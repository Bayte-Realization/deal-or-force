// SPDX-License-Identifier: GPL-3.0-only
//! Clear one ordinary queue after guaranteed deliveries have been debited.
//! The caller lends a slice of the existing affinity matrix, with sparse
//! bilateral exceptions. Buyer order is authoritative, even at equal priority.

use super::MIN_ORDER;

mod bridge;
mod quotes;
#[cfg(test)]
mod tests;

const SEATS: usize = 24;
const MAX_BUYERS: i32 = 96;
const AGREEMENT: u32 = 1;
const BLOCKED: u32 = 2;

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Frame {
    buyers: i32,
    sellers: i32,
    stride: i32,
    cells: i32,
    exceptions: i32,
    deliveries: i32,
    ration: f32,
    alert_factor: f32,
    grey_access: f32,
    world_access: f32,
    partner_weight: f32,
    relief_weight: f32,
    base_price: f32,
}

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Buyer {
    nation: i32,
    row: i32,
    exceptions: u32,
    has_settings: u32,
    production: f32,
    demand: f32,
    access: f32,
    ceiling: f32,
    limit: f32,
    guaranteed: f32,
    priority: f32,
    max_price: f32,
}

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Seller {
    nation: i32,
    column: i32,
    has_settings: u32,
    price: f32,
    min_price: f32,
    access: f32,
    capacity: f32,
}

/// One entry per set bit of Buyer.exceptions in increasing seat order.
/// A treaty with zero relief still confers its partner preference.
#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Exception {
    flags: u32,
    preference: f32,
    cut: f32,
    blocked_reach: f32,
}

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Receipt {
    delivery_end: i32,
    grey: f32,
}

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Delivery {
    seat: i32,
    volume: f32,
    cut: f32,
}

const _: () = assert!(size_of::<Frame>() == 52);
const _: () = assert!(size_of::<Buyer>() == 48);
const _: () = assert!(size_of::<Seller>() == 28);
const _: () = assert!(size_of::<Exception>() == 16);
const _: () = assert!(size_of::<Receipt>() == 8);
const _: () = assert!(size_of::<Delivery>() == 12);

struct Queue<'a> {
    frame: &'a Frame,
    buyers: &'a [Buyer],
    sellers: &'a [Seller],
    affinity: &'a [f32],
    exceptions: &'a [Exception],
}

struct Supply {
    remaining: [f32; SEATS],
    active: u32,
}

impl Supply {
    fn open(sellers: &[Seller]) -> Self {
        let mut pool = Self {
            remaining: [0.; SEATS],
            active: 0,
        };
        for (seat, seller) in sellers.iter().enumerate() {
            pool.remaining[seat] = seller.capacity;
            if seller.capacity > MIN_ORDER {
                pool.active |= 1 << seat;
            }
        }
        pool
    }

    fn debit(&mut self, seat: usize, volume: f32) {
        self.remaining[seat] -= volume;
        if self.remaining[seat] <= MIN_ORDER {
            self.active &= !(1 << seat);
        }
    }
}

struct Ledger<'a> {
    entries: &'a mut [Delivery],
    used: usize,
}

impl Queue<'_> {
    fn clear(&self, receipts: &mut [Receipt], deliveries: &mut [Delivery]) -> Option<i32> {
        if !self.valid() || receipts.len() < self.buyers.len() {
            return None;
        }
        let mut ledger = Ledger {
            entries: deliveries,
            used: 0,
        };
        let mut supply = Supply::open(self.sellers);
        let mut cursor = 0;
        for (buyer, receipt) in self.buyers.iter().zip(receipts) {
            let end = cursor + buyer.exceptions.count_ones() as usize;
            let controls = self.exceptions.get(cursor..end)?;
            cursor = end;
            let need = buyer.shortfall()?;
            // A negative sentinel means there is no grey-market write at all.
            let grey = if need <= MIN_ORDER {
                -1.
            } else {
                let offers = self.quotes(buyer, controls, &supply)?;
                let target = offers.after_sanctions(need)? * self.frame.alert_factor;
                let requested = buyer.rationed(target, self.frame.ration)?;
                let left = offers.fill(requested, &mut supply, &mut ledger)?;
                self.frame.grey(target, requested, left)?
            };
            *receipt = Receipt {
                delivery_end: ledger.used as i32,
                grey,
            };
        }
        (cursor == self.exceptions.len()).then_some(ledger.used as i32)
    }

    fn valid(&self) -> bool {
        let f = self.frame;
        if !f.valid()
            || self.sellers.len() != f.sellers as usize
            || self.buyers.len() != f.buyers as usize
            || self.affinity.len() != f.cells as usize
            || self.exceptions.len() != f.exceptions as usize
        {
            return false;
        }
        let rows = f.cells / f.stride;
        self.buyers.iter().all(|b| b.valid(rows, f.sellers))
            && self.sellers.iter().all(|s| s.valid(f.stride))
            && self.exceptions.iter().all(Exception::valid)
    }
}

impl Frame {
    fn valid(&self) -> bool {
        (1..=MAX_BUYERS).contains(&self.buyers)
            && (1..=SEATS as i32).contains(&self.sellers)
            && self.stride >= self.sellers
            && self.cells >= self.stride
            && self.cells % self.stride == 0
            && (0..=self.buyers * self.sellers).contains(&self.exceptions)
            && self.deliveries >= self.buyers + self.sellers
            && (self.ration.is_finite() || self.ration == f32::INFINITY)
            && self.alert_factor.is_finite()
            && self.grey_access.is_finite()
            && self.world_access.is_finite()
            && self.partner_weight.is_finite()
            && self.relief_weight.is_finite()
            && self.base_price.is_finite()
            && self.base_price >= MIN_ORDER
    }

    fn grey(&self, target: f32, requested: f32, left: f32) -> Option<f32> {
        // Preserve the host's subtraction order. In particular, unmet need
        // includes the part that was rationed before meeting any seller.
        let missing = (target - (requested - left)).max(0.);
        if missing <= MIN_ORDER {
            return Some(-1.);
        }
        let grey = missing * self.grey_access * self.world_access;
        grey.is_finite().then(|| grey.clamp(0., missing))
    }
}

impl Buyer {
    fn valid(&self, rows: i32, sellers: i32) -> bool {
        self.nation >= 0
            && (0..rows).contains(&self.row)
            && self.exceptions >> sellers == 0
            && self.has_settings <= 1
            && self.production.is_finite()
            && self.demand.is_finite()
            && self.access.is_finite()
            && self.ceiling.is_finite()
            && self.limit.is_finite()
            && self.guaranteed.is_finite()
            && self.priority.is_finite()
            && self.max_price.is_finite()
    }

    fn shortfall(&self) -> Option<f32> {
        let gap = (self.demand - self.production).max(0.);
        let capped = gap * self.access * self.ceiling;
        let need = gap.min(capped) * self.limit.clamp(0., 1.) - self.guaranteed;
        (gap.is_finite() && capped.is_finite() && need.is_finite()).then_some(need)
    }

    fn rationed(&self, target: f32, ratio: f32) -> Option<f32> {
        if !target.is_finite() {
            return None;
        }
        if !ratio.is_finite() {
            return Some(target);
        }
        let weighted = target * self.priority.max(MIN_ORDER) * ratio;
        weighted.is_finite().then(|| target.min(weighted))
    }
}

impl Seller {
    fn valid(&self, stride: i32) -> bool {
        self.nation >= 0
            && (0..stride).contains(&self.column)
            && self.has_settings <= 1
            && self.price.is_finite()
            && self.min_price.is_finite()
            && self.access.is_finite()
            && self.capacity.is_finite()
    }
}

impl Exception {
    fn valid(&self) -> bool {
        self.flags & !(AGREEMENT | BLOCKED) == 0
            && self.preference.is_finite()
            && self.cut.is_finite()
            && self.blocked_reach.is_finite()
    }
}
