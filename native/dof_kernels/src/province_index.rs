// SPDX-License-Identifier: GPL-3.0-only
//! Turn a decoded province raster into the packed political layer and land graph.
//! PNG, CSV, mod ordering, lake discovery and precise data errors stay with the
//! original loaders. The caller publishes nothing if this bounded fast path declines.

use std::{mem::size_of, slice};

const INVALID: i32 = 1;
const ODD_MAP: i32 = 2;
const FULL: i32 = 3;
const ALLOC: i32 = 4;
const LAKES: usize = 1 << 16;

// Input and output never share writable storage. All lengths are element
// counts. ABI uses fixed-width integers for both 32- and 64-bit callers.
#[repr(C)]
pub struct ProvinceIndexArgs {
    width: u32,
    height: u32,
    max_province: u32,
    palette_count: u32,
    neighbor_capacity: u32,
    scratch_bytes: u32,
    states: *const u16,
    control: *const u16,
    rgb: *const u8,
    lake_states: *const u8,
    palette: *const u32,
    cells: *mut u16,
    regions: *mut u16,
    owners: *mut u16,
    centers: *mut i32,
    offsets: *mut u32,
    neighbors: *mut u16,
}

/// # Safety
/// Supply a live exclusive frame, aligned non-null pointers and contiguous
/// buffers for the duration of this call. For n = width * height, p = max + 1,
/// inputs hold n states, n owners, 3*n RGB bytes, 65536 lake flags and
/// 2*palette_count words (packed RGB, province). Destinations are disjoint
/// from each other, inputs and frame: n cells, p regions, p owners, p centers,
/// p+1 offsets and neighbor_capacity neighbors. No pointer is retained.
#[no_mangle]
pub unsafe extern "C" fn dof_province_index_v1(args: *mut ProvinceIndexArgs) -> i32 {
    if args.is_null() {
        return INVALID;
    }
    // SAFETY: the caller owns the live frame exclusively for this call.
    let a = unsafe { &mut *args };
    let (width, height) = (a.width as usize, a.height as usize);
    let Some(n) = width.checked_mul(height) else {
        return INVALID;
    };
    if n == 0
        || n > i32::MAX as usize / 3
        || !(1..=65535).contains(&a.max_province)
        || !(1..=65535).contains(&a.palette_count)
        || a.neighbor_capacity > 8 * (a.max_province + 1)
        || a.states.is_null()
        || a.control.is_null()
        || a.rgb.is_null()
        || a.lake_states.is_null()
        || a.palette.is_null()
        || a.cells.is_null()
        || a.regions.is_null()
        || a.owners.is_null()
        || a.centers.is_null()
        || a.offsets.is_null()
        || a.neighbors.is_null()
    {
        return INVALID;
    }
    let p = a.max_province as usize + 1;
    // SAFETY: sizes checked above fit isize on both supported pointer widths.
    // The pinned buffers and non-aliasing are the C ABI contract above.
    let (input, mut output) = unsafe {
        (
            Input {
                width,
                states: slice::from_raw_parts(a.states, n),
                control: slice::from_raw_parts(a.control, n),
                rgb: slice::from_raw_parts(a.rgb, n * 3),
                lake_states: slice::from_raw_parts(a.lake_states, LAKES),
                palette: slice::from_raw_parts(a.palette, 2 * a.palette_count as usize),
            },
            Output {
                cells: slice::from_raw_parts_mut(a.cells, n),
                regions: slice::from_raw_parts_mut(a.regions, p),
                owners: slice::from_raw_parts_mut(a.owners, p),
                centers: slice::from_raw_parts_mut(a.centers, p),
                offsets: slice::from_raw_parts_mut(a.offsets, p + 1),
                neighbors: slice::from_raw_parts_mut(a.neighbors, a.neighbor_capacity as usize),
            },
        )
    };
    match build(input, &mut output) {
        Ok(bytes) => {
            a.scratch_bytes = bytes as u32;
            0
        }
        Err(code) => code,
    }
}

struct Input<'a> {
    width: usize,
    states: &'a [u16],
    control: &'a [u16],
    rgb: &'a [u8],
    lake_states: &'a [u8],
    palette: &'a [u32],
}

struct Output<'a> {
    cells: &'a mut [u16],
    regions: &'a mut [u16],
    owners: &'a mut [u16],
    centers: &'a mut [i32],
    offsets: &'a mut [u32],
    neighbors: &'a mut [u16],
}

#[derive(Clone, Copy, Default)]
struct Centroid {
    origin_x: i32,
    count: i32,
    x: i64,
    y: i64,
    best: i64,
}

fn scratch<T: Copy + Default>(len: usize) -> Result<Vec<T>, i32> {
    let mut buffer = Vec::new();
    buffer.try_reserve_exact(len).map_err(|_| ALLOC)?;
    buffer.resize(len, T::default());
    Ok(buffer)
}

// Zero is reserved for the ocean, so it can also mean an unused slot.
// The open-addressed palette and edge tables stay at or below 50% load.
// Even a badly clustered mod palette has a bounded lookup cost.
#[inline]
fn slot(key: u32, len: usize) -> usize {
    (key.wrapping_mul(0x9e37_79b1) >> (32 - len.trailing_zeros())) as usize
}

fn colors(palette: &[u32], count: usize) -> Result<Vec<u64>, i32> {
    let mut table = scratch::<u64>(palette.len().max(16).next_power_of_two())?;
    for pair in palette.chunks_exact(2) {
        let (rgb, id) = (pair[0], pair[1]);
        if !(1..=0xff_ffff).contains(&rgb) || id == 0 || id as usize >= count {
            return Err(INVALID);
        }
        let mut i = slot(rgb, table.len());
        let mut probes = 0;
        while table[i] != 0 {
            probes += 1;
            if probes > 64 || (table[i] >> 32) as u32 == rgb {
                return Err(FULL);
            }
            i = (i + 1) & (table.len() - 1);
        }
        table[i] = (u64::from(rgb) << 32) | u64::from(id);
    }
    Ok(table)
}

#[inline]
fn province(table: &[u64], rgb: u32) -> Result<u16, i32> {
    let mut i = slot(rgb, table.len());
    for _ in 0..=64 {
        let entry = table[i];
        if entry == 0 {
            break;
        }
        if (entry >> 32) as u32 == rgb {
            return Ok(entry as u16);
        }
        i = (i + 1) & (table.len() - 1);
    }
    Err(ODD_MAP)
}

// Build the final ushort grid directly, accumulating wrapped centroids as we
// validate each cell. The first x of a province is its longitude origin.
fn decode(input: &Input<'_>, out: &mut Output<'_>, sums: &mut [Centroid]) -> Result<usize, i32> {
    let width = input.width;
    let half = (width / 2) as i32;
    let table = colors(input.palette, sums.len())?;
    let mut previous = 0u32;
    let mut id = 0u16;
    out.regions[0] = 0;
    out.owners[0] = 0;
    for (y, row) in out.cells.chunks_exact_mut(width).enumerate() {
        let start = y * width;
        let pixels = &input.rgb[3 * start..3 * (start + width)];
        let states = &input.states[start..start + width];
        let owners = &input.control[start..start + width];
        for (x, (cell, rgb)) in row.iter_mut().zip(pixels.chunks_exact(3)).enumerate() {
            let (state, owner) = (states[x], owners[x]);
            let color = u32::from_be_bytes([0, rgb[0], rgb[1], rgb[2]]);
            if state == 0 || (owner == 0 && input.lake_states[state as usize] == 0) {
                if color != 0 {
                    return Err(ODD_MAP);
                }
                *cell = 0;
                continue;
            }
            if color == 0 {
                return Err(ODD_MAP);
            }
            if color != previous {
                id = province(&table, color)?;
                previous = color;
            }
            *cell = id;
            let p = id as usize;
            let point = &mut sums[p];
            let x = x as i32;
            if point.count == 0 {
                out.regions[p] = state;
                out.owners[p] = owner;
                point.origin_x = x;
            } else if out.regions[p] != state || out.owners[p] != owner {
                return Err(ODD_MAP);
            }
            let dx = x - point.origin_x;
            let unwrapped = if dx > half {
                x - width as i32
            } else if dx < -half {
                x + width as i32
            } else {
                x
            };
            point.x += i64::from(unwrapped);
            point.y += y as i64;
            point.count += 1;
        }
    }
    for point in &mut sums[1..] {
        if point.count == 0 {
            return Err(ODD_MAP);
        }
        // Both languages truncate towards zero before wrapping the longitude.
        point.x = (point.x / i64::from(point.count)).rem_euclid(width as i64);
        point.y /= i64::from(point.count);
        point.best = i64::MAX;
    }
    Ok(table.capacity() * size_of::<u64>())
}

// Unique unordered pairs, with zero meaning an empty entry. Tallies in
// offsets become CSR row ends after the scan and row starts after emission.
struct Borders {
    entries: Vec<u32>,
    directed: usize,
    capacity: usize,
}

impl Borders {
    #[inline]
    fn add(&mut self, a: u16, b: u16, offsets: &mut [u32]) -> Result<(), i32> {
        if b == 0 || a == b {
            return Ok(());
        }
        let key = (u32::from(a.min(b)) << 16) | u32::from(a.max(b));
        let mut i = slot(key, self.entries.len());
        for _ in 0..=64 {
            let entry = self.entries[i];
            if entry == key {
                return Ok(());
            }
            if entry == 0 {
                if self.directed + 2 > self.capacity {
                    return Err(FULL);
                }
                self.directed += 2;
                self.entries[i] = key;
                offsets[a as usize] += 1;
                offsets[b as usize] += 1;
                return Ok(());
            }
            i = (i + 1) & (self.entries.len() - 1);
        }
        Err(FULL)
    }

    fn emit(&self, offsets: &mut [u32], neighbors: &mut [u16]) {
        let mut end = 0;
        for offset in offsets.iter_mut() {
            end += *offset;
            *offset = end;
        }
        for &pair in &self.entries {
            if pair == 0 {
                continue;
            }
            let (a, b) = ((pair >> 16) as u16, pair as u16);
            offsets[a as usize] -= 1;
            offsets[b as usize] -= 1;
            neighbors[offsets[a as usize] as usize] = b;
            neighbors[offsets[b as usize] as usize] = a;
        }
        // Match the sorted land neighbors used by campaign route tie-breaks.
        for pair in offsets.windows(2) {
            neighbors[pair[0] as usize..pair[1] as usize].sort_unstable();
        }
    }
}

fn build(input: Input<'_>, out: &mut Output<'_>) -> Result<usize, i32> {
    let width = input.width;
    let mut sums = scratch::<Centroid>(out.regions.len())?;
    let palette_bytes = decode(&input, out, &mut sums)?;
    let mut edges = Borders {
        entries: scratch(out.neighbors.len().max(64).next_power_of_two())?,
        directed: 0,
        capacity: out.neighbors.len(),
    };
    out.centers.fill(-1);
    out.offsets.fill(0);
    for (y, row) in out.cells.chunks_exact(width).enumerate() {
        let start = y * width;
        let below = start + width;
        for (x, &id) in row.iter().enumerate() {
            if id == 0 {
                continue;
            }
            let p = id as usize;
            let point = &mut sums[p];
            let dx = (x as i32 - point.x as i32).abs();
            let dx = i64::from(dx.min(width as i32 - dx));
            let dy = y as i64 - point.y;
            let score = dx * dx + dy * dy;
            // Keep the first cell in row-major order on exact ties.
            if score < point.best {
                point.best = score;
                out.centers[p] = (start + x) as i32;
            }
            let right = if x + 1 < width { row[x + 1] } else { row[0] };
            edges.add(id, right, out.offsets)?;
            if below < out.cells.len() {
                edges.add(id, out.cells[below + x], out.offsets)?;
            }
        }
    }
    edges.emit(out.offsets, out.neighbors);
    // The palette is gone before the edge table is created. Report actual peak
    // vector capacity, excluding allocator headers, and retain no native state.
    Ok(sums.capacity() * size_of::<Centroid>()
        + palette_bytes.max(edges.entries.capacity() * size_of::<u32>()))
}

#[cfg(test)]
mod tests {
    use super::*;

    struct Map {
        cells: Vec<u16>,
        regions: Vec<u16>,
        owners: Vec<u16>,
        centers: Vec<i32>,
        offsets: Vec<u32>,
        neighbors: Vec<u16>,
    }

    fn raster(
        width: usize,
        ids: &[u16],
        count: usize,
        corrupt: bool,
        capacity: usize,
    ) -> Result<Map, i32> {
        let states: Vec<u16> = ids
            .iter()
            .map(|&id| if id == 0 { 0 } else { id + 20 })
            .collect();
        let mut owners: Vec<u16> = ids.iter().map(|&id| if id == 3 { 0 } else { id }).collect();
        if corrupt {
            owners[1] = 8;
        }
        let mut lakes = vec![0u8; LAKES];
        lakes[23] = 1;
        let rgb: Vec<u8> = ids.iter().flat_map(|&id| [id as u8, 0, id as u8]).collect();
        let palette: Vec<u32> = (1..=count as u32).flat_map(|p| [p * 0x10001, p]).collect();
        let mut map = Map {
            cells: vec![99; ids.len()],
            regions: vec![99; count + 1],
            owners: vec![99; count + 1],
            centers: vec![99; count + 1],
            offsets: vec![99; count + 2],
            neighbors: vec![99; capacity],
        };
        let args = Input {
            width,
            states: &states,
            control: &owners,
            rgb: &rgb,
            lake_states: &lakes,
            palette: &palette,
        };
        let mut output = Output {
            cells: &mut map.cells,
            regions: &mut map.regions,
            owners: &mut map.owners,
            centers: &mut map.centers,
            offsets: &mut map.offsets,
            neighbors: &mut map.neighbors,
        };
        let bytes = build(args, &mut output)?;
        assert!(bytes >= (count + 1) * size_of::<Centroid>());
        Ok(map)
    }

    #[test]
    fn wraps_at_date_line_but_not_poles_and_uses_first_tied_cell() {
        let ids = [
            1, 0, 0, 2, 2, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 3, 3, 3, 0, 0, 0, 0, 0,
        ];
        let map = raster(8, &ids, 3, false, 32).unwrap();
        assert_eq!(map.cells, ids);
        assert_eq!(map.centers, [-1, 7, 3, 17]);
        assert_eq!(map.regions, [0, 21, 22, 23]);
        assert_eq!(map.owners, [0, 1, 2, 0]);
        assert_eq!(map.offsets, [0, 0, 0, 0, 0]);
    }

    #[test]
    fn borders_are_unique_sorted_and_symmetric_including_the_seam() {
        let map = raster(
            5,
            &[1, 1, 0, 3, 2, 1, 1, 0, 3, 2, 0, 2, 2, 3, 2],
            3,
            false,
            32,
        )
        .unwrap();
        assert_eq!(map.offsets, [0, 0, 1, 3, 4]);
        assert_eq!(map.neighbors[..4], [2, 1, 3, 2]);
        let seam = raster(5, &[1, 0, 0, 0, 2], 2, false, 16).unwrap();
        assert_eq!(seam.neighbors[..2], [2, 1]);
    }

    #[test]
    fn unmet_input_contracts_decline_without_publishing() {
        assert_eq!(raster(2, &[1, 1], 1, true, 16).err(), Some(ODD_MAP));
        assert_eq!(raster(2, &[1, 1], 2, false, 16).err(), Some(ODD_MAP));
        assert_eq!(raster(2, &[1, 2], 1, false, 16).err(), Some(ODD_MAP));
        assert_eq!(raster(2, &[1, 2], 2, false, 1).err(), Some(FULL));
        assert_eq!(colors(&[0, 1], 2).err(), Some(INVALID));
        assert_eq!(colors(&[1, 2], 2).err(), Some(INVALID));
    }
}
