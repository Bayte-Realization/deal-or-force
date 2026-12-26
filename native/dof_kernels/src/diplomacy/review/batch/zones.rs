// SPDX-License-Identifier: GPL-3.0-only
//! Project immutable sea distances onto this tick's port controllers.
//! A set cell bit represents every cross-cell port pair. On a threshold
//! boundary the input instead contains the exact qualifying port pairs.
//! No geographic calculation or floating-point threshold is repeated here.

use super::valid;
use std::slice;

#[repr(C)]
pub struct Cell {
    start: u32,
    end: u32,
}

const MAX_CELLS: i32 = 4096;
const MAX_PORTS: i32 = 65536;
const MAX_OWNERS: i32 = 2048;

#[inline]
fn record(pairs: &mut [u64], countries: usize, first: usize, second: usize) {
    let bit = first.min(second) * countries + first.max(second);
    pairs[bit >> 6] |= ((first != second) as u64) << (bit & 63);
}

fn project(
    cells: &[Cell],
    interior: &[u64],
    boundary: &[u32],
    owners: &[i32],
    countries: usize,
    reachable: &mut [u64],
    pairs: &mut [u64],
) -> bool {
    let words = cells.len().div_ceil(64);
    if cells.is_empty()
        || !(2..=MAX_OWNERS as usize).contains(&countries)
        || interior.len() != cells.len() * words
        || reachable.len() != countries * words
        || pairs.len() != (countries * countries).div_ceil(64)
        || owners.iter().any(|&v| v < -1 || v >= countries as i32)
    {
        return false;
    }

    // Combine all fully connected destinations of a country's ports. A
    // country with a long coast often reaches the same cell hundreds of
    // times, but only one bit survives into the owner projection below.
    reachable.fill(0);
    for (cell, row) in cells.iter().zip(interior.chunks_exact(words)) {
        if cells.len() & 63 != 0 && (row[words - 1] >> (cells.len() & 63)) != 0 {
            return false;
        }
        let Some(ports) = owners.get(cell.start as usize..cell.end as usize) else {
            return false;
        };
        let mut previous = -1;
        for &actor in ports {
            if actor < 0 || actor == previous {
                continue;
            }
            previous = actor;
            let at = actor as usize * words;
            let target = &mut reachable[at..at + words];
            for (dst, src) in target.iter_mut().zip(row) {
                *dst |= *src;
            }
        }
    }

    pairs.fill(0);
    // For each group of 64 destination cells, combine the ports of every
    // resident owner into one mask. Test a country's whole reach in that
    // group with a single intersection per owner.
    let mut membership = [0_u64; MAX_OWNERS as usize];
    let mut present = [0_u16; MAX_OWNERS as usize];
    for (group, destinations) in cells.chunks(64).enumerate() {
        let mut count = 0;
        for (index, cell) in destinations.iter().enumerate() {
            let bit = 1_u64 << index;
            for &owner in &owners[cell.start as usize..cell.end as usize] {
                if owner < 0 {
                    continue;
                }
                let row = &mut membership[owner as usize];
                if *row == 0 {
                    present[count] = owner as u16;
                    count += 1;
                }
                *row |= bit;
            }
        }
        let visible = &present[..count];
        for (actor, row) in reachable.chunks_exact(words).enumerate() {
            let word = row[group];
            if word == 0 {
                continue;
            }
            for &other in visible {
                let other = other as usize;
                if membership[other] & word != 0 {
                    record(pairs, countries, actor, other);
                }
            }
        }
        for &other in visible {
            membership[other as usize] = 0;
        }
    }

    // Partial cells are never expanded to all inhabitants. Only the exact
    // harbour pairs validated by the campaign's map are eligible here.
    for &edge in boundary {
        let a = (edge >> 16) as usize;
        let b = (edge & 0xffff) as usize;
        let (Some(&left), Some(&right)) = (owners.get(a), owners.get(b)) else {
            return false;
        };
        // A missing controller is -1. Both ids must be nonnegative.
        if (left | right) >= 0 {
            record(pairs, countries, left as usize, right as usize);
        }
    }
    true
}

/// # Safety
/// Caller pins the cell, distance, boundary and owner arrays and supplies
/// disjoint output storage. Each interior and reachability row has one
/// bit per cell rounded up to whole u64s. Pair bits occupy a square of
/// `countries` rows, rounded to whole u64s only at the end.
#[no_mangle]
pub unsafe extern "C" fn dof_opinion_zones_v1(
    cells: *const Cell,
    cell_count: i32,
    interior: *const u64,
    interior_words: i32,
    boundary: *const u32,
    edges: i32,
    owners: *const i32,
    ports: i32,
    countries: i32,
    reachable: *mut u64,
    reach_words: i32,
    pairs: *mut u64,
    pair_words: i32,
) -> i32 {
    if !(1..=MAX_CELLS).contains(&cell_count)
        || !(2..=MAX_PORTS).contains(&ports)
        || !(2..=MAX_OWNERS).contains(&countries)
        || edges < 0
        || !valid(cells, cell_count)
        || !valid(interior, interior_words)
        || (edges > 0 && !valid(boundary, edges))
        || !valid(owners, ports)
        || !valid(reachable, reach_words)
        || !valid(pairs, pair_words)
    {
        return -1;
    }
    let stride = (cell_count + 63) / 64;
    if interior_words != cell_count * stride
        || reach_words != countries * stride
        || pair_words != (countries * countries + 63) / 64
    {
        return -1;
    }
    let ok = unsafe {
        project(
            slice::from_raw_parts(cells, cell_count as usize),
            slice::from_raw_parts(interior, interior_words as usize),
            if edges == 0 {
                &[]
            } else {
                slice::from_raw_parts(boundary, edges as usize)
            },
            slice::from_raw_parts(owners, ports as usize),
            countries as usize,
            slice::from_raw_parts_mut(reachable, reach_words as usize),
            slice::from_raw_parts_mut(pairs, pair_words as usize),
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

    #[test]
    fn exact_boundaries_and_partial_occupation() {
        let cells = [
            Cell { start: 2, end: 4 },
            Cell { start: 0, end: 2 },
            Cell { start: 4, end: 6 },
        ];
        let owners = [1, 2, 0, 3, 4, -1];
        // Cell zero is connected to itself and one. Of the third cell's
        // ports only port 4 touches port 1, while port 5 has no controller.
        let interior = [3, 0, 0];
        let edges = [4 << 16 | 1, 5 << 16 | 2];
        let mut reach = [u64::MAX; 5];
        let mut pairs = [u64::MAX];
        assert!(project(
            &cells, &interior, &edges, &owners, 5, &mut reach, &mut pairs
        ));
        let expected = [(0, 1), (0, 2), (0, 3), (1, 3), (2, 3), (2, 4)]
            .iter()
            .fold(0_u64, |seen, &(a, b)| seen | (1 << (a * 5 + b)));
        assert_eq!(pairs, [expected]);
        assert!(project(
            &cells, &interior, &edges, &[-1; 6], 5, &mut reach, &mut pairs
        ));
        assert_eq!(pairs, [0]);
    }

    #[test]
    fn compares_multiword_projection_with_pairwise_walk() {
        let (size, n) = (149_usize, 83_usize);
        let width = size.div_ceil(64);
        let mut matrix = vec![0_u64; size * width];
        let mut edges = Vec::new();
        let mut cells = Vec::new();
        for i in 0..size {
            let start = (size - 1 - i) as u32 * 3;
            cells.push(Cell {
                start,
                end: start + 3,
            });
            for j in i..size {
                if (i * 37 + j * 19) % 17 < 3 {
                    matrix[i * width + j / 64] |= 1_u64 << (j & 63);
                } else if (i + j) % 13 == 0 {
                    edges.push((start << 16) | (3 * j + 1) as u32);
                }
            }
        }
        let mut reach = vec![0; n * width];
        let mut pairs = vec![0; (n * n).div_ceil(64)];
        for day in 0..11 {
            let owners: Vec<i32> = (0..size * 3)
                .map(|p| ((p * 7 + day * 5) % (n + 1)) as i32 - 1)
                .collect();
            let mut expected = vec![0_u64; pairs.len()];
            let mut include = |a: u32, b: u32| {
                let (u, v) = (owners[a as usize], owners[b as usize]);
                if u >= 0 && v >= 0 && u != v {
                    let bit = u.min(v) as usize * n + u.max(v) as usize;
                    expected[bit / 64] |= 1_u64 << (bit % 64);
                }
            };
            for (i, left) in cells.iter().enumerate() {
                for (j, right) in cells.iter().enumerate() {
                    if (matrix[i * width + j / 64] >> (j % 64)) & 1 == 0 {
                        continue;
                    }
                    for a in left.start..left.end {
                        for b in right.start..right.end {
                            include(a, b);
                        }
                    }
                }
            }
            for &edge in &edges {
                include(edge >> 16, edge & 65535);
            }
            assert!(project(
                &cells, &matrix, &edges, &owners, n, &mut reach, &mut pairs
            ));
            assert_eq!(pairs, expected);
        }
    }

    #[test]
    fn rejects_bad_ports_ranges_and_padding() {
        let mut out = [0];
        let mut reach = [0; 2];
        let mut valid = |cell: Cell, bits: u64, edges: &[u32], ids: &[i32]| {
            project(&[cell], &[bits], edges, ids, 2, &mut reach, &mut out)
        };
        let cell = || Cell { start: 0, end: 2 };
        assert!(!valid(cell(), 2, &[], &[0, 1]));
        assert!(!valid(cell(), 1, &[2], &[0, 1]));
        assert!(!valid(cell(), 1, &[], &[0, 2]));
        assert!(!valid(Cell { start: 1, end: 3 }, 1, &[], &[0, 1]));
        assert!(!valid(Cell { start: 1, end: 0 }, 1, &[], &[0, 1]));
    }
}
