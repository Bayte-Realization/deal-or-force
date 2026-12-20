// SPDX-License-Identifier: GPL-3.0-only
//! Region totals for the daily state-identity review. The caller resolves
//! scripts, spellings and denominations into equality classes once per batch.

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Region {
    first: i32,
    count: i32,
    culture: i32,
    faith: i32,
}

fn gap(declared: i32, residents: i64, total: i64) -> f32 {
    if declared != 0 && residents.wrapping_mul(2) < total {
        0.5 - residents as f32 / total as f32
    } else {
        0.0
    }
}

fn review(
    regions: &[Region],
    people: &[i64],
    cultures: &[u16],
    religions: &[u16],
    culture_keys: &[i32],
    faith_keys: &[i32],
    values: &mut [f32],
) -> i32 {
    // Holes between slices can contain old data. Check all slices before
    // writing any scores, including the empty markers for skipped regions.
    for r in regions {
        if r.first < 0
            || r.count < 0
            || r.first as usize > people.len()
            || r.count as usize > people.len() - r.first as usize
        {
            return -1;
        }
    }
    for (region, score) in regions.iter().zip(values) {
        if region.count == 0 && region.culture == 0 && region.faith == 0 {
            continue;
        }
        let mut total = 0i64;
        let mut culture = 0i64;
        let mut faith = 0i64;
        for i in region.first as usize..region.first as usize + region.count as usize {
            let size = people[i];
            if size <= 0 {
                continue;
            }
            total = total.wrapping_add(size);
            // PopulationSoA.GetCulture/GetReligion return "" for an invalid
            // id. The tables' first entry is the empty string.
            let c = culture_keys
                .get(cultures[i] as usize)
                .unwrap_or(&culture_keys[0]);
            let f = faith_keys
                .get(religions[i] as usize)
                .unwrap_or(&faith_keys[0]);
            if *c == region.culture {
                culture = culture.wrapping_add(size);
            }
            if *f == region.faith {
                faith = faith.wrapping_add(size);
            }
        }
        *score = if total > 0 {
            let a = gap(region.culture, culture, total);
            let b = gap(region.faith, faith, total);
            (a.max(b) * 2.0).clamp(0.0, 1.0)
        } else {
            0.0
        };
    }
    0
}

/// Return zero on success or -1 for malformed dimensions.
///
/// # Safety
/// Caller pins aligned arrays for the duration of the call. regions and
/// values have slots elements, each population column has rows elements,
/// and the two key arrays have the given lengths. values is exclusively
/// writable and cannot overlap any of the inputs.
#[no_mangle]
pub unsafe extern "C" fn dof_region_alienation_v1(
    slots: i32,
    regions: *const Region,
    rows: i32,
    people: *const i64,
    cultures: *const u16,
    religions: *const u16,
    culture_count: i32,
    culture_keys: *const i32,
    faith_count: i32,
    faith_keys: *const i32,
    values: *mut f32,
) -> i32 {
    if slots <= 0
        || rows <= 0
        || slots as usize > isize::MAX as usize / std::mem::size_of::<Region>()
        || rows as usize > isize::MAX as usize / 8
        || !(1..=65536).contains(&culture_count)
        || !(1..=65536).contains(&faith_count)
        || regions.is_null()
        || people.is_null()
        || cultures.is_null()
        || religions.is_null()
        || culture_keys.is_null()
        || faith_keys.is_null()
        || values.is_null()
    {
        return -1;
    }
    use std::slice::{from_raw_parts, from_raw_parts_mut};
    unsafe {
        review(
            from_raw_parts(regions, slots as usize),
            from_raw_parts(people, rows as usize),
            from_raw_parts(cultures, rows as usize),
            from_raw_parts(religions, rows as usize),
            from_raw_parts(culture_keys, culture_count as usize),
            from_raw_parts(faith_keys, faith_count as usize),
            from_raw_parts_mut(values, slots as usize),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn majority_aliases_unclaimed_and_empty() {
        let r = Region {
            first: 1,
            count: 4,
            culture: 7,
            faith: 4,
        };
        let regions = [
            r,
            Region { culture: 0, ..r },
            Region { faith: 0, ..r },
            Region {
                culture: -1,
                faith: 0,
                ..r
            },
            Region {
                first: 5,
                count: 0,
                ..r
            },
            Region {
                first: 0,
                count: 0,
                culture: 0,
                faith: 0,
            },
        ];
        let mut output = [3.0; 6];
        assert_eq!(
            review(
                &regions,
                &[999, 1, 3, 4, -5],
                &[0, 2, 1, 99, 1],
                &[0, 1, 2, 0, 0],
                &[1, 7, 8],
                &[1, 4, 4],
                &mut output
            ),
            0
        );
        assert_eq!(output, [0.25, 0.0, 0.25, 1.0, 0.0, 3.0]);
    }

    #[test]
    fn truncated_batch_leaves_earlier_scores_intact() {
        let r = Region {
            first: 0,
            count: 1,
            culture: 1,
            faith: 1,
        };
        let mut output = [7.0; 2];
        for invalid in [
            Region { first: -1, ..r },
            Region {
                count: i32::MAX,
                ..r
            },
        ] {
            assert_eq!(
                review(&[r, invalid], &[1], &[0], &[0], &[1], &[1], &mut output),
                -1
            );
            assert_eq!(output, [7.0, 7.0]);
        }
    }
}
