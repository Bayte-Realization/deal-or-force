// SPDX-License-Identifier: GPL-3.0-only
//! Passage for one coalition guest across the complete ordered map directory.
//! Relations belong to the campaign. Only the small returned candidate set
//! requires a live diplomatic lookup, and a grant is never trusted on its own.
const ALLY: u8 = 1;
const FOE: u8 = 2;
const GRANT: u8 = 4;

#[repr(C)]
#[derive(Clone, Copy)]
pub(crate) struct Host {
    nation: i32,
    map: i32,
    overlord: i32,
}

struct Guest {
    nation: i32,
    map: i32,
    overlord: i32,
}

fn candidates(
    hosts: &[Host],
    sides: &[i32],
    grants: &[i32],
    guest: Guest,
    flags: &mut [u8],
    result: &mut [i32],
) -> i32 {
    if guest.nation < 0 || guest.nation as usize >= flags.len() || hosts.len() > result.len() {
        return -1;
    }
    flags.fill(0);
    for &entry in sides {
        // A side member is encoded as its nation ID, an opponent as its complement.
        let (id, side) = if entry >= 0 {
            (entry, ALLY)
        } else {
            (!entry, FOE)
        };
        if let Some(flag) = flags.get_mut(id as usize) {
            *flag |= side;
        }
    }
    for &id in grants {
        if let Some(flag) = flags.get_mut(id as usize) {
            *flag |= GRANT;
        }
    }
    let mut count = 0;
    for (row, &host) in hosts.iter().enumerate() {
        if host.map <= 0 {
            continue;
        }
        let Some(&f) = flags.get(host.nation as usize) else {
            return -1;
        };
        let home = host.map == guest.map;
        if !home && host.nation != guest.nation && f & FOE != 0 {
            continue;
        }
        if home || f & ALLY != 0 || host.nation == guest.overlord || host.overlord == guest.nation {
            result[count] = row as i32;
        } else if f & GRANT != 0 {
            result[count] = !(row as i32);
        } else {
            continue;
        }
        count += 1;
    }
    count as i32
}

/// Returns host rows in input order, or -1 for invalid dimensions. A negative
/// row is complemented and requires a directional grant from that exact host.
/// The caller verifies diplomatic hostility even for family and coalition.
/// # Safety
/// All five pointers are non-null and suitably aligned, even at length zero.
/// The three input arrays must be readable for their declared lengths. Flags
/// and output are disjoint exclusive scratch of nation_count and host_count
/// elements respectively and do not overlap any input.
#[no_mangle]
pub unsafe extern "C" fn dof_passage_candidates_v1(
    hosts: *const Host,
    host_count: u32,
    sides: *const i32,
    side_count: u32,
    grants: *const i32,
    grant_count: u32,
    guest: i32,
    home: i32,
    overlord: i32,
    flags: *mut u8,
    nation_count: u32,
    out: *mut i32,
) -> i32 {
    if hosts.is_null()
        || flags.is_null()
        || out.is_null()
        || sides.is_null()
        || grants.is_null()
        || nation_count == 0
        || nation_count > 65536
        || host_count > nation_count
        || side_count > 1_048_576
        || grant_count > 1_048_576
    {
        return -1;
    }
    unsafe {
        candidates(
            std::slice::from_raw_parts(hosts, host_count as usize),
            std::slice::from_raw_parts(sides, side_count as usize),
            std::slice::from_raw_parts(grants, grant_count as usize),
            Guest {
                nation: guest,
                map: home,
                overlord,
            },
            std::slice::from_raw_parts_mut(flags, nation_count as usize),
            std::slice::from_raw_parts_mut(out, host_count as usize),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn host(id: i32, map: i32, overlord: i32) -> Host {
        Host {
            nation: id,
            map,
            overlord,
        }
    }

    #[test]
    fn guest_zero_hostility_and_order() {
        let hosts = [
            host(1, 10, -1),
            host(3, 3, 0),
            host(0, 4, -1),
            host(2, 8, -1),
            host(4, 9, -1),
            host(5, 0, 0),
        ];
        let mut flags = [255; 6];
        let mut out = [0; 6];
        let g = || Guest {
            nation: 0,
            map: 4,
            overlord: 2,
        };
        let count = candidates(
            &hosts,
            &[0, 1, !1, !0],
            &[1, 4, 4],
            g(),
            &mut flags,
            &mut out,
        );
        assert_eq!(count, 4);
        assert_eq!(out[..4], [1, 2, 3, !4]);
        let count = candidates(&hosts, &[1, !3, !2], &[], g(), &mut flags, &mut out);
        assert_eq!(count, 2);
        assert_eq!(out[..2], [0, 2]);
    }

    #[test]
    fn rejects_out_of_range_host_without_publishing_partial_result() {
        let hosts = [host(1, 1, 0), host(-1, 2, 0)];
        let mut flags = [0; 2];
        let mut out = [0; 2];
        let guest = Guest {
            nation: 0,
            map: 3,
            overlord: -1,
        };
        assert_eq!(
            candidates(&hosts, &[], &[], guest, &mut flags, &mut out),
            -1
        );
    }
}
