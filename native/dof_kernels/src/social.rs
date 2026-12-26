// SPDX-License-Identifier: GPL-3.0-only
//! One ordered schedule for both sides of all relations due today.
//! No worker, RNG, allocations or references survive this call.

mod audience;
mod history;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Country {
    economy: f32,
    authority: f32,
    living: f32,
    notoriety: f32,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Relation {
    a: u32,
    b: u32,
    reasons: f32,
    flags: u32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Audience {
    start: u32,
    end: u32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Targets {
    ab: f32,
    ba: f32,
}

#[inline]
fn base(a: &Country, b: &Country, weight: f32, reasons: f32) -> f32 {
    let affinity = if weight <= 0.0 {
        0.0
    } else {
        let x = a.economy - b.economy;
        let y = a.authority - b.authority;
        let d = ((x * x + y * y).sqrt() / 2.8284).clamp(0.0, 1.0);
        (0.38 - d) * weight
    };
    (reasons + affinity).clamp(-100.0, 100.0) / 100.0 * 0.55
}

#[inline]
fn target(mut value: f32, subject: &Country, flags: u32, shift: u32) -> f32 {
    value += (subject.living - 0.5) * 0.15;
    value -= (subject.notoriety / 100.0).clamp(0.0, 1.0) * 0.40;
    if flags & 1 != 0 {
        value += 0.18;
    }
    if flags & 2 != 0 {
        value -= 0.25;
    }
    if flags & 4 != 0 {
        value += 0.12;
    }
    if flags & (8 << shift) != 0 {
        value += 0.25;
    }
    if flags & (16 << shift) != 0 {
        value -= 0.40;
    }
    value
}

fn plan(
    countries: &[Country],
    pairs: &[Relation],
    weight: f32,
    rows: &mut [Audience],
    order: &mut [u32],
    work: &mut [u32],
    scores: &mut [Targets],
) -> i32 {
    schedule(
        countries,
        pairs,
        weight,
        rows,
        order,
        false,
        |i, _, score, [a, b]| {
            scores[i] = score;
            work[a] = (i << 1) as u32;
            work[b] = (i << 1 | 1) as u32;
        },
    )
}

// Both ABIs share the stable first-encounter order and the exact f32 evaluation.
// The original ABI returns pair numbers. History emits complete audience rows.
fn schedule(
    countries: &[Country],
    pairs: &[Relation],
    weight: f32,
    rows: &mut [Audience],
    order: &mut [u32],
    windowed: bool,
    mut emit: impl FnMut(usize, &Relation, Targets, [usize; 2]),
) -> i32 {
    if !weight.is_finite()
        || pairs.iter().any(|p| {
            if windowed && p.flags == history::INACTIVE {
                return false;
            }
            let invalid_flags = if windowed {
                p.flags & history::INACTIVE != 0
            } else {
                p.flags > 127
            };
            p.a as usize >= countries.len()
                || p.b as usize >= countries.len()
                || p.a == p.b
                || invalid_flags
        })
    {
        return -2;
    }
    rows.fill(Audience::default());
    let mut active = 0;
    for pair in pairs {
        if windowed && pair.flags == history::INACTIVE {
            continue;
        }
        for id in [pair.a, pair.b] {
            let row = &mut rows[id as usize];
            if row.end == 0 {
                order[active] = id;
                active += 1;
            }
            row.end += 1;
        }
    }
    let mut cursor = 0;
    for &id in &order[..active] {
        let row = &mut rows[id as usize];
        let degree = row.end;
        row.start = cursor;
        row.end = cursor;
        cursor += degree;
    }
    for (i, p) in pairs.iter().enumerate() {
        if windowed && p.flags == history::INACTIVE {
            continue;
        }
        let a = &countries[p.a as usize];
        let b = &countries[p.b as usize];
        let value = base(a, b, weight, p.reasons);
        let score = Targets {
            ab: target(value, b, p.flags, 0),
            ba: target(value, a, p.flags, 2),
        };
        let offsets = [p.a, p.b].map(|id| {
            let row = &mut rows[id as usize];
            let index = row.end as usize;
            row.end += 1;
            index
        });
        emit(i, p, score, offsets);
    }
    active as i32
}

/// Returns the number of audiences, or a negative status on invalid input.
///
/// # Safety
/// Buffers must be aligned, valid and disjoint for the call. Countries, rows
/// and order have slots entries, pairs and scores have count, work has 2*count.
#[no_mangle]
pub unsafe extern "C" fn dof_social_plan_v1(
    countries: *const Country,
    slots: i32,
    pairs: *const Relation,
    count: i32,
    weight: f32,
    rows: *mut Audience,
    order: *mut u32,
    work: *mut u32,
    scores: *mut Targets,
) -> i32 {
    if !(1..=1_048_576).contains(&slots)
        || !(1..=4_194_304).contains(&count)
        || countries.is_null()
        || pairs.is_null()
        || rows.is_null()
        || order.is_null()
        || work.is_null()
        || scores.is_null()
    {
        return -1;
    }
    let count = count as usize;
    let slots = slots as usize;
    unsafe {
        use std::slice::{from_raw_parts as read, from_raw_parts_mut as write};
        plan(
            read(countries, slots),
            read(pairs, count),
            weight,
            write(rows, slots),
            write(order, slots),
            write(work, count * 2),
            write(scores, count),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn first_seen_order_and_direction() {
        let mut countries = [Country {
            economy: 0.,
            authority: 0.,
            living: 0.5,
            notoriety: 0.,
        }; 6];
        countries[4].notoriety = 130.;
        let mut pairs = [(4, 1), (2, 1), (1, 4), (0, 4)].map(|(a, b)| Relation {
            a,
            b,
            reasons: 0.,
            flags: 0,
        });
        pairs[0].flags = 4 | 8 | 64;
        let mut rows = [Audience::default(); 6];
        let mut order = [0; 6];
        let mut work = [0; 8];
        let mut scores = [Targets::default(); 4];
        assert_eq!(
            plan(
                &countries,
                &pairs,
                0.,
                &mut rows,
                &mut order,
                &mut work,
                &mut scores
            ),
            4
        );
        assert_eq!(&order[..4], &[4, 1, 2, 0]);
        assert_eq!(work, [0, 5, 7, 1, 3, 4, 2, 6]);
        assert_eq!((rows[4].start, rows[4].end, rows[1].end), (0, 3, 6));
        assert_eq!(scores[0].ab.to_bits(), (0.12f32 + 0.25).to_bits());
        assert_eq!(scores[0].ba.to_bits(), (-0.4f32 + 0.12 - 0.4).to_bits());
        pairs[3].a = 6;
        work.fill(17);
        assert_eq!(
            plan(
                &countries,
                &pairs,
                1.,
                &mut rows,
                &mut order,
                &mut work,
                &mut scores
            ),
            -2
        );
        assert_eq!(work, [17; 8]);
    }

    #[test]
    fn exported_plan_weighted_targets_and_reused_storage() {
        assert_eq!(std::mem::size_of::<Country>(), 16);
        assert_eq!(std::mem::size_of::<Relation>(), 16);
        assert_eq!(std::mem::size_of::<Audience>(), 8);
        assert_eq!(std::mem::size_of::<Targets>(), 8);
        let countries = [
            Country {
                economy: -0.25,
                authority: 0.75,
                living: 0.125,
                notoriety: -10.0,
            },
            Country {
                economy: 0.5,
                authority: -0.25,
                living: 0.875,
                notoriety: 37.5,
            },
            Country {
                economy: -0.5,
                authority: 0.5,
                living: 0.55,
                notoriety: 135.0,
            },
        ];
        let pairs = [
            Relation {
                a: 0,
                b: 1,
                reasons: -8.375,
                flags: 1 | 4 | 8 | 64,
            },
            Relation {
                a: 1,
                b: 2,
                reasons: 205.25,
                flags: 2 | 16 | 32,
            },
        ];
        let mut rows = [Audience::default(); 3];
        let mut order = [0; 3];
        let mut work = [0; 4];
        let mut scores = [Targets::default(); 2];
        for skip in 0..2 {
            let batch = &pairs[skip..];
            // SAFETY: These disjoint arrays cover all slots and both pairs,
            // including four schedule entries. They outlive the synchronous call.
            let active = unsafe {
                dof_social_plan_v1(
                    countries.as_ptr(),
                    3,
                    batch.as_ptr(),
                    batch.len() as i32,
                    32.5,
                    rows.as_mut_ptr(),
                    order.as_mut_ptr(),
                    work.as_mut_ptr(),
                    scores.as_mut_ptr(),
                )
            };
            assert_eq!(active, 3 - skip as i32);
            assert_eq!(&order[..active as usize], &[0, 1, 2][skip..]);
            // Independent f32 expectations in ComputeForeignTarget order. The
            // first pair has distance 1.25 / 2.8284, the second hits the cap.
            if skip == 0 {
                assert_eq!(scores[0].ab.to_bits(), 0x3ecc_58c2);
                assert_eq!(scores[0].ba.to_bits(), 0xbe5a_81b0);
                assert_eq!((rows[1].start, rows[1].end), (1, 3));
            } else {
                assert_eq!((rows[0].start, rows[0].end), (0, 0));
                assert_eq!((rows[1].start, rows[1].end), (0, 1));
                assert_eq!((rows[2].start, rows[2].end), (1, 2));
                assert_eq!(&work[..2], &[0, 1]);
            }
            assert_eq!(scores[1 - skip].ab.to_bits(), 0xbefc_28f6);
            assert_eq!(scores[1 - skip].ba.to_bits(), 0x3ee9_9999);
        }
    }

    #[test]
    fn exported_plan_rejects_invalid_data_before_writing() {
        let countries = [Country {
            economy: 0.0,
            authority: 0.0,
            living: 0.5,
            notoriety: 0.0,
        }; 2];
        let mut rows = [Audience { start: 7, end: 9 }; 2];
        let mut order = [7; 2];
        let mut work = [7; 2];
        let mut scores = [Targets { ab: 7.0, ba: 9.0 }];
        for (b, flags, weight) in [(0, 0, 1.0), (2, 0, 1.0), (1, 128, 1.0), (1, 0, f32::NAN)] {
            let pair = Relation {
                a: 0,
                b,
                reasons: 0.0,
                flags,
            };
            // SAFETY: Only the contents are invalid. All inputs and outputs are
            // disjoint and live for two country slots and one complete pair.
            let status = unsafe {
                dof_social_plan_v1(
                    countries.as_ptr(),
                    2,
                    &pair,
                    1,
                    weight,
                    rows.as_mut_ptr(),
                    order.as_mut_ptr(),
                    work.as_mut_ptr(),
                    scores.as_mut_ptr(),
                )
            };
            assert_eq!(status, -2);
            assert!(rows.iter().all(|r| (r.start, r.end) == (7, 9)));
            assert_eq!(order, [7; 2]);
            assert_eq!(work, [7; 2]);
            assert_eq!((scores[0].ab, scores[0].ba), (7.0, 9.0));
        }
    }
}
