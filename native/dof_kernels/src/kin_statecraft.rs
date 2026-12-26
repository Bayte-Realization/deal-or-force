// SPDX-License-Identifier: GPL-3.0-only
//! Monthly kin review. Each region first sums its cultures, then expands
//! each present culture to the countries which claim it. Splitting a people
//! into professions and religions therefore does not multiply diplomatic work.

use std::slice;

#[repr(C)]
#[derive(Clone, Copy)]
struct Region {
    first: i32,
    count: i32,
    host: i32,
    edited: i32,
    population: i64,
}

#[repr(C)]
struct Edit {
    size: i64,
    claim: i32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
struct Total {
    size: i64,
    stamp: i32,
    order: i32,
}

#[repr(C)]
#[derive(Clone, Copy, Default, PartialEq, Debug)]
struct Hit {
    region: i32,
    country: i32,
    share: f32,
}

struct Votes<'a> {
    sizes: &'a [i64],
    cultures: &'a [u16],
    names: &'a [i32],
    edits: &'a [Edit],
    ends: &'a [i32],
    countries: &'a [i32],
}

struct Totals<'a> {
    rows: &'a mut [Total],
    stamp: i32,
    len: usize,
}

impl<'a> Totals<'a> {
    fn new(rows: &'a mut [Total], stamp: i32) -> Self {
        Self {
            rows,
            stamp,
            len: 0,
        }
    }

    fn add(&mut self, slot: i32, size: i64) {
        let row = &mut self.rows[slot as usize];
        if row.stamp != self.stamp {
            row.stamp = self.stamp;
            row.size = size;
            // Keep the addressable sums and their first-seen order in
            // separate fields of one bounded, reusable scratch array.
            self.rows[self.len].order = slot;
            self.len += 1;
        } else {
            row.size = row.size.wrapping_add(size);
        }
    }

    fn items(&self) -> impl Iterator<Item = (i32, i64)> + '_ {
        self.rows[..self.len].iter().map(|row| {
            let slot = row.order;
            (slot, self.rows[slot as usize].size)
        })
    }
}

fn valid_claims(ends: &[i32], countries: &[i32], nations: usize) -> bool {
    ends.last().copied() == Some(countries.len() as i32)
        && ends[0] >= 0
        && ends.windows(2).all(|pair| pair[0] <= pair[1])
        && countries.iter().all(|&id| (id as usize) < nations)
}

impl Votes<'_> {
    fn valid(&self, regions: &[Region], nations: usize) -> bool {
        let claim = |index: i32| index == -1 || (index as usize) < self.ends.len();
        self.sizes.len() == self.cultures.len()
            && valid_claims(self.ends, self.countries, nations)
            && self.names.iter().all(|&index| claim(index))
            && self.edits.iter().all(|edit| claim(edit.claim))
            && regions.iter().all(|r| {
                let bound = match r.edited {
                    0 => self.sizes.len(),
                    1 => self.edits.len(),
                    _ => return false,
                };
                r.population > 0
                    && (r.host == -1 || (r.host as usize) < nations)
                    && r.first >= 0
                    && r.count >= 0
                    && r.first as usize + r.count as usize <= bound
            })
    }

    fn collect(&self, r: Region, totals: &mut Totals<'_>) {
        let rows = r.first as usize..r.first as usize + r.count as usize;
        if r.edited != 0 {
            for edit in &self.edits[rows] {
                if edit.size > 0 && edit.claim >= 0 {
                    totals.add(edit.claim, edit.size);
                }
            }
        } else {
            for (&size, &culture) in self.sizes[rows.clone()].iter().zip(&self.cultures[rows]) {
                // Out-of-catalog intern IDs read as the empty culture in PopulationSoA.
                let claim = self.names.get(culture as usize).copied().unwrap_or(-1);
                if size > 0 && claim >= 0 {
                    totals.add(claim, size);
                }
            }
        }
    }

    fn review(
        &self,
        regions: &[Region],
        nations: usize,
        minimum: f32,
        scratch: &mut [Total],
        hits: &mut [Hit],
    ) -> Option<(i32, i32)> {
        if !self.valid(regions, nations) || scratch.len() != self.ends.len() + nations {
            return None;
        }
        scratch.fill(Total::default());
        let (people, states) = scratch.split_at_mut(self.ends.len());
        let mut written = 0;
        let mut evaluations = 0;
        for (index, &region) in regions.iter().enumerate() {
            let stamp = index as i32 + 1;
            let mut cultures = Totals::new(people, stamp);
            let mut claimants = Totals::new(states, stamp);
            self.collect(region, &mut cultures);
            // Empty or overflowing totals still count as evaluations. We
            // filter only after all of a country's cultures have contributed.
            for (claim, size) in cultures.items() {
                let start = if claim == 0 {
                    0
                } else {
                    self.ends[claim as usize - 1]
                };
                let end = self.ends[claim as usize];
                for &country in &self.countries[start as usize..end as usize] {
                    if country != region.host {
                        claimants.add(country, size);
                    }
                }
            }
            evaluations += claimants.len as i32;
            for (country, size) in claimants.items() {
                let share = (size as f32 / region.population as f32).clamp(0.0, 1.0);
                if size <= 0 || share < minimum {
                    continue;
                }
                if let Some(hit) = hits.get_mut(written) {
                    *hit = Hit {
                        region: index as i32,
                        country,
                        share,
                    };
                }
                written += 1;
            }
        }
        // On a capacity miss the caller grows and repeats this slice only.
        Some((written as i32, evaluations))
    }
}

#[repr(C)]
pub struct Review {
    regions: *const Region,
    sizes: *const i64,
    cultures: *const u16,
    names: *const i32,
    edits: *const Edit,
    ends: *const i32,
    countries: *const i32,
    scratch: *mut Total,
    hits: *mut Hit,
    region_count: i32,
    group_count: i32,
    name_count: i32,
    edit_count: i32,
    claim_count: i32,
    country_count: i32,
    nations: i32,
    capacity: i32,
    minimum: f32,
    evaluations: i32,
}

unsafe fn input<'a, T>(pointer: *const T, count: i32) -> Option<&'a [T]> {
    if count == 0 {
        return Some(&[]);
    }
    if !(1..=1 << 27).contains(&count) || pointer.is_null() || !pointer.is_aligned() {
        return None;
    }
    Some(unsafe { slice::from_raw_parts(pointer, count as usize) })
}

unsafe fn run(b: &mut Review) -> Option<i32> {
    if !(1..=256).contains(&b.region_count)
        || !(1..=1_048_576).contains(&b.nations)
        || !(1..=1_048_576).contains(&b.claim_count)
        || !(1..=1_048_576).contains(&b.capacity)
        || b.scratch.is_null()
        || !b.scratch.is_aligned()
        || b.hits.is_null()
        || !b.hits.is_aligned()
    {
        return None;
    }
    let votes = unsafe {
        Votes {
            sizes: input(b.sizes, b.group_count)?,
            cultures: input(b.cultures, b.group_count)?,
            names: input(b.names, b.name_count)?,
            edits: input(b.edits, b.edit_count)?,
            ends: input(b.ends, b.claim_count)?,
            countries: input(b.countries, b.country_count)?,
        }
    };
    let regions = unsafe { input(b.regions, b.region_count)? };
    let scratch =
        unsafe { slice::from_raw_parts_mut(b.scratch, (b.nations + b.claim_count) as usize) };
    let hits = unsafe { slice::from_raw_parts_mut(b.hits, b.capacity as usize) };
    let (count, evaluations) =
        votes.review(regions, b.nations as usize, b.minimum, scratch, hits)?;
    b.evaluations = evaluations;
    Some(count)
}

/// Return the required number of hits in region and first-claim order, or
/// -1 for an invalid batch. Never apply a truncated prefix.
///
/// # Safety
/// The caller pins an exclusive Review and aligned, initialized arrays in
/// single allocations for the duration of this call. Sizes and cultures have
/// group_count rows. The other inputs have their corresponding counts.
/// Scratch (nations + claim_count rows) and hits (capacity rows) are
/// exclusively writable and disjoint from one another and from all inputs.
#[no_mangle]
pub unsafe extern "C" fn dof_kin_statecraft_scan_v1(batch: *mut Review) -> i32 {
    if batch.is_null() || !batch.is_aligned() {
        return -1;
    }
    unsafe { run(&mut *batch).unwrap_or(-1) }
}

// A single culture can have thousands of claimants in an old campaign.
// Countries with identical primary cultures can share the same ranked
// targets unless one of them holds a region (it must omit its own land).
#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Prefix {
    culture: i32,
    next: i32,
}

fn claim_groups(
    ends: &[i32],
    countries: &[i32],
    owners: &[u8],
    roots: &mut [i32],
    prefixes: &mut [Prefix],
) -> bool {
    if roots.len() != owners.len()
        || prefixes.len() != countries.len() + 1
        || !valid_claims(ends, countries, roots.len())
    {
        return false;
    }
    // Visit cultures in a fixed order. While processing culture k, every
    // actor with the same preceding sequence gets exactly the same new
    // prefix. This is exact even for repeated entries and needs no hashes.
    roots.fill(0);
    prefixes[0] = Prefix::default();
    let mut next = 1;
    let mut start = 0;
    for (culture, &end) in ends.iter().enumerate() {
        let stamp = culture as i32 + 1;
        for &country in &countries[start..end as usize] {
            let slot = country as usize;
            if owners[slot] != 0 {
                continue;
            }
            let previous = roots[slot] as usize;
            if prefixes[previous].culture != stamp {
                prefixes[previous] = Prefix {
                    culture: stamp,
                    next: next as i32,
                };
                prefixes[next] = Prefix::default();
                next += 1;
            }
            roots[slot] = prefixes[previous].next;
        }
        start = end as usize;
    }
    // The first actor slot of each group represents its shared targets.
    prefixes[..next].fill(Prefix {
        culture: 0,
        next: -1,
    });
    for (slot, root) in roots.iter_mut().enumerate() {
        if *root == 0 {
            *root = slot as i32;
        } else {
            let first = &mut prefixes[*root as usize].next;
            if *first < 0 {
                *first = slot as i32;
            }
            *root = *first;
        }
    }
    true
}

/// Return 1 when the caller can share targets, otherwise use distinct lists.
///
/// # Safety
/// Keep the aligned input slices pinned and readable, each at its named
/// length. Owners and roots have nations elements, prefixes has entries + 1.
/// The two initialized outputs are exclusive and disjoint from all inputs.
#[no_mangle]
pub unsafe extern "C" fn dof_kin_statecraft_groups_v1(
    claims: i32,
    ends: *const i32,
    entries: i32,
    countries: *const i32,
    nations: i32,
    owners: *const u8,
    roots: *mut i32,
    prefixes: *mut Prefix,
) -> i32 {
    if !(1..=1_048_576).contains(&claims)
        || !(1..=1_048_576).contains(&entries)
        || !(1..=1_048_576).contains(&nations)
        || roots.is_null()
        || !roots.is_aligned()
        || prefixes.is_null()
        || !prefixes.is_aligned()
    {
        return -1;
    }
    let inputs = unsafe {
        (
            input(ends, claims),
            input(countries, entries),
            input(owners, nations),
        )
    };
    let (Some(ends), Some(countries), Some(owners)) = inputs else {
        return -1;
    };
    let roots = unsafe { slice::from_raw_parts_mut(roots, nations as usize) };
    let prefixes = unsafe { slice::from_raw_parts_mut(prefixes, entries as usize + 1) };
    i32::from(claim_groups(ends, countries, owners, roots, prefixes))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn exact_claim_groups_exclude_every_host_and_count_repeated_claims() {
        let ends = [6, 11, 14];
        let countries = [2, 1, 7, 5, 0, 3, 5, 0, 1, 2, 7, 4, 6, 6];
        let mut owners = [0u8; 8];
        owners[2] = 1;
        let mut roots = [99; 8];
        let mut prefixes = [Prefix::default(); 15];
        assert!(claim_groups(
            &ends,
            &countries,
            &owners,
            &mut roots,
            &mut prefixes
        ));
        assert_eq!(roots, [0, 0, 2, 3, 4, 0, 6, 0]);
        owners[2] = 0;
        owners[0] = 1;
        assert!(claim_groups(
            &ends,
            &countries,
            &owners,
            &mut roots,
            &mut prefixes
        ));
        assert_eq!(roots, [0, 1, 1, 3, 4, 1, 6, 1]);
        assert!(!claim_groups(
            &ends,
            &countries[..13],
            &owners,
            &mut roots,
            &mut prefixes[..14]
        ));
    }

    #[test]
    fn group_partition_agrees_with_exact_culture_counts() {
        const NATIONS: usize = 97;
        let mut rows = Vec::new();
        let mut ends = [0; 19];
        let mut owners = [0u8; NATIONS];
        let mut membership = [[0u8; 19]; NATIONS];
        for (culture, end) in ends.iter_mut().enumerate() {
            for id in (0..NATIONS).rev() {
                if id % 11 == 0 {
                    owners[id] = 1;
                }
                let count = ((id % 13 + 1) * (culture + 3)) % 4;
                for _ in 0..count {
                    rows.push(id as i32);
                    membership[id][culture] += 1;
                }
            }
            *end = rows.len() as i32;
        }
        let mut out = [0; NATIONS];
        let mut work = vec![Prefix::default(); rows.len() + 1];
        assert!(claim_groups(&ends, &rows, &owners, &mut out, &mut work));
        for id in 0..NATIONS {
            let first = (0..id).find(|&prev| {
                owners[id] == 0
                    && owners[prev] == 0
                    && membership[prev] == membership[id]
                    && membership[id].iter().any(|&count| count != 0)
            });
            assert_eq!(out[id] as usize, first.unwrap_or(id));
        }
    }

    fn region(first: i32, count: i32, host: i32, edited: i32) -> Region {
        Region {
            first,
            count,
            host,
            edited,
            population: 100,
        }
    }

    #[test]
    fn aliases_multiple_peoples_and_exposed_edits() {
        let votes = Votes {
            sizes: &[20, 40, 10, 0, 5, -12],
            cultures: &[0, 1, 2, 1, u16::MAX, 1],
            names: &[1, 0, 1],
            edits: &[Edit { size: 20, claim: 1 }, Edit { size: 15, claim: 0 }],
            ends: &[2, 4],
            countries: &[1, 2, 2, 0],
        };
        let regions = [region(0, 6, 1, 0), region(0, 2, 2, 1)];
        let mut scratch = [Total::default(); 5];
        let mut hits = [Hit::default(); 3];
        let short = votes.review(&regions, 3, 0.2, &mut scratch, &mut hits[..1]);
        assert_eq!(short, Some((3, 4)));
        assert_eq!(
            votes.review(&regions, 3, 0.2, &mut scratch, &mut hits),
            short
        );
        assert_eq!(
            hits,
            [
                Hit {
                    region: 0,
                    country: 2,
                    share: 0.7
                },
                Hit {
                    region: 0,
                    country: 0,
                    share: 0.3
                },
                Hit {
                    region: 1,
                    country: 0,
                    share: 0.2
                },
            ]
        );
    }

    #[test]
    fn invalid_tail_is_rejected_before_publication() {
        let mut votes = Votes {
            sizes: &[15],
            cultures: &[0],
            names: &[0],
            edits: &[],
            ends: &[1],
            countries: &[0],
        };
        let mut scratch = [Total::default(); 2];
        let mut hits = [Hit::default(); 1];
        let first = region(0, 1, -1, 0);
        for bad in [
            region(i32::MAX, 1, 0, 0),
            region(0, -1, -1, 0),
            region(0, 1, -1, 1),
            region(0, 1, 1, 0),
            region(0, 1, -1, 2),
        ] {
            assert_eq!(
                votes.review(&[first, bad], 1, 0.0, &mut scratch, &mut hits),
                None
            );
        }
        votes.countries = &[-1];
        assert_eq!(
            votes.review(&[first], 1, 0.0, &mut scratch, &mut hits),
            None
        );
        votes.countries = &[0];
        votes.ends = &[2];
        assert_eq!(
            votes.review(&[first], 1, 0.0, &mut scratch, &mut hits),
            None
        );
        assert_eq!(hits, [Hit::default()]);
    }

    #[test]
    fn wrapping_sum_filter_and_clamp() {
        let votes = Votes {
            sizes: &[i64::MAX, 5, i64::MAX, 102, 12],
            cultures: &[0, 1, 0, 0, 1],
            names: &[0, 1],
            edits: &[],
            ends: &[2, 3],
            countries: &[0, 1, 1],
        };
        let regions = [region(0, 3, -1, 0), region(3, 2, -1, 0)];
        let mut scratch = [Total::default(); 4];
        let mut hits = [Hit::default(); 4];
        assert_eq!(
            votes.review(&regions, 2, f32::NAN, &mut scratch, &mut hits),
            Some((3, 4))
        );
        assert_eq!(
            hits[0],
            Hit {
                region: 0,
                country: 1,
                share: 0.03
            }
        );
        assert_eq!(hits[1].share, 1.0);
        assert_eq!(hits[2].share, 1.0);
    }

    #[test]
    fn grouped_scan_matches_row_order_for_every_threshold() {
        let n = 151 * 256;
        let sizes: Vec<i64> = (0..n).map(|i| (i * 331) % 941 - 12).collect();
        let cultures: Vec<u16> = (0..n).map(|i| ((i * 8731 + i / 7) % 13) as u16).collect();
        let votes = Votes {
            sizes: &sizes,
            cultures: &cultures,
            names: &[3, 0, 0, 2, -1, 1, 2, 0, 1, -1],
            edits: &[],
            ends: &[3, 5, 8, 11],
            countries: &[2, 4, 0, 1, 2, 4, 2, 3, 0, 5, 1],
        };
        let regions: Vec<_> = (0..256)
            .map(|i| Region {
                population: 50_000 + i as i64 * 32,
                ..region(i * 151, 151, i % 7 - 1, 0)
            })
            .collect();
        let mut scratch = [Total::default(); 10];
        let mut hits = [Hit::default(); 256 * 6];
        for minimum in [0.0, 0.12, 0.2, 0.5, 1.0] {
            let mut reference = Vec::new();
            let mut evaluated = 0;
            for (index, r) in regions.iter().enumerate() {
                let mut sums = [0i64; 6];
                let mut order = Vec::new();
                for i in r.first as usize..(r.first + r.count) as usize {
                    let claim = votes.names.get(cultures[i] as usize).copied().unwrap_or(-1);
                    if sizes[i] <= 0 || claim < 0 {
                        continue;
                    }
                    let start = if claim == 0 {
                        0
                    } else {
                        votes.ends[claim as usize - 1]
                    };
                    for j in start..votes.ends[claim as usize] {
                        let country = votes.countries[j as usize];
                        if country == r.host {
                            continue;
                        }
                        if !order.contains(&country) {
                            order.push(country);
                        }
                        sums[country as usize] += sizes[i];
                    }
                }
                evaluated += order.len() as i32;
                for country in order {
                    let share = (sums[country as usize] as f32 / r.population as f32).min(1.0);
                    if share >= minimum {
                        reference.push(Hit {
                            region: index as i32,
                            country,
                            share,
                        });
                    }
                }
            }
            assert_eq!(
                votes.review(&regions, 6, minimum, &mut scratch, &mut hits),
                Some((reference.len() as i32, evaluated))
            );
            assert_eq!(&hits[..reference.len()], reference);
        }
    }

    #[test]
    fn ffi_handles_empty_columns_and_invalid_offsets() {
        let mut scratch = [Total::default(); 2];
        let mut hits = [Hit::default(); 1];
        let rows = [region(0, 1, -1, 1)];
        let edits = [Edit { size: 54, claim: 0 }];
        let mut batch = Review {
            regions: rows.as_ptr(),
            sizes: std::ptr::null(),
            cultures: std::ptr::null(),
            names: std::ptr::null(),
            edits: edits.as_ptr(),
            ends: &[1i32][0],
            countries: &[0i32][0],
            scratch: scratch.as_mut_ptr(),
            hits: hits.as_mut_ptr(),
            region_count: 1,
            group_count: 0,
            name_count: 0,
            edit_count: 1,
            claim_count: 1,
            country_count: 1,
            nations: 1,
            capacity: 1,
            minimum: 0.54,
            evaluations: -1,
        };
        assert_eq!(unsafe { dof_kin_statecraft_scan_v1(&mut batch) }, 1);
        assert_eq!(hits[0].share.to_bits(), 0.54f32.to_bits());
        assert_eq!(batch.evaluations, 1);
        batch.group_count = 1;
        assert_eq!(unsafe { dof_kin_statecraft_scan_v1(&mut batch) }, -1);
        batch.group_count = 0;
        batch.edit_count = 0;
        assert_eq!(unsafe { dof_kin_statecraft_scan_v1(&mut batch) }, -1);
        assert_eq!(
            unsafe { dof_kin_statecraft_scan_v1(std::ptr::null_mut()) },
            -1
        );
    }
}
