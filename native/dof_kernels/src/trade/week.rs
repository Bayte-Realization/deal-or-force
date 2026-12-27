// SPDX-License-Identifier: GPL-3.0-only
//! A commodity's ordinary order book and the transport/diplomacy scores for
//! sellers that a buyer can actually meet. All storage belongs to this call.
//! The campaign processes supply guarantees and materializes routes itself.

mod affinity;
mod offers;
mod settlement;

const MIN_ORDER: f32 = 0.0001;

fn valid_slice<T>(ptr: *const T, count: i32) -> bool {
    count > 0
        && !ptr.is_null()
        && ptr.is_aligned()
        && count as usize <= isize::MAX as usize / std::mem::size_of::<T>()
        && (ptr as usize)
            .checked_add(count as usize * size_of::<T>())
            .is_some()
}

// Use only after validating both lengths. Even different buffer types may
// refer to overlapping bytes of a pooled host allocation.
fn overlaps<A, B>(a: *const A, n: i32, b: *const B, m: i32) -> bool {
    let begin_a = a as usize;
    let begin_b = b as usize;
    begin_a < begin_b + m as usize * size_of::<B>()
        && begin_b < begin_a + n as usize * size_of::<A>()
}
