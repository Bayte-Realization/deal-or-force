// SPDX-License-Identifier: GPL-3.0-only
use super::super::{overlaps, valid_slice};
use super::{Buyer, Delivery, Exception, Frame, Queue, Receipt, Seller};

struct Output {
    receipts: *mut Receipt,
    deliveries: *mut Delivery,
    buyers: i32,
    capacity: i32,
}

impl Output {
    fn valid(&self) -> bool {
        valid_slice(self.receipts, self.buyers)
            && valid_slice(self.deliveries, self.capacity)
            && !overlaps(self.receipts, self.buyers, self.deliveries, self.capacity)
    }

    fn disjoint<T>(&self, ptr: *const T, count: i32) -> bool {
        !overlaps(ptr, count, self.receipts, self.buyers)
            && !overlaps(ptr, count, self.deliveries, self.capacity)
    }

    unsafe fn input<'a, T>(&self, ptr: *const T, count: i32) -> Option<&'a [T]> {
        if count == 0 {
            return Some(&[]);
        }
        if !valid_slice(ptr, count) || !self.disjoint(ptr, count) {
            return None;
        }
        Some(unsafe { std::slice::from_raw_parts(ptr, count as usize) })
    }

    unsafe fn clear(self, queue: Queue<'_>) -> Option<i32> {
        let receipts =
            unsafe { std::slice::from_raw_parts_mut(self.receipts, self.buyers as usize) };
        let sales =
            unsafe { std::slice::from_raw_parts_mut(self.deliveries, self.capacity as usize) };
        queue.clear(receipts, sales)
    }
}

/// # Safety
/// Keep the frame and all nonempty input slices readable and initialized
/// for the specified counts. Provide exclusive writable scratch for one
/// receipt per buyer and at least buyers + sellers deliveries. No address
/// is retained. Ignore both output arrays when the return value is negative.
#[no_mangle]
pub unsafe extern "C" fn dof_trade_settlement_v1(
    frame: *const Frame,
    buyers: *const Buyer,
    sellers: *const Seller,
    affinity: *const f32,
    exceptions: *const Exception,
    receipts: *mut Receipt,
    deliveries: *mut Delivery,
) -> i32 {
    if !valid_slice(frame, 1) {
        return -1;
    }
    let f = unsafe { frame.read() };
    let out = Output {
        receipts,
        deliveries,
        buyers: f.buyers,
        capacity: f.deliveries,
    };
    if !f.valid() || !out.valid() || !out.disjoint(frame, 1) {
        return -1;
    }
    let run = || -> Option<i32> {
        let queue = Queue {
            frame: &f,
            buyers: unsafe { out.input(buyers, f.buyers)? },
            sellers: unsafe { out.input(sellers, f.sellers)? },
            affinity: unsafe { out.input(affinity, f.cells)? },
            exceptions: unsafe { out.input(exceptions, f.exceptions)? },
        };
        unsafe { out.clear(queue) }
    };
    run().unwrap_or(-1)
}
