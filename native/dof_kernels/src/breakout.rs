// SPDX-License-Identifier: GPL-3.0-only
use crate::DofProvinceGraph;

// The component walk follows the original graph. The corridor walk has a
// different contract: equal-length paths are broken by ascending province ID.
// Never reorder the graph used by supply, military access or other callers.
fn ordered_edges(graph: &DofProvinceGraph) -> &[u32] {
    let sorted = graph.breakout_order.get_or_init(|| {
        let mut copy = Vec::new();
        for span in graph.csr_offsets.windows(2) {
            let range = span[0] as usize..span[1] as usize;
            if graph.csr_edges[range.clone()]
                .windows(2)
                .any(|p| p[0] > p[1])
            {
                if copy.is_empty() {
                    copy.clone_from(&graph.csr_edges);
                }
                copy[range].sort_unstable();
            }
        }
        copy
    });
    if sorted.is_empty() {
        &graph.csr_edges
    } else {
        sorted
    }
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct BreakoutResult {
    // Positive province, zero for no corridor, -2 for a component over the limit.
    pub destination: i32,
    pub head: i32,
    pub tail: i32,
}

/// # Safety
/// graph must be a live graph handle. The three input maps and five distinct
/// writable work arrays each contain slots elements (including the zero slot).
/// access has an entry for every u16 map code. result is a distinct writable
/// object. Buffers must remain pinned and must not alias any writable buffer.
#[no_mangle]
#[allow(clippy::too_many_arguments)]
pub unsafe extern "C" fn dof_graph_breakout_v1(
    graph: *const DofProvinceGraph,
    controllers: *const u16,
    water: *const u8,
    destroyed: *const u8,
    slots: u32,
    access: *const u8,
    access_len: u32,
    start: i32,
    depth_limit: i32,
    pocket_limit: i32,
    pocket_stamp: i32,
    search_stamp: i32,
    pocket: *mut i32,
    visited: *mut i32,
    parent: *mut i32,
    depths: *mut i32,
    queue: *mut i32,
    result: *mut BreakoutResult,
) -> i32 {
    let Some(g) = graph.as_ref() else { return -1 };
    let n = g.province_count;
    if slots as usize != n
        || access_len != 65536
        || start <= 0
        || start as usize >= n
        || depth_limit < 1
        || pocket_limit < 1
        || pocket_stamp < 1
        || search_stamp < 1
        || controllers.is_null()
        || water.is_null()
        || destroyed.is_null()
        || access.is_null()
        || pocket.is_null()
        || visited.is_null()
        || parent.is_null()
        || depths.is_null()
        || queue.is_null()
        || result.is_null()
    {
        return -1;
    }
    let controls = std::slice::from_raw_parts(controllers, n);
    // The graph's initial water mask does not follow wartime destruction.
    let water = std::slice::from_raw_parts(water, n);
    let destroyed = std::slice::from_raw_parts(destroyed, n);
    let access = std::slice::from_raw_parts(access, access_len as usize);
    let land = |v: usize| v != 0 && water[v] == 0 && destroyed[v] == 0;
    let friendly = |v: usize| access[controls[v] as usize] & 2 != 0;
    let allowed = |v: usize| access[controls[v] as usize] & 1 != 0;
    let start = start as usize;
    if !land(start) {
        return -1;
    }
    let pocket = std::slice::from_raw_parts_mut(pocket, n);
    let visited = std::slice::from_raw_parts_mut(visited, n);
    let parent = std::slice::from_raw_parts_mut(parent, n);
    let depths = std::slice::from_raw_parts_mut(depths, n);
    let queue = std::slice::from_raw_parts_mut(queue, n);
    let bounds = |u: usize| g.csr_offsets[u] as usize..g.csr_offsets[u + 1] as usize;
    let mut head = 0usize;
    let mut tail = usize::from(friendly(start));
    queue[0] = start as i32;
    pocket[start] = pocket_stamp;
    while head < tail {
        let u = queue[head] as usize;
        head += 1;
        for &next in &g.csr_edges[bounds(u)] {
            let v = next as usize;
            if !land(v) || pocket[v] == pocket_stamp || !friendly(v) {
                continue;
            }
            pocket[v] = pocket_stamp;
            if tail >= pocket_limit as usize {
                *result = BreakoutResult {
                    destination: -2,
                    head: head as i32,
                    tail: tail as i32,
                };
                return 0;
            }
            queue[tail] = next as i32;
            tail += 1;
        }
    }
    let edges = ordered_edges(g);
    head = 0;
    tail = 1;
    visited[start] = search_stamp;
    parent[start] = -1;
    depths[start] = 0;
    let mut destination = 0;
    while head < tail {
        let u = queue[head] as usize;
        head += 1;
        if pocket[u] != pocket_stamp && friendly(u) {
            destination = u as i32;
            break;
        }
        if depths[u] >= depth_limit {
            continue;
        }
        let depth = depths[u] + 1;
        for &next in &edges[bounds(u)] {
            let v = next as usize;
            if !land(v) || visited[v] == search_stamp || !allowed(v) {
                continue;
            }
            visited[v] = search_stamp;
            parent[v] = u as i32;
            depths[v] = depth;
            queue[tail] = next as i32;
            tail += 1;
        }
    }
    *result = BreakoutResult {
        destination,
        head: head as i32,
        tail: tail as i32,
    };
    0
}

#[cfg(test)]
mod tests {
    use super::*;

    fn graph(rows: &[&[u32]]) -> DofProvinceGraph {
        let mut offsets = vec![0];
        let mut edges = Vec::new();
        for row in rows {
            edges.extend_from_slice(row);
            offsets.push(edges.len() as u32);
        }
        let n = rows.len();
        DofProvinceGraph {
            province_count: n,
            csr_offsets: offsets,
            csr_edges: edges,
            breakout_order: Default::default(),
            edge_km: Vec::new(),
            land_offsets: vec![0; n + 1],
            land_edges: Vec::new(),
            water: vec![0; n],
            coastal_provinces: Vec::new(),
            harbour_basin: vec![-1; n],
            prov_lat: Vec::new(),
            prov_lon: Vec::new(),
        }
    }

    fn search(
        g: &DofProvinceGraph,
        owners: &[u16],
        blocked: usize,
        depth: i32,
        limit: i32,
    ) -> (BreakoutResult, Vec<i32>, Vec<i32>) {
        let n = g.province_count;
        assert_eq!(owners.len(), n);
        let mut roles = vec![0; 65536];
        roles[10] = 3;
        roles[11] = 1;
        let water = vec![0u8; n];
        let mut destroyed = vec![0u8; n];
        destroyed[blocked] = 1;
        let mut scratch = vec![0i32; n * 5];
        let p = scratch.as_mut_ptr();
        let mut result = BreakoutResult {
            destination: -99,
            head: 0,
            tail: 0,
        };
        let rc = unsafe {
            dof_graph_breakout_v1(
                g,
                owners.as_ptr(),
                water.as_ptr(),
                destroyed.as_ptr(),
                n as u32,
                roles.as_ptr(),
                65536,
                1,
                depth,
                limit,
                1,
                2,
                p,
                p.add(n),
                p.add(2 * n),
                p.add(3 * n),
                p.add(4 * n),
                &mut result,
            )
        };
        assert_eq!(rc, 0);
        (
            result,
            scratch[2 * n..3 * n].to_vec(),
            scratch[3 * n..4 * n].to_vec(),
        )
    }

    #[test]
    fn stable_ties_and_live_blockers() {
        let g = graph(&[&[], &[3, 2, 2, 0], &[1, 5], &[4], &[], &[]]);
        let owners = [0, 10, 11, 11, 10, 10];
        let (a, parents, depths) = search(&g, &owners, 0, 2, 200);
        assert_eq!(a.destination, 5);
        assert_eq!((parents[5], parents[2], depths[5]), (2, 1, 2));
        assert_eq!(search(&g, &owners, 2, 2, 200).0.destination, 4);
        assert_eq!(search(&g, &owners, 0, 1, 200).0.destination, 0);
        assert_eq!(g.csr_edges[0], 3);
        assert_eq!(
            search(&g, &[0, 11, 10, 10, 10, 10], 0, 2, 200)
                .0
                .destination,
            2
        );
        assert_eq!(
            search(&g, &[0, 10, 12, 65535, 10, 10], 0, 2, 200)
                .0
                .destination,
            0
        );
    }

    #[test]
    fn limit_counts_start_and_excludes_oversized_components() {
        let g = graph(&[&[], &[2], &[3], &[4], &[]]);
        let owners = [0, 10, 10, 11, 10];
        assert_eq!(search(&g, &owners, 0, 3, 1).0.destination, -2);
        assert_eq!(search(&g, &owners, 0, 3, 2).0.destination, 4);
    }

    #[test]
    fn rejects_invalid_input_before_writing() {
        let g = graph(&[&[], &[]]);
        let mut out = BreakoutResult {
            destination: 777,
            head: 0,
            tail: 0,
        };
        let zero = std::ptr::null_mut();
        let status = unsafe {
            dof_graph_breakout_v1(
                &g,
                std::ptr::null(),
                std::ptr::null(),
                std::ptr::null(),
                2,
                std::ptr::null(),
                65536,
                1,
                1,
                200,
                1,
                1,
                zero,
                zero,
                zero,
                zero,
                zero,
                &mut out,
            )
        };
        assert_eq!(status, -1);
        assert_eq!(out.destination, 777);
    }
}
