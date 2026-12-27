// SPDX-License-Identifier: GPL-3.0-only
//! A shift can be triggered by an abandoned guarantee, an attack on a
//! protected country, a territorial loss or a change of political course.
//! Human partners receive a letter. Their protection stays on the board.

use super::graph::{
    Edge, Graph, Pair, ALLIED, GUARANTEES_A, GUARANTEES_B, LIVING_A, LIVING_B, RIVAL,
};
use super::{run, Frame};

const FORBIDDEN: u32 = 1 << 8;
const INELIGIBLE: u32 = 1 << 9;
const PENDING: u32 = 1 << 10;
const ABANDONED: u32 = 1 << 11;
const WITHDRAWN: u32 = 1 << 12;
const LOST_A: u32 = 1 << 13;
const LOST_B: u32 = 1 << 14;
const TOOK_LAND: u32 = 1 << 15;
const ALLIANCE_REASON: u32 = 1 << 16;
const GUARANTEED: u32 = 1 << 17;
const INWARD_A: u32 = 1 << 18;
const OUTWARD_A: u32 = 1 << 19;
const INWARD_B: u32 = 1 << 20;
const OUTWARD_B: u32 = 1 << 21;
const KNOWN: u32 = (1 << 22) - 1;

const GUARANTEE: u32 = 1;
const FRIEND: u32 = 2;
const LAND: u32 = 3;
const OPINION: u32 = 4;

#[repr(C)]
pub struct Policy {
    day: i32,
    cooldown: i32,
    observer: i32,
    threshold: f32,
    alliance_opinion: f32,
}

#[derive(Default)]
#[repr(C)]
pub struct Relationship {
    pair: Pair,
    last: i32,
    broken_by: i32,
    opinion: f32,
    politics: f32,
    realignment: f32,
}

impl Edge for Relationship {
    fn pair(&self) -> Pair {
        self.pair
    }
}

impl Relationship {
    fn due(&self, policy: &Policy) -> bool {
        !self.pair.has(FORBIDDEN | PENDING | RIVAL)
            && (self.last < 0 || policy.day.wrapping_sub(self.last) >= policy.cooldown.max(1))
            && (self.broken_by >= 0
                || self
                    .pair
                    .has(ALLIED | GUARANTEES_A | GUARANTEES_B | ABANDONED))
    }

    fn eligible(&self, policy: &Policy) -> bool {
        self.pair.has(LIVING_A)
            && self.pair.has(LIVING_B)
            && !self.pair.has(INELIGIBLE)
            && self.pair.humans() < 2
            && (policy.observer == 0 || self.pair.humans() == 0)
    }

    fn abandoned(&self) -> Option<u32> {
        let p = self.pair;
        if self.broken_by == p.a as i32 {
            return Some(p.b);
        }
        if self.broken_by == p.b as i32 {
            return Some(p.a);
        }
        p.has(WITHDRAWN | ABANDONED).then_some(p.a.max(p.b))
    }

    fn lost_territory(&self) -> Option<u32> {
        let p = self.pair;
        match (p.has(LOST_A), p.has(LOST_B)) {
            (true, false) => Some(p.a),
            (false, true) => Some(p.b),
            (true, true) => Some(p.a.min(p.b)),
            (false, false) => p.has(TOOK_LAND).then_some(p.a.min(p.b)),
        }
    }

    fn estranged(&self, policy: &Policy) -> bool {
        let p = self.pair;
        let underlying = self.opinion
            - if p.has(ALLIANCE_REASON) {
                policy.alliance_opinion
            } else {
                0.0
            };
        if self.opinion <= policy.threshold || underlying <= policy.threshold {
            return true;
        }
        if p.has(GUARANTEED) {
            return false;
        }
        let clash = (p.has(INWARD_A) && p.has(OUTWARD_B)) || (p.has(INWARD_B) && p.has(OUTWARD_A));
        let divergence = (self.politics >= 0.45 || clash) && underlying <= 0.0;
        divergence || (policy.day >= 730 && self.realignment <= -0.40 && underlying < 15.0)
    }

    fn cause(&self, policy: &Policy, rows: &[Self], graph: &Graph<'_>) -> Option<(u32, u32)> {
        if let Some(actor) = self.abandoned() {
            return Some((GUARANTEE, actor));
        }
        if let Some(actor) = graph.offended(rows, self.pair) {
            return Some((FRIEND, actor));
        }
        if let Some(actor) = self.lost_territory() {
            return Some((LAND, actor));
        }
        self.estranged(policy)
            .then_some((OPINION, self.pair.a.min(self.pair.b)))
    }
}

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Decision {
    row: u32,
    cause: u32,
    actor: u32,
}

fn plan(
    policy: &Policy,
    rows: &[Relationship],
    graph: &mut Graph<'_>,
    decisions: &mut [Decision],
) -> Option<usize> {
    if policy.day < 0 || !policy.threshold.is_finite() || !policy.alliance_opinion.is_finite() {
        return None;
    }
    let mut count = 0;
    for (index, row) in rows.iter().enumerate() {
        if row.pair.flags & !KNOWN != 0 {
            return None;
        }
        // Every due pair gets a work slice, including pairs which do nothing.
        if row.due(policy) {
            *decisions.get_mut(count)? = Decision {
                row: index as u32,
                ..Decision::default()
            };
            count += 1;
        }
    }
    let due = &mut decisions[..count];
    // This review uses the recorded endpoint order, unlike maintenance.
    due.sort_unstable_by_key(|decision| {
        let pair = rows[decision.row as usize].pair;
        (pair.a, pair.b)
    });
    for decision in due {
        let index = decision.row as usize;
        let row = &rows[index];
        if !row.eligible(policy) {
            continue;
        }
        if ![row.opinion, row.politics, row.realignment]
            .into_iter()
            .all(f32::is_finite)
        {
            return None;
        }
        if let Some((cause, actor)) = row.cause(policy, rows, graph) {
            decision.cause = cause;
            decision.actor = actor;
            if row.pair.humans() == 0 {
                graph.cut(index);
            }
        }
    }
    Some(count)
}

/// # Safety
/// Caller pins the policy and frame with disjoint initialized arrays. No
/// pointer survives this call. Ignore all output on a negative result.
#[no_mangle]
pub unsafe extern "C" fn dof_alliance_shifts_v1(
    policy: *const Policy,
    frame: *const Frame<Relationship, Decision>,
) -> i32 {
    unsafe { run(policy, frame, plan) }
}

#[cfg(test)]
mod tests;
