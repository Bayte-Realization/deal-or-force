// SPDX-License-Identifier: GPL-3.0-only
//! Border regions for a single purchase review. The graph keeps the map's
//! adjacency order, but occupation, water and region membership can change.

use crate::DofProvinceGraph;

fn collect(
    graph: &DofProvinceGraph,
    owned: &[i32],
    buyer: u16,
    owners: &[u16],
    states: &[u16],
    [water, destroyed]: [&[u8]; 2],
    out: &mut [u16],
) -> i32 {
    if owned
        .iter()
        .any(|&p| p <= 0 || p as usize >= graph.province_count)
    {
        return -1;
    }
    let mut seen = [0u64; 1024];
    let mut count = 0;
    for &province in owned {
        let p = province as usize;
        let edges = graph.csr_offsets[p] as usize..graph.csr_offsets[p + 1] as usize;
        for &next in &graph.csr_edges[edges] {
            let i = next as usize;
            if i == 0 || water[i] != 0 || destroyed[i] != 0 || owners[i] == buyer {
                continue;
            }
            let region = states[i];
            let bit = 1u64 << (region & 63);
            let word = &mut seen[(region >> 6) as usize];
            if *word & bit == 0 {
                *word |= bit;
                out[count] = region;
                count += 1;
            }
        }
    }
    count as i32
}

/// Returns the number of distinct regions in first-encounter order, or -1
/// on invalid input. Unclaimed land can have region id zero.
///
/// # Safety
/// The graph is a live immutable handle. The caller pins aligned, readable
/// arrays for the duration of the call. Each map column has slots elements,
/// owned has count elements, and out has capacity exclusively writable
/// elements that do not overlap any input.
#[no_mangle]
pub unsafe extern "C" fn dof_graph_kindred_regions_v1(
    graph: *const DofProvinceGraph,
    slots: u32,
    owned: *const i32,
    count: u32,
    buyer: u16,
    owners: *const u16,
    states: *const u16,
    water: *const u8,
    destroyed: *const u8,
    out: *mut u16,
    capacity: u32,
) -> i32 {
    if graph.is_null()
        || slots == 0
        || owned.is_null()
        || count == 0
        || count > slots
        || slots as usize > isize::MAX as usize / 4
        || owners.is_null()
        || states.is_null()
        || water.is_null()
        || destroyed.is_null()
        || out.is_null()
        || capacity < slots.min(65536)
    {
        return -1;
    }
    let graph = unsafe { &*graph };
    let n = slots as usize;
    if n != graph.province_count {
        return -1;
    }
    use std::slice::{from_raw_parts, from_raw_parts_mut};
    unsafe {
        collect(
            graph,
            from_raw_parts(owned, count as usize),
            buyer,
            from_raw_parts(owners, n),
            from_raw_parts(states, n),
            [from_raw_parts(water, n), from_raw_parts(destroyed, n)],
            from_raw_parts_mut(out, n.min(65536)),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn ordered_live_regions_and_rejected_ranges() {
        let map = DofProvinceGraph {
            province_count: 8,
            csr_offsets: vec![0, 0, 6, 10, 10, 10, 10, 10, 10],
            csr_edges: vec![0, 2, 4, 3, 6, 5, 3, 4, 7, 1],
            breakout_order: std::sync::OnceLock::new(),
            edge_km: vec![],
            land_offsets: vec![],
            land_edges: vec![],
            water: vec![],
            coastal_provinces: vec![],
            harbour_basin: vec![],
            prov_lat: vec![],
            prov_lon: vec![],
        };
        let owners = [0u16, 1, 1, 2, 3, 4, 5, 0];
        let mut regions = [0u16, 1, 1, 64, 65535, 65, 400, 0];
        let mut water = [0u8; 8];
        water[5] = 1;
        let mut destroyed = [0u8; 8];
        destroyed[6] = 1;
        let mut out = [17u16; 8];
        let owned = [1, 2];
        assert_eq!(
            collect(
                &map,
                &owned,
                1,
                &owners,
                &regions,
                [&water, &destroyed],
                &mut out
            ),
            3
        );
        assert_eq!(&out[..4], &[65535, 64, 0, 17]);
        regions[4] = 64;
        water[5] = 0;
        destroyed[6] = 0;
        assert_eq!(
            collect(
                &map,
                &owned,
                1,
                &owners,
                &regions,
                [&water, &destroyed],
                &mut out
            ),
            4
        );
        assert_eq!(&out[..4], &[64, 400, 65, 0]);
        let before = out;
        assert_eq!(
            collect(
                &map,
                &[1, 8],
                1,
                &owners,
                &regions,
                [&water, &destroyed],
                &mut out
            ),
            -1
        );
        assert_eq!(out, before);
        assert_eq!(
            unsafe {
                dof_graph_kindred_regions_v1(
                    &map,
                    8,
                    owned.as_ptr(),
                    2,
                    1,
                    owners.as_ptr(),
                    regions.as_ptr(),
                    water.as_ptr(),
                    destroyed.as_ptr(),
                    out.as_mut_ptr(),
                    7,
                )
            },
            -1
        );
        assert_eq!(out, before);
    }
}
