// SPDX-License-Identifier: GPL-3.0-only
//! A contiguous history for each audience. Preserve the original table's
//! review windows even after inactive relations are filtered out.

use super::{schedule, Audience, Country, Relation};

// Bits 0..6 retain v1's flags. An inactive slot is exactly 0x80.
// Bits 8..31 of active slots carry the original review window number.
pub(super) const INACTIVE: u32 = 1 << 7;

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Visit {
    subject: u32,
    window: u32,
    target: f32,
}

/// Number of active audiences, zero when all slots are inactive.
///
/// # Safety
/// All buffers must be disjoint, aligned and valid for this call. Countries,
/// rows and order have slots entries, pairs has count, visits has 2*count.
#[no_mangle]
pub unsafe extern "C" fn dof_social_history_plan_v1(
    countries: *const Country,
    slots: i32,
    pairs: *const Relation,
    count: i32,
    weight: f32,
    rows: *mut Audience,
    order: *mut u32,
    visits: *mut Visit,
) -> i32 {
    if !(1..=1_048_576).contains(&slots)
        || !(1..=4_194_304).contains(&count)
        || countries.is_null()
        || pairs.is_null()
        || rows.is_null()
        || order.is_null()
        || visits.is_null()
    {
        return -1;
    }
    let count = count as usize;
    let slots = slots as usize;
    use std::slice::{from_raw_parts as read, from_raw_parts_mut as write};
    // SAFETY: The caller guarantees the buffer sizes and exclusive outputs.
    // The bounds above also keep all byte counts below isize::MAX on 32-bit.
    let (countries, pairs, rows, order, visits) = unsafe {
        (
            read(countries, slots),
            read(pairs, count),
            write(rows, slots),
            write(order, slots),
            write(visits, count * 2),
        )
    };
    schedule(
        countries,
        pairs,
        weight,
        rows,
        order,
        true,
        |_, p, value, [a, b]| {
            let window = p.flags >> 8;
            visits[a] = Visit {
                subject: p.b,
                window,
                target: value.ab,
            };
            visits[b] = Visit {
                subject: p.a,
                window,
                target: value.ba,
            };
        },
    )
}

// Exponential factors come from MathF.Exp in the host. An Android libm and
// the Windows CRT may disagree by an ulp, which would change a saved belief.
#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Belief {
    esteem: f32,
    incident: f32,
    familiarity: f32,
    entrenchment: f32,
    target: f32,
    decay: f32,
    memory: f32,
    response: f32,
    consistent: i32,
    status: i32,
    days: i32,
    last_incident: i32,
    forget: i32,
}

impl Belief {
    // Narrative reviews have no diplomatic reasons or stance. Validate
    // their new target before publishing a single row to the host.
    pub(super) fn narrative(&mut self, target: f32, day: i32, minimum: i32) -> bool {
        self.target = target;
        if !self.valid() {
            return false;
        }
        self.review(day, minimum);
        true
    }

    fn valid(&self) -> bool {
        (1..=3650).contains(&self.days)
            && self.esteem.is_finite()
            && self.incident.is_finite()
            && self.familiarity.is_finite()
            && self.entrenchment.is_finite()
            && self.target.is_finite()
            && self.decay.is_finite()
            && self.memory.is_finite()
            && self.response.is_finite()
    }

    fn review(&mut self, day: i32, minimum: i32) {
        let target = self.target;
        self.incident *= self.decay;
        self.target = (target + self.incident).clamp(-1.0, 1.0);
        self.familiarity += (1.0 - self.familiarity) * self.memory;
        let previous = self.esteem;
        self.esteem += (self.target - self.esteem) * self.response;
        // MathF.Sign treats both zeros as 0. signum alone would count a
        // first jump from zero towards either pole as continued agreement.
        let stable = self.esteem.abs() > 0.35
            && previous != 0.0
            && previous.is_sign_negative() == self.esteem.is_sign_negative();
        self.consistent = if stable {
            self.consistent.wrapping_add(self.days).min(36500)
        } else {
            0
        };
        let pole = if stable { 1.0 } else { 0.0 };
        self.entrenchment += (pole - self.entrenchment) * self.memory;
        if (self.status > 0 && self.esteem < 0.40) || (self.status < 0 && self.esteem > -0.40) {
            self.status = 0;
        }
        if self.status == 0 && self.consistent >= minimum {
            if self.esteem >= 0.65 {
                self.status = 1;
            } else if self.esteem <= -0.65 {
                self.status = -1;
            }
        }
        // Forgetting is tested against the external target, before incidents.
        self.forget = i32::from(
            self.status == 0
                && self.esteem.abs() < 0.01
                && self.incident.abs() < 0.01
                && target.abs() < 0.02
                && (self.last_incident < 0 || day.wrapping_sub(self.last_incident) > 365),
        );
    }
}

/// Review an independent batch. Invalid input leaves every row untouched.
///
/// # Safety
/// The caller lends count aligned, initialized Beliefs for exclusive use only
/// until this synchronous call returns.
#[no_mangle]
pub unsafe extern "C" fn dof_social_history_review_v1(
    beliefs: *mut Belief,
    count: i32,
    day: i32,
    minimum: i32,
) -> i32 {
    if beliefs.is_null() || !(1..=1_048_576).contains(&count) || day < 0 {
        return -1;
    }
    // SAFETY: See the caller contract. The count cap fits isize on all targets.
    let rows = unsafe { std::slice::from_raw_parts_mut(beliefs, count as usize) };
    if rows.iter().any(|row| !row.valid()) {
        return -2;
    }
    let minimum = minimum.max(1);
    for row in rows {
        row.review(day, minimum);
    }
    count
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn windows_and_both_directions_survive_compaction() {
        assert_eq!(std::mem::size_of::<Visit>(), 12);
        let countries = [Country {
            economy: 0.,
            authority: 0.,
            living: 0.5,
            notoriety: 0.,
        }; 4];
        let mut pairs = [
            Relation {
                a: 2,
                b: 0,
                reasons: 0.,
                flags: 4 | 8 | 64,
            },
            Relation {
                a: u32::MAX,
                b: 1,
                reasons: 0.,
                flags: INACTIVE,
            },
            Relation {
                a: 1,
                b: 0,
                reasons: 100.,
                flags: (713 << 8) | 2,
            },
        ];
        let mut rows = [Audience::default(); 4];
        let mut order = [0; 4];
        let mut visits = [Visit::default(); 6];
        let run = |pairs: &[Relation; 3],
                   rows: &mut [Audience; 4],
                   order: &mut [u32; 4],
                   visits: &mut [Visit; 6]| {
            // SAFETY: All inputs and outputs are disjoint, initialized and correctly sized.
            unsafe {
                dof_social_history_plan_v1(
                    countries.as_ptr(),
                    4,
                    pairs.as_ptr(),
                    3,
                    0.,
                    rows.as_mut_ptr(),
                    order.as_mut_ptr(),
                    visits.as_mut_ptr(),
                )
            }
        };
        assert_eq!(run(&pairs, &mut rows, &mut order, &mut visits), 3);
        assert_eq!(&order[..3], &[2, 0, 1]);
        assert_eq!((rows[0].start, rows[0].end), (1, 3));
        assert_eq!(
            visits[..4]
                .iter()
                .map(|v| (v.subject, v.window))
                .collect::<Vec<_>>(),
            [(0, 0), (2, 0), (1, 713), (0, 713)]
        );
        assert_eq!(visits[0].target.to_bits(), (0.12_f32 + 0.25).to_bits());
        assert_eq!(visits[1].target.to_bits(), (0.12_f32 - 0.40).to_bits());
        assert_eq!(visits[2].target.to_bits(), (0.55_f32 - 0.25).to_bits());
        pairs[1].a = 3;
        pairs[1].flags = INACTIVE | 1;
        assert_eq!(run(&pairs, &mut rows, &mut order, &mut visits), -2);
        assert_eq!((rows[0].start, rows[0].end), (1, 3));
        pairs.iter_mut().for_each(|p| p.flags = INACTIVE);
        assert_eq!(run(&pairs, &mut rows, &mut order, &mut visits), 0);
        assert!(rows.iter().all(|r| r.start == 0 && r.end == 0));
    }

    #[test]
    fn label_thresholds_and_zero_signs() {
        let neutral = Belief {
            memory: 0.5,
            response: 1.0,
            decay: 0.5,
            days: 7,
            ..Belief::default()
        };
        for pole in [-1.0_f32, 1.0] {
            let mut row = Belief {
                esteem: pole * 0.0,
                target: pole * 0.65,
                ..neutral
            };
            row.review(30, 7);
            assert_eq!((row.status, row.consistent), (0, 0));
            row.review(37, 7);
            assert_eq!((row.status, row.consistent), (pole as i32, 7));
            assert_eq!((row.familiarity, row.entrenchment), (0.75, 0.5));
            row.target = pole * 0.40;
            row.review(44, 7);
            assert_eq!(row.status, pole as i32);
            row.target = pole * 0.35;
            row.review(51, 7);
            assert_eq!((row.status, row.consistent), (0, 0));
        }
    }

    #[test]
    fn caps_consistent_days_without_changing_wrapped_inputs() {
        let mut row = Belief {
            esteem: 0.75,
            consistent: 36498,
            days: 7,
            ..Belief::default()
        };
        row.review(30, 36500);
        assert_eq!((row.consistent, row.status), (36500, 1));
        row.consistent = i32::MAX;
        row.review(37, 36500);
        assert_eq!((row.consistent, row.status), (i32::MIN + 6, 1));
    }

    #[test]
    fn retention_and_rejection_are_atomic() {
        assert_eq!(std::mem::size_of::<Belief>(), 52);
        let mut rows = [
            Belief {
                last_incident: 1,
                incident: 0.01,
                decay: 0.5,
                days: 1,
                ..Belief::default()
            },
            Belief {
                last_incident: 2,
                days: 1,
                ..Belief::default()
            },
            Belief {
                last_incident: -1,
                target: 0.02,
                days: 0,
                ..Belief::default()
            },
        ];
        let run = |rows: &mut [Belief; 3]| {
            // SAFETY: The entire three-element array is borrowed exclusively.
            unsafe { dof_social_history_review_v1(rows.as_mut_ptr(), 3, 367, 0) }
        };
        assert_eq!(run(&mut rows), -2);
        assert_eq!(rows[0].incident, 0.01);
        rows[2].days = 1;
        rows[2].target = f32::NAN;
        assert_eq!(run(&mut rows), -2);
        assert_eq!(rows[0].incident, 0.01);
        rows[2].target = 0.02;
        assert_eq!(run(&mut rows), 3);
        assert_eq!(rows.map(|row| row.forget), [1, 0, 0]);
    }
}
