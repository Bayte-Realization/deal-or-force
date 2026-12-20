// SPDX-License-Identifier: GPL-3.0-only
//! Live peace-settlement facts. Ownership, control and security are distinct:
//! the winner's own shore may currently be held by somebody else.

const FLAGS: usize = 1 << 16;

/// Count controlled provinces by region and collect both coastal subsets in
/// graph order. Returns the distinct secured region count, or -1 on bad input.
/// Outputs are scratch and must be ignored on failure.
///
/// # Safety
/// The four province inputs each hold slots elements, including slot zero.
/// The coastal input, secured output and shores output each hold at least
/// coast_count elements. The held output has region_slots entries and shore_count
/// points to one writable u32. All arrays must be aligned, initialized and
/// contiguous in one allocation each, readable for the call. Outputs must
/// also be writable and exclusive. Nothing is retained.
#[no_mangle]
pub unsafe extern "C" fn dof_peace_anchors_v1(
    slots: u32,
    winner: u16,
    threshold: f32,
    regions: *const u16,
    owners: *const u16,
    control: *const u16,
    occupation: *const f32,
    coastal: *const i32,
    coast_count: u32,
    held: *mut i32,
    region_slots: u32,
    secured: *mut u16,
    shores: *mut i32,
    shore_count: *mut u32,
) -> i32 {
    if !(2..=1_000_000).contains(&slots)
        || !(1..=65_536).contains(&region_slots)
        || coast_count == 0
        || coast_count >= slots
        || winner == 0
        || regions.is_null()
        || owners.is_null()
        || control.is_null()
        || occupation.is_null()
        || coastal.is_null()
        || held.is_null()
        || secured.is_null()
        || shores.is_null()
        || shore_count.is_null()
    {
        return -1;
    }
    let n = slots as usize;
    let m = coast_count as usize;
    let regions = unsafe { std::slice::from_raw_parts(regions, n) };
    let owners = unsafe { std::slice::from_raw_parts(owners, n) };
    let control = unsafe { std::slice::from_raw_parts(control, n) };
    let occupation = unsafe { std::slice::from_raw_parts(occupation, n) };
    let coastal = unsafe { std::slice::from_raw_parts(coastal, m) };
    let held = unsafe { std::slice::from_raw_parts_mut(held, region_slots as usize) };
    let secured = unsafe { std::slice::from_raw_parts_mut(secured, m) };
    let shores = unsafe { std::slice::from_raw_parts_mut(shores, m) };
    if !count_held(&control[1..], &regions[1..], winner, held) {
        return -1;
    }
    let mut seen = [0u64; FLAGS / 64];
    let (mut count, mut home) = (0, 0);
    for &province in coastal {
        let p = province as usize;
        if p == 0 || p >= n {
            return -1;
        }
        if owners[p] == winner {
            shores[home] = province;
            home += 1;
        }
        if control[p] == winner && occupation[p] >= threshold {
            let region = regions[p];
            let mask = 1u64 << (region & 63);
            let word = &mut seen[usize::from(region >> 6)];
            if *word & mask == 0 {
                *word |= mask;
                secured[count] = region;
                count += 1;
            }
        }
    }
    unsafe { *shore_count = home as u32 };
    count as i32
}

fn count_held(control: &[u16], regions: &[u16], winner: u16, held: &mut [i32]) -> bool {
    held.fill(0);
    #[cfg(target_arch = "x86_64")]
    if std::is_x86_feature_detected!("avx2") {
        // SAFETY: runtime feature check above. The helper reads complete chunks only.
        return unsafe { count_avx2(control, regions, winner, held) };
    }
    count_scalar(control, regions, winner, held)
}

fn count_scalar(control: &[u16], regions: &[u16], winner: u16, held: &mut [i32]) -> bool {
    for (&flag, &region) in control.iter().zip(regions) {
        if flag == winner {
            let Some(value) = held.get_mut(region as usize) else {
                return false;
            };
            *value += 1;
        }
    }
    true
}

/// Most blocks contain no ground held by this winner. Only the matching
/// lanes need the second column, the region each province belongs to.
///
/// # Safety
/// The caller must verify AVX2 support on the current processor.
#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
unsafe fn count_avx2(control: &[u16], regions: &[u16], winner: u16, held: &mut [i32]) -> bool {
    use std::arch::x86_64::*;
    let target = _mm256_set1_epi16(winner as i16);
    let (blocks, tail) = control.as_chunks::<16>();
    for (i, block) in blocks.iter().enumerate() {
        // SAFETY: a complete 16-u16 chunk is exactly one unaligned 32-byte load.
        let values = unsafe { _mm256_loadu_si256(block.as_ptr().cast()) };
        let mut mask =
            _mm256_movemask_epi8(_mm256_cmpeq_epi16(target, values)) as u32 & 0x5555_5555;
        while mask != 0 {
            let province = 16 * i + (mask.trailing_zeros() / 2) as usize;
            let Some(value) = held.get_mut(regions[province] as usize) else {
                return false;
            };
            *value += 1;
            mask &= mask - 1;
        }
    }
    count_scalar(tail, &regions[control.len() - tail.len()..], winner, held)
}

#[test]
fn every_vector_tail_matches_scalar() {
    let mut got = vec![7; FLAGS];
    let mut expected = vec![0; FLAGS];
    for n in 1..=67 {
        let controls: Vec<_> = (0..n)
            .map(|p| {
                if p % 5 == 0 || p % 16 == 15 {
                    u16::MAX
                } else {
                    13
                }
            })
            .collect();
        let regions: Vec<_> = (0..n)
            .map(|p| if p % 9 == 0 { u16::MAX } else { p % 11 })
            .collect();
        for winner in [13, u16::MAX, 23] {
            expected.fill(0);
            assert!(count_scalar(&controls, &regions, winner, &mut expected));
            assert!(count_held(&controls, &regions, winner, &mut got));
            assert_eq!(expected, got);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn distinguishes_home_control_and_security() {
        let mut held = vec![11; FLAGS];
        let mut secured = [0u16; 8];
        let mut shores = [0i32; 8];
        let mut home = 0;
        let regions = [1, 7, 7, 65535, 9, 0, 9, 12, 9];
        let owners = [4, 1, 4, 1, 4, 2, 1, 4, 3];
        let control = [4, 4, 4, 4, 2, 4, 4, 4, 4];
        let occupation = [1., 0.5, 0.6, 1., 1., 1., f32::NAN, 0.499, 1.];
        let result = unsafe {
            dof_peace_anchors_v1(
                9,
                4,
                0.5,
                regions.as_ptr(),
                owners.as_ptr(),
                control.as_ptr(),
                occupation.as_ptr(),
                [3, 1, 4, 2, 6, 7, 5, 8].as_ptr(),
                8,
                held.as_mut_ptr(),
                FLAGS as u32,
                secured.as_mut_ptr(),
                shores.as_mut_ptr(),
                &mut home,
            )
        };
        assert_eq!(result, 4);
        assert_eq!(&secured[..4], &[65535, 7, 0, 9]);
        assert_eq!(&shores[..home as usize], &[4, 2, 7]);
        assert_eq!(held[1], 0);
        assert_eq!(held[7], 2);
        assert_eq!(held[9], 2);
        assert_eq!(held[65535], 1);
        assert_eq!(held.iter().sum::<i32>(), 7);
    }

    #[test]
    fn rejects_undersized_output() {
        let mut held = [0; 5];
        let mut regions = [0; 33];
        for index in [0, 15, 16, 31, 32] {
            regions[index] = 5;
            assert!(!count_held(&[3; 33], &regions, 3, &mut held));
            regions[index] = 4;
        }
    }

    #[test]
    fn rejects_invalid_provinces() {
        let mut held = vec![0; FLAGS];
        for p in [-1, 0, 2, i32::MAX] {
            let data = [0, 1];
            let mut home = 0;
            let result = unsafe {
                dof_peace_anchors_v1(
                    2,
                    1,
                    0.0,
                    data.as_ptr(),
                    data.as_ptr(),
                    data.as_ptr(),
                    [0., 1.].as_ptr(),
                    [p].as_ptr(),
                    1,
                    held.as_mut_ptr(),
                    FLAGS as u32,
                    [0u16; 1].as_mut_ptr(),
                    [0i32; 1].as_mut_ptr(),
                    &mut home,
                )
            };
            assert_eq!(result, -1);
        }
    }
}
