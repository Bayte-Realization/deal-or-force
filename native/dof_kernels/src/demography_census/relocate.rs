// SPDX-License-Identifier: GPL-3.0-only
//! Restore population slices to state order in their own allocations. A split
//! can move a region to the tail, a reunion can remove it and a mod can reorder
//! the slots. Build one plan and reuse it across all ten numeric columns.
use super::range;
use std::{ptr, slice};

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Columns {
    map: *mut i32,
    culture: *mut u16,
    religion: *mut u16,
    profession: *mut u16,
    class: *mut u8,
    size: *mut i64,
    employment: *mut u32,
    wealth: *mut u32,
    living: *mut u32,
    radicalism: *mut u32,
}

impl Columns {
    fn valid(self, rows: usize, layout: [(usize, usize); 4]) -> bool {
        let buffers = [
            range(self.map, rows),
            range(self.culture, rows),
            range(self.religion, rows),
            range(self.profession, rows),
            range(self.class, rows),
            range(self.size, rows),
            range(self.employment, rows),
            range(self.wealth, rows),
            range(self.living, rows),
            range(self.radicalism, rows),
            layout[0],
            layout[1],
            layout[2],
            layout[3],
        ];
        buffers
            .iter()
            .enumerate()
            .all(|(i, &(lo, hi))| lo < hi && buffers[..i].iter().all(|&(a, b)| hi <= a || b <= lo))
    }
}

#[repr(C)]
#[derive(Clone, Copy)]
struct Run {
    source: u32,
    target: u32,
    count: u32,
}

impl Run {
    fn extend(&mut self, next: Run) -> bool {
        if self.source + self.count != next.source || self.target + self.count != next.target {
            return false;
        }
        self.count += next.count;
        true
    }
}

struct Plan<'a> {
    direct: &'a [Run],
    saved: &'a [Run],
}

// Destination ranges are disjoint and ordered. A range moving to the left
// cannot overwrite a later left-mover's source. Right-movers are safe in
// reverse order. Save only the smaller opposing stream before any move,
// which also handles cycles, duplicate sources and overlapping intervals.
fn plan<'a>(
    offsets: &[i32],
    counts: &[i32],
    old: usize,
    new: usize,
    runs: &'a mut [Run],
) -> Option<Plan<'a>> {
    let (mut left, mut right) = (0, runs.len());
    let (mut left_rows, mut right_rows) = (0, 0);
    let mut cursor = 0usize;
    for (&offset, &count) in offsets.iter().zip(counts) {
        if offset < -1 || count < 0 || count as usize > new - cursor {
            return None;
        }
        let n = count as usize;
        let target = cursor;
        cursor += n;
        // A managed list will supply the rows for this slot after relocation.
        if offset == -1 || n == 0 {
            continue;
        }
        let source = offset as usize;
        if source > old || n > old - source {
            return None;
        }
        if source == target {
            continue;
        }
        let run = Run {
            source: source as u32,
            target: target as u32,
            count: n as u32,
        };
        if source > target {
            left_rows += n;
            if left == 0 || !runs[left - 1].extend(run) {
                runs[left] = run;
                left += 1;
            }
        } else {
            right_rows += n;
            if right == runs.len() || !runs[right].extend(run) {
                right -= 1;
                runs[right] = run;
            }
        }
    }
    if cursor != new {
        return None;
    }
    let (forward, backward) = (&runs[..left], &runs[right..]);
    Some(if left_rows >= right_rows {
        Plan {
            direct: forward,
            saved: backward,
        }
    } else {
        Plan {
            direct: backward,
            saved: forward,
        }
    })
}

impl Plan<'_> {
    /// # Safety
    /// The column covers all plan rows. Its exclusive, disjoint scratch
    /// holds at least the sum of saved row counts for the largest element.
    unsafe fn apply<T: Copy>(&self, column: *mut T, scratch: *mut u64) {
        let buffer = scratch.cast::<T>();
        let mut used = 0;
        // SAFETY: All offsets were checked before the first column was moved.
        // T is a primitive with alignment and width no larger than u64.
        unsafe {
            for run in self.saved {
                let n = run.count as usize;
                ptr::copy_nonoverlapping(column.add(run.source as usize), buffer.add(used), n);
                used += n;
            }
            for run in self.direct {
                // Source and destination within the same column can overlap.
                ptr::copy(
                    column.add(run.source as usize),
                    column.add(run.target as usize),
                    run.count as usize,
                );
            }
            used = 0;
            for run in self.saved {
                let n = run.count as usize;
                ptr::copy_nonoverlapping(buffer.add(used), column.add(run.target as usize), n);
                used += n;
            }
        }
    }
}

/// Return 1 after the full move, or a negative status with all population
/// columns intact. A failed request may overwrite the scratch only.
///
/// # Safety
/// Supply aligned, initialized, disjoint, pinned buffers for this call.
/// Each population column has capacity max(old_rows, new_rows), scratch holds
/// scratch_words u64 values, and offsets and counts have slots entries each.
/// All columns and scratch must be exclusive until the call returns.
#[no_mangle]
pub unsafe extern "C" fn dof_population_relocate_runs_v1(
    columns: *const Columns,
    old_rows: i32,
    new_rows: i32,
    slots: i32,
    offsets: *const i32,
    counts: *const i32,
    scratch: *mut u64,
    scratch_words: i32,
) -> i32 {
    const LIMIT: i32 = 8_388_608;
    if columns.is_null()
        || !columns.is_aligned()
        || !(1..=LIMIT).contains(&old_rows)
        || !(1..=LIMIT).contains(&new_rows)
        || !(1..=LIMIT).contains(&slots)
        || scratch_words <= 0
    {
        return -1;
    }
    let old = old_rows as usize;
    let new = new_rows as usize;
    let n = slots as usize;
    let words = scratch_words as usize;
    let plan_words = (n * std::mem::size_of::<Run>()).div_ceil(std::mem::size_of::<u64>());
    if words < plan_words + new / 2 {
        return -1;
    }
    // SAFETY: The caller lends one initialized descriptor for the whole call.
    let data = unsafe { columns.read() };
    if !data.valid(
        old.max(new),
        [
            range(columns, 1),
            range(offsets, n),
            range(counts, n),
            range(scratch, words),
        ],
    ) {
        return -1;
    }
    // SAFETY: The checked range lengths fit isize and the scratch is exclusive.
    // Run has only integer fields. The following column buffer stays u64-aligned.
    let (offsets, counts, runs, buffer) = unsafe {
        (
            slice::from_raw_parts(offsets, n),
            slice::from_raw_parts(counts, n),
            slice::from_raw_parts_mut(scratch.cast::<Run>(), n),
            scratch.add(plan_words),
        )
    };
    let Some(plan) = plan(offsets, counts, old, new, runs) else {
        return -2;
    };
    // SAFETY: Each source and target fits. Saved rows number at most new / 2.
    // The four float columns move verbatim, preserving even NaN payloads.
    unsafe {
        plan.apply(data.map, buffer);
        plan.apply(data.culture, buffer);
        plan.apply(data.religion, buffer);
        plan.apply(data.profession, buffer);
        plan.apply(data.class, buffer);
        plan.apply(data.size, buffer);
        plan.apply(data.employment, buffer);
        plan.apply(data.wealth, buffer);
        plan.apply(data.living, buffer);
        plan.apply(data.radicalism, buffer);
    }
    1
}

#[cfg(test)]
mod tests {
    use super::*;

    #[derive(PartialEq, Debug, Clone)]
    struct Table {
        map: Vec<i32>,
        culture: Vec<u16>,
        religion: Vec<u16>,
        profession: Vec<u16>,
        class: Vec<u8>,
        size: Vec<i64>,
        employment: Vec<u32>,
        wealth: Vec<u32>,
        living: Vec<u32>,
        radicalism: Vec<u32>,
    }

    impl Table {
        fn from_ids(ids: &[u32]) -> Self {
            Self {
                map: ids.iter().map(|&x| x as i32 + 11).collect(),
                culture: ids.iter().map(|&x| x as u16 + 17).collect(),
                religion: ids.iter().map(|&x| x as u16 + 19).collect(),
                profession: ids.iter().map(|&x| x as u16 + 29).collect(),
                class: ids.iter().map(|&x| (x ^ 0xa5) as u8).collect(),
                size: ids.iter().map(|&x| i64::MAX - i64::from(x)).collect(),
                employment: ids.iter().map(|&x| 0x7fc0_0000 | x).collect(),
                wealth: ids.iter().map(|&x| 0x8000_0000 | x).collect(),
                living: ids.iter().map(|&x| x.rotate_left(7)).collect(),
                radicalism: ids.iter().map(|&x| x.rotate_right(11)).collect(),
            }
        }

        fn columns(&mut self) -> Columns {
            Columns {
                map: self.map.as_mut_ptr(),
                culture: self.culture.as_mut_ptr(),
                religion: self.religion.as_mut_ptr(),
                profession: self.profession.as_mut_ptr(),
                class: self.class.as_mut_ptr(),
                size: self.size.as_mut_ptr(),
                employment: self.employment.as_mut_ptr(),
                wealth: self.wealth.as_mut_ptr(),
                living: self.living.as_mut_ptr(),
                radicalism: self.radicalism.as_mut_ptr(),
            }
        }

        fn run(&mut self, old: usize, new: usize, offsets: &[i32], counts: &[i32]) -> i32 {
            assert!(self.size.len() >= old.max(new));
            assert_eq!(offsets.len(), counts.len());
            let mut work = vec![47; (counts.len() * 3).div_ceil(2) + new / 2];
            // SAFETY: Each column is a separate owned vector of the checked length.
            unsafe {
                dof_population_relocate_runs_v1(
                    &self.columns(),
                    old as i32,
                    new as i32,
                    counts.len() as i32,
                    offsets.as_ptr(),
                    counts.as_ptr(),
                    work.as_mut_ptr(),
                    work.len() as i32,
                )
            }
        }
    }

    #[test]
    fn reorder_slices_with_holes_and_growing_tail() {
        let mut table = Table::from_ids(&(0..13).collect::<Vec<_>>());
        assert_eq!(
            table.run(10, 13, &[6, -1, 0, 9, 3, -1], &[3, 2, 2, 1, 3, 2]),
            1
        );
        // Reserved positions for incoming lists are untouched.
        assert_eq!(
            table,
            Table::from_ids(&[6, 7, 8, 3, 4, 0, 1, 9, 3, 4, 5, 11, 12])
        );
    }

    #[test]
    fn rotations_and_compressed_or_sparse_permutations_preserve_every_bit() {
        let mut seed = 0x1bac_475du32;
        for n in 2..141 {
            let ids: Vec<_> = (0..n as u32).collect();
            let mut order: Vec<_> = (0..n as i32).collect();
            for i in 0..n {
                seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
                order.swap(i, seed as usize % n);
            }
            let keep = n - n % 17 / 2;
            let mut expected = ids.clone();
            for i in 0..keep {
                if (i + n) % 7 == 0 {
                    order[i] = -1;
                } else {
                    expected[i] = order[i] as u32;
                }
            }
            let mut table = Table::from_ids(&ids);
            assert_eq!(table.run(n, keep, &order[..keep], &vec![1; keep]), 1);
            assert_eq!(table, Table::from_ids(&expected));
        }
    }

    #[test]
    fn overlapping_sources_are_gathered_from_the_original_rows() {
        let mut table = Table::from_ids(&[1, 2, 3, 4]);
        assert_eq!(table.run(4, 4, &[1, 2], &[2, 2]), 1);
        assert_eq!(table, Table::from_ids(&[2, 3, 3, 4]));
    }

    #[test]
    fn invalid_ranges_cannot_mutate_the_columns() {
        let mut table = Table::from_ids(&[1, 2, 3, 4]);
        let before = table.clone();
        for (offsets, counts) in [
            ([1, 3], [2, 2]),
            ([1, -2], [2, 2]),
            ([1, 0], [1, -1]),
            ([1, 0], [1, 1]),
            ([1, 0], [2, 3]),
        ] {
            assert_eq!(table.run(4, 4, &offsets, &counts), -2);
            assert_eq!(table, before);
        }
        let mut columns = table.columns();
        columns.culture = columns.religion;
        let mut scratch = [0; 4];
        // SAFETY: Overlapping columns must be rejected before borrowing them.
        let result = unsafe {
            dof_population_relocate_runs_v1(
                &columns,
                4,
                4,
                1,
                [0].as_ptr(),
                [4].as_ptr(),
                scratch.as_mut_ptr(),
                scratch.len() as i32,
            )
        };
        assert_eq!(result, -1);
        assert_eq!(table, before);
    }
}
