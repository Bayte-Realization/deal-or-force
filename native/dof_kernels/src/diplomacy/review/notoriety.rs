// SPDX-License-Identifier: GPL-3.0-only
//! Weekly witness concern and the standing terms needed by the opinion panel.
//!
//! The caller selects due relations in dictionary order and keeps the original
//! 512-relation yield boundary. The bystander has no particular victim here.
//! Updating or removing a reason also refreshes the political terms displayed
//! beside it. Both use the same ideological distance and country snapshot.

use super::{batch::valid, identity_affinity, Country, Cycle, Policy};
use std::slice;

const BORDER: u32 = 1;
const ALLY: u32 = 2;
const FRIEND: u32 = 4;
const RIVAL: u32 = 8;
const KNOWN_FLAGS: u32 = BORDER | ALLY | FRIEND | RIVAL;

#[repr(C)]
pub struct WitnessPolicy {
    base: f32,
    threshold: f32,
    near_km: f32,
    region_km: f32,
    neighbour: f32,
    near: f32,
    region: f32,
    ally: f32,
    friend: f32,
    rival: f32,
    ideology: f32,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Observation {
    first: u32,
    second: u32,
    flags: u32,
    notoriety: f32,
    km: f32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Decision {
    remember: u32,
    scale: f32,
    politics: f32,
    identity: f32,
    alignment: f32,
}

impl WitnessPolicy {
    fn finite(&self) -> bool {
        [
            self.base,
            self.threshold,
            self.near_km,
            self.region_km,
            self.neighbour,
            self.near,
            self.region,
            self.ally,
            self.friend,
            self.rival,
            self.ideology,
        ]
        .into_iter()
        .all(f32::is_finite)
    }

    #[inline]
    fn proximity(&self, row: &Observation) -> f32 {
        // The game supplies the original single-precision great-circle
        // distance. Transcendentals must not move a modded threshold.
        if row.flags & BORDER != 0 {
            self.neighbour
        } else if !row.km.is_finite() {
            0.0
        } else if row.km <= self.near_km {
            self.near
        } else if row.km <= self.region_km {
            self.region
        } else {
            0.0
        }
    }

    #[inline]
    fn scale(&self, row: &Observation, distance: f32) -> Option<f32> {
        // Older reasons must be removed even when the threshold is negative.
        if row.notoriety < 8.0 {
            return None;
        }
        let mut concern = self.base + self.proximity(row);
        if row.flags & ALLY != 0 {
            concern += self.ally;
        } else if row.flags & FRIEND != 0 {
            concern += self.friend;
        } else if row.flags & RIVAL != 0 {
            concern += self.rival;
        }
        concern += (distance - 0.4) * self.ideology;
        let scale = (row.notoriety / 60.0).clamp(0.1, 1.5) * concern.clamp(-1.0, 1.0);
        (scale >= self.threshold).then_some(scale)
    }
}

#[inline]
fn decide(
    policy: &Policy,
    witnesses: &WitnessPolicy,
    cycle: &Cycle,
    a: &Country,
    b: &Country,
    row: &Observation,
) -> Decision {
    let economic = a.economy - b.economy;
    let authority = a.authority - b.authority;
    let distance = ((economic * economic + authority * authority).sqrt() / 2.8284).clamp(0.0, 1.0);
    let scale = witnesses.scale(row, distance);
    let mut alignment = 0.0;
    if cycle.ramp > 0.0 {
        alignment = cycle.bias(a, b) * 18.0 * cycle.ramp;
        if a.great != 0 && b.great != 0 {
            alignment -= (8.0 + 10.0 * distance) * cycle.ramp;
        }
    }
    Decision {
        remember: u32::from(scale.is_some()),
        scale: scale.unwrap_or(0.0),
        politics: if policy.ideology > 0.0 {
            (0.38 - distance) * policy.ideology
        } else {
            0.0
        },
        identity: identity_affinity(policy.identity, a, b),
        alignment,
    }
}

fn project(
    policy: &Policy,
    witnesses: &WitnessPolicy,
    countries: &[Country],
    rows: &[Observation],
    decisions: &mut [Decision],
) -> bool {
    if policy.day < 0 || rows.len() != decisions.len() || !witnesses.finite() {
        return false;
    }
    let cycle = Cycle::new(policy);
    for (row, result) in rows.iter().zip(decisions.iter_mut()) {
        let Some(a) = countries.get(row.first as usize) else {
            return false;
        };
        let Some(b) = countries.get(row.second as usize) else {
            return false;
        };
        if row.first == row.second
            || a.tag == 0
            || b.tag == 0
            || row.flags & !KNOWN_FLAGS != 0
            || !row.notoriety.is_finite()
            || ![a.economy, a.authority, b.economy, b.authority]
                .into_iter()
                .all(f32::is_finite)
        {
            return false;
        }
        *result = decide(policy, witnesses, &cycle, a, b, row);
    }
    true
}

/// # Safety
/// All inputs point to pinned, initialized records for the stated lengths.
/// The separate writable decision buffer holds `count` elements. The caller
/// discards the entire scratch buffer on failure. No pointer is retained.
#[no_mangle]
pub unsafe extern "C" fn dof_opinion_notoriety_v1(
    policy: *const Policy,
    witnesses: *const WitnessPolicy,
    countries: *const Country,
    slots: i32,
    rows: *const Observation,
    count: i32,
    decisions: *mut Decision,
) -> i32 {
    if !(1..=1_048_576).contains(&slots)
        || !(1..=512).contains(&count)
        || !valid(policy, 1)
        || !valid(witnesses, 1)
        || !valid(countries, slots)
        || !valid(rows, count)
        || !valid(decisions, count)
    {
        return -1;
    }
    let ok = unsafe {
        project(
            &*policy,
            &*witnesses,
            slice::from_raw_parts(countries, slots as usize),
            slice::from_raw_parts(rows, count as usize),
            slice::from_raw_parts_mut(decisions, count as usize),
        )
    };
    if ok {
        0
    } else {
        -2
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn witnesses() -> WitnessPolicy {
        WitnessPolicy {
            base: 0.125,
            threshold: 0.25,
            near_km: 1500.0,
            region_km: 5000.0,
            neighbour: 0.625,
            near: 0.25,
            region: 0.125,
            ally: -0.5,
            friend: -0.125,
            rival: 0.375,
            ideology: 0.0,
        }
    }

    fn sample() -> Observation {
        Observation {
            first: 0,
            second: 1,
            flags: 0,
            notoriety: 60.0,
            km: 5000.0,
        }
    }

    #[test]
    fn inclusive_geography_and_threshold_match_the_witness_panel() {
        let w = witnesses();
        let mut row = sample();
        assert_eq!(w.scale(&row, 0.0), Some(0.25));
        row.km = row.km.next_up();
        assert_eq!(w.scale(&row, 0.0), None);
        row.km = w.near_km;
        assert_eq!(w.scale(&row, 0.0), Some(0.375));
        row.km = row.km.next_up();
        assert_eq!(w.scale(&row, 0.0), Some(0.25));
        row.km = f32::INFINITY;
        assert_eq!(w.scale(&row, 0.0), None);
        row.flags = BORDER | ALLY | RIVAL;
        assert_eq!(w.scale(&row, 0.0), Some(0.25));
        row.flags = BORDER | FRIEND;
        assert_eq!(w.scale(&row, 0.0), Some(0.625));
        row.flags = BORDER | RIVAL;
        row.notoriety = 1000.0;
        assert_eq!(w.scale(&row, 0.0), Some(1.5));
    }

    #[test]
    fn mods_can_admit_negative_concern_but_not_expired_notoriety() {
        let mut w = witnesses();
        w.threshold = -1.0;
        let mut row = sample();
        row.flags = ALLY;
        row.notoriety = 8.0;
        assert_eq!(w.scale(&row, 0.0), Some((8.0 / 60.0) * -0.25));
        row.notoriety = 8.0_f32.next_down();
        assert_eq!(w.scale(&row, 0.0), None);
    }

    #[test]
    fn projected_terms_match_regular_review_and_reject_bad_endpoints() {
        let mut p = Policy {
            seed: 872,
            day: 0,
            shift: -0.14,
            ideology: 27.5,
            social: 7.0,
            identity: 9.0,
            floor: -10.0,
            ceiling: 4.0,
        };
        let countries = [0x41414100, 0x42424200].map(|tag| Country {
            tag,
            culture: 7,
            faith: 5,
            great: 1,
            economy: if tag == 0x41414100 { -0.9 } else { 0.4 },
            authority: -0.2,
        });
        let pair = super::super::Pair {
            a: 0,
            b: 1,
            ab: 0.0,
            ba: 0.0,
            left: 0.0,
            right: 0.0,
            bonus: 0.0,
            base: 0.0,
            against: 0.0,
            support: 0.0,
        };
        let mut rows = [
            sample(),
            Observation {
                first: 1,
                second: 0,
                ..sample()
            },
        ];
        let mut results = [Decision::default(); 2];
        for day in [0, 365, 366, 372, 3650, 73049, i32::MAX] {
            p.day = day;
            assert!(project(&p, &witnesses(), &countries, &rows, &mut results));
            let mut out = [0.0];
            assert_eq!(
                super::super::review(&p, &countries, slice::from_ref(&pair), &mut out),
                0
            );
            for result in results {
                let mut total = result.politics + result.identity;
                if result.alignment.abs() >= 0.05 {
                    total += result.alignment;
                }
                assert_eq!(total.to_bits(), out[0].to_bits());
            }
        }
        for endpoint in [1, 2, u32::MAX] {
            rows[1].second = endpoint;
            assert!(!project(&p, &witnesses(), &countries, &rows, &mut results));
        }
        assert_eq!(
            unsafe {
                dof_opinion_notoriety_v1(
                    &p,
                    &witnesses(),
                    countries.as_ptr(),
                    2,
                    rows.as_ptr(),
                    513,
                    results.as_mut_ptr(),
                )
            },
            -1
        );
    }
}
