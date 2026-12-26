// SPDX-License-Identifier: GPL-3.0-only
//! Reduce opinion reasons, plan ordered removals and score their relations in
//! one call. The game applies the plan only after the entire batch succeeds.

use super::{review, Country, Pair, Policy};
use std::slice;

mod territory;
mod zones;

const FADING: u32 = 1;
const WITNESS: u32 = 2;

#[repr(C)]
pub struct Reason {
    opinion: f32,
    scale: f32,
    stacks: i32,
    granted: i32,
    expires: i32,
    flags: u32,
}

#[repr(C)]
pub struct Segment {
    // The start is the previous relation's end. Keep the original boundaries
    // even when a reason expires so each list can be compacted independently.
    end: i32,
    kept: i32,
}

impl Reason {
    #[inline]
    fn weight(&self, today: i32) -> Option<f32> {
        if self.opinion == 0.0
            || !self.scale.is_finite()
            || (self.expires > 0 && self.expires <= today)
        {
            return None;
        }
        let scale = if self.scale <= 0.0 { 1.0 } else { self.scale };
        let mut value = self.opinion * self.stacks.max(1) as f32 * scale;
        if self.flags & FADING != 0 && self.expires > 0 {
            let life = self.expires.wrapping_sub(self.granted).max(1) as f32;
            let left = self.expires.wrapping_sub(today).max(0) as f32;
            value *= left / life;
            // Small permanent reasons remain in the save. Only a decaying
            // modifier is forgotten early when it drops below the threshold.
            if value.abs() < 0.05 {
                return None;
            }
        }
        Some(value)
    }
}

fn reduce(pair: &mut Pair, today: i32, reasons: &[Reason], survivors: &mut [i32]) -> usize {
    let (mut sum, mut against, mut support) = (0.0_f32, 0.0_f32, 0.0_f32);
    let mut kept = 0;
    for (i, reason) in reasons.iter().enumerate() {
        let Some(weight) = reason.weight(today) else {
            continue;
        };
        survivors[kept] = i as i32;
        kept += 1;
        if weight.abs() < 0.05 {
            continue;
        }
        sum += weight;
        if reason.flags & WITNESS != 0 {
            if weight < 0.0 {
                against += weight;
            } else {
                support += weight;
            }
        }
    }
    // Pair.base carries ForeignSway on entry. Adding it after the reasons
    // follows the exact single-precision order of the settlement and panel.
    if pair.base != 0.0 {
        sum += pair.base;
    }
    pair.base = sum;
    pair.against = against;
    pair.support = support;
    kept
}

fn settle(
    policy: &Policy,
    countries: &[Country],
    pairs: &mut [Pair],
    segments: &mut [Segment],
    reasons: &[Reason],
    survivors: &mut [i32],
    scores: &mut [f32],
) -> i32 {
    if pairs.len() != segments.len() || reasons.len() != survivors.len() {
        return -1;
    }
    let (mut start, mut removed) = (0, 0);
    for (pair, segment) in pairs.iter_mut().zip(segments) {
        let end = segment.end as usize;
        if end < start || end > reasons.len() {
            return -1;
        }
        let kept = reduce(
            pair,
            policy.day,
            &reasons[start..end],
            &mut survivors[start..end],
        );
        segment.kept = kept as i32;
        removed += end - start - kept;
        start = end;
    }
    if start != reasons.len() {
        return -1;
    }
    match review(policy, countries, pairs, scores) {
        0 => removed as i32,
        failure => failure,
    }
}

pub(super) fn valid<T>(ptr: *const T, len: i32) -> bool {
    len > 0
        && !ptr.is_null()
        && ptr.is_aligned()
        && len as usize <= isize::MAX as usize / size_of::<T>()
}

/// # Safety
/// Caller pins a policy, `slots` countries, `count` pairs, segments and
/// scores, and `terms` reasons and survivor indices. All mutable slices are
/// disjoint from one another and the inputs. Negative status discards all
/// scratch output, otherwise the result is the number of removed reasons.
#[no_mangle]
pub unsafe extern "C" fn dof_opinion_settle_v2(
    policy: *const Policy,
    countries: *const Country,
    slots: i32,
    pairs: *mut Pair,
    count: i32,
    segments: *mut Segment,
    reasons: *const Reason,
    terms: i32,
    survivors: *mut i32,
    scores: *mut f32,
) -> i32 {
    if !valid(policy, 1)
        || !(1..=1_048_576).contains(&slots)
        || !(1..=16_384).contains(&count)
        || !valid(countries, slots)
        || !valid(pairs, count)
        || !valid(segments, count)
        || !valid(scores, count)
        || (terms != 0 && (!valid(reasons, terms) || !valid(survivors, terms)))
    {
        return -1;
    }
    unsafe {
        let (input, keep) = if terms == 0 {
            (&[][..], &mut [][..])
        } else {
            (
                slice::from_raw_parts(reasons, terms as usize),
                slice::from_raw_parts_mut(survivors, terms as usize),
            )
        };
        settle(
            &*policy,
            slice::from_raw_parts(countries, slots as usize),
            slice::from_raw_parts_mut(pairs, count as usize),
            slice::from_raw_parts_mut(segments, count as usize),
            input,
            keep,
            slice::from_raw_parts_mut(scores, count as usize),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn reason(opinion: f32, expires: i32, flags: u32) -> Reason {
        Reason {
            opinion,
            scale: 1.0,
            stacks: 1,
            granted: 0,
            expires,
            flags,
        }
    }

    fn pair(sway: f32) -> Pair {
        Pair {
            a: 0,
            b: 1,
            ab: 0.0,
            ba: 0.0,
            left: 0.0,
            right: 0.0,
            bonus: 0.0,
            base: sway,
            against: 0.0,
            support: 0.0,
        }
    }

    #[test]
    fn compaction_keeps_small_standing_reasons_and_exact_cutoff() {
        let mut p = pair(3.0);
        let mut index = [-1; 8];
        let reasons = [
            reason(0.01, 0, 0),
            reason(0.09, 20, FADING),
            reason(-0.1, 20, FADING | WITNESS),
            reason(7.0, 10, WITNESS),
            reason(2.0, 0, WITNESS),
            reason(0.0, 0, 0),
            Reason {
                scale: f32::NAN,
                ..reason(5.0, 0, 0)
            },
            Reason {
                scale: -1.0,
                stacks: 0,
                ..reason(1.0, 0, 0)
            },
        ];
        assert_eq!(reduce(&mut p, 10, &reasons, &mut index), 4);
        assert_eq!(&index[..4], &[0, 2, 4, 7]);
        assert_eq!(p.base.to_bits(), 5.95_f32.to_bits());
        assert_eq!(p.against, -0.05);
        assert_eq!(p.support, 2.0);
    }

    #[test]
    fn sway_is_added_last_and_overflowing_dates_wrap() {
        let mut p = pair(0.5);
        let mut slots = [0; 2];
        let reasons = [reason(16_777_216.0, 0, 0), reason(-16_777_216.0, 0, 0)];
        assert_eq!(reduce(&mut p, 3, &reasons, &mut slots), 2);
        assert_eq!(p.base, 0.5);
        let wrapped = Reason {
            granted: i32::MIN,
            ..reason(3.0, 10, FADING)
        };
        assert_eq!(wrapped.weight(8), Some(6.0));
    }

    #[test]
    fn bad_boundaries_never_publish_scores() {
        let policy = Policy {
            seed: 1,
            day: 2,
            shift: 0.0,
            ideology: 0.0,
            social: 0.0,
            identity: 0.0,
            floor: 0.0,
            ceiling: 0.0,
        };
        let mut p = [pair(1.0)];
        let mut segments = [Segment { end: 1, kept: 0 }];
        let mut scores = [42.0];
        assert_eq!(
            settle(
                &policy,
                &[],
                &mut p,
                &mut segments,
                &[],
                &mut [],
                &mut scores
            ),
            -1
        );
        assert_eq!(scores, [42.0]);
        segments[0].end = 0;
        assert_eq!(
            settle(
                &policy,
                &[],
                &mut p,
                &mut segments,
                &[],
                &mut [],
                &mut scores
            ),
            -2
        );
        assert_eq!(scores, [42.0]);
    }
}
