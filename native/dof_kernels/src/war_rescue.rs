// SPDX-License-Identifier: GPL-3.0-only
//! A defensive appeal can only reach a small part of the world in an
//! internal war or against a deterrent holder. Return eligible roster slots
//! in campaign order. The full diplomatic decision remains with the caller.

const CLOSED: i32 = -2;
const INTERNAL: u32 = 1;
const DETERRENT: u32 = 2;
const SWORN: u8 = 1;
const FIGHTING: u8 = 2;

fn shortlist(
    patrons: &[i32],
    ties: &[i32],
    requester: i32,
    patron: i32,
    restrictions: u32,
    roles: &mut [u8],
    out: &mut [i32],
) -> Option<usize> {
    if requester as usize >= patrons.len()
        || restrictions & !(INTERNAL | DETERRENT) != 0
        || roles.len() < patrons.len()
        || out.len() < patrons.len()
    {
        return None;
    }
    roles.fill(0);
    for &tie in ties {
        // A charter or alliance can appear more than once. A country
        // already in the war is never asked again, in either input order.
        let (id, role) = if tie < 0 {
            (!tie, FIGHTING)
        } else {
            (tie, SWORN)
        };
        if let Some(slot) = roles.get_mut(id as usize) {
            *slot |= role;
        }
    }

    let mut count = 0;
    for (index, &overlord) in patrons.iter().enumerate() {
        let id = index as i32;
        let role = roles[index];
        if overlord == CLOSED || id == requester || role & FIGHTING != 0 {
            continue;
        }
        let protects = id == patron;
        if restrictions & INTERNAL != 0 && !protects && overlord != requester {
            continue;
        }
        // A dependent may be called into a civil war, but dependency alone
        // does not oblige it to join against a nuclear power.
        if restrictions & DETERRENT != 0 && !protects && role & SWORN == 0 {
            continue;
        }
        out[count] = id;
        count += 1;
    }
    Some(count)
}

/// Optional CapAiDiplomacyPrecheck extension. Returns an ordered count or
/// -1 for an unsupported request, in which case the caller uses its own rules.
///
/// # Safety
/// All pointers are aligned and non-null, including an empty ties buffer.
/// Patrons, roles and out each have `nations` elements. The ties buffer is
/// readable for `tie_count` elements. The two writable arrays must not alias
/// one another or any input. The call borrows all four buffers synchronously.
#[no_mangle]
pub unsafe extern "C" fn dof_war_rescue_candidates_v1(
    patrons: *const i32,
    nations: u32,
    ties: *const i32,
    tie_count: u32,
    requester: i32,
    patron: i32,
    restrictions: u32,
    roles: *mut u8,
    out: *mut i32,
) -> i32 {
    if patrons.is_null()
        || ties.is_null()
        || roles.is_null()
        || out.is_null()
        || !(1..=65536).contains(&nations)
        || tie_count > 1_048_576
    {
        return -1;
    }
    let n = nations as usize;
    // SAFETY: see the bounded, non-aliasing slices in the ABI contract above.
    unsafe {
        shortlist(
            std::slice::from_raw_parts(patrons, n),
            std::slice::from_raw_parts(ties, tie_count as usize),
            requester,
            patron,
            restrictions,
            std::slice::from_raw_parts_mut(roles, n),
            std::slice::from_raw_parts_mut(out, n),
        )
        .map_or(-1, |count| count as i32)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn both_restrictions_and_tie_order() {
        let mut roles = [0; 7];
        let mut ids = [-1; 7];
        let patrons = [-1, -1, 0, 0, 0, CLOSED, -1];
        for ties in [[2, !3, 3, 5, 6, 6, !40], [!40, 6, 6, 5, 3, !3, 2]] {
            let count = shortlist(
                &patrons,
                &ties,
                0,
                1,
                INTERNAL | DETERRENT,
                &mut roles,
                &mut ids,
            );
            assert_eq!(count, Some(2));
            assert_eq!(&ids[..2], &[1, 2]);
        }
        // Neither the old charter nor the belligerent mask survives a call.
        assert_eq!(
            shortlist(&patrons, &[], 0, -1, INTERNAL, &mut roles, &mut ids),
            Some(3)
        );
        assert_eq!(&ids[..3], &[2, 3, 4]);
    }

    #[test]
    fn exhaustive_individual_roles() {
        let mut roles = [0; 3];
        let mut ids = [0; 3];
        for flags in 0..128 {
            let closed = flags & 1 != 0;
            let involved = flags & 2 != 0;
            let sworn = flags & 4 != 0;
            let protects = flags & 8 != 0;
            let dependent = flags & 16 != 0;
            let policy = flags >> 5;
            let patron = if protects { 1 } else { -1 };
            let own = if closed {
                CLOSED
            } else if dependent {
                0
            } else {
                -1
            };
            let ties = [if involved { !1 } else { !2 }, if sworn { 1 } else { 2 }];
            let expected = !closed
                && !involved
                && (policy & INTERNAL == 0 || protects || dependent)
                && (policy & DETERRENT == 0 || sworn || protects);
            let actual = shortlist(
                &[patron, own, CLOSED],
                &ties,
                0,
                patron,
                policy,
                &mut roles,
                &mut ids,
            );
            assert_eq!(actual, Some(usize::from(expected)), "flags={flags}");
            if expected {
                assert_eq!(ids[0], 1);
            }
        }
    }

    #[test]
    fn rejects_invalid_requests_before_evaluating() {
        let mut roles = [0; 2];
        let mut ids = [-1; 2];
        for (requester, policy) in [(-1, 0), (2, INTERNAL), (0, 4)] {
            assert_eq!(
                shortlist(&[-1; 2], &[], requester, -1, policy, &mut roles, &mut ids),
                None
            );
        }
        assert_eq!(ids, [-1; 2]);
    }
}
