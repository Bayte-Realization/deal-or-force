// SPDX-License-Identifier: GPL-3.0-only
//! A census over the existing population columns in logical (not physical) order.
//! String aliases, homeland rules and map indices stay with the caller.

#[repr(C)]
#[derive(Default, Copy, Clone, Debug, PartialEq, Eq)]
pub struct CultureCount {
    pub(crate) people: i64,
    pub(crate) largest: i64,
    pub(crate) slot: i32,
    pub(crate) reserved: i32,
}

fn census(
    offsets: &[i32],
    lengths: &[i32],
    ids: &[u16],
    sizes: &[i64],
    counts: &mut [CultureCount],
    order: &mut [u16],
) -> i32 {
    // Validate the entire packet before touching either output. A moved slot can
    // have a lower offset than its predecessor, and holes can contain old data.
    for (&offset, &length) in offsets.iter().zip(lengths) {
        if offset < 0
            || length < 0
            || offset as usize > ids.len()
            || length as usize > ids.len() - offset as usize
        {
            return -1;
        }
    }

    counts.fill(CultureCount::default());
    let mut seen = 0;
    for (slot, (&offset, &length)) in offsets.iter().zip(lengths).enumerate() {
        let start = offset as usize;
        let end = start + length as usize;
        for (&raw, &size) in ids[start..end].iter().zip(&sizes[start..end]) {
            if size <= 0 {
                continue;
            }
            let id = if (raw as usize) < counts.len() {
                raw
            } else {
                0
            };
            let tally = &mut counts[id as usize];
            tally.people = tally.people.wrapping_add(size);
            if size > tally.largest {
                if tally.largest == 0 {
                    order[seen] = id;
                    seen += 1;
                }
                tally.largest = size;
                tally.slot = slot as i32;
            }
        }
    }
    seen as i32
}

/// Returns the number of distinct IDs in order, or -1 on invalid dimensions.
///
/// # Safety
/// Caller pins aligned valid arrays for this call. Each input pair contains
/// slots or rows elements, respectively. Both outputs contain capacity elements,
/// are exclusively writable and do not alias any other array.
#[no_mangle]
pub unsafe extern "C" fn dof_culture_counts_v1(
    slots: i32,
    offsets: *const i32,
    lengths: *const i32,
    rows: i32,
    ids: *const u16,
    sizes: *const i64,
    capacity: i32,
    counts: *mut CultureCount,
    order: *mut u16,
) -> i32 {
    if slots <= 0
        || rows <= 0
        || !(1..=65536).contains(&capacity)
        || offsets.is_null()
        || lengths.is_null()
        || ids.is_null()
        || sizes.is_null()
        || counts.is_null()
        || order.is_null()
        || slots as usize > isize::MAX as usize / 4
        || rows as usize > isize::MAX as usize / 8
    {
        return -1;
    }
    use std::slice::{from_raw_parts, from_raw_parts_mut};
    unsafe {
        census(
            from_raw_parts(offsets, slots as usize),
            from_raw_parts(lengths, slots as usize),
            from_raw_parts(ids, rows as usize),
            from_raw_parts(sizes, rows as usize),
            from_raw_parts_mut(counts, capacity as usize),
            from_raw_parts_mut(order, capacity as usize),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn rejects_late_bad_slot_before_modifying_outputs() {
        let mut counts = [CultureCount {
            people: 7,
            ..Default::default()
        }];
        let mut order = [19];
        for (off, len) in [(-1, 0), (1, -1), (2, 0), (1, i32::MAX)] {
            assert_eq!(
                census(&[0, off], &[1, len], &[0], &[1], &mut counts, &mut order),
                -1
            );
            assert_eq!((counts[0].people, order[0]), (7, 19));
        }
    }
    #[test]
    fn relocated_slots_preserve_order_ties_and_wrapping_sums() {
        assert_eq!(std::mem::size_of::<CultureCount>(), 24);
        let mut counts = [CultureCount::default(); 2];
        let mut order = [0; 2];
        assert_eq!(
            census(
                &[3, 0],
                &[2, 2],
                &[1, 0, 1, 1, 7],
                &[5, 1, 999, 5, i64::MAX],
                &mut counts,
                &mut order
            ),
            2
        );
        assert_eq!(order, [1, 0]);
        assert_eq!((counts[1].people, counts[1].slot), (10, 0));
        assert_eq!(counts[0].people, i64::MIN);
    }
}
