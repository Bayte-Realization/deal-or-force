// SPDX-License-Identifier: GPL-3.0-only
//! A restoration without treaty partners can count only its own controlled
//! land. Unknown scenarios fall through to the host's general readiness test.
use super::bridge::{extent, input};

struct Control<'a> {
    owner: &'a [u16],
    controller: &'a [u16],
    water: &'a [u8],
}

impl Control<'_> {
    fn secured(
        &self,
        claimant: u16,
        required: f32,
        ground: &[i32],
        seen: &mut [u64],
    ) -> Option<bool> {
        if self.owner.len() != self.water.len()
            || seen.len() < self.owner.len().div_ceil(64)
            || claimant == 0
            || !required.is_finite()
        {
            return None;
        }
        seen.fill(0);
        let mut total = 0usize;
        let mut held = 0usize;
        for &id in ground {
            let p = id as usize;
            if p == 0 || p >= self.owner.len() {
                // Invalid ids have a special unresolved-claim rule in C#.
                return None;
            }
            let bit = 1u64 << (p & 63);
            let word = &mut seen[p / 64];
            if self.water[p] != 0 || *word & bit != 0 {
                continue;
            }
            *word |= bit;
            total += 1;
            if self.owner[p] == claimant && self.controller.get(p) == Some(&claimant) {
                held += 1;
            }
        }
        if total == 0 {
            return Some(false);
        }
        let minimum = (total as f32 * required.clamp(0.05, 1.)).ceil() as usize;
        Some(held >= minimum.clamp(1, total))
    }
}

/// # Safety
/// All input slices must be readable for their declared lengths. The caller
/// provides a distinct writable bitset for the duration of this call only.
/// Returns 0 for insufficient land, 1 for enough land or -1 for fallback.
#[no_mangle]
#[allow(clippy::too_many_arguments)]
pub unsafe extern "C" fn dof_formable_homeland_v1(
    owner: *const u16,
    water: *const u8,
    map_len: i32,
    controller: *const u16,
    controller_len: i32,
    ground: *const i32,
    ground_len: i32,
    seen: *mut u64,
    seen_len: i32,
    claimant: i32,
    required: f32,
) -> i32 {
    let run = || -> Option<bool> {
        let claimant = u16::try_from(claimant).ok()?;
        let out = extent(seen, seen_len)?;
        let map = Control {
            owner: unsafe { input(owner, map_len, &out)? },
            water: unsafe { input(water, map_len, &out)? },
            controller: unsafe { input(controller, controller_len, &out)? },
        };
        let ground = unsafe { input(ground, ground_len, &out)? };
        let seen = unsafe { std::slice::from_raw_parts_mut(seen, seen_len as usize) };
        map.secured(claimant, required, ground, seen)
    };
    run().map_or(-1, i32::from)
}

#[test]
fn direct_control_requires_land_and_discards_duplicates() {
    let owners = [1u16; 66];
    let mut controllers = owners;
    controllers[64] = 9;
    let mut water = [0u8; 66];
    water[4] = 1;
    let map = Control {
        owner: &owners,
        controller: &controllers,
        water: &water,
    };
    let mut bits = [u64::MAX; 2];
    let ground = [4, 63, 63, 64];
    assert_eq!(map.secured(1, 0.5, &ground, &mut bits), Some(true));
    assert_eq!(map.secured(1, 0.50001, &ground, &mut bits), Some(false));
    assert_eq!(map.secured(1, 0., &[4], &mut bits), Some(false));
    assert_eq!(map.secured(1, 1., &[65], &mut bits), Some(true));
    assert_eq!(map.secured(1, 0.5, &[0], &mut bits), None);
    assert_eq!(map.secured(1, 0.5, &[-1], &mut bits), None);
    assert_eq!(map.secured(1, 0.5, &[66], &mut bits), None);
    assert_eq!(map.secured(1, 0.5, &ground, &mut bits[..1]), None);
    assert_eq!(map.secured(1, f32::NAN, &ground, &mut bits), None);
}
