// SPDX-License-Identifier: GPL-3.0-only
//! Resolve duplicate governments and underground movements for one review.
//! The caller assigns equality classes using the game's string comparers.

const GOVERNMENT: i32 = 1;
const DUE: i32 = 2;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Exile {
    nation: i32,
    origin: i32,
    tag: i32,
    named_after: i32,
    home_start: i32,
    home_count: i32,
    flags: i32,
}

impl Exile {
    fn homes<'a>(&self, ids: &'a [i32]) -> &'a [i32] {
        let start = self.home_start as usize;
        &ids[start..start + self.home_count as usize]
    }

    fn outranks(&self, other: &Self) -> bool {
        let mine = self.flags & GOVERNMENT;
        let theirs = other.flags & GOVERNMENT;
        mine > theirs || (mine == theirs && self.nation < other.nation)
    }

    fn same_state(&self, other: &Self, ids: &[i32]) -> bool {
        if self.origin != other.origin {
            return false;
        }
        if self.named_after == other.tag || other.named_after == self.tag {
            return true;
        }
        let mine = self.homes(ids);
        let theirs = other.homes(ids);
        // A strict majority of both lists. Match List.Contains exactly:
        // a repeated name in the first list contributes more than once.
        let needed = mine.len().max(theirs.len()) / 2 + 1;
        if theirs.is_empty() || mine.len() < needed {
            return false;
        }
        let mut shared = 0;
        for (i, home) in mine.iter().enumerate() {
            if theirs.contains(home) {
                shared += 1;
                if shared == needed {
                    return true;
                }
            }
            if shared + (mine.len() - i - 1) < needed {
                break;
            }
        }
        false
    }
}

fn review(rows: &[Exile], homes: &[i32], elders: &mut [i32]) -> bool {
    // Validate the entire input before producing even the first answer.
    if rows.len() != elders.len()
        || rows.iter().any(|r| {
            r.home_start < 0
                || r.home_count < 0
                || r.home_start as usize + r.home_count as usize > homes.len()
                || r.flags & !(GOVERNMENT | DUE) != 0
        })
    {
        return false;
    }
    for (mine, result) in rows.iter().zip(elders) {
        *result = -1;
        if mine.flags & DUE == 0 {
            continue;
        }
        // Keep the first match in campaign order, not the highest-ranked
        // match. Its name is used in the chronicle when a movement retires.
        for (i, candidate) in rows.iter().enumerate() {
            if candidate.nation != mine.nation
                && candidate.outranks(mine)
                && mine.same_state(candidate, homes)
            {
                *result = i as i32;
                break;
            }
        }
    }
    true
}

/// # Safety
/// The caller pins aligned arrays of `count` rows, `home_count` homeland IDs
/// and `count` elder indices. The writable array overlaps neither input.
/// A zero-length call probes this optional export of ABI v1.
#[no_mangle]
pub unsafe extern "C" fn dof_movement_exiles_v1(
    count: i32,
    rows: *const Exile,
    home_count: i32,
    homes: *const i32,
    elders: *mut i32,
) -> i32 {
    if count == 0 && home_count == 0 {
        return 0;
    }
    if count <= 0
        || home_count < 0
        || count as usize > isize::MAX as usize / size_of::<Exile>()
        || home_count as usize > isize::MAX as usize / size_of::<i32>()
        || rows.is_null()
        || !rows.is_aligned()
        || (home_count > 0 && (homes.is_null() || !homes.is_aligned()))
        || elders.is_null()
        || !elders.is_aligned()
    {
        return -1;
    }
    use std::slice::{from_raw_parts, from_raw_parts_mut};
    let ok = unsafe {
        let ids = if home_count == 0 {
            &[]
        } else {
            from_raw_parts(homes, home_count as usize)
        };
        review(
            from_raw_parts(rows, count as usize),
            ids,
            from_raw_parts_mut(elders, count as usize),
        )
    };
    if ok {
        0
    } else {
        -1
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn row(nation: i32, flags: i32, start: i32, count: i32) -> Exile {
        Exile {
            nation,
            origin: 0,
            tag: nation,
            named_after: -1,
            flags,
            home_start: start,
            home_count: count,
        }
    }

    #[test]
    fn first_eligible_elder_in_campaign_order() {
        let mut rows = [
            row(10, DUE, 0, 3),
            row(20, GOVERNMENT, 3, 3),
            row(1, GOVERNMENT | DUE, 0, 3),
        ];
        let homes = [1, 2, 3, 1, 3, 9];
        let mut results = [-2; 3];
        assert!(review(&rows, &homes, &mut results));
        assert_eq!(results, [1, -1, -1]);
        rows[1].origin = 1;
        assert!(review(&rows, &homes, &mut results));
        assert_eq!(results, [2, -1, -1]);
    }

    #[test]
    fn exact_half_is_not_a_majority_and_duplicates_are_asymmetric() {
        let a = row(10, DUE, 0, 2);
        let b = row(1, GOVERNMENT, 2, 2);
        assert!(!a.same_state(&b, &[1, 2, 1, 3]));
        assert!(a.same_state(&b, &[1, 1, 1, 3]));
        assert!(!b.same_state(&a, &[1, 1, 1, 3]));
        assert!(!a.same_state(&row(2, 0, 2, 4), &[1, 2, 1, 2, 3, 4]));
    }

    #[test]
    fn name_match_needs_same_origin_even_with_no_homeland() {
        let mut a = row(2, DUE, 0, 0);
        let mut b = row(3, GOVERNMENT, 0, 0);
        a.named_after = b.tag;
        assert!(a.same_state(&b, &[]));
        assert!(b.same_state(&a, &[]));
        b.origin = 1;
        assert!(!b.same_state(&a, &[]));
    }

    #[test]
    fn invalid_ranges_do_not_publish_partial_results() {
        let mut out = [77, 77];
        let rows = [row(3, DUE, 0, 1), row(2, 0, 1, 1)];
        assert!(!review(&rows, &[7], &mut out));
        assert_eq!(out, [77, 77]);
        assert!(!review(&[row(0, DUE, -1, 0)], &[], &mut out[..1]));
    }
}
