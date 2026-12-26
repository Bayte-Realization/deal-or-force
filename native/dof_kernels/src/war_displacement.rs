// SPDX-License-Identifier: GPL-3.0-only
//! A weekly displacement review. Inputs are temporary copies. Each country
//! sees all earlier movements. A rejected review publishes no live changes.
//! The ordered log lets the host keep its existing group objects, money
//! ledger and construction commands at their original decision points.

use std::{ops::Range, slice};

const SAFE: i32 = 1;
const HOME_OWNER: i32 = 2;
const READ: i32 = 4;
const DIRTY: i32 = 8;
const CLEAR_LEDGER: i32 = 16;
const ADOPT_OWNER: i32 = 32;
const RETURNED: i32 = 64;
const SETTLED: u32 = u32::MAX;
const LIMIT: i32 = 1 << 20;
const LOCAL_LIMIT: i32 = u16::MAX as i32;

#[repr(C)]
#[derive(Clone, Copy, Default)]
struct Actor {
    first: i32,
    end: i32,
    abroad_end: i32,
    worst: i32,
    event_end: i32,
}

impl Actor {
    fn home(self) -> Range<usize> {
        self.first as usize..self.end as usize
    }
    fn abroad(self) -> Range<usize> {
        self.end as usize..self.abroad_end as usize
    }
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
struct Region {
    population: i64,
    damage: f32,
    living: f32,
    recovery: f32,
    flags: i32,
    first: i32,
    count: i32,
    tail: i32,
    actor: i32,
    key_start: i32,
    key_count: i32,
}

impl Region {
    fn keys(self) -> Range<usize> {
        self.key_start as usize..self.key_start as usize + self.key_count as usize
    }
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
struct Resident {
    kind: u64,
    size: i64,
    next: i32,
    same_hash: i32,
    same_culture: i32,
    address: u32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
struct Ledger {
    waiting: i64,
    found: i64,
    culture: i32,
    first: i32,
    last: i32,
}

/// The upper half of an address names a region in this review, the lower
/// half a position in its group list. SETTLED records a domestic claim.
#[repr(C)]
#[derive(Clone, Copy, Default, PartialEq, Debug)]
struct Transfer {
    source: u32,
    destination: u32,
    people: i64,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
struct Rules {
    safe_below: f32,
    return_share: f32,
    flee_share: f32,
    stay_home: f32,
    living_loss: f32,
}

struct Review<'a> {
    regions: &'a mut [Region],
    order: &'a [i32],
    rows: &'a mut [Resident],
    keys: &'a mut [Ledger],
    events: &'a mut [Transfer],
    buckets: &'a mut [i32],
    by_culture: &'a mut [i32],
    weights: &'a mut [i64],
    used: usize,
    written: usize,
    rules: Rules,
}

#[derive(Clone, Copy, Debug, PartialEq)]
enum Failure {
    Invalid,
    RowsFull,
    LogFull,
}
type Result<T> = std::result::Result<T, Failure>;

impl Review<'_> {
    fn bucket(&self, region: usize, kind: u64) -> usize {
        let v = kind ^ (region as u64).wrapping_mul(0x9e37_79b9_7f4a_7c15);
        let x = (v ^ (v >> 29)).wrapping_mul(0xbf58_476d_1ce4_e5b9);
        (x ^ (x >> 32)) as usize & (self.buckets.len() - 1)
    }

    fn prepare(&mut self, actors: &[Actor]) -> Result<()> {
        if self.regions.len() > LOCAL_LIMIT as usize
            || self.used > self.rows.len()
            || !self.buckets.len().is_power_of_two()
            || self.weights.len() < self.order.len()
            || self.order.iter().any(|&i| i as usize >= self.regions.len())
            || self
                .keys
                .iter()
                .any(|k| k.culture as usize >= self.by_culture.len() || k.waiting < 0)
            || ![
                self.rules.safe_below,
                self.rules.return_share,
                self.rules.flee_share,
                self.rules.stay_home,
                self.rules.living_loss,
            ]
            .iter()
            .all(|v| v.is_finite())
        {
            return Err(Failure::Invalid);
        }
        self.written = 0;
        self.buckets.fill(-1);
        self.by_culture.fill(-1);
        let mut start = 0;
        let mut keys = 0;
        for (index, r) in self.regions.iter_mut().enumerate() {
            if r.first as usize != start
                || !(0..=LOCAL_LIMIT).contains(&r.count)
                || start + r.count as usize > self.used
                || r.key_start as usize != keys
                || r.key_count < 0
                || keys + r.key_count as usize > self.keys.len()
                || r.population < 0
                || !r.damage.is_finite()
                || !r.living.is_finite()
                || !r.recovery.is_finite()
                || r.flags & !(SAFE | HOME_OWNER) != 0
            {
                return Err(Failure::Invalid);
            }
            r.actor = -1;
            keys += r.key_count as usize;
            if r.count == 0 {
                r.first = -1;
                r.tail = -1;
                continue;
            }
            for offset in 0..r.count as usize {
                let row = &mut self.rows[start + offset];
                row.address = ((index as u32) << 16) | offset as u32;
                row.next = (start + offset + 1) as i32;
            }
            start += r.count as usize;
            r.tail = (start - 1) as i32;
            self.rows[start - 1].next = -1;
        }
        if start != self.used || keys != self.keys.len() {
            return Err(Failure::Invalid);
        }
        // Reverse insertion makes the first original group of a kind the
        // first one found, including a group whose current size is zero.
        for i in (0..self.used).rev() {
            let row = self.rows[i];
            let bucket = self.bucket((row.address >> 16) as usize, row.kind);
            self.rows[i].same_hash = self.buckets[bucket];
            self.buckets[bucket] = i as i32;
        }
        let mut next = 0;
        for (index, &actor) in actors.iter().enumerate() {
            if actor.first != next
                || actor.end <= actor.first
                || actor.abroad_end < actor.end
                || actor.abroad_end as usize > self.order.len()
            {
                return Err(Failure::Invalid);
            }
            next = actor.abroad_end;
            for &slot in &self.order[actor.home()] {
                let r = &mut self.regions[slot as usize];
                if r.actor >= 0 {
                    return Err(Failure::Invalid);
                }
                r.actor = index as i32;
            }
            if self.order[actor.abroad()]
                .iter()
                .any(|&slot| self.regions[slot as usize].actor == index as i32)
            {
                return Err(Failure::Invalid);
            }
        }
        if next as usize != self.order.len() {
            return Err(Failure::Invalid);
        }
        Ok(())
    }

    fn record(&mut self, source: u32, destination: u32, people: i64) -> Result<()> {
        // A short log never reaches the host. Finish the bounded count so
        // it can resize once even when many tiny groups flee to many hosts.
        if self.written == (4 * LIMIT) as usize {
            return Err(Failure::LogFull);
        }
        if let Some(next) = self.events.get_mut(self.written) {
            *next = Transfer {
                source,
                destination,
                people,
            };
        }
        self.written += 1;
        Ok(())
    }

    fn destination(&mut self, state: usize, kind: u64) -> Result<usize> {
        let bucket = self.bucket(state, kind);
        let mut i = self.buckets[bucket];
        while i >= 0 {
            let row = self.rows[i as usize];
            if row.kind == kind && row.address >> 16 == state as u32 {
                return Ok(i as usize);
            }
            i = row.same_hash;
        }
        let r = &mut self.regions[state];
        if r.count >= LOCAL_LIMIT {
            return Err(Failure::Invalid);
        }
        let index = self.used;
        let row = self.rows.get_mut(index).ok_or(Failure::RowsFull)?;
        *row = Resident {
            kind,
            size: 0,
            address: ((state as u32) << 16) | r.count as u32,
            next: -1,
            same_hash: self.buckets[bucket],
            same_culture: -1,
        };
        self.buckets[bucket] = index as i32;
        self.used += 1;
        if r.tail < 0 {
            r.first = index as i32;
        } else {
            self.rows[r.tail as usize].next = index as i32;
        }
        r.tail = index as i32;
        r.count += 1;
        Ok(index)
    }

    fn arrive(&mut self, state: usize, like: Resident, people: i64) -> Result<()> {
        let index = self.destination(state, like.kind)?;
        let row = &mut self.rows[index];
        row.size = row.size.checked_add(people).ok_or(Failure::Invalid)?;
        let address = row.address;
        let r = &mut self.regions[state];
        r.population = r.population.checked_add(people).ok_or(Failure::Invalid)?;
        r.flags |= READ | DIRTY;
        self.record(like.address, address, people)
    }

    fn return_home(&mut self, actor: Actor, home: usize) -> Result<()> {
        let region = self.regions[home];
        if region.key_count == 0 {
            return Ok(());
        }
        if region.flags & HOME_OWNER == 0 {
            self.regions[home].flags |= CLEAR_LEDGER;
            return Ok(());
        }
        if region.flags & SAFE == 0 || region.damage >= self.rules.safe_below {
            return Ok(());
        }
        self.regions[home].flags |= RETURNED;
        // Count all cultures before moving any of them. The host has
        // already sorted these keys by the original ordinal strings.
        for ki in region.keys() {
            let key = &mut self.keys[ki];
            let slot = &mut self.by_culture[key.culture as usize];
            if *slot >= 0 {
                return Err(Failure::Invalid);
            }
            *slot = ki as i32;
            key.found = 0;
            key.first = -1;
            key.last = -1;
        }
        for pos in actor.home() {
            let source = self.order[pos] as usize;
            if source == home || self.regions[source].population <= 0 {
                continue;
            }
            self.regions[source].flags |= READ;
            let mut next = self.regions[source].first;
            while next >= 0 {
                let index = next as usize;
                let row = self.rows[index];
                next = row.next;
                if row.size <= 0 {
                    continue;
                }
                let culture = row.kind as u16;
                let ki = *self
                    .by_culture
                    .get(culture as usize)
                    .ok_or(Failure::Invalid)?;
                if ki < 0 {
                    continue;
                }
                let key = &mut self.keys[ki as usize];
                key.found = key.found.checked_add(row.size).ok_or(Failure::Invalid)?;
                self.rows[index].same_culture = -1;
                if key.last < 0 {
                    key.first = index as i32;
                } else {
                    self.rows[key.last as usize].same_culture = index as i32;
                }
                key.last = index as i32;
            }
        }
        for ki in region.keys() {
            let key = self.keys[ki];
            self.by_culture[key.culture as usize] = -1;
            let coming = key
                .waiting
                .min(1.max((key.waiting as f32 * self.rules.return_share).ceil() as i64));
            // The ledger counts the scheduled return. Actual moves are
            // further limited to one tenth of the residents found.
            self.keys[ki].waiting = key.waiting - coming;
            let moving = coming.min(key.found / 10);
            let mut remaining = moving;
            let mut next = key.first;
            let mut previous = usize::MAX;
            let mut include = true;
            while next >= 0 && remaining > 0 {
                let index = next as usize;
                let row = self.rows[index];
                next = row.same_culture;
                let from = (row.address >> 16) as usize;
                if from != previous {
                    // With several displaced cultures an earlier one can
                    // already have emptied this source region.
                    include = region.key_count == 1 || self.regions[from].population > 0;
                    previous = from;
                }
                if !include {
                    continue;
                }
                let proportional =
                    (moving as f64 * (row.size as f64 / key.found as f64)).ceil() as i64;
                let part = remaining.min(row.size).min(proportional);
                if part <= 0 {
                    continue;
                }
                self.rows[index].size -= part;
                let source = &mut self.regions[from];
                source.population = (source.population - part).max(0);
                source.flags |= DIRTY;
                self.arrive(home, row, part)?;
                remaining -= part;
            }
        }
        Ok(())
    }

    // Capture every weight before the first arrival from this origin.
    // Later origins in this review see the population changed by earlier ones.
    fn capacity(&mut self, entries: Range<usize>, home: Option<usize>) -> Result<i64> {
        let mut total = 0i64;
        for pos in entries {
            let index = self.order[pos] as usize;
            let region = self.regions[index];
            let eligible = match home {
                Some(origin) => index != origin && region.damage < self.rules.safe_below,
                None => true,
            };
            let weight = if eligible { region.population } else { 0 };
            self.weights[pos] = weight;
            total = total.checked_add(weight).ok_or(Failure::Invalid)?;
        }
        Ok(total)
    }

    fn spread(
        &mut self,
        entries: Range<usize>,
        total: i64,
        like: Resident,
        people: i64,
    ) -> Result<()> {
        if total <= 0 {
            return Err(Failure::Invalid);
        }
        let mut remaining = people;
        let mut largest_weight = 0;
        let mut largest = 0;
        for pos in entries {
            let weight = self.weights[pos];
            if weight <= 0 {
                continue;
            }
            let state = self.order[pos] as usize;
            if weight > largest_weight {
                largest_weight = weight;
                largest = state;
            }
            let part = remaining.min((people as f64 * (weight as f64 / total as f64)) as i64);
            if part <= 0 {
                continue;
            }
            self.arrive(state, like, part)?;
            remaining -= part;
            if remaining == 0 {
                break;
            }
        }
        if remaining > 0 {
            self.arrive(largest, like, remaining)?;
        }
        Ok(())
    }

    fn flee(&mut self, actor: Actor, source: usize) -> Result<()> {
        let region = self.regions[source];
        let population = region.population;
        let leaving = (population as f32 * region.damage * self.rules.flee_share) as i64;
        if leaving <= 0 || population <= 0 {
            return Ok(());
        }
        self.regions[source].flags |= READ;
        if region.count == 0 {
            return Ok(());
        }
        let leaving = leaving.min(population / 2);
        let room = self.capacity(actor.home(), Some(source))?;
        let abroad = self.capacity(actor.abroad(), None)?;
        let stay = if room > 0 {
            self.rules.stay_home.clamp(0.0, 1.0)
        } else {
            0.0
        };
        if region.flags & HOME_OWNER == 0 {
            self.regions[source].flags |= CLEAR_LEDGER | ADOPT_OWNER;
        }
        let mut gone = 0;
        let mut next = region.first;
        while next >= 0 {
            let index = next as usize;
            let row = self.rows[index];
            next = row.next;
            if row.size <= 0 {
                continue;
            }
            let proportional =
                (leaving as f64 * (row.size as f64 / population as f64)).round_ties_even() as i64;
            let share = proportional.min(row.size).min(leaving - gone);
            if share <= 0 {
                continue;
            }
            let settling = share.min((share as f32 * stay) as i64);
            // A closed foreign border leaves the foreign share at home.
            let emigrating = if abroad > 0 { share - settling } else { 0 };
            let moved = settling + emigrating;
            if moved <= 0 {
                continue;
            }
            self.rows[index].size -= moved;
            gone += moved;
            if settling > 0 {
                self.spread(actor.home(), room, row, settling)?;
                self.record(row.address, SETTLED, settling)?;
            }
            if emigrating > 0 {
                self.spread(actor.abroad(), abroad, row, emigrating)?;
            }
        }
        if gone > 0 {
            self.regions[source].population -= gone;
            self.regions[source].flags |= DIRTY;
        }
        Ok(())
    }

    fn run(&mut self, actors: &mut [Actor]) -> Result<()> {
        self.prepare(actors)?;
        for actor in actors {
            for pos in actor.home() {
                let state = self.order[pos] as usize;
                self.return_home(*actor, state)?;
            }
            actor.worst = -1;
            for pos in actor.home() {
                let state = self.order[pos] as usize;
                let r = self.regions[state];
                if r.damage <= 0.0 {
                    continue;
                }
                self.regions[state].living =
                    (r.living - r.damage * self.rules.living_loss).clamp(0.0, 1.0);
                self.flee(*actor, state)?;
                let reduced = r.damage * (1.0 - r.recovery) - 0.001;
                let damage = if reduced < 0.0005 { 0.0 } else { reduced };
                self.regions[state].damage = damage;
                if actor.worst < 0 || damage > self.regions[actor.worst as usize].damage {
                    actor.worst = state as i32;
                }
            }
            actor.event_end = self.written as i32;
        }
        if self.written > self.events.len() {
            return Err(Failure::LogFull);
        }
        Ok(())
    }
}

#[repr(C)]
pub struct Window {
    actors: *mut Actor,
    regions: *mut Region,
    order: *const i32,
    rows: *mut Resident,
    keys: *mut Ledger,
    events: *mut Transfer,
    buckets: *mut i32,
    by_culture: *mut i32,
    weights: *mut i64,
    actor_count: i32,
    region_count: i32,
    order_count: i32,
    row_count: i32,
    row_capacity: i32,
    key_count: i32,
    event_capacity: i32,
    bucket_count: i32,
    cultures: i32,
    rules: Rules,
}

unsafe fn buffer<'a, T>(ptr: *mut T, count: i32) -> Result<&'a mut [T]> {
    if count == 0 {
        return Ok(&mut []);
    }
    if !(1..=4 * LIMIT).contains(&count) || ptr.is_null() || !ptr.is_aligned() {
        return Err(Failure::Invalid);
    }
    Ok(unsafe { slice::from_raw_parts_mut(ptr, count as usize) })
}

unsafe fn execute(w: &Window) -> Result<()> {
    if !(1..=LOCAL_LIMIT).contains(&w.region_count)
        || !(1..=w.region_count).contains(&w.actor_count)
        || !(w.actor_count..=LIMIT).contains(&w.order_count)
        || !(0..=LIMIT).contains(&w.row_capacity)
        || !(0..=w.row_capacity).contains(&w.row_count)
        || !(1..=65536).contains(&w.cultures)
        || !(1..=4 * LIMIT).contains(&w.event_capacity)
        || w.order.is_null()
        || !w.order.is_aligned()
    {
        return Err(Failure::Invalid);
    }
    let actors = unsafe { buffer(w.actors, w.actor_count)? };
    let mut review = unsafe {
        Review {
            regions: buffer(w.regions, w.region_count)?,
            order: slice::from_raw_parts(w.order, w.order_count as usize),
            rows: buffer(w.rows, w.row_capacity)?,
            keys: buffer(w.keys, w.key_count)?,
            events: buffer(w.events, w.event_capacity)?,
            buckets: buffer(w.buckets, w.bucket_count)?,
            by_culture: buffer(w.by_culture, w.cultures)?,
            weights: buffer(w.weights, w.order_count)?,
            used: w.row_count as usize,
            written: 0,
            rules: w.rules,
        }
    };
    review.run(actors)
}

/// Simulate one ordered window. Return 1 on success, -2 or -3 for a full
/// resident or transfer buffer, -1 otherwise. On any failure the host
/// discards scratch changes. On -3 the last event_end, if beyond capacity,
/// gives the required length for replay from the original world.
///
/// # Safety
/// Keep the descriptor and all arrays pinned, aligned and initialized in
/// single allocations. The order array and weights have order_count rows.
/// Rows and events have their capacity lengths, all other arrays their
/// respective counts. All scratch arrays are exclusively writable and
/// disjoint from each other, the order array and the descriptor.
#[no_mangle]
pub unsafe extern "C" fn dof_war_displacement_v1(window: *const Window) -> i32 {
    if window.is_null() || !window.is_aligned() {
        return -1;
    }
    match unsafe { execute(&*window) } {
        Ok(()) => 1,
        Err(Failure::Invalid) => -1,
        Err(Failure::RowsFull) => -2,
        Err(Failure::LogFull) => -3,
    }
}

#[cfg(test)]
mod tests;
