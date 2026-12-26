// SPDX-License-Identifier: GPL-3.0-only
//! Count each owner's ground in every region. Provinces are visited in their
//! original order. The first owner of a region uses the dense result array.
//! Other owners contribute a compact stream for the campaign's split map.

use crate::DofProvinceGraph;
use std::slice;

const FLAGS: usize = u16::MAX as usize + 1;

#[repr(C)]
#[derive(Clone, Copy, Default, PartialEq, Eq, Debug)]
pub struct Region {
    provinces: i32,
    held: i32,
    bordered: i32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Opposition {
    previous: u32,
    first: u32,
    end: u32,
}

// Packed wars contain attack count, defence count, attacker map flags, then
// defender map flags. Each participant points at the opposite range. No
// quadratic expansion into country pairs, even for a large coalition.
fn opposition(flags: &[u16], heads: &mut [u32], links: &mut [Opposition]) -> Option<()> {
    heads.fill(0);
    let mut pos = 0;
    let mut used = 0;
    while pos < flags.len() {
        let attackers = usize::from(*flags.get(pos)?);
        let defenders = usize::from(*flags.get(pos + 1)?);
        let begin = pos + 2;
        let middle = begin + attackers;
        let end = middle + defenders;
        if end > flags.len() {
            return None;
        }
        if attackers > 0 && defenders > 0 {
            for (side, first, last) in [
                (&flags[begin..middle], middle, end),
                (&flags[middle..end], begin, middle),
            ] {
                for &owner in side {
                    let head = heads.get_mut(owner as usize)?;
                    *links.get_mut(used)? = Opposition {
                        previous: *head,
                        first: first as u32,
                        end: last as u32,
                    };
                    used += 1;
                    *head = used as u32;
                }
            }
        }
        pos = end;
    }
    Some(())
}

#[inline]
fn hostile_neighbor(
    adjacent: &[u32],
    controllers: &[u16],
    owner: u16,
    mut head: u32,
    flags: &[u16],
    links: &[Opposition],
) -> bool {
    while head != 0 {
        let link = links[(head - 1) as usize];
        let enemies = &flags[link.first as usize..link.end as usize];
        for &next in adjacent {
            if next == 0 {
                continue;
            }
            let other = controllers[next as usize];
            if other != owner && other != 0 && enemies.contains(&other) {
                return true;
            }
        }
        head = link.previous;
    }
    false
}

/// Returns the number of split-owner provinces, or -1 on invalid input.
/// The two low bits of a split entry indicate held and bordered respectively.
///
/// # Safety
/// Caller pins a live validated graph plus three province layers and an
/// exclusive split array of `slots` entries. The two region outputs each
/// have `regions` entries. The roster and exclusive link scratch each have
/// `words` entries, and `heads` has `head_count`. No writable array aliases
/// another input or output. All lengths are in elements.
#[no_mangle]
#[allow(clippy::too_many_arguments)]
pub unsafe extern "C" fn dof_control_tally_v1(
    graph: *const DofProvinceGraph,
    owners: *const u16,
    states: *const u16,
    controllers: *const u16,
    slots: u32,
    flags: *const u16,
    words: u32,
    heads: *mut u32,
    head_count: u32,
    links: *mut Opposition,
    first: *mut u16,
    counts: *mut Region,
    regions: u32,
    splits: *mut u32,
) -> i32 {
    let Some(graph) = graph.as_ref() else {
        return -1;
    };
    let n = graph.province_count;
    if n == 0
        || n != slots as usize
        || n > (u32::MAX >> 2) as usize
        || regions as usize != FLAGS
        || head_count == 0
        || head_count as usize > FLAGS
        || words as usize > isize::MAX as usize / std::mem::size_of::<Opposition>()
        || n > isize::MAX as usize / std::mem::size_of::<u32>()
        || owners.is_null()
        || states.is_null()
        || controllers.is_null()
        || flags.is_null()
        || heads.is_null()
        || links.is_null()
        || first.is_null()
        || counts.is_null()
        || splits.is_null()
    {
        return -1;
    }
    let owners = slice::from_raw_parts(owners, n);
    let states = slice::from_raw_parts(states, n);
    let controllers = slice::from_raw_parts(controllers, n);
    let flags = slice::from_raw_parts(flags, words as usize);
    let heads = slice::from_raw_parts_mut(heads, head_count as usize);
    let links = slice::from_raw_parts_mut(links, words as usize);
    if opposition(flags, heads, links).is_none() {
        return -1;
    }
    let first = slice::from_raw_parts_mut(first, FLAGS);
    let counts = slice::from_raw_parts_mut(counts, FLAGS);
    let splits = slice::from_raw_parts_mut(splits, n);
    first.fill(0);
    counts.fill(Region::default());
    let mut spilled = 0;
    for p in 1..n {
        let owner = owners[p];
        let state = states[p] as usize;
        if owner == 0 || state == 0 {
            continue;
        }
        let held = controllers[p] == owner;
        let head = heads.get(owner as usize).copied().unwrap_or(0);
        let bordered = held && head != 0 && {
            let from = graph.csr_offsets[p] as usize;
            let to = graph.csr_offsets[p + 1] as usize;
            hostile_neighbor(
                &graph.csr_edges[from..to],
                controllers,
                owner,
                head,
                flags,
                links,
            )
        };
        if first[state] == 0 {
            first[state] = owner;
        }
        if first[state] == owner {
            let count = &mut counts[state];
            count.provinces += 1;
            count.held += i32::from(held);
            count.bordered += i32::from(bordered);
        } else {
            splits[spilled] = ((p as u32) << 2) | u32::from(held) | (u32::from(bordered) << 1);
            spilled += 1;
        }
    }
    spilled as i32
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ptr::null;
    const N: usize = 8;
    const OWNERS: [u16; N] = [0, 101, 101, 203, 203, 101, 203, 0];
    const STATES: [u16; N] = [0, 20, 20, 20, 30, 20, 0, 20];
    const CONTROL: [u16; N] = [0, 101, 300, 203, 500, 101, 203, 101];

    fn graph() -> DofProvinceGraph {
        let offsets = [0, 0, 3, 5, 8, 10, 13, 15, 16];
        let edges = [2, 3, 3, 1, 3, 1, 2, 4, 3, 5, 4, 6, 0, 5, 7, 6];
        unsafe {
            DofProvinceGraph::from_raw(
                N as u32,
                offsets.as_ptr(),
                edges.as_ptr(),
                [1.; 16].as_ptr(),
                edges.len() as u32,
                null(),
                null(),
                0,
                [0; N].as_ptr(),
                null(),
                null(),
                null(),
                null(),
            )
            .unwrap()
        }
    }

    struct Output {
        heads: [u32; 501],
        links: [Opposition; 64],
        first: Vec<u16>,
        counts: Vec<Region>,
        splits: [u32; N],
    }
    impl Output {
        fn new() -> Self {
            Self {
                heads: [99; 501],
                links: [Opposition::default(); 64],
                first: vec![999; FLAGS],
                counts: vec![
                    Region {
                        provinces: 9,
                        held: 9,
                        bordered: 9
                    };
                    FLAGS
                ],
                splits: [0; N],
            }
        }
        fn run(&mut self, g: &DofProvinceGraph, control: &[u16; N], flags: &[u16]) -> i32 {
            assert!(flags.len() <= self.links.len());
            unsafe {
                dof_control_tally_v1(
                    g,
                    OWNERS.as_ptr(),
                    STATES.as_ptr(),
                    control.as_ptr(),
                    N as u32,
                    flags.as_ptr(),
                    flags.len() as u32,
                    self.heads.as_mut_ptr(),
                    self.heads.len() as u32,
                    self.links.as_mut_ptr(),
                    self.first.as_mut_ptr(),
                    self.counts.as_mut_ptr(),
                    FLAGS as u32,
                    self.splits.as_mut_ptr(),
                )
            }
        }
    }

    #[test]
    fn coalition_split_region_and_duplicate_neighbors() {
        let graph = graph();
        let mut out = Output::new();
        // 101 is an ally in the first war and leads the second.
        assert_eq!(
            out.run(
                &graph,
                &CONTROL,
                &[2, 2, 102, 101, 204, 203, 1, 1, 101, 500]
            ),
            1
        );
        assert_eq!(out.first[20], 101);
        assert_eq!(out.first[30], 203);
        assert_eq!(out.first[0], 0);
        assert_eq!(
            out.counts[20],
            Region {
                provinces: 3,
                held: 2,
                bordered: 2
            }
        );
        assert_eq!(
            out.counts[30],
            Region {
                provinces: 1,
                held: 0,
                bordered: 0
            }
        );
        assert_eq!(out.counts[FLAGS - 1], Region::default());
        assert_eq!(out.splits[0], (3 << 2) | 3);

        // A new controller and the end of the wars reuse every buffer.
        let mut next = CONTROL;
        next[2] = 101;
        next[3] = 0;
        assert_eq!(out.run(&graph, &next, &[]), 1);
        assert_eq!(
            out.counts[20],
            Region {
                provinces: 3,
                held: 3,
                bordered: 0
            }
        );
        assert_eq!(out.splits[0], 3 << 2);
    }

    #[test]
    fn same_flags_and_empty_or_malformed_sides() {
        let graph = graph();
        let mut out = Output::new();
        assert_eq!(out.run(&graph, &CONTROL, &[1, 0, 101, 1, 1, 101, 101]), 1);
        assert_eq!(out.counts[20].bordered, 0);
        out.first[20] = 123;
        for bad in [&[1][..], &[1, 1, 101], &[1, 1, 101, 600]] {
            assert_eq!(out.run(&graph, &CONTROL, bad), -1);
            assert_eq!(out.first[20], 123);
        }
        assert_eq!(std::mem::size_of::<Region>(), 12);
        assert_eq!(std::mem::size_of::<Opposition>(), 12);
    }

    #[test]
    fn each_border_matches_a_direct_side_search() {
        let graph = graph();
        let mut out = Output::new();
        let mut state = 0x474f444fu32;
        let mut pick = || {
            state = state.wrapping_mul(1664525).wrapping_add(1013904223);
            [0u16, 101, 102, 203, 300, 500][(state as usize >> 12) % 6]
        };
        for _ in 0..128 {
            let controls = std::array::from_fn(|_| pick());
            let wars = [
                [pick(), pick(), pick(), pick()],
                [pick(), pick(), pick(), pick()],
            ];
            let mut flags = vec![];
            for war in wars {
                flags.extend([2, 2]);
                flags.extend(war);
            }
            assert_eq!(out.run(&graph, &controls, &flags), 1);
            let mut primary = Region::default();
            for p in [1, 2, 3, 5] {
                let owner = OWNERS[p];
                let adjacent = &graph.csr_edges
                    [graph.csr_offsets[p] as usize..graph.csr_offsets[p + 1] as usize];
                let held = controls[p] == owner;
                let disputed = held
                    && adjacent.iter().any(|&q| {
                        let other = controls[q as usize];
                        q != 0
                            && other != 0
                            && other != owner
                            && wars.iter().any(|w| {
                                w[..2].contains(&owner) && w[2..].contains(&other)
                                    || w[2..].contains(&owner) && w[..2].contains(&other)
                            })
                    });
                if p == 3 {
                    assert_eq!(
                        out.splits[0],
                        (3 << 2) | u32::from(held) | (u32::from(disputed) << 1)
                    );
                } else {
                    primary.provinces += 1;
                    primary.held += i32::from(held);
                    primary.bordered += i32::from(disputed);
                }
            }
            assert_eq!(out.counts[20], primary);
        }
    }
}
