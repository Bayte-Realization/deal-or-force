// SPDX-License-Identifier: GPL-3.0-only
use std::cmp::Ordering;
use std::collections::BinaryHeap;

pub struct DofProvinceGraph {
    pub province_count: usize,
    pub csr_offsets: Vec<u32>,
    pub csr_edges: Vec<u32>,
    pub(crate) breakout_order: std::sync::OnceLock<Vec<u32>>,
    pub edge_km: Vec<f32>,
    pub land_offsets: Vec<u32>,
    pub land_edges: Vec<u32>,
    pub water: Vec<u8>,
    pub coastal_provinces: Vec<u32>,
    pub harbour_basin: Vec<i32>,
    pub prov_lat: Vec<f32>,
    pub prov_lon: Vec<f32>,
}

#[derive(Copy, Clone)]
struct HeapEntry {
    dist: f32,
    prov: u32,
}

impl PartialEq for HeapEntry {
    #[inline]
    fn eq(&self, other: &Self) -> bool {
        self.dist == other.dist && self.prov == other.prov
    }
}

impl Eq for HeapEntry {}

impl PartialOrd for HeapEntry {
    #[inline]
    fn partial_cmp(&self, other: &Self) -> Option<Ordering> {
        Some(self.cmp(other))
    }
}

impl Ord for HeapEntry {
    #[inline]
    fn cmp(&self, other: &Self) -> Ordering {
        // Reverse order for BinaryHeap (min-heap on (dist, prov)), matching C# PriorityQueue<int, (float, int)>.
        other
            .dist
            .total_cmp(&self.dist)
            .then_with(|| other.prov.cmp(&self.prov))
    }
}

pub struct DofGraphScratch {
    pub province_count: usize,
    generation: u32,
    seen_gen: Vec<u32>,
    best_dist: Vec<f32>,
    heap: BinaryHeap<HeapEntry>,
    touched: Vec<i32>,
    // Logistics BFS scratch (generation-stamped, zero per-tick full clear)
    log_gen: u32,
    reach_gen: Vec<u32>,
    stamp_gen: Vec<u32>,
    hop_dist: Vec<i32>,
    source_state: Vec<u16>,
    bfs_queue: Vec<u32>,
    // Per-state indexed tables (u16 max 65536)
    state_stamp: Vec<u32>,
    hub_prov: Vec<i32>,
    hub_flags: Vec<u8>, // bit 0: isolated, bit 1: forward
    land_stamp: Vec<u32>,
    land_counts: Vec<i32>,
    held_stamp: Vec<u32>,
    held_counts: Vec<i32>,
    open_basins_stamp: Vec<u32>,
    open_basins_gen: u32,
    hub_states: Vec<u16>,
    pair_scratch: Vec<u32>,
    // Two-level hierarchical region CSR cache + refinement scratch
    region_cache_count: usize,
    region_cache_hash: u64,
    region_prov_offsets: Vec<u32>,
    region_prov_ids: Vec<u32>,
    region_offsets: Vec<u32>,
    region_edges: Vec<u32>,
    region_edge_water: Vec<u8>,
    region_edge_min_km: Vec<f32>,
    region_stamp: Vec<u32>,
    region_allowed: Vec<u32>,
    region_allow_gen: u32,
    region_parent: Vec<i32>,
    region_best: Vec<f32>,
    region_heap: BinaryHeap<HeapEntry>,
    prov_parent: Vec<i32>,
}

const MAX_VERTICES: usize = 1_000_000;
const MAX_EDGES: usize = 16_000_000;
const MAX_U16_STATES: usize = 65_536;

impl DofProvinceGraph {
    /// Copies the province graph and the supplied province attributes into owned storage.
    ///
    /// # Safety
    ///
    /// For accepted counts, let `n = province_count`, `e = edge_count` and
    /// `l = land_edge_count`. Supply readable arrays with at least these element counts:
    ///
    /// - `csr_offsets`: `n + 1` u32s. `water`: `n` u8s.
    /// - `csr_edges`: `e` u32s. `edge_km`: `e` f32s. Both may be null if `e == 0`.
    /// - If `land_offsets` is non-null, it needs `n + 1` u32s and `land_edges` needs
    ///   `l` u32s unless `l == 0`. A null `land_offsets` disables both land inputs.
    /// - Each non-null `coastal`, `harbour_basin`, `prov_lat` or `prov_lon` needs
    ///   `n` elements of its declared type.
    ///
    /// Each range must be aligned, initialized and contiguous within one live allocation.
    /// Keep it valid and read-only until return, including on other threads. Input ranges
    /// may overlap each other for shared reads but must not overlap an exclusive borrow.
    /// No input pointer is retained.
    #[allow(clippy::too_many_arguments)]
    pub unsafe fn from_raw(
        province_count: u32,
        csr_offsets: *const u32,
        csr_edges: *const u32,
        edge_km: *const f32,
        edge_count: u32,
        land_offsets: *const u32,
        land_edges: *const u32,
        land_edge_count: u32,
        water: *const u8,
        coastal: *const u8,
        harbour_basin: *const i32,
        prov_lat: *const f32,
        prov_lon: *const f32,
    ) -> Option<Self> {
        let n = province_count as usize;
        let e = edge_count as usize;
        let le = land_edge_count as usize;
        if !(1..=MAX_VERTICES).contains(&n) || e > MAX_EDGES || le > MAX_EDGES {
            return None;
        }
        if csr_offsets.is_null() || water.is_null() || (e > 0 && (csr_edges.is_null() || edge_km.is_null())) {
            return None;
        }
        if (!land_offsets.is_null()) != (le == 0 || !land_edges.is_null()) {
            // If land_offsets is provided and le > 0, land_edges must be non-null
        }
        if !land_offsets.is_null() && le > 0 && land_edges.is_null() {
            return None;
        }

        let offsets_slice = std::slice::from_raw_parts(csr_offsets, n + 1);
        if offsets_slice[0] != 0 || offsets_slice[n] as usize != e {
            return None;
        }
        for i in 0..n {
            if offsets_slice[i] > offsets_slice[i + 1] {
                return None;
            }
        }
        let edges_vec = if e > 0 {
            let s = std::slice::from_raw_parts(csr_edges, e);
            for &v in s {
                if (v as usize) >= n {
                    return None;
                }
            }
            s.to_vec()
        } else {
            Vec::new()
        };
        let km_vec = if e > 0 {
            let s = std::slice::from_raw_parts(edge_km, e);
            for &d in s {
                if !d.is_finite() || d < 0.0 {
                    return None;
                }
            }
            s.to_vec()
        } else {
            Vec::new()
        };

        let land_offsets_vec = if !land_offsets.is_null() {
            let lo = std::slice::from_raw_parts(land_offsets, n + 1);
            if lo[0] != 0 || lo[n] as usize != le {
                return None;
            }
            for i in 0..n {
                if lo[i] > lo[i + 1] {
                    return None;
                }
            }
            lo.to_vec()
        } else {
            vec![0u32; n + 1]
        };

        let land_edges_vec = if !land_offsets.is_null() && le > 0 {
            let s = std::slice::from_raw_parts(land_edges, le);
            for &v in s {
                if (v as usize) >= n {
                    return None;
                }
            }
            s.to_vec()
        } else {
            Vec::new()
        };

        let water_slice = std::slice::from_raw_parts(water, n);
        for &w in water_slice {
            if w > 1 {
                return None;
            }
        }

        let mut coastal_provinces = Vec::new();
        if !coastal.is_null() {
            let cs = std::slice::from_raw_parts(coastal, n);
            for (p, &flag) in cs.iter().enumerate() {
                if p > 0 && flag != 0 {
                    coastal_provinces.push(p as u32);
                }
            }
        }

        let basin_vec = if !harbour_basin.is_null() {
            std::slice::from_raw_parts(harbour_basin, n).to_vec()
        } else {
            vec![-1i32; n]
        };

        let lat_vec = if !prov_lat.is_null() {
            std::slice::from_raw_parts(prov_lat, n).to_vec()
        } else {
            vec![0.0f32; n]
        };

        let lon_vec = if !prov_lon.is_null() {
            std::slice::from_raw_parts(prov_lon, n).to_vec()
        } else {
            vec![0.0f32; n]
        };

        Some(Self {
            province_count: n,
            csr_offsets: offsets_slice.to_vec(),
            csr_edges: edges_vec,
            breakout_order: std::sync::OnceLock::new(),
            edge_km: km_vec,
            land_offsets: land_offsets_vec,
            land_edges: land_edges_vec,
            water: water_slice.to_vec(),
            coastal_provinces,
            harbour_basin: basin_vec,
            prov_lat: lat_vec,
            prov_lon: lon_vec,
        })
    }
}

impl DofGraphScratch {
    pub fn new(province_count: usize) -> Option<Self> {
        if !(1..=MAX_VERTICES).contains(&province_count) {
            return None;
        }
        Some(Self {
            province_count,
            generation: 0,
            seen_gen: vec![0; province_count],
            best_dist: vec![0.0; province_count],
            heap: BinaryHeap::with_capacity(4096),
            touched: Vec::with_capacity(4096),
            log_gen: 0,
            reach_gen: vec![0; province_count],
            stamp_gen: vec![0; province_count],
            hop_dist: vec![0; province_count],
            source_state: vec![0; province_count],
            bfs_queue: Vec::with_capacity(4096),
            state_stamp: vec![0; MAX_U16_STATES],
            hub_prov: vec![0; MAX_U16_STATES],
            hub_flags: vec![0; MAX_U16_STATES],
            land_stamp: vec![0; MAX_U16_STATES],
            land_counts: vec![0; MAX_U16_STATES],
            held_stamp: vec![0; MAX_U16_STATES],
            held_counts: vec![0; MAX_U16_STATES],
            open_basins_stamp: Vec::with_capacity(64),
            open_basins_gen: 0,
            hub_states: Vec::with_capacity(128),
            pair_scratch: Vec::with_capacity(4096),
            region_cache_count: 0,
            region_cache_hash: 0,
            region_prov_offsets: Vec::new(),
            region_prov_ids: Vec::new(),
            region_offsets: Vec::new(),
            region_edges: Vec::new(),
            region_edge_water: Vec::new(),
            region_edge_min_km: Vec::new(),
            region_stamp: Vec::new(),
            region_allowed: Vec::new(),
            region_allow_gen: 0,
            region_parent: Vec::new(),
            region_best: Vec::new(),
            region_heap: BinaryHeap::with_capacity(512),
            prov_parent: vec![-1; province_count],
        })
    }

    #[inline]
    fn bump_gen(&mut self) -> u32 {
        self.generation = self.generation.wrapping_add(1);
        if self.generation == 0 {
            self.seen_gen.fill(0);
            self.generation = 1;
        }
        self.generation
    }

    #[inline]
    fn bump_log_gen(&mut self) -> u32 {
        self.log_gen = self.log_gen.wrapping_add(1);
        if self.log_gen == 0 {
            self.reach_gen.fill(0);
            self.stamp_gen.fill(0);
            self.state_stamp.fill(0);
            self.land_stamp.fill(0);
            self.held_stamp.fill(0);
            self.log_gen = 1;
        }
        self.log_gen
    }
}

/// Bit-identical persistent arena Dijkstra matching `LongRangeMovement.DistanceField`.
pub fn distance_field(
    graph: &DofProvinceGraph,
    scratch: &mut DofGraphScratch,
    sources: &[i32],
    bound_km: f32,
    out_provinces: &mut [i32],
    out_distances: &mut [f32],
) -> Result<usize, i32> {
    let n = graph.province_count;
    if scratch.province_count < n {
        return Err(-2);
    }
    if out_provinces.len() != out_distances.len() {
        return Err(-2);
    }

    let gen_id = scratch.bump_gen();
    scratch.heap.clear();
    scratch.touched.clear();

    for &src in sources {
        if src < 0 || (src as usize) >= n {
            return Err(-2);
        }
        let u = src as usize;
        scratch.seen_gen[u] = gen_id;
        scratch.best_dist[u] = 0.0;
        scratch.heap.push(HeapEntry {
            dist: 0.0,
            prov: src as u32,
        });
    }

    while let Some(entry) = scratch.heap.pop() {
        let u = entry.prov as usize;
        // C#: if (key.Item1 > distance[province]) continue;
        if entry.dist > scratch.best_dist[u] {
            continue;
        }
        scratch.touched.push(entry.prov as i32);

        let begin = graph.csr_offsets[u] as usize;
        let end = graph.csr_offsets[u + 1] as usize;
        for ei in begin..end {
            let v = graph.csr_edges[ei] as usize;
            let km = entry.dist + graph.edge_km[ei];
            if km > bound_km {
                continue;
            }
            if scratch.seen_gen[v] == gen_id && scratch.best_dist[v] <= km {
                continue;
            }
            scratch.seen_gen[v] = gen_id;
            scratch.best_dist[v] = km;
            scratch.heap.push(HeapEntry {
                dist: km,
                prov: v as u32,
            });
        }
    }

    scratch.touched.sort_unstable();
    let count = scratch.touched.len();
    if count > out_provinces.len() {
        return Err(-3);
    }

    for (i, &p) in scratch.touched.iter().enumerate() {
        out_provinces[i] = p;
        out_distances[i] = scratch.best_dist[p as usize];
    }
    Ok(count)
}

#[inline]
fn bit_contains(words: &[u64], id: u16) -> bool {
    let w = (id as usize) >> 6;
    if w >= words.len() {
        return false;
    }
    ((words[w] >> (id & 63)) & 1) != 0
}

/// Generation-stamped land + coastal BFS matching `LogisticsCore.TraceNetwork` / `HubByState` / `TraceDepots`.
#[allow(clippy::too_many_arguments)]
pub fn solve_supply(
    graph: &DofProvinceGraph,
    scratch: &mut DofGraphScratch,
    controllers: &[u16],
    province_to_nation: &[u16],
    passable_bits: &[u64],
    own_map_index: u16,
    province_to_state: &[u16],
    roots: &[i32],
    territory: &[i32],
    barracks_state_bits: &[u64],
    land_state_ids: &[u16],
    land_state_counts: &[i32],
    held_state_ids: &[u16],
    held_state_counts: &[i32],
    insurgent: bool,
    forward_depot_held_share: f32,
    army_provinces: &[i32],
    out_army_flags: &mut [u8],
    out_army_distance: &mut [i32],
    out_army_source_state: &mut [i32],
) -> Result<(), i32> {
    let n = graph.province_count;
    if scratch.province_count < n
        || controllers.len() < n
        || province_to_nation.len() < n
        || province_to_state.len() < n
    {
        return Err(-2);
    }
    if land_state_ids.len() != land_state_counts.len()
        || held_state_ids.len() != held_state_counts.len()
    {
        return Err(-2);
    }
    if out_army_flags.len() < army_provinces.len()
        || out_army_distance.len() < army_provinces.len()
        || out_army_source_state.len() < army_provinces.len()
    {
        return Err(-3);
    }

    let gen_id = scratch.bump_log_gen();
    let passable = |ctrl: u16| -> bool { ctrl == own_map_index || bit_contains(passable_bits, ctrl) };

    // Populate O(1) land & held state count tables for ForwardDepot check.
    for i in 0..land_state_ids.len() {
        let s = land_state_ids[i] as usize;
        scratch.land_stamp[s] = gen_id;
        scratch.land_counts[s] = land_state_counts[i];
    }
    for i in 0..held_state_ids.len() {
        let s = held_state_ids[i] as usize;
        scratch.held_stamp[s] = gen_id;
        scratch.held_counts[s] = held_state_counts[i];
    }

    // 1. TraceNetwork: BFS from roots
    scratch.bfs_queue.clear();
    for &root in roots {
        if root <= 0 || (root as usize) >= n {
            continue;
        }
        let u = root as usize;
        if scratch.reach_gen[u] == gen_id {
            continue;
        }
        scratch.reach_gen[u] = gen_id;
        scratch.bfs_queue.push(u as u32);
    }

    let mut head = 0usize;
    while head < scratch.bfs_queue.len() {
        let u = scratch.bfs_queue[head] as usize;
        head += 1;
        let begin = graph.csr_offsets[u] as usize;
        let end = graph.csr_offsets[u + 1] as usize;
        for &edge in &graph.csr_edges[begin..end] {
            let v = edge as usize;
            if scratch.reach_gen[v] == gen_id || !passable(controllers[v]) {
                continue;
            }
            scratch.reach_gen[v] = gen_id;
            scratch.bfs_queue.push(v as u32);
        }
    }

    // Coastal sea-basin propagation matching SeaLanes.CoastalProvinceArray order.
    if !graph.coastal_provinces.is_empty() {
        scratch.open_basins_gen = scratch.open_basins_gen.wrapping_add(1);
        if scratch.open_basins_gen == 0 {
            scratch.open_basins_stamp.fill(0);
            scratch.open_basins_gen = 1;
        }
        let basin_gen = scratch.open_basins_gen;
        let mut any_basin = false;
        for &c in &graph.coastal_provinces {
            let ci = c as usize;
            if scratch.reach_gen[ci] == gen_id && controllers[ci] == own_map_index {
                let basin = graph.harbour_basin[ci];
                if basin >= 0 {
                    let bi = basin as usize;
                    if bi >= scratch.open_basins_stamp.len() {
                        scratch.open_basins_stamp.resize(bi + 16, 0);
                    }
                    scratch.open_basins_stamp[bi] = basin_gen;
                    any_basin = true;
                }
            }
        }
        if any_basin {
            scratch.bfs_queue.clear();
            for &c in &graph.coastal_provinces {
                let ci = c as usize;
                if scratch.reach_gen[ci] != gen_id && controllers[ci] == own_map_index {
                    let basin = graph.harbour_basin[ci];
                    if basin >= 0
                        && (basin as usize) < scratch.open_basins_stamp.len()
                        && scratch.open_basins_stamp[basin as usize] == basin_gen
                    {
                        scratch.reach_gen[ci] = gen_id;
                        scratch.bfs_queue.push(c);
                    }
                }
            }
            let mut h2 = 0usize;
            while h2 < scratch.bfs_queue.len() {
                let u = scratch.bfs_queue[h2] as usize;
                h2 += 1;
                let begin = graph.csr_offsets[u] as usize;
                let end = graph.csr_offsets[u + 1] as usize;
                for &edge in &graph.csr_edges[begin..end] {
                    let v = edge as usize;
                    if scratch.reach_gen[v] == gen_id || !passable(controllers[v]) {
                        continue;
                    }
                    scratch.reach_gen[v] = gen_id;
                    scratch.bfs_queue.push(v as u32);
                }
            }
        }
    }

    // 2. Build HubByState in territory order (preserving exact priority rules!)
    scratch.hub_states.clear();
    for &prov in territory {
        if prov <= 0 || (prov as usize) >= n {
            continue;
        }
        let p = prov as usize;
        if graph.water[p] != 0 {
            continue;
        }
        let is_connected = scratch.reach_gen[p] == gen_id;
        let state = province_to_state[p];
        let s_idx = state as usize;

        if !insurgent && province_to_nation[p] != own_map_index {
            if !is_connected || forward_depot_held_share > 1.0 {
                continue;
            }
            if scratch.state_stamp[s_idx] == gen_id {
                continue;
            }
            let land = if scratch.land_stamp[s_idx] == gen_id {
                scratch.land_counts[s_idx]
            } else {
                0
            };
            if land <= 0 {
                continue;
            }
            let held = if scratch.held_stamp[s_idx] == gen_id {
                scratch.held_counts[s_idx]
            } else {
                0
            };
            if (held as f32) < (land as f32) * forward_depot_held_share {
                continue;
            }
            scratch.state_stamp[s_idx] = gen_id;
            scratch.hub_prov[s_idx] = prov;
            scratch.hub_flags[s_idx] = 2; // forward
            scratch.hub_states.push(state);
            continue;
        }

        if is_connected {
            if scratch.state_stamp[s_idx] != gen_id {
                scratch.state_stamp[s_idx] = gen_id;
                scratch.hub_states.push(state);
                scratch.hub_prov[s_idx] = prov;
                scratch.hub_flags[s_idx] = 0;
            } else if (scratch.hub_flags[s_idx] & 3) != 0 {
                scratch.hub_prov[s_idx] = prov;
                scratch.hub_flags[s_idx] = 0;
            }
            continue;
        }

        if scratch.state_stamp[s_idx] == gen_id {
            continue;
        }
        if !bit_contains(barracks_state_bits, state) {
            continue;
        }
        scratch.state_stamp[s_idx] = gen_id;
        scratch.hub_prov[s_idx] = prov;
        scratch.hub_flags[s_idx] = 1; // isolated
        scratch.hub_states.push(state);
    }

    // 3. TraceDepots multi-source BFS
    scratch.bfs_queue.clear();
    for &st in &scratch.hub_states {
        let p = scratch.hub_prov[st as usize] as usize;
        scratch.stamp_gen[p] = gen_id;
        scratch.hop_dist[p] = 0;
        scratch.source_state[p] = st;
        scratch.bfs_queue.push(p as u32);
    }
    let run_depot_bfs = |q: &mut Vec<u32>,
                         stamp: &mut [u32],
                         hop_dist: &mut [i32],
                         source_state: &mut [u16]| {
        let mut h = 0usize;
        while h < q.len() {
            let u = q[h] as usize;
            h += 1;
            let begin = graph.csr_offsets[u] as usize;
            let end = graph.csr_offsets[u + 1] as usize;
            let base_d = hop_dist[u];
            let src = source_state[u];
            for ei in begin..end {
                let v = graph.csr_edges[ei] as usize;
                if stamp[v] == gen_id || !passable(controllers[v]) {
                    continue;
                }
                stamp[v] = gen_id;
                hop_dist[v] = base_d + if graph.water[v] != 0 { 0 } else { 1 };
                source_state[v] = src;
                q.push(v as u32);
            }
        }
    };
    run_depot_bfs(
        &mut scratch.bfs_queue,
        &mut scratch.stamp_gen,
        &mut scratch.hop_dist,
        &mut scratch.source_state,
    );

    // 4. Coastal spit home-fragment distribution points
    for &prov in territory {
        if prov <= 0 || (prov as usize) >= n {
            continue;
        }
        let p = prov as usize;
        if scratch.stamp_gen[p] == gen_id
            || scratch.reach_gen[p] != gen_id
            || graph.water[p] != 0
            || province_to_nation[p] != own_map_index
        {
            continue;
        }
        let st = province_to_state[p];
        let s_idx = st as usize;
        if scratch.state_stamp[s_idx] != gen_id || (scratch.hub_flags[s_idx] & 1) != 0 {
            continue;
        }
        scratch.stamp_gen[p] = gen_id;
        scratch.hop_dist[p] = 0;
        scratch.source_state[p] = st;
        scratch.bfs_queue.clear();
        scratch.bfs_queue.push(p as u32);
        run_depot_bfs(
            &mut scratch.bfs_queue,
            &mut scratch.stamp_gen,
            &mut scratch.hop_dist,
            &mut scratch.source_state,
        );
    }

    // 5. Write compact per-army supply outputs
    for (idx, &ap) in army_provinces.iter().enumerate() {
        if ap <= 0 || (ap as usize) >= n {
            out_army_flags[idx] = 0;
            out_army_distance[idx] = -1;
            out_army_source_state[idx] = 0;
            continue;
        }
        let p = ap as usize;
        let mut flags = 0u8;
        if scratch.reach_gen[p] == gen_id {
            flags |= 1;
        }
        if scratch.stamp_gen[p] == gen_id {
            flags |= 2;
            let src = scratch.source_state[p];
            if scratch.state_stamp[src as usize] == gen_id {
                let hf = scratch.hub_flags[src as usize];
                if (hf & 1) != 0 {
                    flags |= 4;
                }
                if (hf & 2) != 0 {
                    flags |= 8;
                }
            }
            out_army_distance[idx] = scratch.hop_dist[p];
            out_army_source_state[idx] = src as i32;
        } else {
            out_army_distance[idx] = -1;
            out_army_source_state[idx] = 0;
        }
        out_army_flags[idx] = flags;
    }

    Ok(())
}

/// Bit-exact connected ownership components matching `OwnershipComponentGraph.FillManaged`.
pub fn owner_components(
    graph: &DofProvinceGraph,
    scratch: &mut DofGraphScratch,
    owners: &[u16],
    out_labels: &mut [i32],
    out_members: &mut [i32],
    out_component_offsets: &mut [i32],
) -> Result<(i32, i32), i32> {
    let n = graph.province_count;
    if scratch.province_count < n || owners.len() != n {
        return Err(-2);
    }
    if out_labels.len() < n || out_members.len() < n || out_component_offsets.len() < n + 1 {
        return Err(-3);
    }

    out_labels[..n].fill(0);
    out_component_offsets[0] = 0;

    let mut components: i32 = 0;
    let mut tail: usize = 0;

    for start in 1..n {
        if out_labels[start] != 0 || owners[start] == 0 || graph.water[start] != 0 {
            continue;
        }
        let owner = owners[start];
        let mut head = tail;
        components += 1;
        out_labels[start] = components;
        out_members[tail] = start as i32;
        tail += 1;

        while head < tail {
            let vertex = out_members[head] as usize;
            head += 1;
            let begin = graph.csr_offsets[vertex] as usize;
            let end = graph.csr_offsets[vertex + 1] as usize;
            for ei in begin..end {
                let next = graph.csr_edges[ei] as usize;
                if next == 0
                    || next >= n
                    || out_labels[next] != 0
                    || owners[next] != owner
                    || graph.water[next] != 0
                {
                    continue;
                }
                out_labels[next] = components;
                out_members[tail] = next as i32;
                tail += 1;
            }
        }
        out_component_offsets[components as usize] = tail as i32;
    }

    Ok((components, tail as i32))
}

/// Fast CSR border adjacency scan matching `CampaignDiplomacy.Borders`.
/// Emits sorted unique `(owner << 16) | other` packed u32 pairs where `owner != 0 && other != 0 && owner != other`.
pub fn border_pairs(
    graph: &DofProvinceGraph,
    scratch: &mut DofGraphScratch,
    controllers: &[u16],
    out_pairs: &mut [u32],
) -> Result<usize, i32> {
    let n = graph.province_count;
    if controllers.len() < n {
        return Err(-2);
    }

    scratch.pair_scratch.clear();
    let offsets = &graph.csr_offsets;
    let edges = &graph.csr_edges;

    let mut last_packed = 0u32;
    for province in 1..n {
        let owner = unsafe { *controllers.get_unchecked(province) };
        if owner == 0 {
            continue;
        }
        let begin = unsafe { *offsets.get_unchecked(province) as usize };
        let end = unsafe { *offsets.get_unchecked(province + 1) as usize };
        let owner_hi = (owner as u32) << 16;
        for ei in begin..end {
            let nb = unsafe { *edges.get_unchecked(ei) as usize };
            let other = unsafe { *controllers.get_unchecked(nb) };
            if other == 0 || other == owner {
                continue;
            }
            let packed = owner_hi | (other as u32);
            if packed != last_packed {
                scratch.pair_scratch.push(packed);
                last_packed = packed;
            }
        }
    }

    scratch.pair_scratch.sort_unstable();
    scratch.pair_scratch.dedup();
    let count = scratch.pair_scratch.len();
    if count > out_pairs.len() {
        return Err(-3);
    }
    out_pairs[..count].copy_from_slice(&scratch.pair_scratch);
    Ok(count)
}

/// Fast occupation census matching `Warfare.MeasureOccupation`.
/// Scans `1..=province_count`, returning sorted `(orig, home_count)` and sorted `((orig << 16) | ctrl, occ_count)`.
#[allow(clippy::too_many_arguments)]
pub fn occupation_census(
    scratch: &mut DofGraphScratch,
    province_to_nation: &[u16],
    controllers: &[u16],
    province_count: usize,
    out_home_keys: &mut [u16],
    out_home_counts: &mut [i32],
    out_occ_pairs: &mut [u32],
    out_occ_counts: &mut [i32],
) -> Result<(usize, usize), i32> {
    if province_count + 1 > province_to_nation.len() || province_count + 1 > controllers.len() {
        return Err(-2);
    }
    if out_home_keys.len() != out_home_counts.len() || out_occ_pairs.len() != out_occ_counts.len() {
        return Err(-2);
    }

    let gen_id = scratch.bump_log_gen();
    scratch.pair_scratch.clear();
    scratch.bfs_queue.clear();

    for p in 1..=province_count {
        let orig = unsafe { *province_to_nation.get_unchecked(p) };
        if orig == 0 {
            continue;
        }
        let oi = orig as usize;
        if scratch.land_stamp[oi] != gen_id {
            scratch.land_stamp[oi] = gen_id;
            scratch.land_counts[oi] = 1;
            scratch.bfs_queue.push(orig as u32);
        } else {
            scratch.land_counts[oi] += 1;
        }
        let ctrl = unsafe { *controllers.get_unchecked(p) };
        if ctrl != 0 && ctrl != orig {
            scratch.pair_scratch.push(((orig as u32) << 16) | (ctrl as u32));
        }
    }

    scratch.bfs_queue.sort_unstable();
    let home_len = scratch.bfs_queue.len();
    if home_len > out_home_keys.len() {
        return Err(-3);
    }
    for (i, &k) in scratch.bfs_queue.iter().enumerate() {
        out_home_keys[i] = k as u16;
        out_home_counts[i] = scratch.land_counts[k as usize];
    }

    scratch.pair_scratch.sort_unstable();
    let mut occ_len = 0usize;
    let mut i = 0usize;
    let plen = scratch.pair_scratch.len();
    while i < plen {
        let key = scratch.pair_scratch[i];
        let mut cnt = 1i32;
        i += 1;
        while i < plen && scratch.pair_scratch[i] == key {
            cnt += 1;
            i += 1;
        }
        if occ_len >= out_occ_pairs.len() {
            return Err(-3);
        }
        out_occ_pairs[occ_len] = key;
        out_occ_counts[occ_len] = cnt;
        occ_len += 1;
    }

    Ok((home_len, occ_len))
}

/// Bit-exact CSR BFS vision flood matching `CampaignIntel.FloodVision`.
/// Applies `(seeds[i], seed_depths[i])` into `reach` and floods outwards along `csr_edges`.
pub fn flood_vision(
    graph: &DofProvinceGraph,
    scratch: &mut DofGraphScratch,
    reach: &mut [u8],
    seeds: &[i32],
    seed_depths: &[u8],
) -> Result<(), i32> {
    let n = graph.province_count;
    if reach.len() < n || seeds.len() != seed_depths.len() {
        return Err(-2);
    }
    scratch.bfs_queue.clear();
    for i in 0..seeds.len() {
        let p = seeds[i];
        if p <= 0 || (p as usize) >= n {
            continue;
        }
        let pu = p as usize;
        let level = seed_depths[i].saturating_add(1);
        if reach[pu] < level {
            reach[pu] = level;
            scratch.bfs_queue.push(pu as u32);
        }
    }

    let offsets = &graph.csr_offsets;
    let edges = &graph.csr_edges;
    let mut head = 0usize;
    while head < scratch.bfs_queue.len() {
        let u = scratch.bfs_queue[head] as usize;
        head += 1;
        let cur = reach[u];
        if cur < 2 {
            continue;
        }
        let next_level = cur - 1;
        let begin = unsafe { *offsets.get_unchecked(u) as usize };
        let end = unsafe { *offsets.get_unchecked(u + 1) as usize };
        for ei in begin..end {
            let v = unsafe { *edges.get_unchecked(ei) as usize };
            if v > 0 && v < n && reach[v] < next_level {
                reach[v] = next_level;
                scratch.bfs_queue.push(v as u32);
            }
        }
    }

    Ok(())
}

/// Clears `reach`, marks `owned_provinces` at `border_depth + 1`, enqueues border tiles only,
/// and floods outwards in flat CSR matching `CampaignIntel.Vision` territory cache build.
pub fn seed_territory_vision(
    graph: &DofProvinceGraph,
    scratch: &mut DofGraphScratch,
    owned_provinces: &[i32],
    border_depth: u8,
    reach: &mut [u8],
) -> Result<(), i32> {
    let n = graph.province_count;
    if reach.len() < n {
        return Err(-2);
    }
    reach[..n].fill(0);
    let own_level = border_depth.saturating_add(1);
    for &p in owned_provinces {
        if p > 0 && (p as usize) < n {
            reach[p as usize] = own_level;
        }
    }
    if border_depth == 0 {
        return Ok(());
    }

    scratch.bfs_queue.clear();
    let offsets = &graph.csr_offsets;
    let edges = &graph.csr_edges;
    for &p in owned_provinces {
        if p <= 0 || (p as usize) >= n {
            continue;
        }
        let u = p as usize;
        let begin = unsafe { *offsets.get_unchecked(u) as usize };
        let end = unsafe { *offsets.get_unchecked(u + 1) as usize };
        for ei in begin..end {
            let v = unsafe { *edges.get_unchecked(ei) as usize };
            if v > 0 && v < n && reach[v] < own_level {
                scratch.bfs_queue.push(u as u32);
                break;
            }
        }
    }

    let mut head = 0usize;
    while head < scratch.bfs_queue.len() {
        let u = scratch.bfs_queue[head] as usize;
        head += 1;
        let cur = reach[u];
        if cur < 2 {
            continue;
        }
        let next_level = cur - 1;
        let begin = unsafe { *offsets.get_unchecked(u) as usize };
        let end = unsafe { *offsets.get_unchecked(u + 1) as usize };
        for ei in begin..end {
            let v = unsafe { *edges.get_unchecked(ei) as usize };
            if v > 0 && v < n && reach[v] < next_level {
                reach[v] = next_level;
                scratch.bfs_queue.push(v as u32);
            }
        }
    }

    Ok(())
}

#[inline]
fn is_prov_passable(
    graph: &DofProvinceGraph,
    controllers: &[u16],
    passable_bits: &[u64],
    own_map_index: u16,
    allow_water: bool,
    p: usize,
) -> bool {
    if p >= graph.province_count {
        return false;
    }
    if graph.water[p] != 0 {
        return allow_water;
    }
    let ctrl = controllers[p];
    if ctrl == 0 {
        return false;
    }
    if own_map_index != 0 && ctrl == own_map_index {
        return true;
    }
    let c = ctrl as usize;
    let word = c >> 6;
    word < passable_bits.len() && (passable_bits[word] & (1u64 << (c & 63))) != 0
}

fn ensure_region_csr_cache(
    graph: &DofProvinceGraph,
    scratch: &mut DofGraphScratch,
    province_to_state: &[u16],
    region_count: usize,
) -> Result<(), i32> {
    let n = graph.province_count;
    if region_count == 0 || province_to_state.len() < n {
        return Err(-2);
    }
    let province_regions = &province_to_state[..n];
    let mut h = 0xcbf29ce484222325u64;
    h ^= (n as u64).wrapping_mul(0x9E3779B97F4A7C15u64);
    h = h.wrapping_mul(0x100000001b3);
    h ^= region_count as u64;
    h = h.wrapping_mul(0x100000001b3);
    for &region in province_regions {
        let r = region as usize;
        if r >= region_count {
            return Err(-2);
        }
        h ^= r as u64;
        h = h.wrapping_mul(0x100000001b3);
    }

    if scratch.region_cache_count == region_count
        && scratch.region_cache_hash == h
        && scratch.region_offsets.len() == region_count + 1
    {
        return Ok(());
    }

    scratch.region_prov_offsets.clear();
    scratch.region_prov_offsets.resize(region_count + 1, 0);
    for &region in province_regions {
        let r = region as usize;
        scratch.region_prov_offsets[r + 1] += 1;
    }
    for r in 0..region_count {
        scratch.region_prov_offsets[r + 1] += scratch.region_prov_offsets[r];
    }
    let mut cursor = scratch.region_prov_offsets.clone();
    scratch.region_prov_ids.clear();
    scratch.region_prov_ids.resize(n, 0);
    for (p, &region) in province_regions.iter().enumerate() {
        let r = region as usize;
        let slot = cursor[r] as usize;
        scratch.region_prov_ids[slot] = p as u32;
        cursor[r] += 1;
    }

    scratch.region_offsets.clear();
    scratch.region_offsets.resize(region_count + 1, 0);
    scratch.region_edges.clear();
    scratch.region_edge_water.clear();
    scratch.region_edge_min_km.clear();
    scratch.region_stamp.clear();
    scratch.region_stamp.resize(region_count, 0);
    scratch.region_allowed.clear();
    scratch.region_allowed.resize(region_count, 0);
    scratch.region_allow_gen = 0;
    scratch.region_parent.clear();
    scratch.region_parent.resize(region_count, -1);
    scratch.region_best.clear();
    scratch.region_best.resize(region_count, 0.0);

    // Per-region dedup stamp -> position inside region_edges.
    let mut edge_pos: Vec<u32> = vec![0; region_count];
    let mut stamp = 0u32;
    for ur in 0..region_count {
        stamp += 1;
        scratch.region_offsets[ur] = scratch.region_edges.len() as u32;
        let p_begin = scratch.region_prov_offsets[ur] as usize;
        let p_end = scratch.region_prov_offsets[ur + 1] as usize;
        for pi in p_begin..p_end {
            let u = scratch.region_prov_ids[pi] as usize;
            let u_water = graph.water[u] != 0;
            let e_begin = graph.csr_offsets[u] as usize;
            let e_end = graph.csr_offsets[u + 1] as usize;
            for ei in e_begin..e_end {
                let v = graph.csr_edges[ei] as usize;
                let vr = province_to_state[v] as usize;
                if vr == ur {
                    continue;
                }
                let is_water_step = if u_water || graph.water[v] != 0 { 1u8 } else { 0u8 };
                let km = graph.edge_km[ei];
                if scratch.region_stamp[vr] != stamp {
                    scratch.region_stamp[vr] = stamp;
                    let idx = scratch.region_edges.len() as u32;
                    edge_pos[vr] = idx;
                    scratch.region_edges.push(vr as u32);
                    scratch.region_edge_water.push(is_water_step);
                    scratch.region_edge_min_km.push(km);
                } else {
                    let idx = edge_pos[vr] as usize;
                    if is_water_step == 0 {
                        scratch.region_edge_water[idx] = 0;
                    }
                    if km < scratch.region_edge_min_km[idx] {
                        scratch.region_edge_min_km[idx] = km;
                    }
                }
            }
        }
    }
    scratch.region_offsets[region_count] = scratch.region_edges.len() as u32;
    scratch.region_cache_count = region_count;
    scratch.region_cache_hash = h;
    Ok(())
}

#[inline]
fn region_has_passable(
    graph: &DofProvinceGraph,
    scratch: &DofGraphScratch,
    controllers: &[u16],
    passable_bits: &[u64],
    own_map_index: u16,
    allow_water: bool,
    region: usize,
) -> bool {
    let b = scratch.region_prov_offsets[region] as usize;
    let e = scratch.region_prov_offsets[region + 1] as usize;
    for &province in &scratch.region_prov_ids[b..e] {
        let p = province as usize;
        if is_prov_passable(graph, controllers, passable_bits, own_map_index, allow_water, p) {
            return true;
        }
    }
    false
}

#[allow(clippy::too_many_arguments)]
fn run_province_dijkstra_corridor(
    graph: &DofProvinceGraph,
    scratch: &mut DofGraphScratch,
    province_to_state: &[u16],
    controllers: &[u16],
    passable_bits: &[u64],
    own_map_index: u16,
    start_prov: usize,
    goal_prov: usize,
    allow_water: bool,
    weighted_km: bool,
    use_corridor: bool,
    allow_gen: u32,
) -> Option<f32> {
    let gen_id = scratch.bump_gen();
    scratch.heap.clear();
    scratch.seen_gen[start_prov] = gen_id;
    scratch.best_dist[start_prov] = 0.0;
    scratch.prov_parent[start_prov] = -1;
    scratch.heap.push(HeapEntry {
        dist: 0.0,
        prov: start_prov as u32,
    });

    while let Some(entry) = scratch.heap.pop() {
        let u = entry.prov as usize;
        if entry.dist > scratch.best_dist[u] {
            continue;
        }
        if u == goal_prov {
            return Some(entry.dist);
        }

        let begin = graph.csr_offsets[u] as usize;
        let end = graph.csr_offsets[u + 1] as usize;
        for ei in begin..end {
            let v = graph.csr_edges[ei] as usize;
            if use_corridor {
                let vr = province_to_state[v] as usize;
                if scratch.region_allowed[vr] != allow_gen {
                    continue;
                }
            }
            if !is_prov_passable(graph, controllers, passable_bits, own_map_index, allow_water, v) {
                continue;
            }
            let step = if weighted_km { graph.edge_km[ei] } else { 1.0f32 };
            let next_dist = entry.dist + step;
            let seen = scratch.seen_gen[v] == gen_id;
            if !seen || next_dist < scratch.best_dist[v] {
                scratch.seen_gen[v] = gen_id;
                scratch.best_dist[v] = next_dist;
                scratch.prov_parent[v] = u as i32;
                scratch.heap.push(HeapEntry {
                    dist: next_dist,
                    prov: v as u32,
                });
            }
        }
    }

    None
}

/// Two-level hierarchical shortest path:
/// Level 1 finds a coarse region corridor over cached region CSR (`province_to_state`);
/// Level 2 refines the exact province path inside the corridor, falling back to full
/// province Dijkstra if a disconnected sub-component inside a region blocks the corridor.
#[allow(clippy::too_many_arguments)]
pub fn hierarchical_path(
    graph: &DofProvinceGraph,
    scratch: &mut DofGraphScratch,
    province_to_state: &[u16],
    region_count: usize,
    controllers: &[u16],
    passable_bits: &[u64],
    own_map_index: u16,
    start_prov: i32,
    goal_prov: i32,
    allow_water: bool,
    weighted_km: bool,
    out_path: &mut [i32],
    out_cost: &mut f32,
) -> Result<usize, i32> {
    let n = graph.province_count;
    if scratch.province_count < n
        || province_to_state.len() < n
        || controllers.len() < n
        || region_count == 0
    {
        return Err(-2);
    }
    if start_prov < 0 || goal_prov < 0 || (start_prov as usize) >= n || (goal_prov as usize) >= n {
        return Err(-2);
    }
    let sp = start_prov as usize;
    let gp = goal_prov as usize;
    if !is_prov_passable(graph, controllers, passable_bits, own_map_index, allow_water, sp)
        || !is_prov_passable(graph, controllers, passable_bits, own_map_index, allow_water, gp)
    {
        *out_cost = 0.0;
        return Ok(0);
    }
    if sp == gp {
        if out_path.is_empty() {
            return Err(-3);
        }
        out_path[0] = start_prov;
        *out_cost = 0.0;
        return Ok(1);
    }

    ensure_region_csr_cache(graph, scratch, province_to_state, region_count)?;

    let start_reg = province_to_state[sp] as usize;
    let goal_reg = province_to_state[gp] as usize;

    scratch.region_allow_gen = scratch.region_allow_gen.wrapping_add(1);
    if scratch.region_allow_gen == 0 {
        scratch.region_allowed.fill(0);
        scratch.region_allow_gen = 1;
    }
    let allow_gen = scratch.region_allow_gen;

    // Level 1: Coarse region Dijkstra -> mark allowed corridor regions.
    let stamp_gen = scratch.bump_log_gen();
    let reg_stamp = stamp_gen;
    scratch.region_heap.clear();
    scratch.region_stamp[start_reg] = reg_stamp;
    scratch.region_best[start_reg] = 0.0;
    scratch.region_parent[start_reg] = -1;
    scratch.region_heap.push(HeapEntry {
        dist: 0.0,
        prov: start_reg as u32,
    });

    let mut found_coarse = false;
    while let Some(entry) = scratch.region_heap.pop() {
        let ur = entry.prov as usize;
        if entry.dist > scratch.region_best[ur] {
            continue;
        }
        if ur == goal_reg {
            found_coarse = true;
            break;
        }
        let begin = scratch.region_offsets[ur] as usize;
        let end = scratch.region_offsets[ur + 1] as usize;
        for ei in begin..end {
            if !allow_water && scratch.region_edge_water[ei] != 0 {
                continue;
            }
            let vr = scratch.region_edges[ei] as usize;
            if !region_has_passable(
                graph,
                scratch,
                controllers,
                passable_bits,
                own_map_index,
                allow_water,
                vr,
            ) {
                continue;
            }
            let step = if weighted_km {
                scratch.region_edge_min_km[ei]
            } else {
                1.0f32
            };
            let next_d = entry.dist + step;
            let seen = scratch.region_stamp[vr] == reg_stamp;
            if !seen || next_d < scratch.region_best[vr] {
                scratch.region_stamp[vr] = reg_stamp;
                scratch.region_best[vr] = next_d;
                scratch.region_parent[vr] = ur as i32;
                scratch.region_heap.push(HeapEntry {
                    dist: next_d,
                    prov: vr as u32,
                });
            }
        }
    }

    if !found_coarse {
        *out_cost = 0.0;
        return Ok(0);
    }

    // Mark coarse corridor path (and direct coarse chain) in region_allowed.
    let mut cur_r = goal_reg as i32;
    while cur_r >= 0 {
        scratch.region_allowed[cur_r as usize] = allow_gen;
        if cur_r as usize == start_reg {
            break;
        }
        cur_r = scratch.region_parent[cur_r as usize];
    }

    // Level 2: Narrow corridor province refinement, then safe unrestricted fallback if internal region split blocked corridor.
    let cost_opt = run_province_dijkstra_corridor(
        graph,
        scratch,
        province_to_state,
        controllers,
        passable_bits,
        own_map_index,
        sp,
        gp,
        allow_water,
        weighted_km,
        true,
        allow_gen,
    )
    .or_else(|| {
        run_province_dijkstra_corridor(
            graph,
            scratch,
            province_to_state,
            controllers,
            passable_bits,
            own_map_index,
            sp,
            gp,
            allow_water,
            weighted_km,
            false,
            allow_gen,
        )
    });

    let Some(final_cost) = cost_opt else {
        *out_cost = 0.0;
        return Ok(0);
    };

    scratch.bfs_queue.clear();
    let mut cur = gp as i32;
    while cur >= 0 {
        scratch.bfs_queue.push(cur as u32);
        if cur == start_prov {
            break;
        }
        cur = scratch.prov_parent[cur as usize];
    }
    let len = scratch.bfs_queue.len();
    if len > out_path.len() {
        return Err(-3);
    }
    for i in 0..len {
        out_path[i] = scratch.bfs_queue[len - 1 - i] as i32;
    }
    *out_cost = final_cost;
    Ok(len)
}

/// Friendly land bordering foreign land, in ascending province order.
/// Use the full outgoing CSR, including straits, like `BorderFronts.Candidates`.
pub fn front_candidates(
    graph: &DofProvinceGraph,
    controllers: &[u16],
    friendly_bits: &[u64],
    foreign_map_index: u16,
    out_candidates: &mut [i32],
) -> Result<usize, i32> {
    let n = graph.province_count;
    if controllers.len() < n {
        return Err(-2);
    }
    if n <= 1 {
        return Ok(0);
    }
    // Cover all u16 controller IDs with 8 KiB. Zero-fill missing words and
    // exclude unclaimed and foreign land once, before scanning the map.
    let mut allowed = [0u64; (u16::MAX as usize + 1) / 64];
    let words = allowed.len().min(friendly_bits.len());
    allowed[..words].copy_from_slice(&friendly_bits[..words]);
    allowed[0] &= !1;
    allowed[foreign_map_index as usize >> 6] &= !(1u64 << (foreign_map_index & 63));

    let foreign_land = |&neighbor: &u32| {
        let q = neighbor as usize;
        controllers[q] == foreign_map_index && graph.water[q] == 0
    };
    let mut count = 0;
    for (p, &owner) in controllers[..n].iter().enumerate().skip(1) {
        if allowed[owner as usize >> 6] & (1u64 << (owner & 63)) == 0 || graph.water[p] != 0 {
            continue;
        }
        let start = graph.csr_offsets[p] as usize;
        let end = graph.csr_offsets[p + 1] as usize;
        if graph.csr_edges[start..end].iter().any(foreign_land) {
            *out_candidates.get_mut(count).ok_or(-3)? = p as i32;
            count += 1;
        }
    }
    Ok(count)
}

/// Computes batched supply reach factors with strict non-FMA IEEE-754 parity.
/// `army_flags`: bit 0 = supplied/friendly tile, bit 1 = isolated pocket, bit 2 = forward hub boost.
#[allow(clippy::too_many_arguments)]
pub fn supply_reach_batch(
    army_flags: &[u8],
    army_hop_dist: &[i32],
    hub_capacity: &[f32],
    hub_demand: &[f32],
    max_hop: i32,
    hop_falloff: f32,
    cut_off_floor: f32,
    out_supply_reach: &mut [f32],
) -> Result<(), i32> {
    let n = army_flags.len();
    if army_hop_dist.len() < n
        || hub_capacity.len() < n
        || hub_demand.len() < n
        || out_supply_reach.len() < n
    {
        return Err(-2);
    }
    let max_hop_f = (if max_hop < 1 { 1 } else { max_hop }) as f32;
    let floor = if cut_off_floor < 0.0 { 0.0 } else { cut_off_floor };
    for i in 0..n {
        let flags = army_flags[i];
        let hop = army_hop_dist[i];
        if (flags & 0x02) != 0 || hop < 0 {
            out_supply_reach[i] = floor;
            continue;
        }
        let dist_clamped = if hop == 0 {
            0.0f32
        } else {
            let hf = hop as f32;
            if hf > max_hop_f { max_hop_f } else { hf }
        };
        let dist_term = 1.0f32 - (dist_clamped * hop_falloff);
        let dist_factor = if dist_term < floor { floor } else { dist_term };
        let dem = hub_demand[i];
        let cap_ratio = if dem <= 0.0001f32 {
            1.0f32
        } else {
            let r = hub_capacity[i] / dem;
            r.clamp(0.15f32, 1.0f32)
        };
        let mut reach = dist_factor * cap_ratio;
        if (flags & 0x04) != 0 {
            reach += 0.15f32;
        }
        if (flags & 0x01) == 0 {
            reach *= 0.75f32;
        }
        out_supply_reach[i] = if reach < floor {
            floor
        } else if reach > 1.0f32 {
            1.0f32
        } else {
            reach
        };
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn front_candidates_keep_live_directed_crossings_and_wide_controllers() {
        let mut owners = [0, 1, 63, 64, 511, 512, 65535, 0, 42, 99, 42, 1];
        // Edges are directed, absent from land CSR. Province 9 only faces water.
        let offsets = [0u32, 0, 1, 2, 4, 5, 6, 7, 8, 9, 10, 11, 12];
        let edges = [8u32, 8, 10, 8, 8, 8, 8, 8, 8, 10, 8, 8];
        let water = [0u8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1];
        // SAFETY: all arrays supply their declared counts and are copied before return.
        let graph = unsafe {
            use std::ptr::null;
            DofProvinceGraph::from_raw(
                12, offsets.as_ptr(), edges.as_ptr(), [1.0; 12].as_ptr(), 12,
                null(), null(), 0, water.as_ptr(), null(), null(), null(), null(),
            ).unwrap()
        };
        let bits = [u64::MAX; 1025];
        let expected = [1, 2, 3, 4, 5, 6];
        for (words, count) in [(0, 0), (1, 2), (2, 3), (8, 4), (9, 5), (1023, 5), (1024, 6), (1025, 6)] {
            let mut out = [-1; 7];
            let got = front_candidates(&graph, &owners, &bits[..words], 42, &mut out);
            assert_eq!(got, Ok(count));
            assert_eq!(out[..count], expected[..count]);
            assert_eq!(out[count], -1);
        }

        let mut out = [-1; 2];
        assert_eq!(front_candidates(&graph, &owners[..11], &bits, 42, &mut out), Err(-2));
        assert_eq!(out, [-1; 2]);
        assert_eq!(front_candidates(&graph, &owners, &bits, 42, &mut out), Err(-3));
        assert_eq!(out, [1, 2]); // Preserve the emitted prefix on short output.
        assert_eq!(front_candidates(&graph, &owners, &[0, 1], 42, &mut out), Ok(1));
        assert_eq!(out[0], 3);
        owners[8] = 0;
        assert_eq!(front_candidates(&graph, &owners, &[0, 1], 42, &mut out), Ok(0));
        assert_eq!(front_candidates(&graph, &owners, &[0, 1], 0, &mut out), Ok(1));
    }

    #[test]
    fn hierarchical_front_and_supply_work_deterministically() {
        // Provinces: 0 unused, 1..6 linear chain, region 1={1,2}, region 2={3,4}, region 3={5,6}
        let offsets = [0u32, 0, 1, 3, 5, 7, 9, 10];
        let edges = [2u32, 1, 3, 2, 4, 3, 5, 4, 6, 5];
        let edge_km = [10.0f32; 10];
        let water = [1u8, 0, 0, 0, 0, 0, 0];
        let g = unsafe {
            DofProvinceGraph::from_raw(
                7,
                offsets.as_ptr(),
                edges.as_ptr(),
                edge_km.as_ptr(),
                10,
                std::ptr::null(),
                std::ptr::null(),
                0,
                water.as_ptr(),
                std::ptr::null(),
                std::ptr::null(),
                std::ptr::null(),
                std::ptr::null(),
            )
            .unwrap()
        };
        let mut s = DofGraphScratch::new(7).unwrap();
        let prov_to_state = [0u16, 1, 1, 2, 2, 3, 3];
        let controllers = [0u16, 1, 1, 1, 1, 1, 2];
        let passable_bits = [1u64 << 1];
        let mut path = [0i32; 16];
        let mut cost = 0.0f32;
        let len = hierarchical_path(
            &g,
            &mut s,
            &prov_to_state,
            4,
            &controllers,
            &passable_bits,
            1,
            1,
            5,
            false,
            true,
            &mut path,
            &mut cost,
        )
        .unwrap();
        assert_eq!(&path[..len], &[1, 2, 3, 4, 5]);
        assert!((cost - 40.0).abs() < 1e-6);

        let mut cands = [0i32; 8];
        let fcnt = front_candidates(&g, &controllers, &passable_bits, 2, &mut cands).unwrap();
        assert_eq!(fcnt, 1);
        assert_eq!(cands[0], 5);

        let mut reach = [0.0f32; 3];
        supply_reach_batch(
            &[1, 5, 2],
            &[2, 1, 0],
            &[5.0, 10.0, 10.0],
            &[10.0, 10.0, 10.0],
            8,
            0.1,
            0.25,
            &mut reach,
        )
        .unwrap();
        assert!((reach[0] - 0.4).abs() < 1e-6);
        assert!((reach[1] - 1.0).abs() < 1e-6);
        assert!((reach[2] - 0.25).abs() < 1e-6);
    }
}
