// SPDX-License-Identifier: GPL-3.0-only
use super::{overlaps, valid_slice, MIN_ORDER};

const SEATS: usize = 24;

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Offer {
    nation: i32,
    production: f32,
    demand: f32,
    export_access: f32,
    import_access: f32,
    ceiling: f32,
    reserve: f32,
    import_limit: f32,
    priority: f32,
}

impl Offer {
    fn valid(&self) -> bool {
        self.nation >= 0
            && self.production.is_finite()
            && self.demand.is_finite()
            && self.export_access.is_finite()
            && self.import_access.is_finite()
            && self.ceiling.is_finite()
            && self.reserve.is_finite()
            && self.import_limit.is_finite()
            && self.priority.is_finite()
    }

    fn exportable(&self, surplus: f32) -> f32 {
        surplus * self.export_access.clamp(0., 1.) * (1. - self.reserve.clamp(0., 1.))
    }

    fn importable(&self, gap: f32) -> f32 {
        gap.min(gap * self.import_access * self.ceiling) * self.import_limit.clamp(0., 1.)
    }
}

#[derive(Clone, Copy, Default)]
#[repr(C)]
struct Seller {
    nation: i32,
    capacity: f32,
}

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct OrderBook {
    sellers: [Seller; SEATS],
    seller_count: i32,
    buyer_count: i32,
    surplus: f32,
    pool: f32,
    ration: f32,
}

const _: () = assert!(size_of::<Offer>() == 36);
const _: () = assert!(size_of::<OrderBook>() == 212);

impl OrderBook {
    fn admit(&mut self, nation: i32, capacity: f32) {
        let n = self.seller_count as usize;
        if n == SEATS && self.sellers[n - 1].capacity >= capacity {
            return;
        }
        // Earlier countries keep their places at equal capacity, including
        // ties for the very last seat. Displace at most one exporter.
        let pos = self.sellers[..n].partition_point(|s| s.capacity >= capacity);
        let last = n.min(SEATS - 1);
        self.sellers.copy_within(pos..last, pos + 1);
        self.sellers[pos] = Seller { nation, capacity };
        self.seller_count = (last + 1) as i32;
    }

    fn finish(&mut self, weighted: f32) -> bool {
        for seller in &self.sellers[..self.seller_count as usize] {
            self.pool += seller.capacity;
        }
        self.ration = if weighted > self.pool && weighted > MIN_ORDER {
            self.pool / weighted
        } else {
            f32::INFINITY
        };
        self.surplus.is_finite() && self.pool.is_finite() && weighted.is_finite()
    }
}

fn prepare(offers: &[Offer], ids: &mut [i32], keys: &mut [f32]) -> Option<OrderBook> {
    let mut book = OrderBook::default();
    let mut weighted = 0.;
    for q in offers {
        if !q.valid() {
            return None;
        }
        let balance = q.production - q.demand;
        if !balance.is_finite() {
            return None;
        }
        if balance > 0. {
            book.surplus += balance;
            let amount = q.exportable(balance);
            if amount > MIN_ORDER {
                book.admit(q.nation, amount);
            }
        } else if balance < 0. {
            let need = q.importable(-balance);
            if need > MIN_ORDER {
                let key = -need * q.priority.max(MIN_ORDER);
                let rank = book.buyer_count as usize;
                ids[rank] = q.nation;
                keys[rank] = key;
                weighted -= key;
                book.buyer_count += 1;
            }
        }
    }
    book.finish(weighted).then_some(book)
}

/// Compute export reserves, importer limits, weighted bids, the ordered
/// seller pool and rationing in one pass over the active quotes for a good.
/// The original managed key sort still owns the ordering of equal bids.
///
/// # Safety
/// All buffers must be initialized, aligned and disjoint. The host supplies
/// count offers, capacity buyer IDs and keys, and one writable order book.
/// On error only the scratch ID/key prefixes can have been written.
#[no_mangle]
pub unsafe extern "C" fn dof_trade_offers_v1(
    offers: *const Offer,
    count: i32,
    buyer_ids: *mut i32,
    buyer_keys: *mut f32,
    capacity: i32,
    output: *mut OrderBook,
) -> i32 {
    if capacity < count
        || !valid_slice(offers, count)
        || !valid_slice(buyer_ids, count)
        || !valid_slice(buyer_keys, count)
        || !valid_slice(output, 1)
        || overlaps(offers, count, buyer_ids, count)
        || overlaps(offers, count, buyer_keys, count)
        || overlaps(buyer_ids, count, buyer_keys, count)
        || overlaps(offers, count, output, 1)
        || overlaps(buyer_ids, count, output, 1)
        || overlaps(buyer_keys, count, output, 1)
    {
        return -1;
    }

    // SAFETY: host guarantees exclusive storage. Only the checked prefixes
    // are used, even if an earlier market needed larger buffers.
    let offers = unsafe { std::slice::from_raw_parts(offers, count as usize) };
    let ids = unsafe { std::slice::from_raw_parts_mut(buyer_ids, count as usize) };
    let keys = unsafe { std::slice::from_raw_parts_mut(buyer_keys, count as usize) };
    let Some(book) = prepare(offers, ids, keys) else {
        return -2;
    };
    unsafe { output.write(book) };
    0
}

#[cfg(test)]
mod tests {
    use super::*;

    fn quote(nation: i32, balance: f32) -> Offer {
        Offer {
            nation,
            production: balance.max(0.),
            demand: (-balance).max(0.),
            export_access: 1.,
            import_access: 1.,
            ceiling: 1.,
            import_limit: 1.,
            priority: 1.,
            reserve: 0.,
        }
    }

    #[test]
    fn stable_last_seat_and_late_exporter() {
        let mut rows: Vec<_> = (0..27).map(|id| quote(id, 1.)).collect();
        rows[26].production = 2.;
        let result = prepare(&rows, &mut [0; 27], &mut [0.; 27]).unwrap();
        assert_eq!(result.seller_count, 24);
        assert_eq!(result.sellers[0].nation, 26);
        assert_eq!(result.sellers[1].nation, 0);
        assert_eq!(result.sellers[23].nation, 22);
        assert_eq!(result.surplus, 28.);
        assert_eq!(result.pool, 25.);
        assert_eq!(result.ration, f32::INFINITY);
    }

    #[test]
    fn ration_uses_authoritative_unsorted_buyer_sum() {
        let mut rows = [
            quote(3, -8.),
            quote(1, 4.),
            quote(4, -2.),
            quote(5, -0.0001),
        ];
        rows[0].import_access = 2.;
        rows[0].import_limit = 0.5;
        rows[1].export_access = 2.;
        rows[1].reserve = 0.25;
        rows[2].priority = 2.;
        let mut ids = [-1; 4];
        let mut keys = [0.; 4];
        let result = prepare(&rows, &mut ids, &mut keys).unwrap();
        assert_eq!(result.buyer_count, 2);
        assert_eq!(ids, [3, 4, -1, -1]);
        assert_eq!(keys, [-4., -4., 0., 0.]);
        assert_eq!(result.pool, 3.);
        assert_eq!(result.ration, 3. / 8.);
    }

    #[test]
    fn overlapping_keys_and_ids_fail_without_writes() {
        let rows = [quote(1, -3.), quote(2, 9.)];
        let mut result = OrderBook::default();
        let mut shared = [123_i32; 4];
        let ptr = shared.as_mut_ptr();
        let rc = unsafe {
            dof_trade_offers_v1(rows.as_ptr(), 2, ptr, ptr.add(1).cast(), 2, &mut result)
        };
        assert_eq!(rc, -1);
        assert_eq!(shared, [123_i32; 4]);
    }

    #[test]
    fn damaged_book_is_not_published() {
        let bad = quote(1, 1.);
        let rows = [
            bad,
            Offer {
                demand: f32::NAN,
                ..bad
            },
        ];
        let mut result = OrderBook {
            pool: 123.,
            ..Default::default()
        };
        let mut ids = [0; 2];
        let mut keys = [0.; 2];
        for (len, expected) in [(1, -1), (2, -2)] {
            let rc = unsafe {
                dof_trade_offers_v1(
                    rows.as_ptr(),
                    2,
                    ids.as_mut_ptr(),
                    keys.as_mut_ptr(),
                    len,
                    &mut result,
                )
            };
            assert_eq!(rc, expected);
            assert_eq!(result.pool, 123.);
        }
    }
}
