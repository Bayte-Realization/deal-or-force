// SPDX-License-Identifier: GPL-3.0-only
//! Consume the tile labels while the sea graph is being built. Until the
//! connected basins are known a shore can face either a pond or open water.
use super::{SeaGraph, COLS, MAX_NODES, ROWS};

// Side order must match FindHarbours when several coasts are equally close.
const EAST: u32 = 0;
const WEST: u32 = 1;
const NORTH: u32 = 2;
const SOUTH: u32 = 3;

#[derive(Default)]
pub(super) struct Coast {
    // Land pixel and (water node << 2 | side). Bounded to 8 MiB even for a
    // checkerboard mod. Exceeding the limit falls back to the managed scan.
    edges: Vec<(u32, u32)>,
}

impl Coast {
    #[inline]
    fn contact(&mut self, land: usize, water: i32, side: u32) -> Option<()> {
        if water >= 0 {
            if self.edges.len() >= MAX_NODES {
                return None;
            }
            self.edges.push((land as u32, (water as u32) << 2 | side));
        }
        Some(())
    }

    #[inline]
    pub(super) fn horizontal(&mut self, left: usize, a: i32, right: usize, b: i32) -> Option<()> {
        if a < 0 {
            self.contact(left, b, EAST)
        } else if b < 0 {
            self.contact(right, a, WEST)
        } else {
            Some(())
        }
    }

    #[inline]
    pub(super) fn vertical(&mut self, lower: usize, width: usize, a: i32, b: i32) -> Option<()> {
        if a < 0 {
            self.contact(lower - width, b, SOUTH)
        } else if b < 0 {
            self.contact(lower, a, NORTH)
        } else {
            Some(())
        }
    }

    pub(super) fn interior(
        &mut self,
        labels: &[i32],
        origin: usize,
        stride: usize,
        w: usize,
        h: usize,
    ) -> Option<()> {
        if !labels[..w * h].contains(&i32::MIN) {
            return Some(());
        }
        for y in 0..h {
            for x in 0..w {
                let at = y * w + x;
                if labels[at] >= 0 {
                    continue;
                }
                let land = origin + y * stride + x;
                if x + 1 < w {
                    self.contact(land, labels[at + 1], EAST)?;
                }
                if x > 0 {
                    self.contact(land, labels[at - 1], WEST)?;
                }
                if y > 0 {
                    self.contact(land, labels[at - w], NORTH)?;
                }
                if y + 1 < h {
                    self.contact(land, labels[at + w], SOUTH)?;
                }
            }
        }
        Some(())
    }

    // The managed algorithm retries a pond-facing province using the closest
    // open basin. Filtering the candidates first gives the same ordering.
    pub(super) fn assign(
        self,
        graph: &SeaGraph,
        raster: &[u16],
        width: usize,
        ports: HarbourTables<'_>,
    ) -> Option<()> {
        let height = raster.len() / width;
        let mut best = vec![(i64::MAX, usize::MAX, u32::MAX, u32::MAX); ports.centres.len()];
        ports.pixels.fill(-1);
        ports.nodes.fill(-1);
        for (land, packed) in self.edges {
            let pixel = land as usize;
            let province = raster[pixel] as usize;
            if province == 0 || province >= best.len() || ports.water[province] != 0 {
                continue;
            }
            let node = (packed >> 2) as usize;
            if graph.sizes[graph.basin[node] as usize] < ports.minimum {
                continue;
            }
            let (x, y) = (pixel % width, pixel / width);
            let cell = (y * ROWS / height) * COLS + x * COLS / width;
            // The original scan never visits an entirely dry land tile, even
            // when a water cell across the tile boundary touches its shore.
            if graph.first[cell] == graph.first[cell + 1] {
                continue;
            }
            let centre = ports.centres[province] as i64;
            if centre < -1 || centre >= raster.len() as i64 {
                return None;
            }
            let dx = (x as i64 - centre % width as i64).abs();
            let dx = dx.min(width as i64 - dx);
            let dy = y as i64 - centre / width as i64;
            let side = packed & 3;
            let rank = (dx * dx + dy * dy, cell, land, side);
            if rank >= best[province] {
                continue;
            }
            best[province] = rank;
            ports.pixels[province] = match side {
                EAST => y * width + (x + 1) % width,
                WEST => y * width + (x + width - 1) % width,
                NORTH => pixel - width,
                _ => pixel + width,
            } as i32;
            ports.nodes[province] = node as i32;
        }
        Some(())
    }
}

pub(super) struct HarbourTables<'a> {
    pub(super) centres: &'a [i32],
    pub(super) water: &'a [u8],
    pub(super) pixels: &'a mut [i32],
    pub(super) nodes: &'a mut [i32],
    pub(super) minimum: i32,
}
