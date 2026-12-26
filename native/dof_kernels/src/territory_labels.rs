// SPDX-License-Identifier: GPL-3.0-only
//! Pick a straight, legible chord through the largest usable component of each
//! country. Longitudes wrap, poles do not. Keep scan, flood and tie order stable
//! because an anchor affects both lettering and the badges placed around it.

use std::{ptr, slice};

const INVALID: i32 = -1;
const CAPACITY: i32 = -2;
const NO_MEMORY: i32 = -3;
const KEEP: usize = 24;
const MAX_CELLS: usize = 1 << 26;

#[derive(Clone, Copy, PartialEq, Debug, Default)]
#[repr(C)]
pub struct Anchor {
    nation: u32,
    cells: u32,
    x: f32,
    y: f32,
    axis_x: f32,
    axis_y: f32,
    half_span: f32,
    thickness: f32,
}

#[derive(Clone, Copy)]
struct Map<'a> {
    cells: &'a [u16],
    width: usize,
    height: usize,
}

#[derive(Clone, Copy, Default)]
struct Run {
    start: f64,
    length: f64,
    origin: [f64; 2],
    axis: [f64; 2],
}

struct Chord {
    center: [f64; 2],
    axis: [f64; 2],
    length: f64,
    thickness: f64,
}

impl Map<'_> {
    #[inline]
    fn contains(&self, nation: u16, x: f64, y: f64) -> bool {
        let row = y.round_ties_even() as i32;
        if row as u32 >= self.height as u32 {
            return false;
        }
        let column = x.round_ties_even() as i32;
        let col = if (column as u32) < self.width as u32 {
            column
        } else {
            column.rem_euclid(self.width as i32)
        };
        self.cells[row as usize * self.width + col as usize] == nation
    }

    fn thickness(&self, nation: u16, at: [f64; 2], axis: [f64; 2], cap: f64) -> f64 {
        let mut reach = cap.ceil();
        for side in [-1.0, 1.0] {
            let mut distance = 0.0;
            while distance < reach {
                let d = distance + 1.0;
                let x = at[0] - axis[1] * d * side;
                let y = at[1] + axis[0] * d * side;
                if !self.contains(nation, x, y) {
                    break;
                }
                distance = d;
            }
            reach = distance;
        }
        reach * 2.0
    }

    fn best_chord(&self, nation: u16, bounds: &Bounds) -> Option<Chord> {
        let major = (bounds.hi[0] - bounds.lo[0]).max(4.0);
        let minor = (bounds.hi[1] - bounds.lo[1]).max(2.0);
        let step = (major / 520.0).max(1.0);
        let mut best = [Run::default(); KEEP];
        for angle_index in 0..9 {
            let correction = (angle_index as f64 / 8.0 - 0.5) * 2.0 * 0.38;
            let angle = (bounds.angle + correction).clamp(-1.5, 1.5);
            let axis = [angle.cos(), angle.sin()];
            for offset_index in 0..17 {
                let offset = bounds.lo[1] + minor * (offset_index as f64 + 0.5) / 17.0;
                let origin = [
                    bounds.mean[0] - axis[1] * offset,
                    bounds.mean[1] + axis[0] * offset,
                ];
                let mut run = Run {
                    axis,
                    origin,
                    ..Run::default()
                };
                let mut first = None;
                let mut t = bounds.lo[0] - step;
                while t <= bounds.hi[0] + step {
                    if self.contains(nation, origin[0] + axis[0] * t, origin[1] + axis[1] * t) {
                        let start = *first.get_or_insert(t);
                        if t - start > run.length {
                            run.start = start;
                            run.length = t - start;
                        }
                    } else {
                        first = None;
                    }
                    t += step;
                }
                if run.length <= best[KEEP - 1].length {
                    continue;
                }
                let at = best.partition_point(|other| other.length >= run.length);
                best.copy_within(at..KEEP - 1, at + 1);
                best[at] = run;
            }
        }
        let mut winner = None;
        let mut score = 0.0;
        for run in best {
            if run.length <= 0.0 {
                break;
            }
            let [ax, ay] = run.axis;
            let mid = run.start + run.length * 0.5;
            let x = run.origin[0] + ax * mid;
            let y = run.origin[1] + ay * mid;
            let length = run.length * 0.84;
            if length * (length * 0.5) <= score {
                continue;
            }
            let mut thick = f64::MAX;
            for k in -2..=2 {
                let along = length * k as f64 / 5.0;
                let at = [x + ax * along, y + ay * along];
                thick = thick.min(self.thickness(nation, at, run.axis, minor));
                if thick == 0.0 {
                    break;
                }
            }
            let value = length * thick.min(length * 0.5) * (1.0 - 0.38 * ay.abs());
            if value > score {
                score = value;
                winner = Some(Chord {
                    center: [x, y],
                    axis: run.axis,
                    length,
                    thickness: thick,
                });
            }
        }
        winner
    }
}

struct Bounds {
    mean: [f64; 2],
    lo: [f64; 2],
    hi: [f64; 2],
    angle: f64,
}

fn unwrapped_x(x: i32, origin: i32, width: i32) -> i32 {
    let delta = x - origin;
    if delta > width / 2 {
        x - width
    } else if delta < -(width / 2) {
        x + width
    } else {
        x
    }
}

fn measure(queue: &[u32], width: u32, base: i32, sums: [i64; 2]) -> Bounds {
    let mean = sums.map(|sum| sum as f64 / queue.len() as f64);
    let stride = (queue.len() / 8192).max(1);
    let points = queue.iter().step_by(stride).map(|&cell| {
        let x = unwrapped_x((cell % width) as i32, base, width as i32);
        [x as f64 - mean[0], (cell / width) as f64 - mean[1]]
    });
    let mut cov = [0.0; 3];
    let n = points.len() as f64;
    for [x, y] in points.clone() {
        cov[0] += x * x;
        cov[1] += x * y;
        cov[2] += y * y;
    }
    let [xx, xy, yy] = cov.map(|value| value / n);
    let angle = (0.5 * (2.0 * xy).atan2(xx - yy)).clamp(-1.35, 1.35);
    // The projected bounds in the managed renderer use float axes. Keep the
    // same precision break before the wider double-precision chord search.
    let ax = angle.cos() as f32 as f64;
    let ay = angle.sin() as f32 as f64;
    let mut lo = [f64::MAX; 2];
    let mut hi = [f64::MIN; 2];
    for [x, y] in points {
        let local = [x * ax + y * ay, -x * ay + y * ax];
        for i in 0..2 {
            lo[i] = lo[i].min(local[i]);
            hi[i] = hi[i].max(local[i]);
        }
    }
    for i in 0..2 {
        let pad = (hi[i] - lo[i]) * 0.12;
        lo[i] -= pad;
        hi[i] += pad;
    }
    Bounds {
        mean,
        lo,
        hi,
        angle,
    }
}

#[inline]
fn mark(visited: &mut [u64], cell: usize) -> bool {
    let word = &mut visited[cell >> 6];
    let mask = 1u64 << (cell & 63);
    let found = *word & mask == 0;
    *word |= mask;
    found
}

fn flood(
    map: Map<'_>,
    visited: &mut [u64],
    queue: &mut Vec<u32>,
    start: usize,
    nation: u16,
    base: i32,
) -> Result<[i64; 2], i32> {
    let mut sums = [0i64; 2];
    let width = map.width;
    queue.clear();
    queue.push(start as u32);
    let mut head = 0;
    while head < queue.len() {
        let cell = queue[head] as usize;
        head += 1;
        let x = cell % width;
        sums[0] += unwrapped_x(x as i32, base, width as i32) as i64;
        sums[1] += (cell / width) as i64;
        if queue.capacity() - queue.len() < 4 {
            queue.try_reserve(4).map_err(|_| NO_MEMORY)?;
        }
        // Changing this order changes the set sampled for large territories.
        let left = if x == 0 { cell + width - 1 } else { cell - 1 };
        let right = if x + 1 == width {
            cell + 1 - width
        } else {
            cell + 1
        };
        for next in [cell.wrapping_sub(width), cell + width, left, right] {
            if next < map.cells.len() && map.cells[next] == nation && mark(visited, next) {
                queue.push(next as u32);
            }
        }
    }
    Ok(sums)
}

fn layout(map: Map<'_>, scale: u32, capacity: usize) -> Result<Vec<Anchor>, i32> {
    let words = map.cells.len().div_ceil(64);
    let mut visited = Vec::new();
    visited.try_reserve_exact(words).map_err(|_| NO_MEMORY)?;
    visited.resize(words, 0u64);
    let mut queue = Vec::new();
    queue
        .try_reserve_exact(32768.min(map.cells.len()))
        .map_err(|_| NO_MEMORY)?;
    let mut rows: Vec<Anchor> = Vec::new();
    rows.try_reserve_exact(capacity).map_err(|_| NO_MEMORY)?;
    let mut by_nation = Vec::new();
    by_nation.try_reserve_exact(65536).map_err(|_| NO_MEMORY)?;
    by_nation.resize(65536, u16::MAX);
    for (start, &nation) in map.cells.iter().enumerate() {
        if nation == 0 || !mark(&mut visited, start) {
            continue;
        }
        let base = (start % map.width) as i32;
        let sums = flood(map, &mut visited, &mut queue, start, nation, base)?;
        // Even a single pixel may sample a diagonal neighbour of the same
        // nation. The managed layout tests the footprint against the full map.
        let cells = queue.len() as u32 * scale * scale;
        let slot = &mut by_nation[nation as usize];
        if *slot != u16::MAX && rows[*slot as usize].cells >= cells {
            continue;
        }
        let bounds = measure(&queue, map.width as u32, base, sums);
        let Some(chord) = map.best_chord(nation, &bounds) else {
            continue;
        };
        let mul = scale as f32;
        let row = Anchor {
            nation: nation as u32,
            cells,
            x: chord.center[0] as f32 * mul,
            y: chord.center[1] as f32 * mul,
            axis_x: chord.axis[0] as f32,
            axis_y: chord.axis[1] as f32,
            half_span: (chord.length as f32 * 0.5 * mul).max(3.0),
            thickness: (chord.thickness as f32 * mul).max(2.0),
        };
        if *slot == u16::MAX {
            if rows.len() >= capacity {
                return Err(CAPACITY);
            }
            *slot = rows.len() as u16;
            rows.push(row);
        } else {
            rows[*slot as usize] = row;
        }
    }
    Ok(rows)
}

/// # Safety
/// The caller supplies an aligned input of n u16 cells and a distinct writable
/// output of capacity Anchor records for this call. No pointer is retained.
/// A negative return leaves output untouched.
#[no_mangle]
pub unsafe extern "C" fn dof_territory_labels_v1(
    cells: *const u16,
    n: u32,
    width: u32,
    height: u32,
    scale: u32,
    out: *mut Anchor,
    capacity: u32,
) -> i32 {
    if cells.is_null()
        || out.is_null()
        || n == 0
        || n as usize > MAX_CELLS
        || width.checked_mul(height) != Some(n)
        || !(1..=64).contains(&scale)
        || n as u64 * scale as u64 * scale as u64 > i32::MAX as u64
        || !(1..=65535).contains(&capacity)
    {
        return INVALID;
    }
    let map = Map {
        cells: unsafe { slice::from_raw_parts(cells, n as usize) },
        width: width as usize,
        height: height as usize,
    };
    match layout(map, scale, capacity as usize) {
        Ok(rows) => {
            unsafe { ptr::copy_nonoverlapping(rows.as_ptr(), out, rows.len()) };
            rows.len() as i32
        }
        Err(code) => code,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn sample() -> Vec<u16> {
        let mut cells = vec![0; 32 * 16];
        for y in 2..12 {
            for x in 0..32 {
                if !(6..27).contains(&x) {
                    cells[y * 32 + x] = u16::MAX;
                }
                if (10..22).contains(&x) {
                    cells[y * 32 + x] = 3;
                }
            }
        }
        cells
    }

    #[test]
    fn seam_and_sparse_tags_preserve_scan_order() {
        let cells = sample();
        let map = Map {
            cells: &cells,
            width: 32,
            height: 16,
        };
        let rows = layout(map, 2, 2).unwrap();
        assert_eq!(rows.len(), 2);
        assert_eq!((rows[0].nation, rows[0].cells), (65535, 440));
        assert_eq!((rows[1].nation, rows[1].cells), (3, 480));
        assert!(rows[0].x.abs() <= 4.0);
        assert_eq!(rows.len() * 32, std::mem::size_of_val(rows.as_slice()));
    }

    #[test]
    fn rejects_bad_lengths_and_does_not_publish_partial_rows() {
        let cells = sample();
        let mut dst = [Anchor::default(); 2];
        for (n, width, scale, capacity, error) in [
            (511, 32, 1, 2, INVALID),
            (512, u32::MAX, 1, 2, INVALID),
            (512, 32, 0, 2, INVALID),
            (512, 32, 1, 1, CAPACITY),
        ] {
            let code = unsafe {
                dof_territory_labels_v1(
                    cells.as_ptr(),
                    n,
                    width,
                    16,
                    scale,
                    dst.as_mut_ptr(),
                    capacity,
                )
            };
            assert_eq!(code, error);
            assert_eq!(dst, [Anchor::default(); 2]);
        }
    }

    #[test]
    fn pixels_use_half_even_rounding_including_the_date_line() {
        let map = Map {
            cells: &[1, 2, 3, 4],
            width: 4,
            height: 1,
        };
        assert!(map.contains(1, -0.5, 0.0));
        assert!(map.contains(3, 1.5, 0.0));
        assert!(map.contains(3, 2.5, 0.0));
        assert!(map.contains(4, -1.0, 0.0));
        assert!(!map.contains(1, 0.0, 1.0));
    }
}
