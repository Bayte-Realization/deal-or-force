// SPDX-License-Identifier: GPL-3.0-only
//! A review never crosses a simulation yield. The first pass reduces the
//! unmaterialised population slices and identifies the two routes to a break.
//! Between passes the host resolves political stress, war status and the exact
//! MathF.Pow used by this runtime. Neither pass writes to campaign memory.

const BLOCKED: u32 = 1;
const LIST_SHARE: u32 = 2;
const CAN_SPLIT: u32 = 4;
const NATIONAL: u32 = 8;
const FEDERAL: u32 = 16;
const LOSING: u32 = 32;
const TORN: u32 = 64;
const RIPE: u32 = 128;
const MAX_REGIONS: i32 = 1_048_576;

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Rules {
    foreign_minimum: f32,
    divergence_minimum: f32,
    approval_ceiling: f32,
    stability_ceiling: f32,
    base: f32,
    radicalism_floor: f32,
    radicalism: f32,
    weakness_floor: f32,
    weakness: f32,
    war: f32,
    civil_war: f32,
    federal_scale: f32,
    overstretch: f32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Region {
    start: i32,
    count: i32,
    primary_start: i32,
    primary_count: i32,
    flags: u32,
    pressure: f32,
    stability: f32,
    radicalism: f32,
    divergence: f32,
    approval: f32,
    owner_stability: f32,
    overstretch: f32,
    foreign: f32,
    identity_weight: f32,
    cycle: f32,
    relief: f32,
}

struct Census<'a> {
    sizes: &'a [i64],
    cultures: &'a [u16],
    classes: &'a [i32],
    primaries: &'a [i32],
}

fn window<T>(values: &[T], first: i32, len: i32) -> Option<&[T]> {
    if first < 0 || len < 0 {
        return None;
    }
    values.get(first as usize..first as usize + len as usize)
}

impl Census<'_> {
    fn foreign_share(&self, region: &Region) -> Option<f32> {
        let own = window(self.primaries, region.primary_start, region.primary_count)?;
        let sizes = window(self.sizes, region.start, region.count)?;
        let cultures = window(self.cultures, region.start, region.count)?;
        let mut total = 0i64;
        let mut foreign = 0i64;
        for (&size, &culture) in sizes.iter().zip(cultures) {
            if size <= 0 {
                continue;
            }
            // PopulationSoA.GetCulture resolves a missing id to the empty
            // string. Reject a bad slice to the same host reader instead.
            let key = self.classes.get(culture as usize)?;
            total = total.wrapping_add(size);
            if !own.contains(key) {
                foreign = foreign.wrapping_add(size);
            }
        }
        Some(if total <= 0 {
            0.0
        } else {
            foreign as f32 / total as f32
        })
    }

    fn classify(&self, rules: &Rules, region: &mut Region) -> Option<()> {
        if region.flags & !(BLOCKED | LIST_SHARE | CAN_SPLIT) != 0 {
            return None;
        }
        if region.flags & BLOCKED != 0 {
            return Some(());
        }
        if region.flags & LIST_SHARE == 0 {
            region.foreign = self.foreign_share(region)?;
        }
        if !region.foreign.is_finite() || !rules.foreign_minimum.is_finite() {
            return None;
        }
        if region.foreign >= rules.foreign_minimum {
            region.flags |= NATIONAL;
        } else if region.flags & CAN_SPLIT != 0 {
            // Use the host's rejection tests verbatim. Unknown approval is
            // negative and cannot be treated as very low approval.
            if region.divergence < rules.divergence_minimum
                || region.approval < 0.0
                || region.approval > rules.approval_ceiling
                || region.owner_stability > rules.stability_ceiling
            {
                return Some(());
            }
            region.flags |= FEDERAL;
        }
        Some(())
    }
}

impl Region {
    fn gain(&self, rules: &Rules) -> f32 {
        if self.flags & (NATIONAL | FEDERAL) == 0 {
            return 0.0;
        }
        let war = if self.flags & LOSING != 0 {
            rules.war
        } else {
            1.0
        };
        let civil_war = if self.flags & TORN != 0 {
            rules.civil_war
        } else {
            1.0
        };
        let federal = if self.flags & FEDERAL != 0 {
            rules.federal_scale.max(0.0)
        } else {
            1.0
        };
        let stretch = 1.0 + self.overstretch.max(0.0) * rules.overstretch;
        // Order and grouping match SecessionCore.Pressure, including the two
        // multipliers for a losing civil war. Reassociation changes saved bits.
        rules.base
            * self.identity_weight
            * (rules.radicalism_floor + rules.radicalism * self.radicalism.clamp(0.0, 1.0))
            * (1.0 - self.stability.clamp(0.0, 1.0))
            * (rules.weakness_floor + rules.weakness * (1.0 - self.owner_stability.clamp(0.0, 1.0)))
            * war
            * civil_war
            * (1.0 - self.relief)
            * federal
            * stretch
            * self.cycle
    }

    fn advance(&mut self, rules: &Rules) -> Option<()> {
        let gain = self.gain(rules);
        if !self.pressure.is_finite()
            || !gain.is_finite()
            || !rules.base.is_finite()
            || !self.overstretch.is_finite()
            || !rules.federal_scale.is_finite()
        {
            return None;
        }
        if gain <= 0.0 {
            // Negative pressure records a crushed rising. It is not a zero.
            if self.pressure > 0.0 {
                self.pressure = (self.pressure - rules.base).max(0.0);
            }
        } else {
            self.pressure += gain;
            if self.pressure >= 1.0 {
                self.flags |= RIPE;
            }
        }
        self.pressure.is_finite().then_some(())
    }
}

/// # Safety
/// All non-null arrays are aligned and live for the corresponding count. The
/// region scratch is writable and disjoint from all other inputs. A failure
/// invalidates the entire scratch buffer, including any earlier results.
#[no_mangle]
pub unsafe extern "C" fn dof_secession_census_v1(
    rules: *const Rules,
    regions: *mut Region,
    count: i32,
    sizes: *const i64,
    cultures: *const u16,
    rows: i32,
    classes: *const i32,
    class_count: i32,
    primaries: *const i32,
    primary_count: i32,
) -> i32 {
    if rules.is_null()
        || regions.is_null()
        || sizes.is_null()
        || cultures.is_null()
        || classes.is_null()
        || primaries.is_null()
        || !(1..=MAX_REGIONS).contains(&count)
        || !(1..=i32::MAX / 8).contains(&rows)
        || !(1..=65536).contains(&class_count)
        || !(0..=MAX_REGIONS).contains(&primary_count)
    {
        return -1;
    }
    // SAFETY: See caller contract. Counts are bounded to fit 32-bit isize.
    let (rules, regions, census) = unsafe {
        (
            &*rules,
            std::slice::from_raw_parts_mut(regions, count as usize),
            Census {
                sizes: std::slice::from_raw_parts(sizes, rows as usize),
                cultures: std::slice::from_raw_parts(cultures, rows as usize),
                classes: std::slice::from_raw_parts(classes, class_count as usize),
                primaries: std::slice::from_raw_parts(primaries, primary_count as usize),
            },
        )
    };
    for region in regions {
        if census.classify(rules, region).is_none() {
            return -2;
        }
    }
    1
}

/// # Safety
/// The caller lends one rules block and an exclusive, fully initialized,
/// non-overlapping scratch array of count classified regions for this call.
#[no_mangle]
pub unsafe extern "C" fn dof_secession_advance_v1(
    rules: *const Rules,
    regions: *mut Region,
    count: i32,
) -> i32 {
    if rules.is_null() || regions.is_null() || !(1..=MAX_REGIONS).contains(&count) {
        return -1;
    }
    // SAFETY: See caller contract. No pointers survive the synchronous call.
    let (rules, regions) = unsafe {
        (
            &*rules,
            std::slice::from_raw_parts_mut(regions, count as usize),
        )
    };
    for region in regions {
        if region.advance(rules).is_none() {
            return -2;
        }
    }
    1
}

#[cfg(test)]
mod tests {
    use super::*;

    fn census() -> Census<'static> {
        Census {
            sizes: &[50, 20, -4, 0, 30, 50],
            cultures: &[1, 2, 1, 2, 3, 4],
            classes: &[0, 1, 2, 2, 4],
            primaries: &[1, 2],
        }
    }

    fn rules() -> Rules {
        Rules {
            foreign_minimum: 0.5,
            divergence_minimum: 0.6,
            approval_ceiling: 0.2,
            stability_ceiling: 0.4,
            base: 0.125,
            radicalism_floor: 0.5,
            radicalism: 0.5,
            weakness_floor: 0.25,
            weakness: 0.75,
            war: 2.0,
            civil_war: 1.5,
            federal_scale: 0.5,
            overstretch: 0.5,
        }
    }

    #[test]
    fn layout_guards_and_invalid_rows() {
        assert_eq!(std::mem::size_of::<Rules>(), 52);
        assert_eq!(std::mem::size_of::<Region>(), 64);
        let mut region = Region {
            count: 7,
            ..Region::default()
        };
        assert!(census().classify(&rules(), &mut region).is_none());
        region.count = 1;
        region.primary_start = -1;
        assert!(census().classify(&rules(), &mut region).is_none());
        region.primary_start = 0;
        let mut data = census();
        data.classes = &[0];
        assert!(data.classify(&rules(), &mut region).is_none());
        region.pressure = f32::NAN;
        assert!(region.advance(&rules()).is_none());
        // SAFETY: Null and negative counts are checked before any dereference.
        unsafe {
            assert_eq!(
                dof_secession_advance_v1(&rules(), std::ptr::null_mut(), 1),
                -1
            );
            assert_eq!(dof_secession_advance_v1(&rules(), &mut region, -1), -1);
        }
    }

    #[test]
    fn aliases_multiple_primaries_and_positive_sizes_only() {
        let data = census();
        let mut region = Region {
            count: 6,
            primary_count: 2,
            ..Region::default()
        };
        assert_eq!(data.foreign_share(&region), Some(50.0 / 150.0));
        region.primary_count = 1;
        region.primary_start = 1;
        region.start = 1;
        region.count = 5;
        data.classify(&rules(), &mut region).unwrap();
        assert_eq!(region.foreign, 0.5);
        assert_eq!(region.flags, NATIONAL);
        region.primary_count = 0;
        assert_eq!(data.foreign_share(&region), Some(1.0));
        region.start = 2;
        region.count = 2;
        assert_eq!(data.foreign_share(&region), Some(0.0));
    }

    #[test]
    fn federal_boundaries_authoritative_list_and_unknown_approval() {
        let mut region = Region {
            flags: LIST_SHARE | CAN_SPLIT,
            foreign: 0.45,
            approval: 0.2,
            divergence: 0.6,
            owner_stability: 0.4,
            ..Region::default()
        };
        census().classify(&rules(), &mut region).unwrap();
        assert_ne!(region.flags & FEDERAL, 0);
        region.flags &= !FEDERAL;
        region.approval = -1.0;
        census().classify(&rules(), &mut region).unwrap();
        assert_eq!(region.flags & FEDERAL, 0);
        region.approval = 0.0;
        region.flags &= !CAN_SPLIT;
        census().classify(&rules(), &mut region).unwrap();
        assert_eq!(region.flags & FEDERAL, 0);
    }

    #[test]
    fn threshold_is_checked_only_after_a_positive_gain() {
        let mut region = Region {
            flags: FEDERAL | LOSING | TORN,
            pressure: 0.71875,
            radicalism: 2.0,
            stability: -1.0,
            identity_weight: 1.0,
            overstretch: 1.0,
            cycle: 1.0,
            ..Region::default()
        };
        region.advance(&rules()).unwrap();
        assert_eq!(region.pressure, 1.0);
        assert_ne!(region.flags & RIPE, 0);
        region.flags = BLOCKED;
        region.pressure = 1.25;
        region.advance(&rules()).unwrap();
        assert_eq!(region.pressure, 1.125);
        assert_eq!(region.flags & RIPE, 0);
        region.pressure = -0.75;
        region.advance(&rules()).unwrap();
        assert_eq!(region.pressure, -0.75);
        region.pressure = -0.0;
        region.advance(&rules()).unwrap();
        assert_eq!(region.pressure.to_bits(), (-0.0f32).to_bits());
    }
}
