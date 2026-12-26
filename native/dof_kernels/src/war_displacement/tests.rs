// SPDX-License-Identifier: GPL-3.0-only
use super::*;

struct Scenario {
    actors: Vec<Actor>,
    order: Vec<i32>,
    regions: Vec<Region>,
    rows: Vec<Resident>,
    keys: Vec<Ledger>,
    rules: Rules,
}

impl Scenario {
    fn new() -> Self {
        Self {
            actors: Vec::new(),
            order: Vec::new(),
            regions: Vec::new(),
            rows: Vec::new(),
            keys: Vec::new(),
            rules: Rules {
                safe_below: 0.1,
                return_share: 0.25,
                flee_share: 0.2,
                stay_home: 0.5,
                living_loss: 0.02,
            },
        }
    }

    fn region(&mut self, damage: f32, groups: &[(u64, i64)], waiting: &[(i32, i64)]) {
        self.regions.push(Region {
            population: groups.iter().map(|x| x.1).sum(),
            damage,
            living: 0.7,
            recovery: 0.1,
            flags: SAFE | HOME_OWNER,
            first: self.rows.len() as i32,
            count: groups.len() as i32,
            key_start: self.keys.len() as i32,
            key_count: waiting.len() as i32,
            ..Default::default()
        });
        self.rows
            .extend(groups.iter().map(|&(kind, size)| Resident {
                kind,
                size,
                ..Default::default()
            }));
        self.keys
            .extend(waiting.iter().map(|&(culture, waiting)| Ledger {
                culture,
                waiting,
                ..Default::default()
            }));
    }

    fn actor(&mut self, home: &[i32], abroad: &[i32]) {
        let first = self.order.len() as i32;
        self.order.extend_from_slice(home);
        let end = self.order.len() as i32;
        self.order.extend_from_slice(abroad);
        self.actors.push(Actor {
            first,
            end,
            abroad_end: self.order.len() as i32,
            ..Default::default()
        });
    }

    fn run(&mut self, extra: usize, capacity: usize) -> Result<Vec<Transfer>> {
        let used = self.rows.len();
        self.rows.resize(used + extra, Resident::default());
        let mut events = vec![Transfer::default(); capacity];
        let mut buckets = [0i32; 32];
        let mut lookup = [0i32; 64];
        let mut weights = vec![0; self.order.len()];
        let mut review = Review {
            regions: &mut self.regions,
            order: &self.order,
            rows: &mut self.rows,
            keys: &mut self.keys,
            events: &mut events,
            buckets: &mut buckets,
            by_culture: &mut lookup,
            weights: &mut weights,
            used,
            written: 0,
            rules: self.rules,
        };
        review.run(&mut self.actors)?;
        let (valid, written) = (review.used, review.written);
        self.rows.truncate(valid);
        events.truncate(written);
        Ok(events)
    }

    fn populations(&self) -> Vec<i64> {
        self.regions.iter().map(|r| r.population).collect()
    }
}

fn chain() -> Scenario {
    let mut s = Scenario::new();
    s.region(0.5, &[(1, 1000)], &[]);
    s.region(0.0, &[(1, 100)], &[]);
    s.region(0.5, &[(2, 1000)], &[]);
    s.region(0.0, &[(3, 100)], &[]);
    s.actor(&[0, 1], &[2]);
    s.actor(&[2, 3], &[]);
    s
}

#[test]
fn newly_arrived_people_participate_in_the_next_countrys_turn() {
    let mut s = chain();
    let moves = s.run(4, 16).unwrap();
    assert_eq!(s.populations(), [900, 150, 998, 152]);
    assert_eq!(s.actors[0].event_end, 3);
    assert_eq!(s.actors[1].event_end, 7);
    assert_eq!((s.actors[0].worst, s.actors[1].worst), (0, 2));
    assert_eq!(
        moves[2],
        Transfer {
            source: 0,
            destination: (2 << 16) | 1,
            people: 50
        }
    );
    assert_eq!(
        moves[5],
        Transfer {
            source: (2 << 16) | 1,
            destination: (3 << 16) | 2,
            people: 2
        }
    );
    assert_eq!(moves[6].destination, SETTLED);
    assert_eq!(
        s.regions[0].damage.to_bits(),
        (0.5f32 * (1.0 - 0.1) - 0.001).to_bits()
    );
}

#[test]
fn displaced_keys_are_read_before_any_return_and_first_matching_group_wins() {
    let mut s = Scenario::new();
    s.region(0.0, &[(1, 0), (1, 20)], &[(2, 100), (1, 100)]);
    s.region(0.0, &[(1, 100), (2, 200)], &[]);
    s.region(0.0, &[(1, 300), (2, 100)], &[]);
    s.actor(&[0, 1, 2], &[]);
    let moves = s.run(1, 8).unwrap();
    assert_eq!(
        moves.iter().map(|t| t.people).collect::<Vec<_>>(),
        [17, 8, 7, 18]
    );
    assert_eq!(s.populations(), [70, 276, 374]);
    assert_eq!((s.rows[0].size, s.rows[1].size), (25, 20));
    assert_eq!((s.keys[0].waiting, s.keys[1].waiting), (75, 75));
    assert_eq!(moves[0].destination, 2);
    assert_eq!(moves[2].destination, 0);
}

#[test]
fn half_even_flight_and_first_largest_remainder() {
    let mut s = Scenario::new();
    s.rules.stay_home = 1.0;
    s.rules.flee_share = 0.02;
    s.region(1.0, &[(1, 25), (2, 75)], &[]);
    for _ in 0..3 {
        s.region(0.0, &[(2, 1)], &[]);
    }
    s.actor(&[0, 1, 2, 3], &[]);
    let moves = s.run(0, 2).unwrap();
    assert_eq!(
        moves[0],
        Transfer {
            source: 1,
            destination: 1 << 16,
            people: 2
        }
    );
    assert_eq!(s.populations(), [98, 3, 1, 1]);
}

#[test]
fn closed_borders_and_owner_changes_leave_no_phantom_migrants() {
    let mut s = Scenario::new();
    s.region(0.7, &[(1, 100)], &[(1, 55)]);
    s.regions[0].flags = 0;
    s.actor(&[0], &[]);
    assert!(s.run(0, 0).unwrap().is_empty());
    assert_eq!(s.populations(), [100]);
    assert_eq!(s.regions[0].flags, READ | CLEAR_LEDGER | ADOPT_OWNER);
}

#[test]
fn inaccessible_regions_and_short_scratch_are_rejected() {
    let mut s = chain();
    s.order[1] = -1;
    assert_eq!(s.run(8, 12), Err(Failure::Invalid));
    let mut s = chain();
    s.order[2] = 0;
    assert_eq!(s.run(8, 12), Err(Failure::Invalid));
    let mut s = chain();
    s.regions[2].first = i32::MAX;
    assert_eq!(s.run(8, 12), Err(Failure::Invalid));
    assert_eq!(chain().run(0, 12), Err(Failure::RowsFull));
    let mut short = chain();
    assert_eq!(short.run(8, 1), Err(Failure::LogFull));
    assert_eq!(short.actors.last().unwrap().event_end, 7);
    assert_eq!(chain().run(8, 7).unwrap().len(), 7);
    assert_eq!(unsafe { dof_war_displacement_v1(std::ptr::null()) }, -1);
}

#[test]
fn transport_log_replays_every_size_and_conserves_each_identity() {
    use std::collections::BTreeMap;
    for seed in 1..=64u64 {
        let mut s = Scenario::new();
        s.rules.stay_home = (seed % 9) as f32 / 8.0;
        s.rules.flee_share = 0.77;
        let mut world = Vec::new();
        let mut totals = BTreeMap::new();
        for index in 0..16u64 {
            let mut rows = Vec::new();
            for j in 0..8u64 {
                let key = ((j + seed * 3 + index) % 7) | (((j + index * seed) % 5) << 32);
                let people = ((j * 317 + index * 571 + seed * 821) % 1000) as i64;
                rows.push((key, people));
                *totals.entry(key).or_insert(0i64) += people;
            }
            let damage = [0.99, 0.07, 0.0, 0.35][index as usize % 4];
            s.region(damage, &rows, &[(1, 201), (2, 729), (4, 192)]);
            world.push(rows);
        }
        for start in [0, 4, 8, 12] {
            s.actor(
                &[start, start + 1, start + 2, start + 3],
                &[(start + 4) % 16, (start + 5) % 16],
            );
        }
        let moves = s.run(16 * 40, 32_768).unwrap();
        for t in moves {
            if t.destination == SETTLED {
                continue;
            }
            let origin = &mut world[(t.source >> 16) as usize][t.source as u16 as usize];
            assert!(t.people > 0 && origin.1 >= t.people);
            origin.1 -= t.people;
            let kind = origin.0;
            let dest = &mut world[(t.destination >> 16) as usize];
            let idx = t.destination as u16 as usize;
            assert_eq!(
                idx,
                dest.iter()
                    .position(|&(k, _)| k == kind)
                    .unwrap_or(dest.len())
            );
            if idx == dest.len() {
                dest.push((kind, 0));
            }
            dest[idx].1 += t.people;
        }
        for (region, rows) in s.regions.iter().zip(&world) {
            assert_eq!(region.population, rows.iter().map(|r| r.1).sum());
            assert_eq!(region.count as usize, rows.len());
            let mut next = region.first;
            for &(kind, size) in rows {
                let row = s.rows[next as usize];
                assert_eq!((row.kind, row.size), (kind, size));
                next = row.next;
                *totals.get_mut(&kind).unwrap() -= size;
            }
            assert_eq!(next, -1);
        }
        assert!(totals.values().all(|&count| count == 0));
    }
}
