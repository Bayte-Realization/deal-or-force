// SPDX-License-Identifier: GPL-3.0-only
//! One read of resident population columns, in logical slot order. A district
//! requests a local tally with a nonnegative offset in the sparse output.
use crate::culture_counts::CultureCount;
use std::{mem::size_of, slice};

mod protection;
mod relocate;

#[repr(C)]
#[derive(Debug, Clone, Copy, Default)]
pub struct District {
    first: i32,
    used: i32,
}

#[repr(C)]
#[derive(Debug, Clone, Copy, Default)]
pub struct Local {
    people: i64,
    id: u16,
    pad: [u16; 3],
}

fn range<T>(p: *const T, n: usize) -> (usize, usize) {
    let lo = p as usize;
    if p.is_null() || !p.is_aligned() || n > isize::MAX as usize / size_of::<T>() {
        return (0, 0);
    }
    (lo, lo.wrapping_add(n * size_of::<T>()))
}

#[allow(clippy::too_many_arguments)]
fn tally(
    offsets: &[i32],
    lengths: &[i32],
    ids: &[u16],
    sizes: &[i64],
    world: &mut [CultureCount],
    order: &mut [u16],
    slots: &mut [District],
    local: &mut [Local],
) -> i32 {
    // Physical slices may be out of order. Local scratch must be ordered and
    // disjoint so a previous district can never be mistaken for this one.
    let mut past = 0;
    for ((&offset, &len), district) in offsets.iter().zip(lengths).zip(slots.iter()) {
        if offset < 0
            || len < 0
            || offset as usize > ids.len()
            || len as usize > ids.len() - offset as usize
        {
            return -1;
        }
        if district.first >= 0 {
            let first = district.first as usize;
            if first < past || first > local.len() || len as usize > local.len() - first {
                return -1;
            }
            past = first + len as usize;
        }
    }
    world.fill(CultureCount::default());
    let mut seen = 0;
    for (slot, ((&offset, &len), district)) in offsets
        .iter()
        .zip(lengths)
        .zip(slots.iter_mut())
        .enumerate()
    {
        let start = offset as usize;
        let end = start + len as usize;
        let first = district.first;
        let mut used = 0;
        for (&raw, &size) in ids[start..end].iter().zip(&sizes[start..end]) {
            if size <= 0 {
                continue;
            }
            let id = if (raw as usize) < world.len() { raw } else { 0 };
            let tally = &mut world[id as usize];
            tally.people = tally.people.wrapping_add(size);
            if size > tally.largest {
                if tally.largest == 0 {
                    order[seen] = id;
                    seen += 1;
                }
                tally.largest = size;
                tally.slot = slot as i32;
            }
            // Unnamed groups count toward the world but do not assimilate.
            // Preserve a legacy out-of-range ID for the managed region path.
            if first < 0 || raw == 0 || used < 0 {
                continue;
            }
            if raw != id {
                used = -1;
                continue;
            }
            if tally.reserved <= first {
                local[(first + used) as usize] = Local {
                    people: size,
                    id,
                    pad: [0; 3],
                };
                used += 1;
                tally.reserved = first + used;
            } else {
                let cell = &mut local[(tally.reserved - 1) as usize];
                cell.people = cell.people.wrapping_add(size);
            }
        }
        district.used = used;
    }
    for &id in &order[..seen] {
        world[id as usize].reserved = 0;
    }
    seen as i32
}

/// Return distinct global IDs, or -1 before any write for an invalid packet.
///
/// # Safety
/// When dimensions and ranges pass validation, supply aligned, initialized,
/// pinned buffers in single allocations for the whole call. Offsets, lengths
/// and districts have slots elements. IDs and sizes have rows. World and order
/// have capacity (1..=65536). Local has space elements. The four mutable
/// columns are exclusive, the four inputs are read-only, also across threads.
/// No pointer is retained.
#[no_mangle]
pub unsafe extern "C" fn dof_demography_census_v1(
    slots: i32,
    offsets: *const i32,
    lengths: *const i32,
    rows: i32,
    ids: *const u16,
    sizes: *const i64,
    capacity: i32,
    world: *mut CultureCount,
    order: *mut u16,
    districts: *mut District,
    space: i32,
    local: *mut Local,
) -> i32 {
    if slots <= 0 || rows <= 0 || space <= 0 || !(1..=65536).contains(&capacity) {
        return -1;
    }
    let (s, n, c, m) = (
        slots as usize,
        rows as usize,
        capacity as usize,
        space as usize,
    );
    let ranges = [
        range(offsets, s),
        range(lengths, s),
        range(ids, n),
        range(sizes, n),
        range(world, c),
        range(order, c),
        range(districts, s),
        range(local, m),
    ];
    for (i, &(lo, hi)) in ranges.iter().enumerate() {
        if hi <= lo || (i >= 4 && ranges[..i].iter().any(|&(a, b)| lo < b && a < hi)) {
            return -1;
        }
    }
    unsafe {
        tally(
            slice::from_raw_parts(offsets, s),
            slice::from_raw_parts(lengths, s),
            slice::from_raw_parts(ids, n),
            slice::from_raw_parts(sizes, n),
            slice::from_raw_parts_mut(world, c),
            slice::from_raw_parts_mut(order, c),
            slice::from_raw_parts_mut(districts, s),
            slice::from_raw_parts_mut(local, m),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn sparse_relocated_ties_and_invalid_ids() {
        let mut totals = [CultureCount::default(); 4];
        let mut order = [0; 4];
        let mut slots = [
            District { first: 0, used: 0 },
            District { first: -1, used: 0 },
            District { first: 4, used: 0 },
        ];
        let mut local = [Local::default(); 7];
        let n = tally(
            &[6, 4, 0],
            &[4, 1, 3],
            &[2, 1, 55, 3, 2, 3, 2, 1, 2, 0],
            &[8, -1, 7, 999, 8, 999, 8, 3, 2, 9],
            &mut totals,
            &mut order,
            &mut slots,
            &mut local,
        );
        assert_eq!(n, 3);
        assert_eq!(&order[..3], &[2, 1, 0]);
        assert_eq!(
            (totals[2].people, totals[2].largest, totals[2].slot),
            (26, 8, 0)
        );
        assert_eq!(totals[0].people, 16);
        assert_eq!((slots[0].used, slots[1].used, slots[2].used), (2, 0, -1));
        assert_eq!((local[0].people, local[1].people), (10, 3));
        assert_eq!(local[4].people, 8);
    }
    #[test]
    fn rejects_overlapping_destinations_before_writes() {
        let mut counts = [CultureCount::default(); 2];
        counts[0].people = 19;
        let mut order = [42; 2];
        let mut slots = [District { first: 0, used: 33 }; 2];
        let mut local = [Local::default(); 2];
        assert_eq!(
            tally(
                &[0, 1],
                &[1, 1],
                &[1, 1],
                &[5, 6],
                &mut counts,
                &mut order,
                &mut slots,
                &mut local
            ),
            -1
        );
        assert_eq!((counts[0].people, slots[0].used, order[0]), (19, 33, 42));
    }
}
