// SPDX-License-Identifier: GPL-3.0-only
//! A row contributes zero, one or two promises. Cutting a row removes both
//! directions immediately, so no later decision can rely on a former ally.

pub(super) const ALLIED: u32 = 1;
pub(super) const RIVAL: u32 = 2;
pub(super) const GUARANTEES_A: u32 = 4;
pub(super) const GUARANTEES_B: u32 = 8;
pub(super) const HUMAN_A: u32 = 16;
pub(super) const HUMAN_B: u32 = 32;
pub(super) const LIVING_A: u32 = 64;
pub(super) const LIVING_B: u32 = 128;

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub(super) struct Pair {
    pub a: u32,
    pub b: u32,
    pub flags: u32,
}

impl Pair {
    pub fn has(self, flags: u32) -> bool {
        self.flags & flags != 0
    }

    pub fn humans(self) -> u32 {
        (self.flags & (HUMAN_A | HUMAN_B)).count_ones()
    }

    pub fn key(self) -> u64 {
        key(self.a, self.b)
    }
}

fn key(a: u32, b: u32) -> u64 {
    (u64::from(a.min(b)) << 32) | u64::from(a.max(b))
}

pub(super) trait Edge {
    fn pair(&self) -> Pair;
}

#[repr(C)]
pub(super) struct Member {
    pub country: u32,
    // Two entries per war in the index, attacker first.
    pub side: u32,
}

const END: u32 = u32::MAX;

pub(super) struct Graph<'a> {
    head: &'a mut [u32],
    next: &'a mut [u32],
    removed: &'a mut [u32],
    rivals: &'a [u64],
    wars: &'a [u64],
    stride: usize,
}

impl<'a> Graph<'a> {
    pub(super) fn build<R: Edge>(
        countries: usize,
        war_count: usize,
        rows: &[R],
        parties: &[Member],
        links: &'a mut [u32],
        maps: &'a mut [u64],
    ) -> Option<Self> {
        // There are two links per pair, even for one-sided guarantees.
        let stride = war_count.div_ceil(64) * 2;
        let links = links.get_mut(..countries + 3 * rows.len())?;
        let maps = maps.get_mut(..countries * stride + rows.len())?;
        let (head, rest) = links.split_at_mut(countries);
        let (removed, next) = rest.split_at_mut(rows.len());
        let (wars, rivals) = maps.split_at_mut(countries * stride);
        head.fill(END);
        removed.fill(0);
        wars.fill(0);
        for member in parties {
            let country = member.country as usize;
            let side = member.side as usize;
            if country >= countries || side / 2 >= war_count {
                return None;
            }
            let war = side / 2;
            let word = country * stride + (war / 64) * 2 + side % 2;
            wars[word] |= 1u64 << (war % 64);
        }

        let mut count = 0;
        for (index, row) in rows.iter().enumerate() {
            let pair = row.pair();
            let a = pair.a as usize;
            let b = pair.b as usize;
            if a >= countries || b >= countries || a == b {
                return None;
            }
            if pair.has(RIVAL) {
                rivals[count] = pair.key();
                count += 1;
            }
            if pair.has(ALLIED | GUARANTEES_A) {
                next[index * 2] = head[a];
                head[a] = (index * 2) as u32;
            }
            if pair.has(ALLIED | GUARANTEES_B) {
                next[index * 2 + 1] = head[b];
                head[b] = (index * 2 + 1) as u32;
            }
        }
        let rivals = &mut rivals[..count];
        rivals.sort_unstable();
        Some(Self { head, next, removed, rivals, wars, stride })
    }

    pub(super) fn cut(&mut self, row: usize) {
        self.removed[row] = 1;
    }

    fn protected<'r, R: Edge>(
        &'r self,
        rows: &'r [R],
        actor: u32,
    ) -> impl Iterator<Item = (u32, bool)> + 'r {
        let mut link = self.head[actor as usize];
        std::iter::from_fn(move || {
            while link != END {
                let edge = link as usize;
                link = self.next[edge];
                if self.removed[edge / 2] != 0 {
                    continue;
                }
                let pair = rows[edge / 2].pair();
                return Some(if edge & 1 == 0 {
                    (pair.b, pair.has(LIVING_B))
                } else {
                    (pair.a, pair.has(LIVING_A))
                });
            }
            None
        })
    }

    fn service(&self, id: u32) -> &[u64] {
        let start = id as usize * self.stride;
        &self.wars[start..start + self.stride]
    }

    fn enemies(&self, a: u32, b: u32) -> bool {
        self.service(a).chunks_exact(2).zip(self.service(b).chunks_exact(2))
            .any(|(x, y)| (x[0] & y[1]) | (x[1] & y[0]) != 0)
    }

    pub(super) fn fighting_together(&self, pair: Pair) -> bool {
        self.service(pair.a).chunks_exact(2).zip(self.service(pair.b).chunks_exact(2))
            .any(|(x, y)| {
                let together = (x[0] & y[0]) | (x[1] & y[1]);
                let opposed = (x[0] & y[1]) | (x[1] & y[0]);
                together & !opposed != 0
            })
    }

    fn conflict<R: Edge>(&self, rows: &[R], actor: u32, partner: u32) -> bool {
        self.protected(rows, actor).any(|(third, _)| {
            third != partner &&
                (self.enemies(partner, third) || self.rivals.binary_search(&key(partner, third)).is_ok())
        })
    }

    pub(super) fn conflicts<R: Edge>(&self, rows: &[R], pair: Pair) -> bool {
        self.conflict(rows, pair.a, pair.b) || self.conflict(rows, pair.b, pair.a)
    }

    fn first_attacked<R: Edge>(&self, rows: &[R], actor: u32, partner: u32) -> Option<u32> {
        self.protected(rows, actor)
            .filter_map(|(id, alive)| (alive && id != partner && self.enemies(partner, id)).then_some(id))
            .min()
    }

    // The country protecting the lowest-numbered living victim speaks.
    // The first signatory wins a tie, independent of graph traversal order.
    pub(super) fn offended<R: Edge>(&self, rows: &[R], pair: Pair) -> Option<u32> {
        if self.stride == 0 {
            return None;
        }
        let left = self.first_attacked(rows, pair.a, pair.b);
        let right = self.first_attacked(rows, pair.b, pair.a);
        match (left, right) {
            (None, None) => None,
            (Some(a), Some(b)) if a > b => Some(pair.b),
            (None, Some(_)) => Some(pair.b),
            (Some(_), _) => Some(pair.a),
        }
    }
}
