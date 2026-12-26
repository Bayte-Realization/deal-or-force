// SPDX-License-Identifier: GPL-3.0-only
//! Weekly research survey and practice. GDP must pass through the original
//! country order every time a discovery changes a technology's coverage.
//! Practice points use ordinal technology order, including full ceilings in
//! the denominator. The caller owns all buffers for the campaign.

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Country {
    gdp: f32,
    end: u32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Practice {
    id: u32,
    requirement: u32,
    cost: f32,
    familiarity: f32,
}

#[repr(C)]
pub struct Offer {
    active: u32,
    weekly: f32,
    share: f32,
    ceiling: f32,
    awarded: u32,
    spent: f32,
}

fn survey(
    countries: &[Country],
    acquired: &[u32],
    coverage: &mut [u64],
    totals: &mut [f32],
) -> bool {
    let words = countries.len().div_ceil(64);
    let known = totals.len() - 1;
    let mut previous = 0;
    for nation in countries {
        if nation.end < previous || nation.end as usize > acquired.len() {
            return false;
        }
        previous = nation.end;
    }
    if previous as usize != acquired.len() || acquired.iter().any(|&id| id as usize >= known) {
        return false;
    }

    coverage.fill(0);
    totals.fill(0.);
    let mut start = 0;
    for (i, nation) in countries.iter().enumerate() {
        let ids = &acquired[start..nation.end as usize];
        start = nation.end as usize;
        if nation.gdp <= 0. {
            continue;
        }
        totals[0] += nation.gdp;
        let bit = 1u64 << (i % 64);
        for &id in ids {
            let code = id as usize;
            let block = &mut coverage[code * words + i / 64];
            if *block & bit == 0 {
                *block |= bit;
                totals[code + 1] += nation.gdp;
            }
        }
    }
    true
}

fn learn(countries: &[Country], members: &mut [u64], learner: usize) -> f32 {
    members[learner / 64] |= 1u64 << (learner % 64);
    let mut sum = 0.;
    // Inserting the learner into the previous sum loses bits for unequal
    // economies. Visit the set bits in campaign order, skipping empty blocks.
    for (index, &bits) in members.iter().enumerate() {
        let mut bits = bits;
        while bits != 0 {
            let slot = index * 64 + bits.trailing_zeros() as usize;
            bits &= bits - 1;
            if let Some(country) = countries.get(slot) {
                if country.gdp > 0. {
                    sum += country.gdp;
                }
            }
        }
    }
    sum
}

fn normalized_share(value: f32) -> f32 {
    if value.is_finite() && value > 0. {
        value.min(1.)
    } else {
        0.
    }
}

fn practice(offer: &mut Offer, candidates: &mut [Practice]) {
    offer.awarded = 0;
    offer.spent = 0.;
    let share = normalized_share(offer.share);
    let ceiling = normalized_share(offer.ceiling);
    if share == 0. || ceiling == 0. || !offer.weekly.is_finite() || offer.weekly <= 0. {
        return;
    }
    let mut active = 0;
    for i in 0..candidates.len() {
        let entry = candidates[i];
        if entry.requirement & offer.active != 0 {
            candidates[active] = entry;
            active += 1;
        }
    }
    if active == 0 {
        return;
    }
    let in_use = &mut candidates[..active];
    in_use.sort_unstable_by_key(|r| r.id);
    let mut unique = 0;
    for i in 0..active {
        let entry = in_use[i];
        if unique == 0 || in_use[unique - 1].id != entry.id {
            in_use[unique] = entry;
            unique += 1;
        }
    }
    let each = offer.weekly * share / unique as f32;
    if each <= 0. {
        return;
    }
    for i in 0..unique {
        let mut entry = in_use[i];
        let before = if entry.familiarity.is_finite() && entry.familiarity > 0. {
            entry.familiarity
        } else {
            0.
        };
        let room = entry.cost.max(0.) * ceiling - before;
        if room <= 0. {
            continue;
        }
        let gain = each.min(room);
        entry.familiarity = before + gain;
        in_use[offer.awarded as usize] = entry;
        offer.awarded += 1;
        offer.spent += gain;
    }
}

fn fits<T>(count: usize) -> bool {
    count <= isize::MAX as usize / std::mem::size_of::<T>()
}

/// # Safety
/// All nonempty buffers are aligned, initialized and contiguous for the
/// supplied lengths. The two mutable buffers are exclusive and disjoint
/// from the inputs. No pointers are retained.
#[no_mangle]
#[allow(clippy::too_many_arguments)]
pub unsafe extern "C" fn dof_research_survey_v1(
    countries: *const Country,
    count: u32,
    acquired: *const u32,
    learned_count: u32,
    coverage: *mut u64,
    blocks: u32,
    totals: *mut f32,
    total_count: u32,
) -> i32 {
    let n = count as usize;
    let k = learned_count as usize;
    let b = blocks as usize;
    let t = total_count as usize;
    if n == 0
        || k == 0
        || t <= 1
        || n.div_ceil(64).checked_mul(t - 1) != Some(b)
        || !fits::<Country>(n)
        || !fits::<u32>(k)
        || !fits::<u64>(b)
        || !fits::<f32>(t)
        || countries.is_null()
        || acquired.is_null()
        || coverage.is_null()
        || totals.is_null()
    {
        return -1;
    }
    if !survey(
        std::slice::from_raw_parts(countries, n),
        std::slice::from_raw_parts(acquired, k),
        std::slice::from_raw_parts_mut(coverage, b),
        std::slice::from_raw_parts_mut(totals, t),
    ) {
        return -2;
    }
    0
}

/// # Safety
/// Countries, a single technology's coverage column and one writable result
/// are aligned, valid, disjoint slices for this call. No pointers are retained.
#[no_mangle]
pub unsafe extern "C" fn dof_research_learned_v1(
    countries: *const Country,
    count: u32,
    members: *mut u64,
    blocks: u32,
    learner: u32,
    output: *mut f32,
) -> i32 {
    let n = count as usize;
    let b = blocks as usize;
    if learner >= count
        || n.div_ceil(64) != b
        || !fits::<Country>(n)
        || !fits::<u64>(b)
        || countries.is_null()
        || members.is_null()
        || output.is_null()
    {
        return -1;
    }
    *output = learn(
        std::slice::from_raw_parts(countries, n),
        std::slice::from_raw_parts_mut(members, b),
        learner as usize,
    );
    0
}

/// # Safety
/// Offer is one aligned exclusive record. Candidates are an initialized
/// aligned exclusive slice, disjoint from it, overwritten with positive awards
/// in canonical ID order. Duplicate IDs refer to the same technology. No
/// pointers are retained.
#[no_mangle]
pub unsafe extern "C" fn dof_research_practice_v1(
    offer: *mut Offer,
    candidates: *mut Practice,
    count: u32,
) -> i32 {
    let n = count as usize;
    if offer.is_null() || (n > 0 && candidates.is_null()) || !fits::<Practice>(n) {
        return -1;
    }
    let entries = if n == 0 {
        &mut []
    } else {
        std::slice::from_raw_parts_mut(candidates, n)
    };
    practice(&mut *offer, entries);
    0
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn course_order_is_independent_of_grant_and_duplicate_order() {
        let mut offer = Offer {
            active: 3,
            weekly: 16.,
            share: 0.5,
            ceiling: 0.25,
            awarded: 0,
            spent: 0.,
        };
        let entry = |id, requirement, familiarity| Practice {
            id,
            requirement,
            cost: 40.,
            familiarity,
        };
        let mut rows = [
            entry(4, 1, 0.),
            entry(1, 2, 9.),
            entry(0, 4, 0.),
            entry(1, 2, 9.),
            entry(2, 1, 10.),
            entry(3, 2, f32::NAN),
        ];
        practice(&mut offer, &mut rows);
        // Four in use, including a full one. Nobody receives its unused points.
        assert_eq!(offer.spent, 5.);
        assert_eq!(offer.awarded, 3);
        assert_eq!(
            rows[..3]
                .iter()
                .map(|r| (r.id, r.familiarity))
                .collect::<Vec<_>>(),
            [(1, 10.), (3, 2.), (4, 2.)]
        );
        offer.share = f32::NAN;
        practice(&mut offer, &mut rows);
        assert_eq!((offer.spent, offer.awarded), (0., 0));
    }

    #[test]
    fn a_discovery_is_inserted_in_country_order() {
        let mut countries = vec![Country { gdp: 0., end: 2 }; 130];
        countries[0] = Country { gdp: 1., end: 2 };
        countries[64].gdp = 1.;
        countries[129] = Country {
            gdp: 16_777_216.,
            end: 3,
        };
        let mut totals = [0.; 2];
        let mut members = [0; 3];
        assert!(survey(&countries, &[0, 0, 0], &mut members, &mut totals));
        assert_eq!(totals, [16_777_218., 16_777_216.]);
        assert_eq!(members, [1, 0, 2]);
        assert_eq!(learn(&countries, &mut members, 64), 16_777_218.);
        assert_eq!(members, [1, 1, 2]);
        assert_eq!(learn(&countries, &mut members, 64), 16_777_218.);
    }

    #[test]
    fn malformed_catalogue_cannot_publish_half_a_survey() {
        let mut members = [7];
        let mut totals = [5.; 2];
        let nations = [Country { gdp: 2., end: 1 }, Country { gdp: 1., end: 2 }];
        let rc = unsafe {
            dof_research_survey_v1(
                nations.as_ptr(),
                2,
                [0, 1].as_ptr(),
                2,
                members.as_mut_ptr(),
                1,
                totals.as_mut_ptr(),
                2,
            )
        };
        assert_eq!(rc, -2);
        assert_eq!(members, [7]);
        assert_eq!(totals, [5.; 2]);
    }
}
