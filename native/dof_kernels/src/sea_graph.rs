// SPDX-License-Identifier: GPL-3.0-only
//! Build the navigable water graph, keeping the managed scan and tie order.
//! Scratch scales with one tile, the edges of the raster and the output graph.
//! Neither the input raster nor the map is retained after the call.

use std::ptr;
use std::slice;

const COLS: usize = 360;
const ROWS: usize = 180;
const CELLS: usize = COLS * ROWS;
const MAX_NODES: usize = 1 << 20;
const MAX_EDGES: usize = 1 << 22;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Override {
    pixel: i32,
    class: i32,
}

struct SeaGraph {
    first: Vec<i32>,
    representative: Vec<i32>,
    passage: Vec<i16>,
    offset: Vec<i32>,
    adjacent: Vec<i32>,
    basin: Vec<i32>,
    sizes: Vec<i32>,
}

#[repr(C)]
pub struct SeaView {
    first: *const i32,
    representative: *const i32,
    passage: *const i16,
    offset: *const i32,
    adjacent: *const i32,
    basin: *const i32,
    sizes: *const i32,
    nodes: i32,
    links: i32,
    basins: i32,
}

impl SeaGraph {
    fn view(&self) -> SeaView {
        SeaView {
            first: self.first.as_ptr(),
            representative: self.representative.as_ptr(),
            passage: self.passage.as_ptr(),
            offset: self.offset.as_ptr(),
            adjacent: self.adjacent.as_ptr(),
            basin: self.basin.as_ptr(),
            sizes: self.sizes.as_ptr(),
            nodes: self.representative.len() as i32,
            links: self.adjacent.len() as i32,
            basins: self.sizes.len() as i32,
        }
    }
}

// Edges are undirected. Long coastlines have many contacts between the same
// two nodes. Collapse runs before sorting to avoid allocating millions of pairs.
#[inline]
fn link(edges: &mut Vec<(i32, i32)>, a: i32, b: i32) -> Option<()> {
    if a >= 0 && b >= 0 && a != b {
        let edge = (a.min(b), a.max(b));
        if edges.last() != Some(&edge) {
            if edges.len() >= MAX_EDGES {
                return None;
            }
            edges.push(edge);
        }
    }
    Some(())
}

struct Tile {
    // An unvisited water pixel holds its negative class. Land uses i32::MIN.
    labels: Vec<i32>,
    stack: Vec<usize>,
    pixels: Vec<usize>,
}

impl Tile {
    fn new(cap: usize) -> Self {
        Self {
            labels: vec![0; cap],
            stack: Vec::with_capacity(cap),
            pixels: Vec::with_capacity(cap),
        }
    }

    #[inline]
    fn visit(&mut self, cell: usize, target: i32, id: i32) {
        if self.labels[cell] == target {
            self.labels[cell] = id;
            self.stack.push(cell);
        }
    }

    fn flood(&mut self, seed: usize, w: usize, h: usize, id: i32) -> usize {
        let class = self.labels[seed];
        self.pixels.clear();
        self.visit(seed, class, id);
        let (mut sx, mut sy) = (0usize, 0usize);
        while let Some(at) = self.stack.pop() {
            self.pixels.push(at);
            let (x, y) = (at % w, at / w);
            sx += x;
            sy += y;
            // Match C#'s stack insertion order. Equal distances keep the first
            // visited candidate, including when the geometric middle is land.
            if x + 1 < w {
                self.visit(at + 1, class, id);
            }
            if x > 0 {
                self.visit(at - 1, class, id);
            }
            if y + 1 < h {
                self.visit(at + w, class, id);
            }
            if y > 0 {
                self.visit(at - w, class, id);
            }
        }
        let count = self.pixels.len() as f32;
        let (mx, my) = (sx as f32 / count, sy as f32 / count);
        let (mut nearest, mut best) = (seed, f32::MAX);
        for &at in &self.pixels {
            let x = (at % w) as f32 - mx;
            let y = (at / w) as f32 - my;
            let distance = x * x + y * y;
            if distance < best {
                best = distance;
                nearest = at;
            }
        }
        nearest
    }
}

fn build(
    raster: &[u16],
    width: usize,
    height: usize,
    top: usize,
    bottom: usize,
    changes: &[Override],
) -> Option<SeaGraph> {
    if !valid_size(width, height, top, bottom) || raster.len() != width * height {
        return None;
    }
    // Overrides are sparse. Apply closed pixels first, then canal openings,
    // and let polar ice win over either. Preserve input order within each tile.
    let mut edits = Vec::with_capacity(changes.len());
    for change in changes {
        let pixel = usize::try_from(change.pixel).ok()?;
        if pixel >= raster.len() || !(0..=255).contains(&change.class) {
            return None;
        }
        let (x, y) = (pixel % width, pixel / width);
        if y >= top && y < bottom {
            let cell = (y * ROWS / height) * COLS + x * COLS / width;
            edits.push((cell, x, y, change.class));
        }
    }
    edits.sort_by_key(|item| item.0);
    let mut next_edit = 0;
    let mut first = Vec::with_capacity(CELLS + 1);
    let mut representative = Vec::with_capacity(CELLS);
    let mut passage = Vec::with_capacity(CELLS);
    let mut edges = Vec::with_capacity(2 * CELLS);
    let mut east = vec![-1; height];
    let mut west = vec![-1; height];
    let mut previous = vec![-1; width];
    let mut south = vec![-1; width];
    let mut tile = Tile::new(width.div_ceil(COLS) * height.div_ceil(ROWS));
    for row in 0..ROWS {
        let y0 = (row * height).div_ceil(ROWS);
        let h = ((row + 1) * height).div_ceil(ROWS) - y0;
        for col in 0..COLS {
            let cell = row * COLS + col;
            let x0 = (col * width).div_ceil(COLS);
            let w = ((col + 1) * width).div_ceil(COLS) - x0;
            first.push(representative.len() as i32);
            if w == 0 || h == 0 {
                continue;
            }
            for ly in 0..h {
                let y = y0 + ly;
                let start = y * width + x0;
                let line = &mut tile.labels[ly * w..(ly + 1) * w];
                if y < top || y >= bottom {
                    line.fill(i32::MIN);
                } else {
                    for (dst, &land) in line.iter_mut().zip(&raster[start..start + w]) {
                        *dst = if land == 0 { -1 } else { i32::MIN };
                    }
                }
            }
            while next_edit < edits.len() && edits[next_edit].0 == cell {
                let (_, x, y, class) = edits[next_edit];
                tile.labels[(y - y0) * w + (x - x0)] = if class == 0 { i32::MIN } else { -class };
                next_edit += 1;
            }
            for at in 0..w * h {
                let label = tile.labels[at];
                if label >= 0 || label == i32::MIN {
                    continue;
                }
                if representative.len() >= MAX_NODES {
                    return None;
                }
                let nearest = tile.flood(at, w, h, representative.len() as i32);
                representative.push(((y0 + nearest / w) * width + x0 + nearest % w) as i32);
                passage.push((-label - 2) as i16);
            }
            let part = &tile.labels;
            for ly in 0..h {
                let y = y0 + ly;
                let begin = ly * w;
                for lx in 0..w {
                    let i = begin + lx;
                    if part[i] < 0 {
                        continue;
                    }
                    if lx + 1 < w {
                        link(&mut edges, part[i], part[i + 1])?;
                    }
                    if ly + 1 < h {
                        link(&mut edges, part[i], part[i + w])?;
                    }
                }
                if col > 0 {
                    link(&mut edges, part[begin], east[y])?;
                } else {
                    west[y] = part[begin];
                }
                east[y] = part[begin + w - 1];
                if x0 + w == width {
                    link(&mut edges, east[y], west[y])?;
                }
            }
            for lx in 0..w {
                if row > 0 {
                    link(&mut edges, part[lx], previous[x0 + lx])?;
                }
                south[x0 + lx] = part[(h - 1) * w + lx];
            }
        }
        // At sub-degree raster resolutions several latitude bands share
        // a boundary. Only a nonempty band supplies a new southern edge.
        if h > 0 {
            std::mem::swap(&mut previous, &mut south);
        }
    }
    first.push(representative.len() as i32);
    let nodes = representative.len();
    edges.sort_unstable();
    edges.dedup();
    let mut offset = vec![0i32; nodes + 1];
    for &(a, b) in &edges {
        offset[a as usize + 1] += 1;
        offset[b as usize + 1] += 1;
    }
    for i in 0..nodes {
        offset[i + 1] += offset[i];
    }
    let mut adjacent = vec![0i32; edges.len() * 2];
    let mut cursor = offset[..nodes].to_vec();
    for &(a, b) in &edges {
        adjacent[cursor[a as usize] as usize] = b;
        adjacent[cursor[b as usize] as usize] = a;
        cursor[a as usize] += 1;
        cursor[b as usize] += 1;
    }
    drop(edges);
    let mut basin = vec![-1i32; nodes];
    let mut sizes = Vec::new();
    let mut pending = Vec::new();
    for seed in 0..nodes {
        if basin[seed] >= 0 {
            continue;
        }
        let id = sizes.len() as i32;
        basin[seed] = id;
        pending.push(seed);
        let mut size = 0;
        while let Some(i) = pending.pop() {
            size += 1;
            for &j in &adjacent[offset[i] as usize..offset[i + 1] as usize] {
                if basin[j as usize] < 0 {
                    basin[j as usize] = id;
                    pending.push(j as usize);
                }
            }
        }
        sizes.push(size);
    }
    Some(SeaGraph {
        first,
        representative,
        passage,
        offset,
        adjacent,
        basin,
        sizes,
    })
}

fn valid_size(width: usize, height: usize, top: usize, bottom: usize) -> bool {
    width > 0
        && height > 0
        && width <= 32768
        && height <= 16384
        && width * height <= 64 * 1024 * 1024
        && top <= bottom
        && bottom <= height
}

/// # Safety
/// Provide a readable width*height raster, edit_count non-overlapping valid edits and
/// a writable output view. Its arrays are borrowed until dof_sea_graph_free_v1.
#[no_mangle]
pub unsafe extern "C" fn dof_sea_graph_build_v1(
    raster: *const u16,
    width: u32,
    height: u32,
    top: u32,
    bottom: u32,
    edits: *const Override,
    edit_count: u32,
    view: *mut SeaView,
) -> *mut std::ffi::c_void {
    let (w, h, t, b) = (
        width as usize,
        height as usize,
        top as usize,
        bottom as usize,
    );
    if raster.is_null()
        || view.is_null()
        || !valid_size(w, h, t, b)
        || edit_count > 1_048_576
        || (edit_count > 0 && edits.is_null())
    {
        return ptr::null_mut();
    }
    let changes = if edit_count == 0 {
        &[]
    } else {
        unsafe { slice::from_raw_parts(edits, edit_count as usize) }
    };
    let pixels = unsafe { slice::from_raw_parts(raster, w * h) };
    let Some(result) = build(pixels, w, h, t, b, changes) else {
        return ptr::null_mut();
    };
    unsafe {
        view.write(result.view());
    }
    Box::into_raw(Box::new(result)).cast()
}

/// # Safety
/// Pass a live handle returned by dof_sea_graph_build_v1 once, or null.
#[no_mangle]
pub unsafe extern "C" fn dof_sea_graph_free_v1(graph: *mut std::ffi::c_void) {
    if !graph.is_null() {
        drop(unsafe { Box::from_raw(graph.cast::<SeaGraph>()) });
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn wraps_longitude_and_excludes_closed_basins() {
        let mut data = vec![1u16; CELLS];
        for i in [1, 0, COLS - 1, 20, COLS + 20, 2 * COLS + 20] {
            data[i] = 0;
        }
        let graph = build(&data, COLS, ROWS, 0, ROWS, &[]).unwrap();
        assert_eq!(graph.representative, vec![0, 1, 20, 359, 380, 740]);
        assert_eq!(graph.basin, vec![0, 0, 1, 0, 1, 1]);
        assert_eq!(graph.sizes, vec![3, 3]);
        assert_eq!(graph.offset, vec![0, 2, 3, 4, 5, 7, 8]);
        assert_eq!(graph.adjacent, vec![1, 3, 0, 4, 0, 2, 5, 4]);
    }

    #[test]
    fn sparse_grid_respects_land_and_wraps_the_last_real_column() {
        let mut data = vec![1u16; 180 * 90];
        data[0] = 0;
        data[179] = 0;
        data[2 * 180] = 0;
        let graph = build(&data, 180, 90, 0, 90, &[]).unwrap();
        assert_eq!(graph.representative, vec![0, 179, 360]);
        assert_eq!(graph.sizes, vec![2, 1]);
        assert_eq!(graph.adjacent, vec![1, 0]);
        data[180] = 0;
        let joined = build(&data, 180, 90, 0, 90, &[]).unwrap();
        assert_eq!(joined.sizes, vec![4]);
    }

    #[test]
    fn passage_beats_a_closure_but_not_ice() {
        let mut data = vec![1u16; CELLS];
        data[COLS] = 0;
        data[COLS + 2] = 0;
        let p = (COLS + 1) as i32;
        let graph = build(
            &data,
            COLS,
            ROWS,
            1,
            ROWS,
            &[
                Override { pixel: p, class: 0 },
                Override { pixel: p, class: 4 },
                Override { pixel: 1, class: 8 },
            ],
        )
        .unwrap();
        assert_eq!(graph.passage, vec![-1, 2, -1]);
        assert_eq!(graph.sizes, vec![3]);
        assert_eq!(graph.first[COLS], 0);
        assert_eq!(graph.first[CELLS], 3);
    }

    #[test]
    fn centre_tie_and_disconnected_water_in_one_square() {
        let w = 3 * COLS;
        let mut data = vec![1u16; w * 2 * ROWS];
        data[0] = 0;
        data[w] = 0;
        data[2] = 0;
        let graph = build(&data, w, 2 * ROWS, 0, 2 * ROWS, &[]).unwrap();
        assert_eq!(graph.representative, vec![0, 2]);
        assert_eq!(graph.sizes, vec![1, 1]);
        assert_eq!(graph.first[1], 2);
    }

    #[test]
    fn rejects_invalid_inputs_before_reading_or_exporting_buffers() {
        assert!(build(&[], 1, 1, 0, 1, &[]).is_none());
        assert!(build(
            &[0],
            1,
            1,
            0,
            1,
            &[Override {
                pixel: -1,
                class: 3
            }]
        )
        .is_none());
        assert!(build(&[0], 1, 1, 0, 1, &[Override { pixel: 1, class: 3 }]).is_none());
        assert!(!valid_size(0, 0, 0, 0));
        assert!(!valid_size(32768, 16384, 0, 1));
        let mut view = std::mem::MaybeUninit::<SeaView>::uninit();
        unsafe {
            assert!(dof_sea_graph_build_v1(
                ptr::null(),
                1,
                1,
                0,
                1,
                ptr::null(),
                0,
                view.as_mut_ptr()
            )
            .is_null());
            let h = dof_sea_graph_build_v1(
                [1u16].as_ptr(),
                1,
                1,
                0,
                1,
                ptr::null(),
                0,
                view.as_mut_ptr(),
            );
            assert!(!h.is_null());
            let v = view.assume_init();
            assert_eq!((v.nodes, v.links, v.basins), (0, 0, 0));
            assert_eq!(*v.first.add(CELLS), 0);
            assert_eq!(*v.offset, 0);
            dof_sea_graph_free_v1(h);
            dof_sea_graph_free_v1(ptr::null_mut());
        }
    }
}
