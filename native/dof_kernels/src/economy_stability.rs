// SPDX-License-Identifier: GPL-3.0-only
//! Economic-week regional stability, administrative strain and national targets.
//! One pass over each country's regions in campaign order. Borrow the existing
//! cohort columns only for states whose list has not been exposed for editing.

use crate::simd::{clamp01_f32, clamp_f32, lerp_clamped_f32, max0_f32};

const CAPITAL: u32 = 1;
const UNCLAIMED: u32 = 2;
const HOMELAND: u32 = 4;
const AUTONOMOUS: u32 = 8;
const AT_WAR: u32 = 1;
const PRINCIPAL: u32 = 2;
const LOCAL_DISPUTE: u32 = 4;
const RELOCATED: u32 = 8;

#[repr(C)]
#[derive(Default)]
pub struct Rules {
    day: i32,
    continuous: i32,
    capacity: i32,
    base: f32,
    tolerance: f32,
    living: f32,
    radicalism: f32,
    minority: f32,
    occupation: f32,
    literacy: f32,
    capital_share: f32,
    war: f32,
    war_support: f32,
    ally_share: f32,
    imperial: f32,
    floor: f32,
    ceiling: f32,
    minority_relief: f32,
    strain_relief: f32,
    autonomous_weight: f32,
    foreign_threshold: f32,
    frontier_relief: f32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Country {
    population: i64,
    end: u32,
    subjects: i32,
    flags: u32,
    first_war_day: i32,
    literacy_offset: f32,
    support: f32,
    bias: f32,
    governance: f32,
    memory: f32,
    consent: f32,
    primary_start: u32,
    primary_end: u32,
    // These terms also feed the player's numerical breakdown.
    capital: f32,
    country: f32,
    war_cost: f32,
    overstretch: f32,
    raw_target: f32,
    target: f32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Region {
    population: i64,
    flags: u32,
    provinces: i32,
    held: i32,
    living: f32,
    literacy: f32,
    urban: f32,
    radicalism: f32,
    foreign_share: f32,
    accepted: f32,
    divergence: f32,
    settled: f32,
    group_start: u32,
    group_end: u32,
    reserved: u32,
}

struct Population<'a> {
    size: &'a [i64],
    culture: &'a [u16],
    primary: &'a [u16],
}

impl Population<'_> {
    #[inline]
    fn foreign_share(&self, r: &Region, primary: &[u16]) -> f32 {
        let rows = r.group_start as usize..r.group_end as usize;
        if rows.is_empty() {
            return r.foreign_share;
        }
        let mut total = 0i64;
        let mut foreign = 0i64;
        for (&size, id) in self.size[rows.clone()].iter().zip(&self.culture[rows]) {
            if size <= 0 {
                continue;
            }
            total = total.wrapping_add(size);
            if !primary.contains(id) {
                foreign = foreign.wrapping_add(size);
            }
        }
        if total <= 0 {
            0.0
        } else {
            foreign as f32 / total as f32
        }
    }
}

#[inline]
fn regional_stability(d: &Rules, n: &Country, r: &Region, ramp: f32, occupied: f32) -> f32 {
    let adaptive = clamp_f32(
        0.45 + 0.16 * clamp01_f32(r.literacy) + 0.10 * clamp01_f32(r.urban),
        0.45,
        0.68,
    );
    let expected = lerp_clamped_f32(d.tolerance, adaptive, ramp);
    let minority_factor = if r.accepted <= 0.0 {
        1.0
    } else {
        1.0 - clamp01_f32(d.minority_relief) * r.accepted
    };
    let value = d.base + (r.living - expected) * d.living
        - r.radicalism * d.radicalism
        - r.foreign_share * d.minority * minority_factor
        + (r.literacy + n.literacy_offset - 0.5) * d.literacy
        - occupied * d.occupation;
    clamp01_f32(value)
}

#[inline]
fn strain(d: &Rules, n: &Country, r: &Region) -> f32 {
    if r.flags & UNCLAIMED != 0 {
        return 0.0;
    }
    if r.flags & HOMELAND == 0 && r.foreign_share >= d.foreign_threshold {
        let mut weight = 0.4 + 0.6 * clamp01_f32(r.radicalism / 0.4);
        if r.accepted > 0.0 {
            weight *= 1.0 - clamp01_f32(d.strain_relief) * r.accepted;
        }
        if r.flags & AUTONOMOUS != 0 {
            weight *= max0_f32(d.autonomous_weight);
        }
        return weight;
    }
    if d.day > 0 && r.flags & CAPITAL == 0 && r.divergence >= 0.50 {
        if d.continuous == 0 {
            return 0.5;
        }
        let people = 10.0 * r.population.max(0) as f32 / n.population.max(1) as f32;
        return people.min(0.5) * clamp01_f32((r.divergence - 0.5) / 0.30);
    }
    0.0
}

fn evaluate(d: &Rules, n: &mut Country, regions: &mut [Region], pop: &Population<'_>) {
    let primary = &pop.primary[n.primary_start as usize..n.primary_end as usize];
    let ramp = clamp01_f32((d.day as f32 - 365.0) / 1095.0);
    let relief = clamp01_f32(d.frontier_relief);
    let mut capital = -1.0;
    let mut weighted = 0.0f64;
    let mut people = 0i64;
    let mut exposed = 0.0f64;
    let mut strained = 0.0f32;
    for r in regions {
        r.foreign_share = pop.foreign_share(r, primary);
        let occupied = if r.provinces == 0 {
            0.0
        } else {
            r.provinces.wrapping_sub(r.held) as f32 / r.provinces as f32
        };
        r.settled = regional_stability(d, n, r, ramp, occupied);
        if r.flags & CAPITAL != 0 {
            capital = r.settled;
        }
        if r.population > 0 {
            // The managed rule deliberately widens the population products
            // and accumulators only. Do not fold these into the f32 formulas.
            if relief > 0.0 && r.held < r.provinces {
                exposed += f64::from(occupied) * r.population as f64;
            }
            weighted += f64::from(r.settled) * r.population as f64;
            people = people.wrapping_add(r.population);
        }
        strained += strain(d, n, r);
    }
    if d.day > 0 && n.subjects > 2 {
        strained += (n.subjects - 2) as f32 * 0.5;
    }
    n.overstretch = if strained <= d.capacity as f32 {
        0.0
    } else {
        let excess = (strained - d.capacity as f32) * 0.08;
        if excess > 1.0 {
            1.0
        } else {
            excess
        }
    };
    n.country = if people > 0 {
        (weighted / people as f64) as f32
    } else {
        d.base
    };
    n.capital = if capital < 0.0 {
        n.country * 0.85
    } else {
        capital
    };
    let share = clamp01_f32(d.capital_share);
    let geography = n.capital * share + n.country * (1.0 - share);
    n.war_cost = 0.0;
    if n.flags & AT_WAR != 0 {
        let stake = if n.flags & PRINCIPAL != 0 {
            1.0
        } else {
            clamp01_f32(d.ally_share)
        };
        n.war_cost = d.war * stake + (1.0 - n.support) * d.war_support;
        if relief > 0.0 && people > 0 && n.flags & (RELOCATED | LOCAL_DISPUTE) == LOCAL_DISPUTE {
            let duration = clamp01_f32(d.day.wrapping_sub(n.first_war_day) as f32 / 365.0);
            let exposure = clamp01_f32((10.0 * exposed / people as f64) as f32);
            n.war_cost *= 1.0 - relief * (1.0 - duration) * (1.0 - exposure);
        }
    }
    let relocation = if n.flags & RELOCATED != 0 { 0.05 } else { 0.0 };
    n.raw_target = geography - n.war_cost - n.overstretch * d.imperial - relocation
        + n.bias
        + n.governance
        + n.memory;
    if n.consent != 0.0 {
        n.raw_target += n.consent;
    }
    n.target = clamp_f32(n.raw_target, d.floor, d.ceiling);
}

/// # Safety
/// For a nonempty call rules points to one initialized Rules. Each nonempty
/// table is aligned, initialized and contiguous in one allocation. Countries
/// and regions are exclusively writable and disjoint from all other inputs.
/// Size and culture both have row_count elements. They and the primary IDs
/// remain read-only until return. No pointers are retained.
#[no_mangle]
#[allow(clippy::too_many_arguments)]
pub unsafe extern "C" fn dof_economy_stability_soa_v1(
    rules: *const Rules,
    countries: *mut Country,
    nation_count: u32,
    regions: *mut Region,
    region_count: u32,
    size: *const i64,
    culture: *const u16,
    row_count: u32,
    primary: *const u16,
    primary_count: u32,
) -> i32 {
    let nc = nation_count as usize;
    let rc = region_count as usize;
    let rows = row_count as usize;
    let pc = primary_count as usize;
    if nc == 0 {
        return if rc == 0 { 0 } else { -2 };
    }
    if countries.is_null()
        || rules.is_null()
        || (rc > 0 && regions.is_null())
        || (rows > 0 && (size.is_null() || culture.is_null()))
        || (pc > 0 && primary.is_null())
    {
        return -1;
    }
    if nc > isize::MAX as usize / std::mem::size_of::<Country>()
        || rc > isize::MAX as usize / std::mem::size_of::<Region>()
        || rows > isize::MAX as usize / std::mem::size_of::<i64>()
        || pc > isize::MAX as usize / std::mem::size_of::<u16>()
    {
        return -2;
    }
    let nations = std::slice::from_raw_parts_mut(countries, nc);
    // Validate the entire partition before writing any result, including
    // repeated endpoints for landless movements and governments in exile.
    let mut start = 0;
    for n in nations.iter() {
        let end = n.end as usize;
        if end < start || end > rc || n.primary_start > n.primary_end || n.primary_end as usize > pc
        {
            return -3;
        }
        start = end;
    }
    if start != rc {
        return -3;
    }
    let states = if rc == 0 {
        &mut []
    } else {
        std::slice::from_raw_parts_mut(regions, rc)
    };
    for r in states.iter() {
        if r.group_start > r.group_end || r.group_end as usize > rows {
            return -3;
        }
    }
    let pop = Population {
        size: if rows == 0 {
            &[]
        } else {
            std::slice::from_raw_parts(size, rows)
        },
        culture: if rows == 0 {
            &[]
        } else {
            std::slice::from_raw_parts(culture, rows)
        },
        primary: if pc == 0 {
            &[]
        } else {
            std::slice::from_raw_parts(primary, pc)
        },
    };
    start = 0;
    for n in nations {
        let end = n.end as usize;
        evaluate(&*rules, n, &mut states[start..end], &pop);
        start = end;
    }
    0
}

#[cfg(test)]
mod tests {
    use super::*;

    fn run(
        d: &Rules,
        n: &mut [Country],
        r: &mut [Region],
        sizes: &[i64],
        cultures: &[u16],
        primary: &[u16],
    ) -> i32 {
        assert_eq!(sizes.len(), cultures.len());
        unsafe {
            dof_economy_stability_soa_v1(
                d,
                n.as_mut_ptr(),
                n.len() as u32,
                r.as_mut_ptr(),
                r.len() as u32,
                sizes.as_ptr(),
                cultures.as_ptr(),
                sizes.len() as u32,
                primary.as_ptr(),
                primary.len() as u32,
            )
        }
    }

    #[test]
    fn invalid_partitions_leave_the_first_result_untouched() {
        assert_eq!(std::mem::size_of::<Rules>(), 88);
        assert_eq!(std::mem::size_of::<Country>(), 80);
        assert_eq!(std::mem::size_of::<Region>(), 64);
        let d = Rules::default();
        let mut nations = [
            Country {
                end: 1,
                target: 33.0,
                ..Country::default()
            },
            Country::default(),
        ];
        let mut regions = [Region {
            settled: 17.0,
            ..Region::default()
        }];
        assert_eq!(run(&d, &mut nations, &mut regions, &[], &[], &[]), -3);
        nations[1].end = 1;
        regions[0].group_end = 3;
        assert_eq!(run(&d, &mut nations, &mut regions, &[1], &[0], &[]), -3);
        regions[0].group_end = 0;
        nations[1].primary_end = 2;
        assert_eq!(run(&d, &mut nations, &mut regions, &[], &[], &[2]), -3);
        assert_eq!(nations[0].target, 33.0);
        assert_eq!(regions[0].settled, 17.0);
    }

    #[test]
    fn mixed_authority_occupation_subjects_and_exile() {
        let d = Rules {
            base: 0.62,
            day: 730,
            ceiling: 0.98,
            minority: 0.3,
            minority_relief: 0.5,
            strain_relief: 0.6,
            autonomous_weight: 0.4,
            foreign_threshold: 0.35,
            occupation: 0.55,
            capital_share: 0.35,
            war: 0.08,
            ally_share: 0.4,
            war_support: 0.1,
            frontier_relief: 0.65,
            imperial: 0.18,
            ..Rules::default()
        };
        let mut nations = [
            Country {
                population: 4_000_000_000,
                end: 2,
                primary_end: 2,
                subjects: 6,
                flags: AT_WAR | LOCAL_DISPUTE,
                first_war_day: 639,
                support: 0.55,
                ..Country::default()
            },
            Country {
                end: 2,
                flags: RELOCATED,
                ..Country::default()
            },
        ];
        let mut regions = [
            Region {
                flags: CAPITAL | HOMELAND,
                population: 3_000_000_000,
                provinces: 100,
                held: 98,
                group_end: 5,
                ..Region::default()
            },
            Region {
                flags: AUTONOMOUS,
                population: 1_000_000_000,
                foreign_share: 0.44,
                accepted: 0.2,
                radicalism: 0.25,
                ..Region::default()
            },
        ];
        assert_eq!(
            run(
                &d,
                &mut nations,
                &mut regions,
                &[1_000_000_000, 1_000_000_000, 1_000_000_000, -20, 0],
                &[2, 4, 7, 9, 10],
                &[2, 7]
            ),
            0
        );
        assert_eq!(regions[0].foreign_share, 1.0 / 3.0);
        assert_eq!(regions[1].foreign_share, 0.44);
        assert_eq!(regions[0].settled, 0.62 - (1.0 / 3.0) * 0.3 - 0.02 * 0.55);
        assert_eq!(regions[1].settled, 0.62 - 0.44 * 0.3 * (1.0 - 0.5 * 0.2));
        let mean =
            (f64::from(regions[0].settled) * 3e9 + f64::from(regions[1].settled) * 1e9) / 4e9;
        assert_eq!(nations[0].country, mean as f32);
        let weight = (0.4 + 0.6 * (0.25 / 0.4)) * (1.0 - 0.6 * 0.2) * 0.4;
        assert_eq!(nations[0].overstretch, (weight + 4.0 * 0.5) * 0.08);
        let exposure = (10.0 * f64::from(0.02f32) * 3e9 / 4e9) as f32;
        let cost = (0.08 * 0.4 + (1.0 - 0.55) * 0.1)
            * (1.0 - 0.65 * (1.0 - 91.0 / 365.0) * (1.0 - exposure));
        assert_eq!(nations[0].war_cost.to_bits(), cost.to_bits());
        assert_eq!(nations[1].country, d.base);
        assert_eq!(nations[1].capital, d.base * 0.85);
        nations[0].flags |= RELOCATED | PRINCIPAL;
        assert_eq!(
            run(&d, &mut nations, &mut regions, &[1; 5], &[7; 5], &[2, 7]),
            0
        );
        assert_eq!(nations[0].war_cost, 0.08 + (1.0 - 0.55) * 0.1);
        assert_eq!(regions[0].foreign_share, 0.0);
    }
}
