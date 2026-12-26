// SPDX-License-Identifier: GPL-3.0-only
//! A cabinet reviews the day's movement roster in its original order.
//! Return only rows with a possible action. Claims, live sponsors and the
//! command's refusal rules are consulted at commit, including after a refusal.

use std::slice;

const INACTIVE: u32 = 1;
const HAS_SUPPORT: u32 = 2;
const WITHOUT_HQ: u32 = 4;

const FUND_RIVAL: u32 = 1;
const RECOGNISE_RIVAL: u32 = 2;
const DESIGNATE: u32 = 4;
const CRACK_DOWN: u32 = 8;
const RECOGNISE: u32 = 16;
const OFFER_ASYLUM: u32 = 32;
const SPONSOR: u32 = 64;

#[repr(C)]
pub struct Policy {
    seed: u32,
    country: u32,
    day: u32,
    intelligence: u32,
    treasury: f32,
    annual_subsidy: f32,
    treasury_years: f32,
    funded: i32,
    max_funded: i32,
    fund_chance: f32,
    recognise_chance: f32,
    recognition_opinion: f32,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Movement {
    id: u32,
    flags: u32,
    opinion: f32,
    legitimacy: f32,
}

#[repr(C)]
#[derive(Default, Clone, Copy)]
pub struct Proposal {
    index: u32,
    actions: u32,
}

struct Cabinet {
    base: u32,
    can_incite: bool,
    can_fund: bool,
    can_sponsor: bool,
    fund_chance: f32,
    recognise_from: f32,
    recognition_opinion: f32,
}

impl Cabinet {
    fn new(policy: &Policy) -> Self {
        Self {
            base: policy.seed.wrapping_mul(2654435761)
                ^ policy.country.wrapping_mul(2246822519)
                ^ policy.day.wrapping_mul(3266489917),
            can_incite: policy.intelligence != 0,
            can_fund: policy.funded < policy.max_funded
                && policy.treasury >= policy.annual_subsidy * policy.treasury_years,
            can_sponsor: policy.treasury > 5.0,
            fund_chance: policy.fund_chance,
            recognise_from: 1.0 - policy.recognise_chance,
            recognition_opinion: policy.recognition_opinion,
        }
    }

    // Same 24-bit draw as MovementRules.Roll. A discarded proposal never
    // consumes a campaign RNG value or changes the draw for a later movement.
    #[inline]
    fn roll(&self, id: u32) -> f32 {
        let mut h = self.base ^ id.wrapping_mul(668265263);
        h = (h ^ (h >> 15)).wrapping_mul(2246822519);
        h = (h ^ (h >> 13)).wrapping_mul(3266489917);
        ((h ^ (h >> 16)) >> 8) as f32 * (1.0 / 16777216.0)
    }

    #[inline]
    fn backing(&self, opinion: f32, roll: f32) -> u32 {
        if !self.can_incite || opinion <= -20.0 {
            return 0;
        }
        let mut actions = 0;
        if self.can_fund && roll < self.fund_chance {
            actions |= FUND_RIVAL;
        }
        if roll >= self.recognise_from {
            actions |= RECOGNISE_RIVAL;
        }
        actions
    }

    #[inline]
    fn consider(&self, target: &Movement, roll: f32) -> u32 {
        let mut actions = 0;
        // A claim on this country or its ally can make even a popular
        // movement a threat. Keep both branches until that lookup is made.
        if target.opinion <= -30.0 && roll < 0.08 {
            actions |= DESIGNATE;
        }
        if target.flags & HAS_SUPPORT != 0 && roll < 0.35 {
            actions |= CRACK_DOWN;
        }
        if target.opinion <= -40.0 {
            return actions;
        }
        actions |= self.backing(target.opinion, roll);
        if roll < 0.03
            && target.opinion >= self.recognition_opinion - target.legitimacy * 20.0 + 25.0
        {
            actions |= RECOGNISE;
        }
        if target.flags & WITHOUT_HQ != 0 && target.opinion >= 20.0 && roll < 0.25 {
            actions |= OFFER_ASYLUM;
        }
        if self.can_sponsor && target.opinion >= 60.0 && roll < 0.02 {
            actions |= SPONSOR;
        }
        actions
    }
}

fn plan(policy: &Policy, rows: &[Movement], out: &mut [Proposal]) -> Option<usize> {
    let cabinet = Cabinet::new(policy);
    let mut next = 0;
    for (index, row) in rows.iter().enumerate() {
        if row.flags & INACTIVE != 0 {
            continue;
        }
        if !row.opinion.is_finite() || row.flags & !(HAS_SUPPORT | WITHOUT_HQ) != 0 {
            return None;
        }
        let actions = cabinet.consider(row, cabinet.roll(row.id));
        if actions != 0 {
            *out.get_mut(next)? = Proposal {
                index: index as u32,
                actions,
            };
            next += 1;
        }
    }
    Some(next)
}

/// # Safety
/// The caller pins a policy, `count` inputs and a distinct writable output
/// array of the same capacity. Negative status discards the whole result.
#[no_mangle]
pub unsafe extern "C" fn dof_movement_dealings_v1(
    policy: *const Policy,
    rows: *const Movement,
    count: i32,
    out: *mut Proposal,
) -> i32 {
    if !(1..=1_048_576).contains(&count)
        || policy.is_null()
        || !policy.is_aligned()
        || rows.is_null()
        || !rows.is_aligned()
        || out.is_null()
        || !out.is_aligned()
    {
        return -1;
    }
    unsafe {
        plan(
            &*policy,
            slice::from_raw_parts(rows, count as usize),
            slice::from_raw_parts_mut(out, count as usize),
        )
        .map_or(-1, |n| n as i32)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn policy() -> Policy {
        Policy {
            seed: 777,
            country: 6,
            day: 73049,
            intelligence: 1,
            treasury: 6.0,
            annual_subsidy: 1.5,
            treasury_years: 4.0,
            funded: 1,
            max_funded: 2,
            fund_chance: 0.06,
            recognise_chance: 0.02,
            recognition_opinion: 30.0,
        }
    }

    #[test]
    fn ordered_options_survive_at_money_and_opinion_boundaries() {
        let mut policy = policy();
        let row = Movement {
            id: 8,
            flags: HAS_SUPPORT | WITHOUT_HQ,
            opinion: 60.0,
            legitimacy: 0.75,
        };
        let cabinet = Cabinet::new(&policy);
        assert_eq!(
            cabinet.consider(&row, 0.02_f32.next_down()),
            FUND_RIVAL | CRACK_DOWN | RECOGNISE | OFFER_ASYLUM | SPONSOR
        );
        assert_eq!(
            cabinet.consider(&row, 0.02),
            FUND_RIVAL | CRACK_DOWN | RECOGNISE | OFFER_ASYLUM
        );
        assert_eq!(cabinet.consider(&row, 0.06), CRACK_DOWN | OFFER_ASYLUM);
        assert_eq!(cabinet.consider(&row, 0.25), CRACK_DOWN);
        assert_eq!(cabinet.consider(&row, 0.35), 0);
        assert_eq!(cabinet.consider(&row, 1.0 - 0.02), RECOGNISE_RIVAL);
        policy.treasury = policy.treasury.next_down();
        assert_eq!(Cabinet::new(&policy).backing(60.0, 0.01), 0);
        policy.treasury = 6.0;
        policy.funded = policy.max_funded;
        assert_eq!(Cabinet::new(&policy).backing(60.0, 0.01), 0);
        policy.intelligence = 0;
        assert_eq!(Cabinet::new(&policy).backing(60.0, 0.99), 0);
    }

    #[test]
    fn eligibility_handles_modded_recognition_and_hostile_opinions() {
        let mut policy = policy();
        policy.recognition_opinion = -50.0;
        let cabinet = Cabinet::new(&policy);
        let mut row = Movement {
            id: 10,
            flags: 0,
            opinion: -40.0,
            legitimacy: 1.0,
        };
        assert_eq!(cabinet.consider(&row, 0.08), 0);
        assert_eq!(cabinet.consider(&row, 0.01), DESIGNATE);
        row.opinion = -30.0;
        assert_eq!(cabinet.consider(&row, 0.01), DESIGNATE | RECOGNISE);
        row.opinion = -20.0;
        assert_eq!(cabinet.consider(&row, 0.01), RECOGNISE);
        row.opinion = (-20.0_f32).next_up();
        assert_eq!(cabinet.consider(&row, 0.01), FUND_RIVAL | RECOGNISE);
    }

    #[test]
    fn candidates_retain_roster_order_and_skip_dissolved_rows() {
        let mut policy = policy();
        policy.fund_chance = 1.0;
        let mut rows = [9, 8, 77, 42].map(|id| Movement {
            id,
            flags: 0,
            opinion: 0.0,
            legitimacy: 0.5,
        });
        rows[1].flags = INACTIVE;
        let mut out = [Proposal::default(); 4];
        assert_eq!(plan(&policy, &rows, &mut out), Some(3));
        assert_eq!(out.map(|item| item.index), [0, 2, 3, 0]);
        assert!(out[..3].iter().all(|row| row.actions & FUND_RIVAL != 0));
        rows[3].opinion = f32::NAN;
        assert!(plan(&policy, &rows, &mut out).is_none());
    }
}
