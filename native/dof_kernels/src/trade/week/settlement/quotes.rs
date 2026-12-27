// SPDX-License-Identifier: GPL-3.0-only
use super::{
    Buyer, Delivery, Exception, Ledger, Queue, Seller, Supply, AGREEMENT, BLOCKED, MIN_ORDER, SEATS,
};

#[derive(Clone, Copy, Default)]
struct Quote {
    weight: f32,
    cut: f32,
}

#[derive(Default)]
pub(super) struct Quotes {
    seats: [Quote; SEATS],
    eligible: u32,
    best: usize,
    available: f32,
    blocked: f32,
}

impl Quotes {
    fn admit(&mut self, seat: usize, quote: Quote) {
        // The traversal is in seller order. Equal weights never displace
        // the earlier seat, including on the second and later purchases.
        if self.eligible == 0 || quote.weight > self.seats[self.best].weight {
            self.best = seat;
        }
        self.seats[seat] = quote;
        self.eligible |= 1 << seat;
    }

    fn next_best(&self) -> usize {
        let mut bits = self.eligible;
        let mut best = bits.trailing_zeros() as usize;
        bits &= bits - 1;
        while bits != 0 {
            let seat = bits.trailing_zeros() as usize;
            bits &= bits - 1;
            if self.seats[seat].weight > self.seats[best].weight {
                best = seat;
            }
        }
        best
    }

    pub(super) fn after_sanctions(&self, need: f32) -> Option<f32> {
        if !self.blocked.is_finite() || !self.available.is_finite() {
            return None;
        }
        if self.blocked <= MIN_ORDER {
            return Some(need);
        }
        let total = self.available + self.blocked;
        if !total.is_finite() {
            return None;
        }
        let share = self.blocked / total.max(MIN_ORDER);
        Some(need * (1. - 0.35 * share.clamp(0., 1.)))
    }

    pub(super) fn fill(
        mut self,
        mut need: f32,
        supply: &mut Supply,
        ledger: &mut Ledger<'_>,
    ) -> Option<f32> {
        while self.eligible != 0 && need > MIN_ORDER {
            let seat = self.best;
            let take = need.min(supply.remaining[seat]);
            let entry = ledger.entries.get_mut(ledger.used)?;
            *entry = Delivery {
                seat: seat as i32,
                volume: take,
                cut: self.seats[seat].cut,
            };
            ledger.used += 1;
            supply.debit(seat, take);
            need -= take;
            self.eligible &= !(1 << seat);
            // Each purchase either fills one buyer or empties one seller.
            // Thus the entire queue requires at most one extra search per
            // seller, and at most buyers + sellers delivery records.
            if need > MIN_ORDER && self.eligible != 0 {
                self.best = self.next_best();
            }
        }
        Some(need)
    }
}

impl Queue<'_> {
    pub(super) fn quotes(
        &self,
        buyer: &Buyer,
        controls: &[Exception],
        supply: &Supply,
    ) -> Option<Quotes> {
        let first = buyer.row as usize * self.frame.stride as usize;
        let row = &self.affinity[first..first + self.frame.stride as usize];
        let mut offers = Quotes::default();
        let mut bits = supply.active;
        while bits != 0 {
            let seat = bits.trailing_zeros() as usize;
            bits &= bits - 1;
            let seller = &self.sellers[seat];
            if seller.nation == buyer.nation {
                continue;
            }

            let raw = row[seller.column as usize];
            if !raw.is_finite() {
                return None;
            }
            let mut weight = raw;
            let mut cut = 0.;
            let mut access = buyer.access * seller.access;
            let bit = 1u32 << seat;
            if buyer.exceptions & bit != 0 {
                // Capacity can disappear before this buyer. Recover a sparse
                // record by its original seat even when earlier ones ran dry.
                let ix = (buyer.exceptions & (bit - 1)).count_ones() as usize;
                let control = controls.get(ix)?;
                if control.flags & BLOCKED != 0 {
                    offers.blocked += supply.remaining[seat] * control.blocked_reach;
                    continue;
                }
                if control.flags & AGREEMENT != 0 && weight > 0. {
                    cut = control.cut;
                    weight *= 1. + self.frame.partner_weight + self.frame.relief_weight * cut;
                }
                access *= control.preference;
            }
            // Negative raw scores require an explicit distance weight. If
            // a host cannot supply one, leave the entire batch to that host.
            if raw < 0. {
                return None;
            }
            weight *= access;
            if !weight.is_finite() {
                return None;
            }
            if weight <= MIN_ORDER {
                continue;
            }
            // Refusing a price does not remove that offer from the measure
            // of world capacity used to calculate the effect of sanctions.
            offers.available += supply.remaining[seat] * weight;
            if seller.accepts(buyer, self.frame.base_price) {
                offers.admit(seat, Quote { weight, cut });
            }
        }
        Some(offers)
    }
}

impl Seller {
    fn accepts(&self, buyer: &Buyer, base: f32) -> bool {
        if self.has_settings == 0 && buyer.has_settings == 0 {
            return true;
        }
        let multiple = self.price / base;
        !(buyer.max_price > MIN_ORDER && multiple > buyer.max_price
            || self.min_price > MIN_ORDER && multiple < self.min_price)
    }
}
