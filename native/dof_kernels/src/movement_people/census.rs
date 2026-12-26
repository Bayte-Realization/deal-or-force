// SPDX-License-Identifier: GPL-3.0-only
//! Summarise regional population groups for the movement index. The managed
//! side owns string identity, name equivalence and locale-independent order.
use std::slice;

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Name {
    culture: i32,
    religion: i32,
    rank: i32,
    hash: u32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Region {
    signature: u64,
    end: i32,
    cultures: i32,
    religions: i32,
    pairs: i32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Group {
    size: i64,
    culture: i32,
    religion: i32,
    // Previous row of this culture while grouping, then the final sort key.
    key: i64,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Total {
    size: i64,
    culture: i32,
    // First-appearance order for religions is independent of the cultures.
    religion: i32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Stamp {
    culture: i32,
    religion: i32,
    total: i32,
    head: i32,
}

#[inline]
fn mix(hash: u64, value: u64) -> u64 {
    (hash ^ value).wrapping_mul(1_099_511_628_211)
}

fn district(
    row: &mut Region,
    stamp: i32,
    groups: &mut [Group],
    totals: &mut [Total],
    names: &[Name],
    classes: &mut [Stamp],
) -> Option<()> {
    let (mut cultures, mut religions, mut pairs) = (0, 0, 0);
    let mut signature = row.signature;
    // The number of pairs cannot exceed the number of input rows already
    // consumed, so the first part of the source doubles as the result.
    for i in 0..groups.len() {
        let group = groups[i];
        if group.size <= 0 {
            continue;
        }
        let culture = names.get(group.culture as usize)?;
        let faith = names.get(group.religion as usize)?;
        let cid = culture.culture;
        let rid = faith.religion;
        signature = mix(signature, group.size as u64);
        signature = mix(signature, culture.hash as u64);
        signature = mix(signature, faith.hash as u64);

        let c = classes.get_mut(cid as usize)?;
        if c.culture != stamp {
            c.culture = stamp;
            c.head = -1;
            c.total = cultures as i32;
            totals[cultures].culture = cid;
            totals[cultures].size = group.size;
            cultures += 1;
        } else {
            let total = &mut totals[c.total as usize];
            total.size = total.size.wrapping_add(group.size);
        }
        let mut pair = c.head;
        while pair >= 0 && groups[pair as usize].religion != rid {
            pair = groups[pair as usize].key as i32;
        }
        if pair < 0 {
            groups[pairs] = Group {
                size: group.size,
                culture: group.culture,
                religion: rid,
                key: c.head as i64,
            };
            c.head = pairs as i32;
            pairs += 1;
        } else {
            let found = &mut groups[pair as usize];
            found.size = found.size.wrapping_add(group.size);
        }
        let r = classes.get_mut(rid as usize)?;
        if r.religion != stamp {
            r.religion = stamp;
            totals[religions].religion = rid;
            religions += 1;
        }
    }

    // Within a culture, preserve the order of the first matching groups.
    // The index keeps the raw spelling of the first group in each pair.
    let mut ordered = true;
    let mut last = i64::MIN;
    for (i, pair) in groups[..pairs].iter_mut().enumerate() {
        pair.key = ((names[pair.culture as usize].rank as i64) << 32) | i as i64;
        ordered &= pair.key >= last;
        last = pair.key;
    }
    if !ordered {
        groups[..pairs].sort_unstable_by_key(|pair| pair.key);
    }
    row.signature = signature;
    row.cultures = cultures as i32;
    row.religions = religions as i32;
    row.pairs = pairs as i32;
    Some(())
}

fn tally(
    regions: &mut [Region],
    groups: &mut [Group],
    totals: &mut [Total],
    names: &[Name],
    classes: &mut [Stamp],
) -> Option<()> {
    classes.fill(Stamp::default());
    let mut start = 0;
    for (i, row) in regions.iter_mut().enumerate() {
        let end = row.end as usize;
        let local = groups.get_mut(start..end)?;
        let sums = totals.get_mut(start..end)?;
        // An unknown name requires the managed interning pass for this
        // region only. Its stamp cannot leak into the next region.
        if district(row, (i + 1) as i32, local, sums, names, classes).is_none() {
            row.pairs = -1;
        }
        start = end;
    }
    (start == groups.len()).then_some(())
}

fn valid<T>(ptr: *const T, count: i32) -> bool {
    !ptr.is_null()
        && ptr.is_aligned()
        && count > 0
        && count as usize <= isize::MAX as usize / size_of::<T>()
}

/// # Safety
/// Caller pins disjoint buffers for the duration of this call. `regions`
/// contains `count` consecutive ranges, `groups` and `totals` have `rows`
/// entries each. `names` and `classes` have the stated numbers of entries.
/// Ignore all output on error. Empty input probes the optional ABI v1 export.
#[no_mangle]
pub unsafe extern "C" fn dof_movement_census_v1(
    count: i32,
    regions: *mut Region,
    rows: i32,
    groups: *mut Group,
    totals: *mut Total,
    name_count: i32,
    names: *const Name,
    class_count: i32,
    classes: *mut Stamp,
) -> i32 {
    if count == 0 && rows == 0 && name_count == 0 && class_count == 0 {
        return 0;
    }
    if !valid(regions, count)
        || !valid(groups, rows)
        || !valid(totals, rows)
        || !valid(names, name_count)
        || !valid(classes, class_count)
    {
        return -1;
    }
    let result = unsafe {
        tally(
            slice::from_raw_parts_mut(regions, count as usize),
            slice::from_raw_parts_mut(groups, rows as usize),
            slice::from_raw_parts_mut(totals, rows as usize),
            slice::from_raw_parts(names, name_count as usize),
            slice::from_raw_parts_mut(classes, class_count as usize),
        )
    };
    if result.is_some() {
        0
    } else {
        -1
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn group(size: i64, culture: i32, religion: i32) -> Group {
        Group {
            size,
            culture,
            religion,
            key: 0,
        }
    }

    fn name(culture: i32, religion: i32, rank: i32, hash: u32) -> Name {
        Name {
            culture,
            religion,
            rank,
            hash,
        }
    }

    #[test]
    fn aggregate_by_class_keep_spelling_and_order_and_fold_every_group() {
        let names = [name(0, 1, 4, u32::MAX), name(1, 0, 2, 5), name(0, 1, 1, 17)];
        let mut regions = [
            Region {
                signature: 3,
                end: 5,
                ..Region::default()
            },
            Region {
                signature: 9,
                end: 6,
                ..Region::default()
            },
        ];
        let mut rows = [
            group(5, 0, 1),
            group(8, 1, 1),
            group(9, 2, 2),
            group(7, 2, 1),
            group(0, 0, 0),
            group(11, 0, 1),
        ];
        let mut totals = [Total::default(); 6];
        tally(
            &mut regions,
            &mut rows,
            &mut totals,
            &names,
            &mut [Stamp::default(); 2],
        )
        .unwrap();
        assert_eq!(
            (regions[0].cultures, regions[0].religions, regions[0].pairs),
            (2, 2, 3)
        );
        assert_eq!(
            (totals[0].culture, totals[0].size, totals[0].religion),
            (0, 21, 0)
        );
        assert_eq!(
            (totals[1].culture, totals[1].size, totals[1].religion),
            (1, 8, 1)
        );
        assert_eq!((rows[0].culture, rows[0].religion, rows[0].size), (2, 1, 9));
        assert_eq!((rows[1].culture, rows[1].religion, rows[1].size), (1, 0, 8));
        assert_eq!(
            (rows[2].culture, rows[2].religion, rows[2].size),
            (0, 0, 12)
        );
        let words = [5, u32::MAX as u64, 5, 8, 5, 5, 9, 17, 17, 7, 17, 5];
        assert_eq!(regions[0].signature, words.into_iter().fold(3, mix));
        assert_eq!(regions[1].pairs, 1);
        assert_eq!((totals[5].culture, totals[5].size), (0, 11));
    }

    #[test]
    fn unresolved_class_only_defers_its_own_region_and_sums_wrap() {
        let mut regions = [
            Region {
                end: 1,
                ..Region::default()
            },
            Region {
                end: 3,
                ..Region::default()
            },
        ];
        let mut rows = [group(1, 0, -1), group(i64::MAX, 0, 0), group(1, 0, 0)];
        let mut totals = [Total::default(); 3];
        let mut stamp = [Stamp::default()];
        let names = [name(0, 0, 0, 2)];
        tally(&mut regions, &mut rows, &mut totals, &names, &mut stamp).unwrap();
        assert_eq!(regions[0].pairs, -1);
        assert_eq!(regions[1].pairs, 1);
        assert_eq!(totals[1].size, i64::MIN);
        assert_eq!(rows[1].size, i64::MIN);
        regions[0].end = 4;
        assert!(tally(&mut regions, &mut rows, &mut totals, &names, &mut stamp).is_none());
    }
}
