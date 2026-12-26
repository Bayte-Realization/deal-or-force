// SPDX-License-Identifier: GPL-3.0-only
//! Cold river display surface. A stable row index lets the same painter target
//! a full image or a packed sheet without a world-sized distance field.
//! No simulation crossing, terrain or province data is modified here.

use std::{mem::size_of, slice};

const TILE: usize = 32;
const SHEET: usize = 2048;
const COLS: usize = SHEET / TILE;
const MAX_AXIS: usize = 8192;
const MAX_BUCKETS: usize = MAX_AXIS / TILE;
const MAX_CELLS: usize = 16 * 1024 * 1024;
const MAX_STROKES: usize = 256 * 1024;
const MAX_PACKED_PIXELS: usize = 10 * 1024 * 1024 / 4;
const REACH: f32 = 7.9;
const DRY: u32 = u32::from_ne_bytes([128, 128, 0, 0]);
const INVALID: i32 = 1;
const BUDGET: i32 = 2;
const ALLOC: i32 = 3;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct RiverStroke {
    ax: f32,
    ay: f32,
    bx: f32,
    by: f32,
    // Preserve the host atan2 result and its exact tie rounding on every target.
    style: u32, // importance | (heading << 8)
}

#[repr(C)]
pub struct RiverSurfaceArgs {
    width: u32,
    height: u32,
    count: u32,
    packed: u32,
    capacity_pixels: u32,
    written_pixels: u32,
    wet_tiles: u32,
    scratch_bytes: u32,
    strokes: *const RiverStroke,
    pixels: *mut u32,
}

/// # Safety
/// Caller owns a live, exclusively borrowed frame with disjoint, aligned
/// buffers of count strokes and capacity_pixels initialized RGBA words.
/// Both buffers remain live for the duration of this call only. Publish the
/// output prefix only after a zero result. No pointer escapes the call.
#[no_mangle]
pub unsafe extern "C" fn dof_river_surface_v1(args: *mut RiverSurfaceArgs) -> i32 {
    if args.is_null() || !args.is_aligned() {
        return INVALID;
    }
    // SAFETY: the caller keeps the exclusive frame alive.
    let a = unsafe { &mut *args };
    a.written_pixels = 0;
    a.wet_tiles = 0;
    a.scratch_bytes = 0;
    let (w, h) = (a.width as usize, a.height as usize);
    let (count, capacity) = (a.count as usize, a.capacity_pixels as usize);
    if !(1..=MAX_AXIS).contains(&w)
        || !(1..=MAX_AXIS).contains(&h)
        || w * h > MAX_CELLS
        || !(1..=MAX_STROKES).contains(&count)
        || a.packed > 1
        || capacity == 0
        || (a.packed == 0 && capacity != w * h)
        || (a.packed == 1 && (capacity > MAX_PACKED_PIXELS || capacity >= w * h))
        || a.strokes.is_null()
        || !a.strokes.is_aligned()
        || a.pixels.is_null()
        || !a.pixels.is_aligned()
    {
        return INVALID;
    }
    // SAFETY: the fixed-width dimensions above fit isize on 32- and 64-bit.
    // The FFI contract supplies separate, live arrays of exactly these lengths.
    let (strokes, out) = unsafe {
        (
            slice::from_raw_parts(a.strokes, count),
            slice::from_raw_parts_mut(a.pixels, capacity),
        )
    };
    let result = if a.packed == 1 {
        render::<true>(w, h, strokes, out)
    } else {
        render::<false>(w, h, strokes, out)
    };
    match result {
        Ok((length, wet, scratch)) => {
            a.written_pixels = length as u32;
            a.wet_tiles = wet as u32;
            a.scratch_bytes = scratch as u32;
            0
        }
        Err(code) => code,
    }
}

fn buffer<T: Copy>(count: usize, value: T) -> Result<Vec<T>, i32> {
    let mut dst = Vec::new();
    dst.try_reserve_exact(count).map_err(|_| ALLOC)?;
    dst.resize(count, value);
    Ok(dst)
}

impl RiverStroke {
    fn valid(&self, width: usize, height: usize) -> bool {
        let w = width as f32;
        let h = height as f32;
        let x = -0.5..=(w * 1.5);
        let y = -0.5..=(h - 0.5);
        x.contains(&self.ax)
            && x.contains(&self.bx)
            && y.contains(&self.ay)
            && y.contains(&self.by)
            && (self.ax - self.bx).abs() <= w * 0.5 + 0.001
            && self.style <= 65535
            && self.style & 0xff != 0
    }

    #[inline]
    fn rows(&self, height: usize) -> (usize, usize) {
        let top = (self.ay.min(self.by) - REACH).floor().max(0.0) as usize;
        let bottom = ((self.ay.max(self.by) + REACH).ceil() as usize).min(height - 1);
        (top, bottom)
    }

    #[inline]
    fn cols(&self) -> (i32, i32) {
        (
            (self.ax.min(self.bx) - REACH).floor() as i32,
            (self.ax.max(self.bx) + REACH).ceil() as i32,
        )
    }
}

// One contiguous table of indices, ordered exactly like the source polylines.
// Count first so tall mod strokes cannot force unbounded list growth.
fn index<const PACKED: bool>(
    width: usize,
    height: usize,
    strokes: &[RiverStroke],
    offsets: &mut [usize],
) -> Result<Vec<u32>, i32> {
    let limit = if PACKED { 256 * 1024 } else { 1024 * 1024 };
    let mut references = 0;
    let mut visits = 0_u64;
    for s in strokes {
        if !s.valid(width, height) {
            return Err(INVALID);
        }
        let (top, bottom) = s.rows(height);
        let (left, right) = s.cols();
        visits += (right - left + 1) as u64 * (bottom - top + 1) as u64;
        let (a, b) = (top / TILE, bottom / TILE);
        references += b - a + 1;
        if references > limit || visits > 256 * 1024 * 1024 {
            return Err(BUDGET);
        }
        for n in &mut offsets[a + 1..=b + 1] {
            *n += 1;
        }
    }
    let mut entries = buffer(references, 0_u32)?;
    let mut cursors = [0_usize; MAX_BUCKETS];
    for i in 1..offsets.len() {
        offsets[i] += offsets[i - 1];
        cursors[i - 1] = offsets[i - 1];
    }
    for (i, s) in strokes.iter().enumerate() {
        let (top, bottom) = s.rows(height);
        for at in &mut cursors[top / TILE..=bottom / TILE] {
            entries[*at] = i as u32;
            *at += 1;
        }
    }
    Ok(entries)
}

fn render<const PACKED: bool>(
    width: usize,
    height: usize,
    strokes: &[RiverStroke],
    out: &mut [u32],
) -> Result<(usize, usize, usize), i32> {
    let columns = width.div_ceil(TILE);
    let bands = height.div_ceil(TILE);
    let header = (columns * bands).div_ceil(SHEET);
    let mut offsets = [0_usize; MAX_BUCKETS + 1];
    let entries = index::<PACKED>(width, height, strokes, &mut offsets[..=bands])?;
    let mut best = buffer(width * TILE.min(height), f32::MAX)?;
    let surface = Surface {
        width,
        height,
        strokes,
        offsets: &offsets[..=bands],
        entries: &entries,
    };
    let scratch = (entries.capacity() + best.capacity()) * size_of::<u32>();
    if !PACKED {
        let extra = surface.full(out, &mut best);
        return Ok((width * height, 0, scratch + extra));
    }
    let mut wet = 0;
    let mut written = header * SHEET;
    if columns * bands > u16::MAX as usize || width.max(height) < SHEET || out.len() < written {
        return Err(BUDGET);
    }
    out[..written].fill(0);
    let mut strip = buffer(best.len(), DRY)?;
    let scratch = scratch + strip.capacity() * size_of::<u32>();
    for b in 0..bands {
        if offsets[b] == offsets[b + 1] {
            continue;
        }
        let rows = TILE.min(height - b * TILE);
        let mut used = [false; MAX_BUCKETS];
        surface.band::<true>(b, &mut strip[..rows * width], &mut best, &mut used);
        for (c, &occupied) in used[..columns].iter().enumerate() {
            if !occupied {
                continue;
            }
            if wet % COLS == 0 {
                let next = written + SHEET * TILE;
                if next > out.len() || next / SHEET > width.max(height) || next >= width * height {
                    return Err(BUDGET);
                }
                out[written..next].fill(0);
                written = next;
            }
            let left = c * TILE;
            let len = TILE.min(width - left);
            let dst = (header + wet / COLS * TILE) * SHEET + wet % COLS * TILE;
            for y in 0..rows {
                let start = y * width + left;
                let at = dst + y * SHEET;
                out[at..at + len].copy_from_slice(&strip[start..start + len]);
            }
            wet += 1;
            out[b * columns + c] = u32::from_ne_bytes([wet as u8, (wet >> 8) as u8, 0, 0]);
        }
    }
    Ok((written, wet, scratch))
}

struct Surface<'a> {
    width: usize,
    height: usize,
    strokes: &'a [RiverStroke],
    offsets: &'a [usize],
    entries: &'a [u32],
}

impl Surface<'_> {
    fn full(&self, out: &mut [u32], best: &mut [f32]) -> usize {
        // Only a large desktop surface amortizes a second worker. Both
        // ranges are disjoint, keep source order and finish before returning
        // to the host. A refused spawn leaves the serial path intact.
        #[cfg(all(target_os = "windows", target_arch = "x86_64"))]
        if out.len() >= 4 * 1024 * 1024
            && self.entries.len() >= 50_000
            && std::thread::available_parallelism().is_ok_and(|n| n.get() >= 2)
        {
            let at = self
                .offsets
                .partition_point(|&i| i < self.entries.len() / 2);
            if at + 1 < self.offsets.len() {
                if let Ok(mut other) = buffer(best.len(), f32::MAX) {
                    let (upper, lower) = out.split_at_mut(at * TILE * self.width);
                    let done = std::thread::scope(|scope| {
                        let worker = std::thread::Builder::new()
                            .stack_size(256 * 1024)
                            .spawn_scoped(scope, || self.paint_rows(0, upper, &mut other));
                        let Ok(worker) = worker else {
                            return false;
                        };
                        self.paint_rows(at, lower, best);
                        worker.join().is_ok()
                    });
                    if done {
                        return other.capacity() * size_of::<f32>();
                    }
                }
            }
        }
        self.paint_rows(0, out, best);
        0
    }

    fn paint_rows(&self, start: usize, out: &mut [u32], best: &mut [f32]) {
        for (i, pixels) in out.chunks_mut(self.width * TILE).enumerate() {
            self.band::<false>(i + start, pixels, best, &mut []);
        }
    }

    fn band<const PACKED: bool>(
        &self,
        b: usize,
        pixels: &mut [u32],
        best: &mut [f32],
        used: &mut [bool],
    ) {
        let ids = &self.entries[self.offsets[b]..self.offsets[b + 1]];
        pixels.fill(DRY);
        if ids.is_empty() {
            return;
        }
        best[..pixels.len()].fill(f32::MAX);
        for &id in ids {
            paint::<PACKED>(
                self.width,
                self.height,
                b * TILE,
                self.strokes[id as usize],
                pixels,
                best,
                used,
            );
        }
    }
}

#[inline]
fn paint<const PACKED: bool>(
    width: usize,
    height: usize,
    first: usize,
    s: RiverStroke,
    pixels: &mut [u32],
    best: &mut [f32],
    used: &mut [bool],
) {
    let (a, b) = s.rows(height);
    let (left, right) = s.cols();
    let dx = s.bx - s.ax;
    let dy = s.by - s.ay;
    let length2 = dx * dx + dy * dy;
    let start = left.rem_euclid(width as i32) as usize;
    let importance = s.style as u8;
    let heading = (s.style >> 8) as u8;
    for y in a.max(first)..=b.min(first + TILE - 1) {
        let off = (y - first) * width;
        let output = &mut pixels[off..off + width];
        let distances = &mut best[off..off + width];
        let vertical = (y as f32 - s.ay) * dy;
        let mut next = start;
        // Four independent projections let the compiler vectorize divide and
        // sqrt without architecture intrinsics or an approximate distance.
        // Consume only live lanes in increasing x order, including repeated
        // wraps on very narrow mod maps. Heading and equal-distance ties
        // therefore still follow the original stroke and texel order.
        let mut first_x = left;
        while first_x <= right {
            let px = [
                first_x as f32,
                (first_x + 1) as f32,
                (first_x + 2) as f32,
                (first_x + 3) as f32,
            ];
            let t = if length2 > 0.00001 {
                px.map(|x| (((x - s.ax) * dx + vertical) / length2).clamp(0.0, 1.0))
            } else {
                [0.0; 4]
            };
            let ox: [f32; 4] = std::array::from_fn(|i| px[i] - (s.ax + dx * t[i]));
            let oy = t.map(|p| y as f32 - (s.ay + dy * p));
            let lengths: [f32; 4] = std::array::from_fn(|i| (ox[i] * ox[i] + oy[i] * oy[i]).sqrt());
            for lane in 0..(right - first_x + 1).min(4) as usize {
                let at = next;
                next = if at + 1 == width { 0 } else { at + 1 };
                let distance = lengths[lane];
                if distance > REACH
                    || distance > distances[at]
                    || distance == distances[at] && importance <= output[at].to_ne_bytes()[2]
                {
                    continue;
                }
                distances[at] = distance;
                let r = (128.0 - ox[lane] * 16.0).round_ties_even() as u8;
                let g = (128.0 - oy[lane] * 16.0).round_ties_even() as u8;
                output[at] = u32::from_ne_bytes([r, g, importance, heading]);
                if PACKED {
                    used[at / TILE] = true;
                }
            }
            first_x += 4;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn line(ax: f32, ay: f32, bx: f32, by: f32, rank: u8, heading: u8) -> RiverStroke {
        RiverStroke {
            ax,
            ay,
            bx,
            by,
            style: rank as u32 | ((heading as u32) << 8),
        }
    }

    #[test]
    fn exact_tie_order_and_wrap() {
        let mut out = vec![0; 64 * 48];
        let strokes = [
            line(63.0, 15.0, 65.0, 15.0, 90, 43),
            line(63.0, 15.0, 65.0, 15.0, 160, 12),
            line(63.0, 15.0, 65.0, 15.0, 160, 123),
            line(10.03125, 32.0, 10.03125, 32.0, 60, 41),
        ];
        render::<false>(64, 48, &strokes, &mut out).unwrap();
        assert_eq!(out[15 * 64].to_ne_bytes(), [128, 128, 160, 12]);
        assert_eq!(out[15 * 64 + 62].to_ne_bytes(), [144, 128, 160, 12]);
        assert_eq!(out[15 * 64 + 32], DRY);
        assert_eq!(out[32 * 64 + 10].to_ne_bytes(), [128, 128, 60, 41]);
    }

    #[test]
    fn sheet_matches_full_across_bands() {
        let (w, h) = (2050, 1026);
        let strokes = [
            line(2049.0, 0.0, 2052.0, 90.0, 191, 90),
            line(17.0, 24.0, 29.0, 1000.0, 210, 128),
            line(2048.0, 1024.0, 2049.0, 1025.0, 180, 51),
        ];
        let mut full = vec![0; w * h];
        let mut sheet = vec![u32::MAX; SHEET * 160];
        render::<false>(w, h, &strokes, &mut full).unwrap();
        let (len, wet, _) = render::<true>(w, h, &strokes, &mut sheet).unwrap();
        assert_eq!(len, SHEET * (2 + wet.div_ceil(COLS) * TILE));
        assert_eq!(sheet[0].to_ne_bytes()[0], 1);
        assert_eq!(sheet[len - 1], 0);
        for y in 0..h {
            for x in 0..w {
                let [r, g, _, _] = sheet[y / TILE * w.div_ceil(TILE) + x / TILE].to_ne_bytes();
                let tile = u16::from_le_bytes([r, g]) as usize;
                let sample = if tile == 0 {
                    DRY
                } else {
                    let yy = 2 + (tile - 1) / COLS * TILE + y % TILE;
                    let xx = (tile - 1) % COLS * TILE + x % TILE;
                    sheet[yy * SHEET + xx]
                };
                assert_eq!(sample, full[y * w + x]);
            }
        }
    }

    #[test]
    fn two_full_ranges_preserve_global_rows_and_ties() {
        let (w, h) = (129, 99);
        let strokes = [
            line(128.0, 0.0, 130.0, 98.0, 201, 88),
            line(42.0, 25.0, 69.0, 95.0, 100, 91),
            line(42.0, 25.0, 69.0, 95.0, 100, 17),
            line(44.0, 64.0, 62.0, 64.0, 161, 41),
        ];
        let mut offsets = [0; 5];
        let entries = index::<false>(w, h, &strokes, &mut offsets).unwrap();
        let surface = Surface {
            width: w,
            height: h,
            strokes: &strokes,
            offsets: &offsets,
            entries: &entries,
        };
        let mut best = vec![0.0; w * TILE];
        let mut full = vec![0; w * h];
        surface.paint_rows(0, &mut full, &mut best);
        for split in 1..4 {
            let mut divided = vec![0; w * h];
            let (upper, lower) = divided.split_at_mut(split * TILE * w);
            surface.paint_rows(split, lower, &mut best);
            surface.paint_rows(0, upper, &mut best);
            assert_eq!(divided, full);
        }
    }

    #[test]
    fn unsupported_surface_requests_managed_fallback() {
        let mut sheet = vec![0; SHEET * 2];
        let edge = line(1., 1., 3., 1., 20, 17);
        assert_eq!(render::<true>(2050, 1026, &[edge], &mut sheet), Err(BUDGET));
        let bad = RiverStroke {
            ax: f32::NAN,
            ..edge
        };
        assert_eq!(render::<true>(2050, 1026, &[bad], &mut sheet), Err(INVALID));
        let polar = line(0., 0., 0., 1025., 20, 17);
        assert_eq!(
            render::<true>(2050, 1026, &vec![polar; 8500], &mut sheet),
            Err(BUDGET)
        );
    }
}
