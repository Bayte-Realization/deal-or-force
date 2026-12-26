// SPDX-License-Identifier: GPL-3.0-only
//! Long-held ground can become a homeland. An old title may also lapse
//! when a claimant has lost every piece of its original territory.
//! All decisions are proposals. The simulation owns population reads,
//! final share checks, title writes and ordered chronicle publication.

use std::ops::Range;
use std::slice::{from_raw_parts as read, from_raw_parts_mut as write};

const TRACK: i32 = 1;
const SHARE: i32 = 2;
const SETTLED: i32 = 3;
const LIMIT: i32 = 1 << 20;

// Three contiguous lists in the same integer buffer. A title names the
// current map or its origin. A renunciation/remaining piece names an origin.
#[repr(C)]
#[derive(Clone, Copy, Default)]
struct Holder {
    country: i32,
    start: i32,
    home_end: i32,
    renounced_end: i32,
    held_end: i32,
}

impl Holder {
    fn valid(self, length: usize) -> bool {
        self.start >= 0
            && self.start <= self.home_end
            && self.home_end <= self.renounced_end
            && self.renounced_end <= self.held_end
            && self.held_end as usize <= length
    }

    fn home(self) -> Range<usize> {
        self.start as usize..self.home_end as usize
    }

    fn renounced(self) -> Range<usize> {
        self.home_end as usize..self.renounced_end as usize
    }

    fn held(self) -> Range<usize> {
        self.renounced_end as usize..self.held_end as usize
    }
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
struct Region {
    map: i32,
    origin: i32,
    nation: i32,
    tracked: i32,
    since: i32,
    owner: i32,
    acceptance_of: i32,
    acceptance: f32,
    radicalism: f32,
    core_start: i32,
    core_end: i32,
    decision: i32,
    first: i32,
    end: i32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
struct Rules {
    today: i32,
    years: i32,
    fade: i32,
    calm: f32,
}

#[derive(Default)]
struct Register<'a> {
    countries: &'a [Holder],
    titles: &'a [i32],
    rules: Rules,
}

impl Register<'_> {
    fn homeland(&self, region: &Region, slot: i32, country: Holder) -> bool {
        let cores = &self.titles[region.core_start as usize..region.core_end as usize];
        if cores.contains(&slot) {
            return true;
        }
        let home = &self.titles[country.home()];
        home.contains(&region.map) || (region.map != region.origin && home.contains(&region.origin))
    }

    fn integration(&self, region: &Region, owner: Holder, days: i32) -> i32 {
        // Acceptance belongs to the nation that earned it. A successor
        // cannot inherit the predecessor's acceptance by moving the border.
        let accepted = region.acceptance_of == owner.country && region.acceptance >= 1.0;
        let years = self.rules.years;
        if !accepted && (years <= 0 || days < years.wrapping_mul(365)) {
            return 0;
        }
        if self.titles[owner.renounced()].contains(&region.origin)
            || self.homeland(region, region.owner, owner)
        {
            return 0;
        }
        if accepted || (days >= years.wrapping_mul(730) && region.radicalism < self.rules.calm) {
            SETTLED
        } else {
            SHARE
        }
    }

    fn review(&self, regions: &mut [Region], claims: &mut [i32]) -> Result<usize, i32> {
        if self
            .countries
            .iter()
            .any(|holder| !holder.valid(self.titles.len()))
        {
            return Err(-2);
        }
        let mut next = 0;
        for region in regions {
            if region.core_start < 0
                || region.core_end < region.core_start
                || region.core_end as usize > self.titles.len()
            {
                return Err(-2);
            }
            region.first = next as i32;
            region.end = region.first;
            region.decision = 0;
            if region.nation != region.tracked {
                // Initial observation starts the age on campaign day zero.
                region.since = if region.tracked == 0 {
                    -1
                } else {
                    self.rules.today
                };
                region.tracked = region.nation;
                region.decision = TRACK;
                continue;
            }
            if region.owner == -1 {
                continue;
            }
            let Some(&owner) = self.countries.get(region.owner as usize) else {
                return Err(-2);
            };
            let days = self.rules.today.wrapping_sub(region.since.max(0));
            region.decision = self.integration(region, owner, days);
            if self.rules.fade <= 0 || days < self.rules.fade.wrapping_mul(365) {
                continue;
            }
            for (slot, &country) in self.countries.iter().enumerate() {
                if country.country == owner.country
                    || self.titles[country.renounced()].contains(&region.origin)
                    || !self.homeland(region, slot as i32, country)
                {
                    continue;
                }
                let Some(entry) = claims.get_mut(next) else {
                    return Err(-3);
                };
                // A claimant retaining a piece is protected. Keep even
                // that entry to preserve population reads in the host.
                *entry = if self.titles[country.held()].contains(&region.origin) {
                    !(slot as i32)
                } else {
                    slot as i32
                };
                next += 1;
            }
            region.end = next as i32;
        }
        Ok(next)
    }
}

#[repr(C)]
pub struct HomelandReview {
    holders: *const Holder,
    titles: *const i32,
    regions: *mut Region,
    claims: *mut i32,
    holder_count: i32,
    title_count: i32,
    region_count: i32,
    claim_capacity: i32,
    rules: Rules,
}

/// Return the number of ordered title checks. A negative status invalidates
/// both scratch outputs, including any earlier entries.
///
/// # Safety
/// The caller lends a readable frame and four aligned nonoverlapping arrays
/// of the declared lengths. Regions and claims are exclusive for this call.
/// No pointer is retained.
#[no_mangle]
pub unsafe extern "C" fn dof_homeland_review_v1(frame: *const HomelandReview) -> i32 {
    // SAFETY: see the frame contract.
    let Some(frame) = (unsafe { frame.as_ref() }) else {
        return -1;
    };
    if frame.holders.is_null()
        || frame.titles.is_null()
        || frame.regions.is_null()
        || frame.claims.is_null()
        || !(1..=LIMIT).contains(&frame.holder_count)
        || !(1..=LIMIT).contains(&frame.title_count)
        || !(1..=LIMIT).contains(&frame.region_count)
        || !(1..=LIMIT).contains(&frame.claim_capacity)
    {
        return -1;
    }
    // SAFETY: the limits above keep byte spans below isize::MAX even on
    // 32-bit hosts. The caller guarantees lengths and exclusive outputs.
    let result = unsafe {
        let roster = Register {
            countries: read(frame.holders, frame.holder_count as usize),
            titles: read(frame.titles, frame.title_count as usize),
            rules: frame.rules,
        };
        roster.review(
            write(frame.regions, frame.region_count as usize),
            write(frame.claims, frame.claim_capacity as usize),
        )
    };
    result.map_or_else(|status| status, |count| count as i32)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn region(map: i32) -> Region {
        Region {
            map,
            origin: 1,
            nation: 7,
            tracked: 7,
            since: -1,
            owner: 0,
            acceptance_of: -1,
            ..Region::default()
        }
    }

    #[test]
    fn first_observation_then_transfer_reset_the_clock_before_any_title() {
        let roster = Register {
            rules: Rules {
                today: 73051,
                ..Rules::default()
            },
            ..Register::default()
        };
        let mut states = [region(2), region(3)];
        states[0].tracked = 0;
        states[1].tracked = 22;
        assert_eq!(roster.review(&mut states, &mut []), Ok(0));
        assert!(states.iter().all(|r| r.decision == TRACK && r.tracked == 7));
        assert_eq!(states[0].since, -1);
        assert_eq!(states[1].since, 73051);
    }

    #[test]
    fn acceptance_applies_only_to_the_state_that_earned_it() {
        let holders = [Holder {
            country: 10,
            ..Holder::default()
        }];
        let mut roster = Register {
            countries: &holders,
            rules: Rules {
                today: 7300,
                years: 10,
                fade: 0,
                calm: 0.25,
            },
            ..Register::default()
        };
        let mut states = [region(2); 4];
        states[1].radicalism = 0.25;
        states[2].since = 3651;
        states[3].since = 3650;
        assert_eq!(roster.review(&mut states, &mut []), Ok(0));
        assert_eq!(states.map(|r| r.decision), [SETTLED, SHARE, 0, SHARE]);
        roster.rules.years = 0;
        states[2].acceptance = 1.0;
        states[2].acceptance_of = 10;
        states[3].acceptance = 1.0;
        states[3].acceptance_of = 11;
        assert_eq!(roster.review(&mut states, &mut []), Ok(0));
        assert_eq!(states.map(|r| r.decision), [0, 0, SETTLED, 0]);
    }

    #[test]
    fn claimants_are_ordered_and_renouncing_an_origin_overrides_a_core() {
        let holders = [
            Holder {
                country: 4,
                ..Holder::default()
            },
            Holder {
                country: 9,
                start: 0,
                home_end: 1,
                renounced_end: 1,
                held_end: 2,
            },
            Holder {
                country: 14,
                start: 2,
                home_end: 3,
                renounced_end: 4,
                held_end: 4,
            },
            Holder {
                country: 20,
                start: 4,
                home_end: 4,
                renounced_end: 4,
                held_end: 4,
            },
        ];
        let roster = Register {
            countries: &holders,
            titles: &[1, 1, 2, 1, 2, 3],
            rules: Rules {
                today: 365,
                years: 0,
                fade: 1,
                calm: 0.1,
            },
        };
        let mut states = [region(2)];
        states[0].core_start = 4;
        states[0].core_end = 6;
        let mut output = [0; 2];
        assert_eq!(roster.review(&mut states, &mut output[..1]), Err(-3));
        assert_eq!(roster.review(&mut states, &mut output), Ok(2));
        assert_eq!(output, [!1, 3]);
        assert_eq!((states[0].first, states[0].end), (0, 2));
        states[0].core_end = 7;
        assert_eq!(roster.review(&mut states, &mut output), Err(-2));
    }
}
