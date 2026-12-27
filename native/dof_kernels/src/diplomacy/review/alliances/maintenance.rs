// SPDX-License-Identifier: GPL-3.0-only
//! Review existing alliances in canonical pair-key order. The effects of
//! leaving an alliance are visible to later rows before the plan is returned.

use super::graph::{Edge, Graph, Pair, ALLIED, HUMAN_A, HUMAN_B, RIVAL};
use super::{run, Frame};

const REFUSED_CALL: u32 = 1 << 8;
const TRADE: u32 = 1 << 9;
const PACT: u32 = 1 << 10;
const EMBARGO: u32 = 1 << 11;
const KNOWN: u32 = ALLIED | RIVAL | HUMAN_A | HUMAN_B | REFUSED_CALL | TRADE | PACT | EMBARGO;

const FIRST_REVIEW: u32 = 1;
const STEADY: u32 = 2;
const STRAINED: u32 = 3;
const RUPTURE: u32 = 4;

#[repr(C)]
pub struct Policy {
    day: i32,
    interval: i32,
    grace: i32,
    rupture: i32,
    response: f32,
    threshold: f32,
}

#[derive(Default)]
#[repr(C)]
pub struct Relationship {
    pair: Pair,
    last: i32,
    since: i32,
    strained: i32,
    cohesion: f32,
    opinion: f32,
    trust: f32,
    politics: f32,
    notoriety: f32,
    overstretch: f32,
}

impl Edge for Relationship {
    fn pair(&self) -> Pair {
        self.pair
    }
}

impl Relationship {
    fn due(&self, policy: &Policy) -> bool {
        self.pair.has(ALLIED)
            && (self.last < 0 || policy.day.wrapping_sub(self.last) >= policy.interval)
    }

    fn target(&self, rows: &[Self], graph: &Graph<'_>) -> Option<f32> {
        if ![
            self.cohesion,
            self.opinion,
            self.trust,
            self.politics,
            self.notoriety,
            self.overstretch,
        ]
        .into_iter()
        .all(f32::is_finite)
        {
            return None;
        }
        // Keep the addition order of the public, explained score. In
        // particular the ideology penalty is one term, not two additions.
        let mut total = 0.55_f32;
        if self.trust != 0.0 {
            total += self.trust;
        }
        total += self.opinion.clamp(-100.0, 100.0) * 0.004;
        total += -self.politics * 0.26 - if self.politics >= 0.55 { 0.12 } else { 0.0 };
        total += -(self.notoriety / 100.0).clamp(0.0, 1.0) * 0.25;
        if self.overstretch > 0.15 {
            total += -self.overstretch * 0.18;
        }
        if self.pair.has(REFUSED_CALL) {
            total -= 0.22;
        }
        if self.pair.has(TRADE) {
            total += 0.08;
        }
        if self.pair.has(PACT) {
            total += 0.05;
        }
        if self.pair.has(EMBARGO) {
            total -= 0.35;
        }
        if graph.fighting_together(self.pair) {
            total += 0.2;
        }
        if graph.conflicts(rows, self.pair) {
            total -= 0.25;
        }
        Some(total.clamp(0.0, 0.98))
    }
}

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Decision {
    row: u32,
    action: u32,
    cohesion: f32,
    strained: i32,
}

impl Decision {
    fn settle(&mut self, policy: &Policy, row: &Relationship, target: f32) {
        self.cohesion = (row.cohesion + (target - row.cohesion) * policy.response.clamp(0.0, 1.0))
            .clamp(0.0, 1.0);
        if self.cohesion >= policy.threshold {
            self.action = STEADY;
            self.strained = 0;
            return;
        }
        self.strained = row.strained.wrapping_add(policy.interval);
        let withdraw = self.strained >= policy.interval.max(policy.rupture)
            && policy.day.wrapping_sub(row.since) >= policy.grace
            && row.pair.humans() != 2;
        self.action = if withdraw { RUPTURE } else { STRAINED };
    }
}

fn plan(
    policy: &Policy,
    rows: &[Relationship],
    graph: &mut Graph<'_>,
    decisions: &mut [Decision],
) -> Option<usize> {
    if policy.day < 0
        || policy.interval < 1
        || !policy.response.is_finite()
        || !policy.threshold.is_finite()
    {
        return None;
    }
    let mut count = 0;
    for (index, row) in rows.iter().enumerate() {
        if row.pair.flags & !KNOWN != 0 || row.pair.has(ALLIED) == row.pair.has(RIVAL) {
            return None;
        }
        if row.due(policy) {
            *decisions.get_mut(count)? = Decision {
                row: index as u32,
                ..Decision::default()
            };
            count += 1;
        }
    }
    let due = &mut decisions[..count];
    due.sort_unstable_by_key(|decision| rows[decision.row as usize].pair.key());
    for decision in due {
        let index = decision.row as usize;
        let row = &rows[index];
        if row.last < 0 {
            decision.action = FIRST_REVIEW;
            continue;
        }
        let target = row.target(rows, graph)?;
        decision.settle(policy, row, target);
        if decision.action == RUPTURE {
            graph.cut(index);
        }
    }
    Some(count)
}

/// # Safety
/// Caller pins a policy, a frame and disjoint buffers as documented by
/// `run`. A negative return discards all output without applying any row.
#[no_mangle]
pub unsafe extern "C" fn dof_alliance_review_v1(
    policy: *const Policy,
    frame: *const Frame<Relationship, Decision>,
) -> i32 {
    unsafe { run(policy, frame, plan) }
}

#[cfg(test)]
mod tests;
