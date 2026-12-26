// SPDX-License-Identifier: GPL-3.0-only
//! Sparse front passage. A map directory can have thousands of entries while
//! only a few can be the guest's home, overlord, subjects, war partners or
//! hosts with a possible grant. Fold these claims, then restore directory order
//! so even the insertion order of the managed controller set stays unchanged.

const ALLY: u8 = 1;
const FOE: u8 = 2;
const GRANT: u8 = 4;
const HOME: u8 = 8;

fn collect(
    row_by_id: &[i32],
    sides: &[i32],
    grants: &[i32],
    guest: i32,
    home_owner: i32,
    flags: &mut [u8],
    out: &mut [i32],
) -> Option<usize> {
    let &guest_row = row_by_id.get(guest as usize)?;
    flags.fill(0);
    let mut count = 0;
    let mut mark = |id: i32, bit: u8| -> Option<()> {
        // Old wars and grants may contain a country outside this map.
        let Some(&row) = row_by_id.get(id as usize) else {
            return Some(());
        };
        if row == -1 {
            return Some(());
        }
        let state = flags.get_mut(row as usize)?;
        if *state == 0 {
            *out.get_mut(count)? = row;
            count += 1;
        }
        *state |= bit;
        Some(())
    };

    // The first country carrying a shared map code represents that home.
    mark(home_owner, HOME)?;
    for &side in sides {
        if side < 0 {
            mark(!side, FOE)?;
        } else {
            mark(side, ALLY)?;
        }
    }
    for &id in grants {
        mark(id, GRANT)?;
    }

    out[..count].sort_unstable();
    let mut written = 0;
    for i in 0..count {
        let row = out[i];
        let f = flags[row as usize];
        if f & HOME == 0 && row != guest_row && f & FOE != 0 {
            continue;
        }
        if f & (HOME | ALLY) != 0 {
            out[written] = row;
        } else if f & GRANT != 0 {
            // The caller must check the actual direction and stance, even
            // when the candidate came from another loaded campaign.
            out[written] = !row;
        } else {
            continue;
        }
        written += 1;
    }
    Some(written)
}

/// Returns ordered candidate rows or -1. This is an optional extension to
/// CapPassage. Callers with an earlier library continue to use passage v1.
///
/// # Safety
/// All pointers must be aligned and non-null, including empty input slices.
/// The directory, flags and output have `nations` entries. The side and grant
/// arrays are readable for their declared lengths. Scratch arrays are writable
/// and neither overlap each other nor any input. No addresses are retained.
#[no_mangle]
pub unsafe extern "C" fn dof_front_passage_v2(
    row_by_id: *const i32,
    nations: u32,
    sides: *const i32,
    side_count: u32,
    grants: *const i32,
    grant_count: u32,
    guest: i32,
    home_owner: i32,
    flags: *mut u8,
    out: *mut i32,
) -> i32 {
    if row_by_id.is_null()
        || sides.is_null()
        || grants.is_null()
        || flags.is_null()
        || out.is_null()
        || !(1..=65536).contains(&nations)
        || side_count > 1_048_576
        || grant_count > 1_048_576
    {
        return -1;
    }
    let n = nations as usize;
    // SAFETY: the caller supplies the five independent slices documented above.
    unsafe {
        collect(
            std::slice::from_raw_parts(row_by_id, n),
            std::slice::from_raw_parts(sides, side_count as usize),
            std::slice::from_raw_parts(grants, grant_count as usize),
            guest,
            home_owner,
            std::slice::from_raw_parts_mut(flags, n),
            std::slice::from_raw_parts_mut(out, n),
        )
        .map_or(-1, |count| count as i32)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn hostile_wins_over_ally_and_grant_but_never_over_home() {
        let mut flags = [255; 8];
        let mut out = [0; 8];
        let order = [3, 5, 0, 4, 1, 2, -1, 6];
        let n = collect(
            &order,
            &[1, !1, !0, 4, 4, 6, 9],
            &[2, 1, 4, 5, 2],
            0,
            0,
            &mut flags,
            &mut out,
        );
        assert_eq!(n, Some(4));
        assert_eq!(out[..4], [!0, 1, !2, 3]);
        let n = collect(&order, &[!7], &[], 6, 7, &mut flags, &mut out);
        assert_eq!(n, Some(1));
        assert_eq!(out[0], 6);
    }

    #[test]
    fn invalid_guest_row_and_short_output_fail_without_a_partial_count() {
        let mut f = [0; 2];
        let mut o = [0; 1];
        assert_eq!(collect(&[0], &[], &[], -1, 0, &mut f, &mut o), None);
        assert_eq!(collect(&[2], &[], &[], 0, 0, &mut f, &mut o), None);
        assert_eq!(collect(&[0, 1], &[1], &[], 0, 0, &mut f, &mut o), None);
        assert_eq!(collect(&[-1], &[], &[], 0, -1, &mut f, &mut o), Some(0));
    }

    #[test]
    fn sparse_claims_match_ordered_walk_for_all_four_party_conflicts() {
        // The game visits controllers in map order, not by numeric country ID.
        // Include all 4,096 combinations of ally, enemy and possible grant.
        let by_row = [2, 0, 3, 1];
        let by_id = [1, 3, 0, 2];
        let mut flags = [0; 4];
        let mut out = [0; 4];
        for mask in 0..4096 {
            let mut sides = Vec::new();
            let mut grants = Vec::new();
            let has = |id: i32, bit: i32| mask & (bit << (3 * id)) != 0;
            for id in 0..4 {
                if has(id, 1) {
                    sides.push(id);
                }
                if has(id, 2) {
                    sides.push(!id);
                }
                if has(id, 4) {
                    grants.push(id);
                }
            }
            let mut expected = Vec::new();
            for (row, &id) in by_row.iter().enumerate() {
                if id == 0 || !has(id, 2) && has(id, 1) {
                    expected.push(row as i32);
                } else if !has(id, 2) && has(id, 4) {
                    expected.push(!(row as i32));
                }
            }
            let n = collect(&by_id, &sides, &grants, 0, 0, &mut flags, &mut out);
            assert_eq!(n, Some(expected.len()), "mask={mask}");
            assert_eq!(&out[..expected.len()], expected.as_slice(), "mask={mask}");
        }
    }
}
