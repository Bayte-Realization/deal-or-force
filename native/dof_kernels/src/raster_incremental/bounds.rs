// SPDX-License-Identifier: GPL-3.0-only
use crate::buffers::{overlaps, valid_slice};

const WEST: u8 = 1;
const EAST: u8 = 2;

/// Inclusive coordinates. Layout shared with ProvinceRasterBounds.Extent.
#[derive(Clone, Copy, Default, PartialEq, Debug)]
#[repr(C)]
pub struct Extent {
    min_x: u16,
    min_y: u16,
    max_x: u16,
    max_y: u16,
    present: u8,
    edges: u8,
}

impl Extent {
    fn include_run(&mut self, run: std::ops::Range<usize>, y: usize, east: usize) {
        let left = run.start;
        let right = run.end - 1;
        if self.present == 0 {
            self.present = 1;
            self.min_x = left as u16;
            self.min_y = y as u16;
        }
        self.min_x = self.min_x.min(left as u16);
        self.max_x = self.max_x.max(right as u16);
        self.max_y = y as u16; // Rows arrive in ascending order.
        if left < 8 {
            self.edges |= WEST;
        }
        if right >= east {
            self.edges |= EAST;
        }
    }
}

fn scan_row(row: &[u16], y: usize, bounds: &mut [Extent]) -> Option<()> {
    // On maps narrower than 16 pixels the original x < 8 branch wins over east.
    let east = row.len().saturating_sub(8).max(8);
    let mut left = 0;
    while left < row.len() {
        let id = row[left];
        let mut end = left + 1;
        while end < row.len() && row[end] == id {
            end += 1;
        }
        if id != 0 {
            bounds.get_mut(id as usize)?.include_run(left..end, y, east);
        }
        left = end;
    }
    Some(())
}

/// Passed by value. Only the active cells of a pooled grid are readable.
#[derive(Clone, Copy)]
#[repr(C)]
pub struct DofRasterShape {
    cells: i32,
    width: i32,
    height: i32,
}

impl DofRasterShape {
    fn valid(self) -> bool {
        let axis = 1..=65536;
        axis.contains(&self.width)
            && axis.contains(&self.height)
            && self.width.checked_mul(self.height) == Some(self.cells)
    }
}

/// # Safety
/// The caller pins a readable grid and an exclusive writable table of the stated
/// lengths for this call. Discard the table on any nonzero return.
#[no_mangle]
pub unsafe extern "C" fn dof_raster_bounds_v2(
    grid: *const u16,
    shape: DofRasterShape,
    table: *mut Extent,
    entries: i32,
) -> i32 {
    if !shape.valid() || !(1..=65536).contains(&entries) {
        return -1;
    }
    let cells = shape.cells;
    if !valid_slice(grid, cells) || !valid_slice(table, entries) {
        return -1;
    }
    if overlaps(grid, cells, table, entries) {
        return -1;
    }
    // SAFETY: checked lengths, alignment and non-overlap above. The caller owns both buffers.
    let grid = unsafe { std::slice::from_raw_parts(grid, cells as usize) };
    // SAFETY: the table is exclusively writable for this call and does not overlap the grid.
    let table = unsafe { std::slice::from_raw_parts_mut(table, entries as usize) };
    table.fill(Extent::default());
    for (y, row) in grid.chunks_exact(shape.width as usize).enumerate() {
        if scan_row(row, y, table).is_none() {
            return -2;
        }
    }
    0
}

#[cfg(test)]
mod tests {
    use super::*;

    fn reference_row(row: &[u16], y: usize, expected: &mut [Extent]) {
        for (x, &id) in row.iter().enumerate().filter(|(_, &id)| id != 0) {
            let cell = &mut expected[id as usize];
            if cell.present == 0 {
                cell.min_x = u16::MAX;
                cell.min_y = u16::MAX;
                cell.present = 1;
            }
            cell.min_x = cell.min_x.min(x as u16);
            cell.min_y = cell.min_y.min(y as u16);
            cell.max_x = cell.max_x.max(x as u16);
            cell.max_y = cell.max_y.max(y as u16);
            if x < 8 {
                cell.edges |= WEST;
            } else if x + 8 >= row.len() {
                cell.edges |= EAST;
            }
        }
    }

    #[test]
    fn runs_match_individual_cells_including_narrow_maps() {
        for w in [1, 7, 8, 9, 15, 16, 17, 47, 256, 65536] {
            let mut actual = [Extent::default(); 13];
            let mut expected = actual;
            for y in 0..15 {
                let row: Vec<_> = (0..w).map(|x| ((x / (1 + y) + y) % 13) as u16).collect();
                scan_row(&row, y, &mut actual).unwrap();
                reference_row(&row, y, &mut expected);
            }
            assert_eq!(actual, expected);
        }
    }

    #[test]
    fn rejects_bad_shapes_overlaps_and_short_tables() {
        let mut grid = [1u16; 10];
        let mut table = [Extent::default(); 2];
        let output = table.as_mut_ptr();
        let alias = grid.as_mut_ptr().cast::<Extent>();
        let src = grid.as_ptr();
        let shape = DofRasterShape {
            cells: 10,
            width: 5,
            height: 2,
        };
        let mismatch = DofRasterShape { height: 3, ..shape };
        // SAFETY: all non-null ranges are backed by the local arrays, alias rejected before slicing.
        unsafe {
            assert_eq!(dof_raster_bounds_v2(src, shape, output, 2), 0);
            assert_eq!((table[1].max_x, table[1].max_y), (4, 1));
            assert_eq!(dof_raster_bounds_v2(src, shape, alias, 2), -1);
            assert_eq!(dof_raster_bounds_v2(src, mismatch, output, 2), -1);
            assert_eq!(dof_raster_bounds_v2(src, shape, output, 1), -2);
            assert_eq!(
                dof_raster_bounds_v2(src, shape, std::ptr::null_mut(), 2),
                -1
            );
        }
    }
}
