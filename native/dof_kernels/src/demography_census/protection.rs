// SPDX-License-Identifier: GPL-3.0-only
//! A population review needs to know which movements reach a region and
//! whose homeland it is. Invert all those footprints once, including sparse
//! and modded map IDs. The host still evaluates each country's live cultures.

use super::range;
use std::slice;

#[repr(C)]
#[derive(Default, Clone, Copy)]
pub struct Link {
    source: i32,
    next: i32,
}

fn bucket(region: i32, mask: usize) -> usize {
    let value = region as u32;
    (value ^ (value >> 16)) as usize & mask
}

fn build(ends: &[i32], regions: &[i32], heads: &mut [i32], links: &mut [Link]) -> bool {
    if ends.last().copied() != Some(regions.len() as i32)
        || ends[0] < 0
        || !ends.windows(2).all(|pair| pair[0] <= pair[1])
    {
        return false;
    }
    heads.fill(-1);
    let mask = heads.len() - 1;
    let mut end = regions.len();
    // Insert sources in reverse. Each chain is therefore in campaign order.
    // Repeated support, infiltration and headquarters yield a single source.
    for source in (0..ends.len()).rev() {
        let start = if source == 0 {
            0
        } else {
            ends[source - 1] as usize
        };
        for row in (start..end).rev() {
            let region = regions[row];
            let mut slot = bucket(region, mask);
            let mut probe = 0;
            while heads[slot] >= 0 && regions[heads[slot] as usize] != region {
                probe += 1;
                if probe == 64 {
                    // Crowded or adversarial map ids retain the managed lookup.
                    return false;
                }
                slot = (slot + 1) & mask;
            }
            let old = heads[slot];
            if old >= 0 && links[old as usize].source == source as i32 {
                continue;
            }
            links[row] = Link {
                source: source as i32,
                next: old,
            };
            heads[slot] = row as i32;
        }
        end = start;
    }
    true
}

/// Return 1 on success. A negative result discards the whole scratch index.
/// The caller keeps the original region keys and actor order for readers.
///
/// # Safety
/// Supply initialized, pinned, aligned arrays in single allocations. The
/// source ends and region IDs are immutable. Heads and links are exclusive,
/// disjoint output storage. No borrowed pointers survive the call.
#[no_mangle]
pub unsafe extern "C" fn dof_demography_protection_v1(
    sources: i32,
    ends: *const i32,
    entries: i32,
    regions: *const i32,
    capacity: i32,
    heads: *mut i32,
    links: *mut Link,
) -> i32 {
    const LIMIT: i32 = 1_048_576;
    if !(1..=LIMIT).contains(&sources)
        || !(1..=LIMIT).contains(&entries)
        || !(64..=LIMIT).contains(&capacity)
        || !(capacity as u32).is_power_of_two()
    {
        return -1;
    }
    let (n, rows, slots) = (sources as usize, entries as usize, capacity as usize);
    let ranges = [
        range(ends, n),
        range(regions, rows),
        range(heads, slots),
        range(links, rows),
    ];
    for (i, &(lo, hi)) in ranges.iter().enumerate() {
        if hi <= lo || (i >= 2 && ranges[..i].iter().any(|&(a, b)| lo < b && a < hi)) {
            return -1;
        }
    }
    // SAFETY: See the caller contract. All output ranges are exclusive,
    // lengths fit isize and the source boundaries are validated before use.
    let ready = unsafe {
        build(
            slice::from_raw_parts(ends, n),
            slice::from_raw_parts(regions, rows),
            slice::from_raw_parts_mut(heads, slots),
            slice::from_raw_parts_mut(links, rows),
        )
    };
    if ready {
        1
    } else {
        -2
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn overlaps_sparse_keys_and_empty_sources_stay_in_order() {
        let regions = [i32::MAX, 0, 42, 42, 106, 42, i32::MIN, 42, 0, i32::MAX, 42];
        let mut heads = [0; 64];
        let mut links = [Link::default(); 11];
        assert!(build(&[5, 5, 8, 11], &regions, &mut heads, &mut links));
        let chain = |region| {
            let mut slot = bucket(region, 63);
            while heads[slot] >= 0 && regions[heads[slot] as usize] != region {
                slot = (slot + 1) & 63;
            }
            let mut row = heads[slot];
            let mut found = Vec::new();
            while row >= 0 {
                let link = links[row as usize];
                found.push(link.source);
                row = link.next;
            }
            found
        };
        assert_eq!(chain(42), [0, 2, 3]);
        assert_eq!(chain(106), [0]);
        assert_eq!(chain(i32::MIN), [2]);
        assert_eq!(chain(i32::MAX), [0, 3]);
        assert_eq!(chain(0), [0, 3]);
        assert!(chain(77).is_empty());
    }
    #[test]
    fn malformed_or_overcrowded_input_is_rejected() {
        let regions = [0; 65];
        let mut heads = [0; 64];
        let mut links = [Link::default(); 65];
        assert!(!build(&[-1, 65], &regions, &mut heads, &mut links));
        assert!(!build(&[34, 33, 65], &regions, &mut heads, &mut links));
        assert!(!build(&[64], &regions, &mut heads, &mut links));
        let keys: Vec<i32> = (0..65).map(|id| id * 64).collect();
        assert!(!build(&[65], &keys, &mut heads, &mut links));
    }
}
