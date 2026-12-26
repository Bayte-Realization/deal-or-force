// SPDX-License-Identifier: GPL-3.0-only
use super::{overlaps, valid_slice};

const BLOCKED: u8 = 1;
const BORDER: u8 = 2;
const ALLIED: u8 = 4;
const RIVAL: u8 = 8;
const UNUSED: u8 = 16;

#[derive(Clone, Copy)]
#[repr(C)]
pub struct Endpoint {
    slot: i32,
    reach: f32,
    customs: u64,
}

#[derive(Clone, Copy)]
#[repr(C)]
pub struct Frame {
    rows: i32,
    columns: i32,
    distance_stride: i32,
    distance_len: i32,
    flag_len: i32,
    score_len: i32,
    inside: f32,
    outside: f32,
    half_reach: f32,
}

const _: () = assert!(size_of::<Endpoint>() == 16);
const _: () = assert!(size_of::<Frame>() == 36);

impl Frame {
    fn dimensions(&self) -> Option<i32> {
        if self.rows <= 0 || self.columns <= 0 || self.distance_stride <= 0 {
            return None;
        }
        let pairs = self.rows.checked_mul(self.columns)?;
        if self.flag_len < pairs || self.score_len < pairs {
            return None;
        }
        if !self.inside.is_finite() || !self.outside.is_finite() || !(self.half_reach > 0.) {
            return None;
        }
        Some(pairs)
    }

    fn scores(
        &self,
        buyers: &[Endpoint],
        sellers: &[Endpoint],
        distances: &[f32],
        flags: &[u8],
        values: &mut [f32],
    ) -> bool {
        let stride = self.distance_stride as usize;
        if sellers
            .iter()
            .any(|s| s.slot as usize >= stride || !s.reach.is_finite())
        {
            return false;
        }
        let width = sellers.len();
        for (i, buyer) in buyers.iter().enumerate() {
            if buyer.slot as usize >= distances.len() / stride || !buyer.reach.is_finite() {
                return false;
            }
            let start = buyer.slot as usize * stride;
            let km = &distances[start..start + stride];
            let row = i * width;
            for (j, seller) in sellers.iter().enumerate() {
                let bits = flags[row + j];
                let score = &mut values[row + j];
                if bits & UNUSED != 0 {
                    *score = 0.;
                } else if bits & BLOCKED != 0 {
                    *score = -1.;
                } else {
                    *score = self.affinity(buyer, seller, *score, bits, km[seller.slot as usize]);
                }
            }
        }
        true
    }

    // Preserve the game's order of single-precision products. In particular
    // distance and the endpoints' mean reach form one term before applying it.
    fn affinity(
        &self,
        buyer: &Endpoint,
        seller: &Endpoint,
        opinion: f32,
        bits: u8,
        km: f32,
    ) -> f32 {
        let mut score = (1. + opinion / 160.).clamp(0.35, 1.65);
        if bits & ALLIED != 0 {
            score *= 1.30;
        } else if bits & RIVAL != 0 {
            score *= 0.68;
        }
        if buyer.customs != 0 {
            score *= if buyer.customs & seller.customs != 0 {
                self.inside
            } else {
                self.outside
            };
        }
        if bits & BORDER == 0 {
            let span = km / self.half_reach;
            let falloff = 1. / (1. + span * span);
            let reach = (buyer.reach + seller.reach) * 0.5;
            score *= falloff * reach;
        }
        score
    }
}

/// A contiguous slice of active buyer rows. The caller packs opinions into
/// the output matrix. The kernel replaces them with normalized affinities.
///
/// # Safety
/// The frame and all arrays must be initialized and aligned for the indicated
/// element counts. Each call owns its output rows exclusively; all input arrays
/// must be disjoint from those rows. On failure regenerate the entire slice.
#[no_mangle]
pub unsafe extern "C" fn dof_trade_affinity_slice_v1(
    frame: *const Frame,
    buyers: *const Endpoint,
    sellers: *const Endpoint,
    distances: *const f32,
    flags: *const u8,
    values: *mut f32,
) -> i32 {
    if !valid_slice(frame, 1) {
        return -1;
    }
    let frame = unsafe { &*frame };
    let Some(pairs) = frame.dimensions() else {
        return -1;
    };
    if !valid_slice(buyers, frame.rows)
        || !valid_slice(sellers, frame.columns)
        || !valid_slice(distances, frame.distance_len)
        || !valid_slice(flags, pairs)
        || !valid_slice(values, pairs)
        || overlaps(frame as *const Frame, 1, values, pairs)
        || overlaps(buyers, frame.rows, values, pairs)
        || overlaps(sellers, frame.columns, values, pairs)
        || overlaps(distances, frame.distance_len, values, pairs)
        || overlaps(flags, pairs, values, pairs)
    {
        return -1;
    }

    // SAFETY: see the per-slice ownership contract above. Counts were checked
    // before constructing the borrows. No pointer survives the call.
    let buyers = unsafe { std::slice::from_raw_parts(buyers, frame.rows as usize) };
    let sellers = unsafe { std::slice::from_raw_parts(sellers, frame.columns as usize) };
    let km = unsafe { std::slice::from_raw_parts(distances, frame.distance_len as usize) };
    let mask = unsafe { std::slice::from_raw_parts(flags, pairs as usize) };
    let out = unsafe { std::slice::from_raw_parts_mut(values, pairs as usize) };
    if frame.scores(buyers, sellers, km, mask, out) {
        0
    } else {
        -2
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn frame() -> Frame {
        Frame {
            rows: 1,
            columns: 5,
            distance_stride: 5,
            distance_len: 5,
            flag_len: 5,
            score_len: 5,
            inside: 1.2,
            outside: 0.75,
            half_reach: 4200.,
        }
    }

    #[test]
    fn customs_borders_stance_and_blocking_are_independent() {
        let f = frame();
        let buyer = Endpoint {
            slot: 0,
            reach: 0.25,
            customs: 8,
        };
        let mut sellers = [Endpoint {
            slot: 1,
            reach: 0.75,
            customs: 16,
        }; 5];
        sellers[1].customs |= 8;
        let mut values = [0., 80., -1000., 0., 10.];
        assert!(f.scores(
            &[buyer],
            &sellers,
            &[4200.; 5],
            &[UNUSED, BORDER | ALLIED, RIVAL, 0, BLOCKED | BORDER],
            &mut values
        ));
        assert_eq!(
            values,
            [
                0.,
                1.5 * 1.30 * 1.2,
                0.35 * 0.68 * 0.75 * 0.25,
                0.75 * 0.25,
                -1.
            ]
        );
    }

    #[test]
    fn unsafe_dimensions_are_rejected_before_borrow() {
        let f = frame();
        assert_eq!(Frame { score_len: 4, ..f }.dimensions(), None);
        assert_eq!(
            Frame {
                rows: i32::MAX,
                ..f
            }
            .dimensions(),
            None
        );
        let rc = unsafe {
            dof_trade_affinity_slice_v1(
                &f,
                std::ptr::null(),
                std::ptr::null(),
                std::ptr::null(),
                std::ptr::null(),
                std::ptr::null_mut(),
            )
        };
        assert_eq!(rc, -1);
    }
}
