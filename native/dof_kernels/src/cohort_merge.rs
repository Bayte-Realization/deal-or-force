// SPDX-License-Identifier: GPL-3.0-only
//! One contiguous region per call. Workers own disjoint slices. Keep the original
//! row order both for tie breaking and for the rounding of successive merges.
use std::{mem, slice};

const MAX_ROWS: usize = 256;
const SLOTS: usize = 2 * MAX_ROWS;

#[derive(Clone, Copy)]
struct Range(usize, usize);

fn column<T>(p: *const T, n: usize) -> Range {
    let start = p as usize;
    if start == 0 || !p.is_aligned() {
        return Range(0, 0);
    }
    Range(start, start.wrapping_add(n * mem::size_of::<T>()))
}

// Read-only inputs can share storage. Check byte ranges before borrowing any column.
fn valid(columns: &[Range], inputs: usize) -> bool {
    columns.iter().enumerate().all(|(i, &Range(lo, hi))| {
        lo < hi && (i < inputs || columns[..i].iter().all(|&Range(a, b)| hi <= a || b <= lo))
    })
}

// Store row + 1. The table is at most half full, and lookup never reorders rows.
#[inline]
fn slot(table: &mut [u16; SLOTS], key: u64, matches: impl Fn(usize) -> bool) -> &mut u16 {
    let mut i = (key.wrapping_mul(0x9e37_79b9_7f4a_7c15) >> (64 - SLOTS.trailing_zeros())) as usize;
    while table[i] != 0 && !matches(table[i] as usize - 1) {
        i = (i + 1) & (SLOTS - 1);
    }
    &mut table[i]
}

/// Move residents to the first matching target cohort. Return 0 for no change,
/// 1 + number of new cohorts for a change or -1 before writing for an invalid shape.
///
/// # Safety
/// For 1..=256 rows supply that many initialized elements per column in one
/// allocation each, valid and pinned until return. Inputs stay immutable and
/// the final three columns require exclusive access, including across threads.
/// All pointers must be aligned and non-null. No pointer is retained.
#[no_mangle]
pub unsafe extern "C" fn dof_cohort_shift_v1(
    rows: i32,
    religion: *const u16,
    profession: *const u16,
    class_sector: *const u8,
    rates: *const f32,
    people: *mut i64,
    sources: *mut i32,
    added: *mut i64,
) -> i32 {
    let n = rows as usize;
    if !(1..=MAX_ROWS).contains(&n)
        || !valid(
            &[
                column(religion, n),
                column(profession, n),
                column(class_sector, n),
                column(rates, n),
                column(people, n),
                column(sources, n),
                column(added, n),
            ],
            4,
        )
    {
        return -1;
    }
    let religion = slice::from_raw_parts(religion, n);
    let profession = slice::from_raw_parts(profession, n);
    let class = slice::from_raw_parts(class_sector, n);
    let rates = slice::from_raw_parts(rates, n);
    let people = slice::from_raw_parts_mut(people, n);
    let sources = slice::from_raw_parts_mut(sources, n);
    let added = slice::from_raw_parts_mut(added, n);
    let key = |i: usize| {
        (u64::from(religion[i]) << 24) | (u64::from(profession[i]) << 8) | u64::from(class[i])
    };
    let mut hosts = [0u16; SLOTS];
    // A target may currently be empty. Match it even when it follows the donor.
    for (i, &rate) in rates.iter().enumerate() {
        if rate == -1.0 {
            let k = key(i);
            let host = slot(&mut hosts, k, |j| key(j) == k);
            if *host == 0 {
                *host = (i + 1) as u16;
            }
        }
    }
    let mut changed = false;
    let mut extra = 0;
    for (i, &rate) in rates.iter().enumerate() {
        let size = people[i];
        if size <= 0 || rate <= 0.0 || rate.is_nan() {
            continue;
        }
        // .NET 10 uses saturating double -> long conversion and ties to even.
        let mut moved = size.min((size as f64 * f64::from(rate)).round_ties_even() as i64);
        if moved <= 0 && size <= 10 {
            moved = if size <= 3 { size } else { 1 };
        }
        if moved <= 0 {
            continue;
        }
        people[i] -= moved;
        changed = true;
        let k = key(i);
        let host = slot(&mut hosts, k, |j| {
            key(if j < n { j } else { sources[j - n] as usize }) == k
        });
        if *host == 0 {
            *host = (n + extra + 1) as u16;
            sources[extra] = i as i32;
            added[extra] = moved;
            extra += 1;
        } else {
            let j = *host as usize - 1;
            let sum = if j < n {
                &mut people[j]
            } else {
                &mut added[j - n]
            };
            *sum = sum.wrapping_add(moved);
        }
    }
    i32::from(changed) + extra as i32
}

fn merge(people: &mut [i64], stats: &mut [&mut [f32]; 4], host: usize, gone: usize) {
    let total = people[host].wrapping_add(people[gone]);
    if total > 0 {
        let share = people[gone] as f64 / total as f64;
        for col in stats {
            // The difference rounds in float before multiplication by the double weight.
            col[host] = (f64::from(col[host]) + f64::from(col[gone] - col[host]) * share) as f32;
        }
    }
    people[host] = total;
    people[gone] = 0;
}

/// Combine identical rows, then tiny groups with a larger host of the same
/// culture and religion. Return 0/1 (unchanged/changed), -1 before any write
/// for an invalid shape.
///
/// # Safety
/// For 1..=256 rows supply that many initialized elements per column in one
/// allocation each, valid and pinned until return. Inputs stay immutable and
/// the final five columns require exclusive access, including across threads.
/// All pointers must be aligned and non-null. No pointer is retained.
#[no_mangle]
pub unsafe extern "C" fn dof_cohort_merge_v1(
    rows: i32,
    culture: *const u16,
    religion: *const u16,
    profession: *const u16,
    class_sector: *const u8,
    people: *mut i64,
    employment: *mut f32,
    wealth: *mut f32,
    living: *mut f32,
    radicalism: *mut f32,
) -> i32 {
    let n = rows as usize;
    if !(1..=MAX_ROWS).contains(&n)
        || !valid(
            &[
                column(culture, n),
                column(religion, n),
                column(profession, n),
                column(class_sector, n),
                column(people, n),
                column(employment, n),
                column(wealth, n),
                column(living, n),
                column(radicalism, n),
            ],
            4,
        )
    {
        return -1;
    }
    let culture = slice::from_raw_parts(culture, n);
    let religion = slice::from_raw_parts(religion, n);
    let profession = slice::from_raw_parts(profession, n);
    let class = slice::from_raw_parts(class_sector, n);
    let people = slice::from_raw_parts_mut(people, n);
    let mut stats = [
        slice::from_raw_parts_mut(employment, n),
        slice::from_raw_parts_mut(wealth, n),
        slice::from_raw_parts_mut(living, n),
        slice::from_raw_parts_mut(radicalism, n),
    ];
    let pair = |i: usize| (u64::from(culture[i]) << 16) | u64::from(religion[i]);
    let exact = |i: usize| (pair(i) << 24) | (u64::from(profession[i]) << 8) | u64::from(class[i]);
    let micro = n > 16 && people.iter().any(|&s| (s.wrapping_sub(1) as u32) < 250);
    let mut hosts = [0u16; SLOTS];
    let mut best = [0u16; SLOTS];
    let mut changed = false;
    for i in 0..n {
        let size = people[i];
        if size <= 0 {
            continue;
        }
        let k = exact(i);
        let host = slot(&mut hosts, k, |j| exact(j) == k);
        if *host != 0 {
            merge(people, &mut stats, *host as usize - 1, i);
            changed = true;
            continue;
        }
        *host = (i + 1) as u16;
        if micro {
            // A later exact duplicate updates its host but never re-elects it.
            let k = pair(i);
            let leader = slot(&mut best, k, |j| pair(j) == k);
            if *leader == 0 || size > people[*leader as usize - 1] {
                *leader = *host;
            }
        }
    }
    if micro {
        for i in 0..n {
            let size = people[i];
            if !(1..=250).contains(&size) {
                continue;
            }
            let k = pair(i);
            if k == u64::from(u32::MAX) {
                continue;
            } // -1 sentinel in the managed pass
            let leader = *slot(&mut best, k, |j| pair(j) == k);
            if leader != 0 && people[leader as usize - 1] > size {
                merge(people, &mut stats, leader as usize - 1, i);
                changed = true;
            }
        }
    }
    i32::from(changed)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn first_destination_and_first_donor_are_stable() {
        let ids = [1u16; 8];
        let roles = [1, 2, 1, 1, 2, 3, 4, 1];
        let rates = [0.5, 0.5, -1.0, -1.0, 0.5, 0.001, 0.001, 0.5];
        let mut people = [13, 15, 0, 99, 17, 3, 10, 15];
        let mut sources = [-1; 8];
        let mut added = [-1; 8];
        let status = unsafe {
            dof_cohort_shift_v1(
                8,
                ids.as_ptr(),
                ids.as_ptr(),
                roles.as_ptr(),
                rates.as_ptr(),
                people.as_mut_ptr(),
                sources.as_mut_ptr(),
                added.as_mut_ptr(),
            )
        };
        assert_eq!(status, 4);
        assert_eq!(people, [7, 7, 14, 99, 9, 0, 9, 7]);
        assert_eq!(sources, [1, 5, 6, -1, -1, -1, -1, -1]);
        assert_eq!(added, [16, 3, 1, -1, -1, -1, -1, -1]);
    }

    #[test]
    fn exact_duplicate_does_not_reselect_the_micro_host() {
        let ids = [1u16; 17];
        let mut roles = [0; 17];
        roles[..4].copy_from_slice(&[1, 2, 2, 3]);
        let mut people = [0; 17];
        people[..4].copy_from_slice(&[500, 300, 300, 200]);
        let mut x = [0.; 17];
        let mut y = x;
        let mut z = x;
        let mut w = x;
        x[1] = 2.;
        x[2] = 4.;
        x[3] = 7.;
        let status = unsafe {
            dof_cohort_merge_v1(
                17,
                ids.as_ptr(),
                ids.as_ptr(),
                ids.as_ptr(),
                roles.as_ptr(),
                people.as_mut_ptr(),
                x.as_mut_ptr(),
                y.as_mut_ptr(),
                z.as_mut_ptr(),
                w.as_mut_ptr(),
            )
        };
        assert_eq!(status, 1);
        assert_eq!(people[..4], [700, 600, 0, 0]);
        assert_eq!(x[..4], [2., 3., 4., 7.]);
    }

    #[test]
    fn rejects_bad_columns_before_modifying_a_row() {
        let ids = [1u16; 2];
        let roles = [1, 1];
        let rates = [0.5, 0.5];
        let mut people = [12i64, 15];
        let mut added = [0; 2];
        let mut sources = [0; 2];
        let p = people.as_mut_ptr();
        let call = |n, from, output| unsafe {
            dof_cohort_shift_v1(
                n,
                ids.as_ptr(),
                ids.as_ptr(),
                roles.as_ptr(),
                rates.as_ptr(),
                p,
                from,
                output,
            )
        };
        assert_eq!(call(2, p.cast(), added.as_mut_ptr()), -1);
        assert_eq!(call(2, sources.as_mut_ptr(), p), -1);
        assert_eq!(call(2, sources.as_mut_ptr(), std::ptr::null_mut()), -1);
        assert_eq!(call(257, sources.as_mut_ptr(), added.as_mut_ptr()), -1);
        assert_eq!(call(0, sources.as_mut_ptr(), added.as_mut_ptr()), -1);
        assert_eq!(people, [12, 15]);
        assert_eq!(added, [0, 0]);
    }
}
