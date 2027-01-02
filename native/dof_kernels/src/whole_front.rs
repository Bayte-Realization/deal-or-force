// SPDX-License-Identifier: GPL-3.0-only
//! A whole front may face multiple countries across several wars. Read the
//! current controller and terrain flags, even when the cached graph is old.
use crate::buffers::{separate, valid_slice, Span};
use crate::DofProvinceGraph;
use std::slice;

const FRIEND: u8 = 1;
const ENEMY: u8 = 2;

#[repr(C)]
pub struct DofWholeFront {
    controllers: *const u16,
    water: *const u8,
    destroyed: *const u8,
    sides: *const u8,
    provinces: i32,
    side_count: i32,
}

impl DofWholeFront {
    fn buffers_fit(&self, graph: &DofProvinceGraph, output: *mut i32, capacity: i32) -> Option<()> {
        let n = self.provinces;
        if n as usize != graph.province_count || capacity < n - 1 {
            return None;
        }
        if !(1..=65536).contains(&self.side_count) || capacity <= 0 {
            return None;
        }
        let reads = [
            Span::of(graph, 1)?,
            Span::of(self, 1)?,
            Span::of(self.controllers, n)?,
            Span::of(self.water, n)?,
            Span::of(self.destroyed, n)?,
            Span::of(self.sides, self.side_count)?,
        ];
        separate(&[Span::of(output, capacity)?], &reads).then_some(())
    }
}

struct Front<'a> {
    controllers: &'a [u16],
    water: &'a [u8],
    destroyed: &'a [u8],
    sides: &'a [u8],
}

impl Front<'_> {
    fn on_side(&self, p: usize, side: u8) -> bool {
        let owner = self.controllers[p] as usize;
        owner != 0 && self.sides.get(owner) == Some(&side) && self.live(p)
    }

    fn live(&self, p: usize) -> bool {
        self.water[p] == 0 && self.destroyed[p] == 0
    }

    #[inline(always)]
    fn touches_enemy(&self, graph: &DofProvinceGraph, p: usize) -> bool {
        // Use all outgoing edges, including crossings missing from the land CSR.
        let first = graph.csr_offsets[p] as usize;
        let end = graph.csr_offsets[p + 1] as usize;
        graph.csr_edges[first..end]
            .iter()
            .any(|&q| self.on_side(q as usize, ENEMY))
    }

    fn collect(&self, graph: &DofProvinceGraph, output: &mut [i32]) -> i32 {
        if let Some(owner) = self.single_owner() {
            return self.collect_one(graph, output, owner);
        }
        let mut count = 0;
        for p in 1..self.controllers.len() {
            if !self.on_side(p, FRIEND) {
                continue;
            }
            if self.touches_enemy(graph, p) {
                output[count] = p as i32;
                count += 1;
            }
        }
        count as i32
    }

    fn single_owner(&self) -> Option<u16> {
        // Limit the role scan to one entry per block. Country zero is never a participant.
        if self.sides.len() > self.controllers.len() / 8 {
            return None;
        }
        let owner = self.sides[1..].iter().position(|&role| role == FRIEND)? + 1;
        (!self.sides[owner + 1..].contains(&FRIEND)).then_some(owner as u16)
    }

    // Keep the block scan separate so the coalition loop stays small.
    #[inline(never)]
    fn collect_one(&self, graph: &DofProvinceGraph, output: &mut [i32], owner: u16) -> i32 {
        let mut count = 0;
        self.visit_owned(owner, |p| {
            if self.live(p) && self.touches_enemy(graph, p) {
                output[count] = p as i32;
                count += 1;
            }
        });
        count as i32
    }

    fn visit_owned(&self, owner: u16, mut visit: impl FnMut(usize)) {
        // Compare eight controllers at once. Each matching byte contributes one bit,
        // ordered from the lowest province ID irrespective of host endianness.
        let (blocks, tail) = self.controllers[1..].as_chunks::<8>();
        for (i, block) in blocks.iter().enumerate() {
            let mut mask = u64::from_le_bytes(block.map(|value| u8::from(value == owner)));
            while mask != 0 {
                visit(1 + i * 8 + mask.trailing_zeros() as usize / 8);
                mask &= mask - 1;
            }
        }
        let start = self.controllers.len() - tail.len();
        for (i, _) in tail.iter().enumerate().filter(|(_, &value)| value == owner) {
            visit(start + i);
        }
    }
}

/// # Safety
/// Supply a live immutable graph from dof_graph_create_v1 and pinned, aligned,
/// initialized buffers of the indicated lengths. Output is exclusively writable
/// and must not alias the graph's storage. No pointers survive the call.
#[no_mangle]
pub unsafe extern "C" fn dof_graph_whole_front_v1(
    graph: *const DofProvinceGraph,
    input: *const DofWholeFront,
    output: *mut i32,
    capacity: i32,
) -> i32 {
    if !valid_slice(graph, 1) || !valid_slice(input, 1) {
        return -1;
    }
    // SAFETY: checked both pointers above, and the caller keeps the objects alive.
    let (graph, input) = unsafe { (&*graph, &*input) };
    if input.buffers_fit(graph, output, capacity).is_none() {
        return -2;
    }
    let n = graph.province_count;
    // SAFETY: buffers_fit checked lengths, alignment and separation before the
    // first borrow. The graph constructor validates every neighbor index.
    unsafe {
        let front = Front {
            controllers: slice::from_raw_parts(input.controllers, n),
            water: slice::from_raw_parts(input.water, n),
            destroyed: slice::from_raw_parts(input.destroyed, n),
            sides: slice::from_raw_parts(input.sides, input.side_count as usize),
        };
        front.collect(graph, slice::from_raw_parts_mut(output, capacity as usize))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ptr::null;

    fn theatre() -> DofProvinceGraph {
        let offsets = [0u32, 0, 3, 5, 6, 6, 6, 7, 8, 9];
        let edges = [3u32, 4, 5, 4, 5, 2, 4, 5, 1];
        directed_graph(&offsets, &edges)
    }

    fn directed_graph(offsets: &[u32], edges: &[u32]) -> DofProvinceGraph {
        let n = offsets.len() - 1;
        // SAFETY: the constructor copies the arrays of the supplied lengths inside this call.
        unsafe {
            DofProvinceGraph::from_raw(
                n as u32,
                offsets.as_ptr(),
                edges.as_ptr(),
                vec![1.0; edges.len()].as_ptr(),
                edges.len() as u32,
                null(),
                null(),
                0,
                vec![0; n].as_ptr(),
                null(),
                null(),
                null(),
                null(),
            )
            .unwrap()
        }
    }

    #[test]
    fn single_owner_matches_scalar_in_order_for_every_tail() {
        for n in 64..72 {
            let offsets: Vec<u32> = (0..=n as u32).collect();
            let mut edges = vec![2; n];
            edges[7] = 3;
            let graph = directed_graph(&offsets, &edges);
            let mut controllers = vec![1; n];
            controllers[1..6].copy_from_slice(&[0, 2, 2, u16::MAX, 3]);
            let mut water = vec![0; n];
            water[3] = 1;
            water[8] = 1;
            let mut destroyed = vec![0; n];
            destroyed[9] = 1;
            let sides = [FRIEND, FRIEND, ENEMY, 0];
            let mut wide = [0; 128];
            wide[..sides.len()].copy_from_slice(&sides);
            let mut view = Front {
                controllers: &controllers,
                water: &water,
                destroyed: &destroyed,
                sides: &sides,
            };
            let mut actual = vec![-1; n - 1];
            let mut expected = actual.clone();
            assert_eq!(view.single_owner(), Some(1));
            let count = view.collect(&graph, &mut actual);
            assert_eq!(actual[..2], [6, 10]);
            view.sides = &wide;
            assert_eq!(view.single_owner(), None);
            assert_eq!(count, view.collect(&graph, &mut expected));
            assert_eq!(actual, expected);
        }
    }

    #[test]
    fn coalition_and_unknown_roles_use_the_live_role_table() {
        let mut view = Front {
            controllers: &[1; 64],
            water: &[0; 64],
            destroyed: &[0; 64],
            sides: &[0, FRIEND, ENEMY, 9, FRIEND],
        };
        assert_eq!(view.single_owner(), None);
        view.sides = &[FRIEND, 9, ENEMY];
        assert_eq!(view.single_owner(), None);
        view.sides = &[0, 9, ENEMY, FRIEND];
        assert_eq!(view.single_owner(), Some(3));
    }

    #[test]
    fn includes_directed_crossings_and_skips_water_destroyed_and_unknown_flags() {
        let graph = theatre();
        let sides = [0, FRIEND, FRIEND, ENEMY, ENEMY];
        let controllers = [0, 1, 2, 0, 3, 4, 2, 65535, 3];
        let mut terrain = [0; 9];
        let mut output = [-1; 8];
        let mut view = Front {
            controllers: &controllers,
            water: &[0; 9],
            destroyed: &[0; 9],
            sides: &sides,
        };
        assert_eq!(view.collect(&graph, &mut output), 3);
        assert_eq!(&output[..4], &[1, 2, 6, -1]);
        terrain[4] = 1;
        terrain[1] = 1;
        view.destroyed = &terrain;
        assert_eq!(view.collect(&graph, &mut output), 1);
        assert_eq!(output[0], 2);
        view.water = &[0, 0, 0, 0, 0, 1, 0, 0, 0];
        assert_eq!(view.collect(&graph, &mut output), 0);
    }

    #[test]
    fn rejects_bad_shapes_before_writing() {
        let graph = theatre();
        let owners = [1u16; 9];
        let water = [0u8; 9];
        let roles = [0, 1];
        let mut out = [-1; 8];
        let mut input = DofWholeFront {
            controllers: owners.as_ptr(),
            water: water.as_ptr(),
            destroyed: water.as_ptr(),
            sides: roles.as_ptr(),
            provinces: 9,
            side_count: 2,
        };
        // SAFETY: all pointers are backed by live arrays. Invalid shapes and
        // overlapping buffers are rejected before creating any slices.
        unsafe {
            assert_eq!(
                dof_graph_whole_front_v1(&graph, &input, out.as_mut_ptr(), 7),
                -2
            );
            input.provinces = 8;
            assert_eq!(
                dof_graph_whole_front_v1(&graph, &input, out.as_mut_ptr(), 8),
                -2
            );
            input.provinces = 9;
            input.water = out.as_ptr().cast();
            assert_eq!(
                dof_graph_whole_front_v1(&graph, &input, out.as_mut_ptr(), 8),
                -2
            );
        }
        assert_eq!(out, [-1; 8]);
    }
}
