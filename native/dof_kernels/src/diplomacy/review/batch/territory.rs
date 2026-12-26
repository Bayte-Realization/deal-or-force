// SPDX-License-Identifier: GPL-3.0-only
//! Directed possibilities for claims, cores and remembered homelands.
//! This is an exclusion index. The few hits still need the live diplomatic
//! rules, including renunciations, subject status and current population.

use super::valid;
use std::slice;

const BAD_INPUT: i32 = -1;
const NEED_SPACE: i32 = -2;
const LIMIT: i32 = 1 << 20;

// Links are one-based. Zero means absent, leaving every signed map and
// country identifier usable (including zero and the negative map ids).
#[repr(C)]
pub struct Actor {
    map: i32,
    id: i32,
    previous_tag: u32,
}

#[repr(C)]
pub struct Region {
    map: i32,
    origin: i32,
    owner_map: i32,
    claims_end: u32,
}

#[repr(C)]
pub struct Home {
    claimant: i32,
    map: i32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct MapEntry {
    key: i32,
    direct: u32,
    parts: u32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Resolved {
    actor: u32,
    next_part: u32,
}

// The caller supplies space for at least twice as many keys as either
// pass can insert. A missing key therefore always reaches an empty slot.
#[inline]
fn map_entry(table: &mut [MapEntry], key: i32) -> &mut MapEntry {
    let mask = table.len() - 1;
    let mut at = (key as u32).wrapping_mul(0x9e37_79b9) as usize & mask;
    while table[at].key != key && (table[at].direct | table[at].parts) != 0 {
        at = (at + 1) & mask;
    }
    table[at].key = key;
    &mut table[at]
}

struct Pairs<'a> {
    keys: &'a mut [u64],
    count: usize,
}

impl Pairs<'_> {
    #[inline]
    fn add(&mut self, claimant: i32, holder: i32) -> Result<(), i32> {
        if claimant == holder {
            return Ok(());
        }
        let key = ((claimant as u32 as u64) << 32) | holder as u32 as u64;
        // Match PairKeyComparer. A non-self pair can never be the empty key.
        let mask = self.keys.len() - 1;
        let mut i = (key.wrapping_mul(0x9e37_79b9_7f4a_7c15) >> 32) as usize & mask;
        loop {
            if self.keys[i] == key {
                return Ok(());
            }
            if self.keys[i] == 0 {
                if self.count >= self.keys.len() * 3 / 4 {
                    return Err(NEED_SPACE);
                }
                self.keys[i] = key;
                self.count += 1;
                return Ok(());
            }
            i = (i + 1) & mask;
        }
    }
}

fn build(
    actors: &[Actor],
    regions: &[Region],
    claims: &[u32],
    homes: &[Home],
    table: &mut [MapEntry],
    owned: &mut [Resolved],
    keys: &mut [u64],
) -> Result<i32, i32> {
    if !table.len().is_power_of_two()
        || table.len() < (actors.len() * 2).max(regions.len() * 4)
        || owned.len() != regions.len()
        || !keys.len().is_power_of_two()
        || keys.len() < 4
    {
        return Err(BAD_INPUT);
    }

    table.fill(MapEntry::default());
    for (i, actor) in actors.iter().enumerate() {
        // Only a strictly earlier actor may share this tag. No cycles.
        if actor.previous_tag as usize > i {
            return Err(BAD_INPUT);
        }
        let entry = map_entry(table, actor.map);
        if entry.direct == 0 {
            entry.direct = (i + 1) as u32;
        }
    }

    keys.fill(0);
    let mut pairs = Pairs { keys, count: 0 };
    let mut start = 0;
    for (i, region) in regions.iter().enumerate() {
        let actor = map_entry(table, region.owner_map).direct;
        owned[i] = Resolved {
            actor,
            next_part: 0,
        };
        let end = region.claims_end as usize;
        let heads = claims.get(start..end).ok_or(BAD_INPUT)?;
        start = end;
        for &head in heads {
            if head as usize > actors.len() {
                return Err(BAD_INPUT);
            }
            if actor == 0 {
                continue;
            }
            let holder = actors[actor as usize - 1].id;
            let mut link = head;
            while link != 0 {
                let claimant = &actors[link as usize - 1];
                pairs.add(claimant.id, holder)?;
                link = claimant.previous_tag;
            }
        }
    }
    if start != claims.len() {
        return Err(BAD_INPUT);
    }

    // Reuse the owner lookup storage for the region map. The original map
    // names its last direct holder, and every owned partition contributes.
    table.fill(MapEntry::default());
    for (i, region) in regions.iter().enumerate() {
        if owned[i].actor == 0 {
            continue;
        }
        let link = (i + 1) as u32;
        map_entry(table, region.map).direct = link;
        if region.origin != region.map {
            let origin = map_entry(table, region.origin);
            owned[i].next_part = origin.parts;
            origin.parts = link;
        }
    }

    for home in homes {
        let entry = map_entry(table, home.map);
        if entry.direct != 0 {
            let direct = owned[entry.direct as usize - 1];
            pairs.add(home.claimant, actors[direct.actor as usize - 1].id)?;
        }
        let mut link = entry.parts;
        while link != 0 {
            let part = owned[link as usize - 1];
            pairs.add(home.claimant, actors[part.actor as usize - 1].id)?;
            link = part.next_part;
        }
    }
    Ok(pairs.count as i32)
}

/// # Safety
/// All buffers are pinned for this call. The three writable slices are
/// disjoint from each other and the inputs. The caller provides one resolved
/// slot per region. A negative result discards the entire scratch table.
#[no_mangle]
pub unsafe extern "C" fn dof_opinion_disputes_v1(
    actors: *const Actor,
    countries: i32,
    regions: *const Region,
    states: i32,
    claims: *const u32,
    titles: i32,
    homes: *const Home,
    homelands: i32,
    table: *mut MapEntry,
    capacity: i32,
    owned: *mut Resolved,
    keys: *mut u64,
    slots: i32,
) -> i32 {
    if !(1..=LIMIT).contains(&countries)
        || !(1..=LIMIT).contains(&states)
        || !(0..=LIMIT).contains(&titles)
        || !(0..=LIMIT).contains(&homelands)
        || capacity > 4 * LIMIT
        || slots > 4 * LIMIT
        || !valid(actors, countries)
        || !valid(regions, states)
        || (titles != 0 && !valid(claims, titles))
        || (homelands != 0 && !valid(homes, homelands))
        || !valid(table, capacity)
        || !valid(owned, states)
        || !valid(keys, slots)
    {
        return BAD_INPUT;
    }
    unsafe {
        build(
            slice::from_raw_parts(actors, countries as usize),
            slice::from_raw_parts(regions, states as usize),
            if titles == 0 {
                &[]
            } else {
                slice::from_raw_parts(claims, titles as usize)
            },
            if homelands == 0 {
                &[]
            } else {
                slice::from_raw_parts(homes, homelands as usize)
            },
            slice::from_raw_parts_mut(table, capacity as usize),
            slice::from_raw_parts_mut(owned, states as usize),
            slice::from_raw_parts_mut(keys, slots as usize),
        )
        .unwrap_or_else(|status| status)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn actor(map: i32, id: i32, previous_tag: u32) -> Actor {
        Actor {
            map,
            id,
            previous_tag,
        }
    }

    fn region(map: i32, origin: i32, owner_map: i32, claims_end: u32) -> Region {
        Region {
            map,
            origin,
            owner_map,
            claims_end,
        }
    }

    fn fixture(
        actors: &[Actor],
        regions: &[Region],
        claims: &[u32],
        homes: &[Home],
        keys: &mut [u64],
    ) -> Result<i32, i32> {
        let mut table = [MapEntry::default(); 32];
        let mut owned = [Resolved::default(); 8];
        build(
            actors,
            regions,
            claims,
            homes,
            &mut table,
            &mut owned[..regions.len()],
            keys,
        )
    }

    #[test]
    fn owners_tags_partitions_and_signed_maps() {
        let actors = [
            actor(-1, 0, 0),
            actor(-1, 99, 0),
            actor(2, 2, 0),
            actor(0, -7, 3),
        ];
        let regions = [
            region(7, 7, -1, 1),
            region(39, 7, 2, 2),
            region(71, 7, 0, 2),
            region(103, 7, 404, 3),
        ];
        let homes = [
            Home {
                claimant: 8,
                map: 7,
            },
            Home {
                claimant: 8,
                map: 39,
            },
            Home {
                claimant: 2,
                map: 39,
            },
            Home {
                claimant: -7,
                map: i32::MIN,
            },
        ];
        let mut keys = [u64::MAX; 16];
        let result = fixture(&actors, &regions, &[4, 3, 1], &homes, &mut keys);
        assert_eq!(result, Ok(5));
        let mut actual: Vec<_> = keys
            .iter()
            .copied()
            .filter(|&k| k != 0)
            .map(|k| ((k >> 32) as i32, k as i32))
            .collect();
        actual.sort_unstable();
        assert_eq!(actual, [(-7, 0), (2, 0), (8, -7), (8, 0), (8, 2)]);
        assert_eq!(
            fixture(&actors, &regions, &[0, 0, 0], &[], &mut keys),
            Ok(0)
        );
        assert!(keys.iter().all(|&key| key == 0));
    }

    #[test]
    fn duplicate_region_map_keeps_last_direct_owner() {
        let actors = [actor(1, 6, 0), actor(2, 7, 0)];
        let regions = [region(0, 0, 1, 0), region(0, 0, 2, 0)];
        let mut keys = [0; 8];
        assert_eq!(
            fixture(
                &actors,
                &regions,
                &[],
                &[Home {
                    claimant: 0,
                    map: 0
                }],
                &mut keys
            ),
            Ok(1)
        );
        assert!(keys.contains(&7));
    }

    #[test]
    fn rejects_bad_chains_boundaries_and_small_output() {
        let mut keys = [0; 4];
        let actors = [actor(1, 1, 0)];
        let a = region(5, 5, 1, 1);
        assert_eq!(
            fixture(&[actor(1, 1, 1)], &[], &[], &[], &mut keys),
            Err(BAD_INPUT)
        );
        assert_eq!(fixture(&actors, &[a], &[2], &[], &mut keys), Err(BAD_INPUT));
        assert_eq!(
            fixture(&actors, &[region(5, 5, 1, 1)], &[], &[], &mut keys),
            Err(BAD_INPUT)
        );
        assert_eq!(
            fixture(&actors, &[region(5, 5, 1, 0)], &[1], &[], &mut keys),
            Err(BAD_INPUT)
        );
        let homes = [2, 3, 4, 5].map(|claimant| Home { claimant, map: 5 });
        assert_eq!(
            fixture(&actors, &[region(5, 5, 1, 0)], &[], &homes, &mut keys),
            Err(NEED_SPACE)
        );
    }
}
