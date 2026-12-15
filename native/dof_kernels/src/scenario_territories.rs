// SPDX-License-Identifier: GPL-3.0-only
/// Group province IDs by owner, in the same increasing order as the C# export.
/// The province table has a sentinel at index zero. Unknown owners are skipped.
///
/// # Safety
/// All buffers must be aligned, non-overlapping and valid for the duration of this call.
/// Owners has count + 1 entries; starts has slot_count + 1; output has count.
#[no_mangle]
pub unsafe extern "C" fn dof_scenario_territories_v1(
    owners: *const u16,
    count: i32,
    slot_count: i32,
    starts: *mut i32,
    output: *mut i32,
) -> i32 {
    if owners.is_null()
        || starts.is_null()
        || output.is_null()
        || !(1..=16_777_216).contains(&count)
        || !(1..=65536).contains(&slot_count)
    {
        return -1;
    }
    let count = count as usize;
    let n = slot_count as usize;
    let owners = std::slice::from_raw_parts(owners, count + 1);
    let starts = std::slice::from_raw_parts_mut(starts, n + 1);
    let output = std::slice::from_raw_parts_mut(output, count);
    starts.fill(0);
    for &owner in &owners[1..] {
        let i = usize::from(owner);
        if i < n {
            starts[i] += 1;
        }
    }
    for i in 1..=n {
        starts[i] += starts[i - 1];
    }
    for province in (1..=count).rev() {
        let i = usize::from(owners[province]);
        if i < n {
            starts[i] -= 1;
            output[starts[i] as usize] = province as i32;
        }
    }
    0
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn no_sentinel_stable_order_and_missing_owner() {
        let owners = [1u16, 2, 1, 0, 3, 65535, 1, 2];
        let mut starts = [-9; 6];
        let mut out = [-9; 7];
        let rc = unsafe {
            dof_scenario_territories_v1(
                owners.as_ptr(),
                7,
                5,
                starts.as_mut_ptr(),
                out.as_mut_ptr(),
            )
        };
        assert_eq!(rc, 0);
        assert_eq!(starts, [0, 1, 3, 5, 6, 6]);
        assert_eq!(out, [3, 2, 6, 1, 7, 4, -9]);
    }
    #[test]
    fn bad_length_rejected_before_access() {
        let mut starts = [0; 2];
        let mut out = [0; 1];
        let owners = [1u16; 2];
        for (n, k) in [(-1, 1), (1, 65537), (1, 0), (i32::MAX, 1)] {
            let rc = unsafe {
                dof_scenario_territories_v1(
                    owners.as_ptr(),
                    n,
                    k,
                    starts.as_mut_ptr(),
                    out.as_mut_ptr(),
                )
            };
            assert_eq!(rc, -1);
        }
    }
}
