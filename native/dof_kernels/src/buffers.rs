// SPDX-License-Identifier: GPL-3.0-only
//! Shape and alias checks on host-owned slices. The caller still guarantees
//! that these ranges are allocated and pinned for the duration of a call.

pub(crate) fn valid_slice<T>(ptr: *const T, count: i32) -> bool {
    count > 0
        && !ptr.is_null()
        && ptr.is_aligned()
        && count as usize <= isize::MAX as usize / size_of::<T>()
        && (ptr as usize)
            .checked_add(count as usize * size_of::<T>())
            .is_some()
}

// Use only after validating both lengths. Even different buffer types may
// refer to overlapping bytes of a pooled host allocation.
pub(crate) fn overlaps<A, B>(a: *const A, n: i32, b: *const B, m: i32) -> bool {
    let begin_a = a as usize;
    let begin_b = b as usize;
    begin_a < begin_b + m as usize * size_of::<B>()
        && begin_b < begin_a + n as usize * size_of::<A>()
}

#[derive(Clone, Copy)]
pub(crate) struct Span(usize, usize);

impl Span {
    pub(crate) fn of<T>(ptr: *const T, count: i32) -> Option<Span> {
        if count == 0 {
            return Some(Span(0, 0));
        }
        if !valid_slice(ptr, count) {
            return None;
        }
        let start = ptr as usize;
        Some(Span(start, start + count as usize * size_of::<T>()))
    }
}

/// Read-only inputs may share storage. Scratch and output buffers may not.
pub(crate) fn separate(writes: &[Span], reads: &[Span]) -> bool {
    writes.iter().enumerate().all(|(i, a)| {
        reads
            .iter()
            .chain(&writes[..i])
            .all(|b| a.1 <= b.0 || b.1 <= a.0)
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn checks_alignment_lengths_and_overlapping_bytes() {
        let bytes = [0_u32; 8];
        let head = bytes.as_ptr();
        let a = Span::of(head, 4).unwrap();
        let b = Span::of(head.wrapping_add(4), 4).unwrap();
        let mid = Span::of(head.cast::<u8>().wrapping_add(15), 2).unwrap();
        let empty = Span::of(std::ptr::null::<u8>(), 0).unwrap();
        assert!(separate(&[a, b], &[empty]));
        assert!(separate(&[b], &[a, a]));
        assert!(!separate(&[mid], &[b]));
        assert!(!separate(&[a, mid], &[]));
        assert!(Span::of(head, -1).is_none());
        assert!(Span::of(std::ptr::null::<i32>(), 1).is_none());
        assert!(Span::of(head.cast::<u8>().wrapping_add(1).cast::<u32>(), 1).is_none());
        assert!(Span::of(std::ptr::without_provenance::<u8>(usize::MAX - 2), 3).is_none());
    }
}
