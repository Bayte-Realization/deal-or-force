// SPDX-License-Identifier: GPL-3.0-only
//! LogisticsSystem owns the generation stamps. Only the ordered CSR belongs
//! to the graph: crossings, controller permissions and damage can all change.
use crate::DofProvinceGraph;
use std::slice;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct SupplyCoast {
    province: i32,
    basin: i32,
}

struct Network<'a> {
    graph: &'a DofProvinceGraph,
    controllers: &'a [u16],
    owner: u16,
    corridors: &'a [i32],
    corridor_gen: i32,
}

impl Network<'_> {
    // First discovery wins even on a lake (zero road hops). Do not sort the
    // neighbours or relax the distance of a province reached by another depot.
    fn walk(
        &self,
        queue: &mut [i32],
        mut tail: usize,
        stamp: &mut [i32],
        generation: i32,
        mut visit: impl FnMut(usize, usize),
    ) -> usize {
        let mut head = 0;
        let offsets = &self.graph.csr_offsets;
        while head < tail {
            let u = queue[head] as usize;
            head += 1;
            let row = offsets[u] as usize..offsets[u + 1] as usize;
            for &next in &self.graph.csr_edges[row] {
                let v = next as usize;
                if stamp[v] == generation {
                    continue;
                }
                let code = self.controllers[v];
                if code != self.owner
                    && (code == 0 || self.corridors.get(code as usize) != Some(&self.corridor_gen))
                {
                    continue;
                }
                stamp[v] = generation;
                visit(u, v);
                queue[tail] = next as i32;
                tail += 1;
            }
        }
        tail
    }
}

/// Group the live harbour list once per synchronous worker batch. Prefix
/// offsets retain the input order within each flag, including repeated ports.
/// # Safety
/// Controllers has slots elements. Coast, basin and output have count
/// elements, offsets has 65537 entries. Every output is a distinct writable
/// buffer that does not overlap any input. The arrays remain pinned.
#[no_mangle]
#[allow(clippy::too_many_arguments)]
pub unsafe extern "C" fn dof_logistics_coasts_v1(
    controllers: *const u16,
    slots: i32,
    coast: *const i32,
    basin: *const i32,
    count: i32,
    offsets: *mut i32,
    grouped: *mut SupplyCoast,
    basin_slots: *mut i32,
) -> i32 {
    if slots <= 0
        || count < 0
        || controllers.is_null()
        || offsets.is_null()
        || basin_slots.is_null()
        || (count > 0 && (coast.is_null() || basin.is_null() || grouped.is_null()))
    {
        return -1;
    }
    let controls = slice::from_raw_parts(controllers, slots as usize);
    let offsets = slice::from_raw_parts_mut(offsets, 65537);
    if count == 0 {
        *basin_slots = 0;
        offsets[0] = 0;
        offsets[1] = 0;
        return 0;
    }
    let coast = slice::from_raw_parts(coast, count as usize);
    let basin = slice::from_raw_parts(basin, count as usize);
    let mut max_flag = 0;
    let mut max_basin = -1;
    for (&p, &b) in coast.iter().zip(basin) {
        if p as usize >= controls.len() || b >= slots {
            return -1;
        }
        max_flag = max_flag.max(controls[p as usize] as usize);
        max_basin = max_basin.max(b);
    }
    let offsets = &mut offsets[..max_flag + 2];
    offsets.fill(0);
    for &p in coast {
        offsets[controls[p as usize] as usize] += 1;
    }
    let mut end = 0;
    for item in offsets.iter_mut() {
        end += *item;
        *item = end;
    }
    let grouped = slice::from_raw_parts_mut(grouped, count as usize);
    for (&province, &basin) in coast.iter().zip(basin).rev() {
        let index = &mut offsets[controls[province as usize] as usize];
        *index -= 1;
        grouped[*index as usize] = SupplyCoast { province, basin };
    }
    *basin_slots = max_basin + 1;
    max_flag as i32
}

// Rust requires a non-null slice pointer even for empty .NET spans.
unsafe fn input<'a, T>(ptr: *const T, count: i32) -> Option<&'a [T]> {
    if count == 0 {
        return Some(&[]);
    }
    if count < 0 || ptr.is_null() {
        return None;
    }
    Some(slice::from_raw_parts(ptr, count as usize))
}

/// # Safety
/// The graph must be live. Controllers, reach and queue have slots entries;
/// other arrays have their specified counts. All mutable buffers are disjoint
/// from one another and all inputs, and remain pinned for the entire call.
#[no_mangle]
#[allow(clippy::too_many_arguments)]
pub unsafe extern "C" fn dof_logistics_network_v1(
    graph: *const DofProvinceGraph,
    slots: i32,
    controllers: *const u16,
    owner: u16,
    corridors: *const i32,
    corridor_count: i32,
    corridor_gen: i32,
    roots: *const i32,
    root_count: i32,
    coasts: *const SupplyCoast,
    coast_count: i32,
    basins: *mut i32,
    basin_count: i32,
    basin_gen: i32,
    reach: *mut i32,
    generation: i32,
    queue: *mut i32,
) -> i32 {
    let Some(g) = graph.as_ref() else { return -1 };
    let n = g.province_count;
    if slots <= 0
        || slots as usize != n
        || generation <= 0
        || corridor_gen <= 0
        || controllers.is_null()
        || reach.is_null()
        || queue.is_null()
        || basin_count < 0
        || (basin_count > 0 && (basins.is_null() || basin_gen <= 0))
    {
        return -1;
    }
    let Some(corridors) = input(corridors, corridor_count) else {
        return -1;
    };
    let Some(roots) = input(roots, root_count) else {
        return -1;
    };
    let Some(coasts) = input(coasts, coast_count) else {
        return -1;
    };
    let controllers = slice::from_raw_parts(controllers, n);
    if roots.iter().any(|&p| p as usize >= n)
        || coasts.iter().any(|c| {
            c.province as usize >= n
                || c.basin >= basin_count
                || controllers[c.province as usize] != owner
        })
    {
        return -1;
    }
    let roads = Network {
        graph: g,
        controllers,
        owner,
        corridors,
        corridor_gen,
    };
    let reach = slice::from_raw_parts_mut(reach, n);
    let queue = slice::from_raw_parts_mut(queue, n);
    let mut tail = 0;
    for &root in roots {
        if reach[root as usize] != generation {
            reach[root as usize] = generation;
            queue[tail] = root;
            tail += 1;
        }
    }
    let first = roads.walk(queue, tail, reach, generation, |_, _| {});
    if basin_count == 0 || coasts.is_empty() {
        return first as i32;
    }
    // No transitive sea jumping: open basins only from the first land walk.
    let basins = slice::from_raw_parts_mut(basins, basin_count as usize);
    for coast in coasts {
        if coast.basin >= 0 && reach[coast.province as usize] == generation {
            basins[coast.basin as usize] = basin_gen;
        }
    }
    tail = 0;
    for coast in coasts {
        let p = coast.province as usize;
        if coast.basin >= 0 && reach[p] != generation && basins[coast.basin as usize] == basin_gen {
            reach[p] = generation;
            queue[tail] = coast.province;
            tail += 1;
        }
    }
    (first + roads.walk(queue, tail, reach, generation, |_, _| {})) as i32
}

/// # Safety
/// The graph must be live. Corridors has corridor_count entries and every
/// other array has slots entries. All writable buffers are disjoint from
/// each other and all inputs. Buffers remain pinned throughout the call.
#[no_mangle]
#[allow(clippy::too_many_arguments)]
pub unsafe extern "C" fn dof_logistics_depots_v1(
    graph: *const DofProvinceGraph,
    slots: i32,
    controllers: *const u16,
    owner: u16,
    corridors: *const i32,
    corridor_count: i32,
    corridor_gen: i32,
    water: *const u8,
    destroyed: *const u8,
    queue: *mut i32,
    seed_count: i32,
    stamp: *mut i32,
    generation: i32,
    distance: *mut i32,
    source: *mut i32,
) -> i32 {
    let Some(g) = graph.as_ref() else { return -1 };
    let n = g.province_count;
    if slots <= 0
        || slots as usize != n
        || seed_count as usize > n
        || generation <= 0
        || corridor_gen <= 0
        || controllers.is_null()
        || water.is_null()
        || destroyed.is_null()
        || queue.is_null()
        || stamp.is_null()
        || distance.is_null()
        || source.is_null()
    {
        return -1;
    }
    let Some(corridors) = input(corridors, corridor_count) else {
        return -1;
    };
    let controllers = slice::from_raw_parts(controllers, n);
    let roads = Network {
        graph: g,
        controllers,
        owner,
        corridors,
        corridor_gen,
    };
    let queue = slice::from_raw_parts_mut(queue, n);
    let stamp = slice::from_raw_parts_mut(stamp, n);
    // Check each seed is unique and already marked. Thus even an invalid
    // external seed list cannot exhaust the graph-sized queue.
    let seeds = &queue[..seed_count as usize];
    for (i, &seed) in seeds.iter().enumerate() {
        if stamp.get(seed as usize) != Some(&generation) {
            for &prior in &seeds[..i] {
                stamp[prior as usize] = generation;
            }
            return -1;
        }
        stamp[seed as usize] = 0;
    }
    for &seed in seeds {
        stamp[seed as usize] = generation;
    }
    let water = slice::from_raw_parts(water, n);
    let destroyed = slice::from_raw_parts(destroyed, n);
    let distance = slice::from_raw_parts_mut(distance, n);
    let source = slice::from_raw_parts_mut(source, n);
    roads.walk(queue, seed_count as usize, stamp, generation, |u, v| {
        let step = i32::from(v == 0 || (water[v] == 0 && destroyed[v] == 0));
        distance[v] = distance[u].wrapping_add(step);
        source[v] = source[u];
    }) as i32
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn stable_coastal_ranges_follow_live_controllers() {
        let mut owners = [0u16, 11, 65535, 11, 2];
        let mut grouped = [SupplyCoast {
            province: 0,
            basin: -1,
        }; 4];
        let mut starts = vec![-1; 65537];
        let mut slots = 0;
        for high in [65535, 11] {
            let status = unsafe {
                dof_logistics_coasts_v1(
                    owners.as_ptr(),
                    5,
                    [3, 2, 1, 4].as_ptr(),
                    [2, 1, 1, 0].as_ptr(),
                    4,
                    starts.as_mut_ptr(),
                    grouped.as_mut_ptr(),
                    &mut slots,
                )
            };
            assert_eq!(status, high);
            assert_eq!(slots, 3);
            assert_eq!(starts[2], 0);
            assert_eq!(starts[3], 1);
            assert_eq!(starts[high as usize + 1], 4);
            assert_eq!(grouped[starts[11] as usize].province, 3);
            assert_eq!(grouped[starts[12] as usize - 1].province, 1);
            owners[2] = 11;
        }
    }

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

    #[test]
    fn only_the_initial_land_walk_opens_basins() {
        let g = graph(&[&[], &[2, 7], &[3], &[], &[5], &[], &[], &[]]);
        let owners = [0u16, 1, 2, 1, 1, 1, 1, 0];
        let mut open = [0, 0, 0];
        let mut reach = [0; 8];
        let mut q = [0; 8];
        let corridors = [9, 0, 9];
        let roots = [1, 1];
        let coasts = [(3, 1), (4, 1), (5, 2), (6, 2)]
            .map(|(province, basin)| SupplyCoast { province, basin });
        let mut call = |origins: &[i32], points: &[SupplyCoast], reach: &mut [i32; 8]| unsafe {
            dof_logistics_network_v1(
                &g,
                8,
                owners.as_ptr(),
                1,
                corridors.as_ptr(),
                3,
                9,
                origins.as_ptr(),
                origins.len() as i32,
                points.as_ptr(),
                points.len() as i32,
                open.as_mut_ptr(),
                3,
                27,
                reach.as_mut_ptr(),
                19,
                q.as_mut_ptr(),
            )
        };
        assert_eq!(call(&[1, -1], &coasts, &mut reach), -1);
        assert_eq!(
            call(
                &roots,
                &[SupplyCoast {
                    province: 2,
                    basin: 0
                }],
                &mut reach
            ),
            -1
        );
        assert_eq!(
            call(
                &roots,
                &[SupplyCoast {
                    province: 3,
                    basin: 3
                }],
                &mut reach
            ),
            -1
        );
        assert_eq!(reach, [0; 8]);
        assert_eq!(call(&roots, &coasts, &mut reach), 5);
        assert_eq!(reach, [0, 19, 19, 19, 19, 19, 0, 0]);
        assert_eq!(open, [0, 27, 0]);
    }
    #[test]
    fn depot_order_zero_hops_and_invalid_seed_rollback() {
        let g = graph(&[&[], &[4, 3, 2], &[5], &[5], &[5], &[6], &[], &[5]]);
        let owners = [0u16, 1, 1, 1, 1, 1, u16::MAX, 1];
        let mut q = [1, 1, 0, 0, 0, 0, 0, 0];
        let mut stamp = [0, 7, 0, 0, 0, 0, 0, 7];
        let mut dist = [0; 8];
        let mut src = [0, 10, 0, 0, 0, 0, 0, 20];
        let mut run = |q: &mut [i32; 8], mark: &mut [i32; 8]| unsafe {
            dof_logistics_depots_v1(
                &g,
                8,
                owners.as_ptr(),
                1,
                std::ptr::null(),
                0,
                1,
                [0, 0, 0, 1u8, 0, 0, 0, 0].as_ptr(),
                [0, 0, 0, 0, 1u8, 0, 0, 0].as_ptr(),
                q.as_mut_ptr(),
                2,
                mark.as_mut_ptr(),
                7,
                dist.as_mut_ptr(),
                src.as_mut_ptr(),
            )
        };
        assert_eq!(run(&mut q, &mut stamp), -1);
        assert_eq!(stamp, [0, 7, 0, 0, 0, 0, 0, 7]);
        q[1] = 7;
        assert_eq!(run(&mut q, &mut stamp), 6);
        assert_eq!(q[..6], [1, 7, 4, 3, 2, 5]);
        assert_eq!(dist, [0, 0, 1, 0, 0, 1, 0, 0]);
        assert_eq!(src, [0, 10, 10, 10, 10, 20, 0, 20]);
    }
}
