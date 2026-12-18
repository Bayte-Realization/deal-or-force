// SPDX-License-Identifier: GPL-3.0-only
//! Optional historical age review. The original demographic step keeps its own rules.
use crate::simd::{clamp_f32, m_max_f32, m_min_f32, max0_f32};

/// Same array contract and status codes as `dof_demo_step_cohorts_batch_v1`.
/// A zero-length call probes this export without accessing any arrays.
///
/// # Safety
/// For a nonempty call all pointers must cover `count` aligned entries of their
/// stated type. Inputs must be readable, outputs writable and disjoint.
#[no_mangle]
#[allow(clippy::too_many_arguments)]
pub unsafe extern "C" fn dof_historical_cohorts_v1(
    count: u32,
    population: *const f32,
    review_births: *const i64,
    review_deaths: *const i64,
    young_share: *const f32,
    old_share: *const f32,
    maturation_annual: f32,
    ageing_annual: f32,
    mortality_old_weight: f32,
    interval: f32,
    out_young: *mut f32,
    out_old: *mut f32,
    out_working: *mut f32,
) -> i32 {
    if count == 0 {
        return 0;
    }
    if population.is_null()
        || review_births.is_null()
        || review_deaths.is_null()
        || young_share.is_null()
        || old_share.is_null()
        || out_young.is_null()
        || out_old.is_null()
        || out_working.is_null()
    {
        return -1;
    }

    let old_weight = max0_f32(mortality_old_weight);
    for i in 0..count as usize {
        let pop = m_max_f32(1.0, *population.add(i));
        let born = clamp_f32((*review_births.add(i) as f32) / pop, 0.0, 0.2);
        let died = clamp_f32((*review_deaths.add(i) as f32) / pop, 0.0, 0.2);
        let young = *young_share.add(i);
        let old = *old_share.add(i);
        let working = clamp_f32((1.0 - young) - old, 0.05, 0.95);

        // Shares before the review use the earlier population. Both flows
        // and the age-weighted deaths below use today's population.
        let before = (1.0 - born) + died;
        let matured = (young * maturation_annual) * interval;
        let aged = (working * ageing_annual) * interval;
        let young_risk = young * 2.5;
        let old_risk = (old * old_weight) * 10.0;
        let risk = (young_risk + working) + old_risk;
        let young_deaths = (died * young_risk) / risk;
        let old_deaths = (died * old_risk) / risk;
        let next_young = clamp_f32(
            ((young - matured) * before + born) - young_deaths,
            0.05,
            0.62,
        );
        let next_old = clamp_f32(
            (old + aged) * before - old_deaths,
            0.02,
            m_min_f32(0.45, 0.95 - next_young),
        );
        *out_young.add(i) = next_young;
        *out_old.add(i) = next_old;
        *out_working.add(i) = clamp_f32((1.0 - next_young) - next_old, 0.05, 0.95);
    }
    0
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ptr::{null, null_mut};

    #[test]
    fn zero_length_probe_and_missing_buffer() {
        for (n, expected) in [(0, 0), (1, -1)] {
            let code = unsafe {
                dof_historical_cohorts_v1(
                    n,
                    null(),
                    null(),
                    null(),
                    null(),
                    null(),
                    0.0,
                    0.0,
                    0.0,
                    0.0,
                    null_mut(),
                    null_mut(),
                    null_mut(),
                )
            };
            assert_eq!(code, expected);
        }
    }

    #[test]
    fn historical_batch_matches_rounded_values_and_leaves_tail_alone() {
        let mut y = [-1.0_f32; 6];
        let mut o = y;
        let mut w = y;
        let code = unsafe {
            dof_historical_cohorts_v1(
                5,
                [1_234_567.0, 0.0, 50_000_000.0, 777.0, 1000.0].as_ptr(),
                [3421, 2, 16_777_217, -2, 0].as_ptr(),
                [975, 1, 88392, -1, 0].as_ptr(),
                [0.37, 0.60, 0.04, 0.0, 0.62].as_ptr(),
                [0.09, 0.40, 0.48, 0.0, 0.38].as_ptr(),
                0.055,
                0.018,
                1.4,
                7.0 / 365.0,
                y.as_mut_ptr(),
                o.as_mut_ptr(),
                w.as_mut_ptr(),
            )
        };
        assert_eq!(code, 0);
        // Independently rounded to binary32 after each arithmetic operation.
        let expected = [
            [0x3ebe2592, 0x3db79686, 0x3f09fa66],
            [0x3f1eb852, 0x3e793702, 0x3e0be7b6],
            [0x3e6d94bb, 0x3ec446fa, 0x3ec4eea8],
            [0x3d4ccccd, 0x3ca3d70a, 0x3f6e147b],
            [0x3f1e8d76, 0x3ea94b7a, 0x3d4cccd0],
        ];
        for (i, bits) in expected.iter().enumerate() {
            assert_eq!([y[i], o[i], w[i]].map(f32::to_bits), *bits, "row {i}");
        }
        assert_eq!([y[5], o[5], w[5]], [-1.0; 3]);
    }

    #[test]
    fn negative_old_mortality_is_zero() {
        for weight in [-2.0, 0.0] {
            let (mut y, mut o, mut w) = (0.0, 0.0, 0.0);
            let code = unsafe {
                dof_historical_cohorts_v1(
                    1,
                    &1000.0,
                    &3,
                    &200,
                    &0.22,
                    &0.11,
                    0.055,
                    0.018,
                    weight,
                    7.0 / 365.0,
                    &mut y,
                    &mut o,
                    &mut w,
                )
            };
            assert_eq!(code, 0);
            assert_eq!(
                [y, o, w].map(f32::to_bits),
                [0x3e341eae, 0x3e071d14, 0x3f31310f]
            );
        }
    }
}
