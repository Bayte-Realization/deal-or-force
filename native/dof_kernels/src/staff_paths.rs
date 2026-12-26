// SPDX-License-Identifier: GPL-3.0-only
use crate::DofProvinceGraph;

/// The staff walks the live route mask in map order. A target requests the
/// prefix of a breadth-first tree through its first discovery. Zero requests
/// an entire donor component and a constant label instead of parent links.
///
/// # Safety
/// graph must point to a live, validated graph. The three province layers
/// and three work arrays each contain slots elements, including the zero
/// slot. access contains access_len bytes. Callers must pin each buffer and
/// ensure that mutable arrays alias no other argument.
#[no_mangle]
#[allow(clippy::too_many_arguments)]
pub unsafe extern "C" fn dof_staff_paths_v1(
    graph: *const DofProvinceGraph,
    controllers: *const u16,
    water: *const u8,
    destroyed: *const u8,
    slots: u32,
    access: *const u8,
    access_len: u32,
    root: i32,
    target: i32,
    generation: i32,
    marks: *mut i32,
    links: *mut i32,
    queue: *mut i32,
) -> i32 {
    let Some(graph) = graph.as_ref() else {
        return -1;
    };
    let n = graph.province_count;
    if n != slots as usize
        || n > i32::MAX as usize
        || root <= 0
        || root as usize >= n
        || target < 0
        || target as usize >= n
        || generation <= 0
        || controllers.is_null()
        || water.is_null()
        || destroyed.is_null()
        || access.is_null()
        || access_len == 0
        || access_len > 65536
        || marks.is_null()
        || links.is_null()
        || queue.is_null()
    {
        return -1;
    }

    let controllers = std::slice::from_raw_parts(controllers, n);
    let water = std::slice::from_raw_parts(water, n);
    let destroyed = std::slice::from_raw_parts(destroyed, n);
    let access = std::slice::from_raw_parts(access, access_len as usize);
    let marks = std::slice::from_raw_parts_mut(marks, n);
    let links = std::slice::from_raw_parts_mut(links, n);
    let queue = std::slice::from_raw_parts_mut(queue, n);
    let start = root as usize;
    if water[start] != 0 || destroyed[start] != 0 {
        return -1;
    }

    marks[start] = generation;
    links[start] = root;
    queue[0] = root;
    let (mut head, mut tail) = (0, 1);
    while head < tail && (target == 0 || marks[target as usize] != generation) {
        let current = queue[head] as usize;
        head += 1;
        let begin = graph.csr_offsets[current] as usize;
        let end = graph.csr_offsets[current + 1] as usize;
        let link = if target == 0 { root } else { current as i32 };
        for &raw in &graph.csr_edges[begin..end] {
            let next = raw as usize;
            if marks[next] == generation {
                continue;
            }
            let code = controllers[next] as usize;
            if code >= access.len()
                || access[code] == 0
                || (next != 0 && (water[next] != 0 || destroyed[next] != 0))
            {
                continue;
            }
            marks[next] = generation;
            links[next] = link;
            queue[tail] = raw as i32;
            tail += 1;
        }
    }
    tail as i32
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ptr::null;
    const N: usize = 7;

    fn graph() -> DofProvinceGraph {
        // Two shortest paths to 4, with 3 listed before 2. A one-way
        // crossing from 5 to 6, and a duplicate edge to 5.
        let offsets = [0, 0, 2, 4, 8, 10, 12, 12];
        let edges = [3, 2, 1, 4, 1, 5, 5, 4, 2, 3, 3, 6];
        unsafe {
            DofProvinceGraph::from_raw(
                N as u32,
                offsets.as_ptr(),
                edges.as_ptr(),
                [1.; 12].as_ptr(),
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

    #[derive(Default)]
    struct Scratch {
        control: [u16; N],
        water: [u8; N],
        destroyed: [u8; N],
        seen: [i32; N],
        links: [i32; N],
        queue: [i32; N],
    }

    impl Scratch {
        fn run(&mut self, g: &DofProvinceGraph, start: i32, target: i32, generation: i32) -> i32 {
            unsafe {
                dof_staff_paths_v1(
                    g,
                    self.control.as_ptr(),
                    self.water.as_ptr(),
                    self.destroyed.as_ptr(),
                    N as u32,
                    [1, 0].as_ptr(),
                    2,
                    start,
                    target,
                    generation,
                    self.seen.as_mut_ptr(),
                    self.links.as_mut_ptr(),
                    self.queue.as_mut_ptr(),
                )
            }
        }
    }

    #[test]
    fn ordered_prefix_and_live_masks() {
        let g = graph();
        let mut s = Scratch::default();
        assert_eq!(s.run(&g, 1, 4, 1), 5);
        assert_eq!(&s.queue[..5], &[1, 3, 2, 5, 4]);
        assert_eq!(s.links[4], 3);
        s.water[3] = 1;
        assert_eq!(s.run(&g, 1, 4, 2), 3);
        assert_eq!(s.links[4], 2);
        s.destroyed[2] = 1;
        assert_eq!(s.run(&g, 1, 4, 3), 1);
        s.water[3] = 0;
        s.control[3] = u16::MAX;
        assert_eq!(s.run(&g, 1, 4, 4), 1);
        s.control[3] = 0;
        assert_eq!(s.run(&g, 1, 4, 5), 4);
    }

    #[test]
    fn donor_flood_keeps_existing_labels_and_edge_direction() {
        let g = graph();
        let mut s = Scratch::default();
        assert_eq!(s.run(&g, 6, 0, 7), 1);
        assert_eq!(s.run(&g, 1, 0, 7), 5);
        assert_eq!(s.links, [0, 1, 1, 1, 1, 1, 6]);
        assert_eq!(s.run(&g, 1, 0, 8), 6);
        assert_eq!(s.links, [0, 1, 1, 1, 1, 1, 1]);
        s.control[3] = 1;
        assert_eq!(s.run(&g, 1, 6, 9), 3);
        assert_eq!(s.seen[6], 8);
    }

    #[test]
    fn invalid_requests_never_touch_scratch() {
        let g = graph();
        let mut s = Scratch::default();
        s.water[3] = 1;
        for (root, target, generation) in [
            (0, 2, 1),
            (7, 0, 1),
            (3, 0, 1),
            (1, -1, 1),
            (1, 7, 1),
            (1, 4, 0),
        ] {
            assert_eq!(s.run(&g, root, target, generation), -1);
        }
        assert_eq!(s.seen, [0; N]);
        assert_eq!(s.links, [0; N]);
        assert_eq!(s.queue, [0; N]);
    }
}
