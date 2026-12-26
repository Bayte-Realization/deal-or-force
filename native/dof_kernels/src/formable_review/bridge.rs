// SPDX-License-Identifier: GPL-3.0-only
use super::{Cabinet, Catalogue, Founder, Holding, Project};
use std::ops::Range;

pub(super) fn extent<T>(ptr: *const T, count: i32) -> Option<Range<usize>> {
    if count <= 0 || ptr.is_null() || !ptr.is_aligned() {
        return None;
    }
    let bytes = (count as usize).checked_mul(size_of::<T>())?;
    if bytes > isize::MAX as usize {
        return None;
    }
    let start = ptr as usize;
    Some(start..start.checked_add(bytes)?)
}

// The only writable data is a result or scratch slice. Never allow it
// to overwrite an input, including a region list with a different stride.
pub(super) unsafe fn input<'a, T>(
    ptr: *const T,
    count: i32,
    output: &Range<usize>,
) -> Option<&'a [T]> {
    if count == 0 {
        return Some(&[]);
    }
    let bytes = extent(ptr, count)?;
    if bytes.start < output.end && output.start < bytes.end {
        return None;
    }
    Some(unsafe { std::slice::from_raw_parts(ptr, count as usize) })
}

/// # Safety
/// The caller keeps each declared input slice initialized and readable and
/// the result writable exclusively until this call returns. No address is kept.
/// A negative count invalidates the entire result, including any prefix.
#[no_mangle]
pub unsafe extern "C" fn dof_formable_review_v1(
    cabinet: *const Cabinet,
    projects: *const Project,
    selectors: *const i32,
    regions: *const u16,
    facts: *const i32,
    holdings: *const Holding,
    result: *mut i32,
    capacity: i32,
) -> i32 {
    let run = || -> Option<i32> {
        let out = extent(result, capacity)?;
        let c = unsafe { input(cabinet, 1, &out)? }.first()?;
        if c.project_count <= 0
            || c.project_count > capacity
            || c.history_end < 0
            || c.history_end > c.fact_count
        {
            return None;
        }
        let catalogue = Catalogue {
            projects: unsafe { input(projects, c.project_count, &out)? },
            selectors: unsafe { input(selectors, c.selector_count, &out)? },
            regions: unsafe { input(regions, c.region_count, &out)? },
        };
        let facts = unsafe { input(facts, c.fact_count, &out)? };
        let (history, identities) = facts.split_at(c.history_end as usize);
        let founder = Founder {
            cabinet: c,
            history,
            identities,
            holdings: unsafe { input(holdings, c.holding_count, &out)? },
        };
        let output = unsafe { std::slice::from_raw_parts_mut(result, capacity as usize) };
        catalogue.review(founder, output)
    };
    run().unwrap_or(-1)
}
