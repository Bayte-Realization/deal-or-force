// SPDX-License-Identifier: GPL-3.0-only
//! Regional movement census, faith support and exile reviews. All batches
//! preserve the source order used by the campaign's managed rules.
mod census;
mod dealings;
mod exiles;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Group {
    size: i64,
    culture: i32,
    first: i32,
}

fn tally(
    rows: &[Group],
    excluded: &[i32],
    generation: i32,
    regions: &mut [i32],
    totals: &mut [i64],
) -> Option<i32> {
    let mut count = 0;
    let mut last = -1;
    let mut sum = 0i64;
    for (i, row) in rows.iter().enumerate() {
        if row.first < 0 || row.first as usize > i {
            return None;
        }
        if excluded.get(row.culture as usize)? == &generation {
            continue;
        }
        if row.first != last {
            if last >= 0 {
                regions[count] = last;
                totals[count] = sum;
                count += 1;
            }
            last = row.first;
            sum = 0;
        }
        sum = sum.wrapping_add(row.size);
    }
    if last >= 0 {
        regions[count] = last;
        totals[count] = sum;
        count += 1;
    }
    Some(count as i32)
}

/// # Safety
/// Each pointer is pinned and aligned. Group, region and total buffers have
/// rows entries. The exclusion mask has classes entries. Each output is
/// distinct from all other arrays. Outputs are ignored if the result is -1.
#[no_mangle]
pub unsafe extern "C" fn dof_movement_support_v1(
    rows: i32,
    groups: *const Group,
    classes: i32,
    excluded: *const i32,
    generation: i32,
    regions: *mut i32,
    totals: *mut i64,
) -> i32 {
    if rows <= 0
        || classes <= 0
        || generation <= 0
        || rows as usize > isize::MAX as usize / size_of::<Group>()
        || classes as usize > isize::MAX as usize / size_of::<i32>()
        || groups.is_null()
        || excluded.is_null()
        || regions.is_null()
        || totals.is_null()
    {
        return -1;
    }
    use std::slice::{from_raw_parts, from_raw_parts_mut};
    unsafe {
        tally(
            from_raw_parts(groups, rows as usize),
            from_raw_parts(excluded, classes as usize),
            generation,
            from_raw_parts_mut(regions, rows as usize),
            from_raw_parts_mut(totals, rows as usize),
        )
        .unwrap_or(-1)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn excludes_whole_regions_but_keeps_first_visible_order() {
        let rows = [
            (5, 0, 0),
            (7, 1, 0),
            (8, 1, 0),
            (42, 0, 3),
            (2, 1, 4),
            (3, 0, 4),
            (1, 2, 4),
        ]
        .map(|(size, culture, first)| Group {
            size,
            culture,
            first,
        });
        let mut regions = [-1; 7];
        let mut totals = [0; 7];
        assert_eq!(
            tally(&rows, &[1, 0, 0], 1, &mut regions, &mut totals),
            Some(2)
        );
        assert_eq!(regions[..2], [0, 4]);
        assert_eq!(totals[..2], [15, 3]);
        assert_eq!(
            tally(&rows, &[1, 0, 0], 2, &mut regions, &mut totals),
            Some(3)
        );
        assert_eq!(totals[..3], [20, 42, 6]);
        assert_eq!(
            tally(&rows, &[4, 4, 4], 4, &mut regions, &mut totals),
            Some(0)
        );
    }
    #[test]
    fn wraps_in_the_same_order_and_rejects_invalid_ids() {
        let mut rows = [
            Group {
                size: i64::MAX,
                culture: 0,
                first: 0,
            },
            Group {
                size: 1,
                culture: 0,
                first: 0,
            },
        ];
        let mut regions = [0; 2];
        let mut totals = [0; 2];
        assert_eq!(tally(&rows, &[0], 1, &mut regions, &mut totals), Some(1));
        assert_eq!(totals[0], i64::MIN);
        rows[1].culture = -1;
        assert_eq!(tally(&rows, &[0], 1, &mut regions, &mut totals), None);
        rows[1].first = 2;
        rows[1].culture = 0;
        assert_eq!(tally(&rows, &[0], 1, &mut regions, &mut totals), None);
    }
}
