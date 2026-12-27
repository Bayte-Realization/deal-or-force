// SPDX-License-Identifier: GPL-3.0-only
//! The opinion pass needs only the final opinion. Reuse the scalar scorer,
//! gathering the immutable country terms directly in the order of the pairs.
use super::{score_one, PAIR_FLAG_BOTH_GP, PAIR_FLAG_CLAIM_OR_HOME, PAIR_FLAG_IMAGES_ON};

mod batch;
mod notoriety;
mod alliances;

#[repr(C)]
pub struct Policy {
    seed: u32,
    day: i32,
    shift: f32,
    ideology: f32,
    social: f32,
    identity: f32,
    floor: f32,
    ceiling: f32,
}

#[repr(C)]
pub struct Country {
    tag: u32, // up to four upper-case ASCII bytes, left-aligned in reading order
    culture: i32,
    faith: i32,
    great: i32,
    economy: f32,
    authority: f32,
}

#[repr(C)]
pub struct Pair {
    a: u32,
    b: u32,
    ab: f32,
    ba: f32,
    left: f32,
    right: f32,
    bonus: f32,
    base: f32,
    against: f32,
    support: f32,
}

// Match GeopoliticalCycle's replay sequence, including the tag terminator.
#[inline]
fn mix(h: u32, v: u8) -> u32 {
    (h ^ v as u32).wrapping_mul(16777619)
}

#[inline]
fn word(h: u32, v: u32) -> u32 {
    v.to_le_bytes().into_iter().fold(h, mix)
}

#[inline]
fn tag(mut h: u32, v: u32) -> u32 {
    for b in v.to_be_bytes() {
        if b == 0 {
            break;
        }
        h = mix(h, b);
    }
    mix(h, 0x5a)
}

#[inline]
fn phase(pair: u32, epoch: u32, salt: u32) -> f32 {
    let mut v = word(word(pair, epoch), salt);
    v = (v ^ (v >> 16)).wrapping_mul(0x85ebca6b);
    v = (v ^ (v >> 13)).wrapping_mul(0xc2b2ae35);
    (((v ^ (v >> 16)) & 0xffffff) as f32 / 16777216.0) * 2.0 - 1.0
}

// All pairs in a synchronous review share the same position in the cycle.
// The weekly witness pass needs the same bias for the displayed breakdown.
struct Cycle {
    seed: u32,
    decade: u32,
    century: u32,
    ramp: f32,
    blend: f32,
    shift: f32,
}

impl Cycle {
    fn new(policy: &Policy) -> Self {
        let days = policy.day as u32;
        let t = (days % 3650) as f32 / 3650.0;
        Self {
            seed: word(2166136261, policy.seed),
            decade: days / 3650,
            century: days / 36500,
            ramp: ((policy.day as f32 - 365.0) / 1095.0).clamp(0.0, 1.0),
            blend: t * t * (3.0 - 2.0 * t),
            shift: policy.shift,
        }
    }

    #[inline]
    fn bias(&self, a: &Country, b: &Country) -> f32 {
        let key = tag(tag(self.seed, a.tag.min(b.tag)), a.tag.max(b.tag));
        let now = phase(key, self.decade, 0xb10c);
        let next = phase(key, self.decade + 1, 0xb10c);
        let slow = phase(key, self.century, 0xce47);
        // PairBias is consumed past day 365, after its 180-day ramp.
        ((now + (next - now) * self.blend) * 0.68 + slow * 0.32 + self.shift).clamp(-1.0, 1.0)
    }
}

#[inline]
fn identity_affinity(weight: f32, a: &Country, b: &Country) -> f32 {
    let mut affinity = 0.0;
    if weight > 0.0 {
        if a.faith != 0 && a.faith == b.faith {
            affinity += weight;
        }
        if a.culture != 0 && a.culture == b.culture {
            affinity += weight * 0.5;
        }
    }
    affinity
}

fn review(p: &Policy, countries: &[Country], pairs: &[Pair], scores: &mut [f32]) -> i32 {
    if scores.len() != pairs.len()
        || p.day < 0
        || pairs.iter().any(|row| {
            row.a as usize >= countries.len()
                || row.b as usize >= countries.len()
                || row.a == row.b
                || countries[row.a as usize].tag == 0
                || countries[row.b as usize].tag == 0
        })
    {
        return -2;
    }
    let cycle = Cycle::new(p);
    for (r, out) in pairs.iter().zip(scores) {
        let a = &countries[r.a as usize];
        let b = &countries[r.b as usize];
        let mut flags = PAIR_FLAG_IMAGES_ON;
        if r.left != 0.0 || r.right != 0.0 {
            flags |= PAIR_FLAG_CLAIM_OR_HOME;
        }
        let mut bias = 0.0;
        if cycle.ramp > 0.0 {
            if a.great != 0 && b.great != 0 {
                flags |= PAIR_FLAG_BOTH_GP;
            }
            bias = cycle.bias(a, b);
        }
        *out = score_one(
            flags,
            a.economy,
            a.authority,
            b.economy,
            b.authority,
            r.ab,
            r.ba,
            r.left,
            r.right,
            r.bonus,
            bias,
            r.base,
            r.against,
            r.support,
            identity_affinity(p.identity, a, b),
            p.ideology,
            p.social,
            cycle.ramp,
            p.floor.min(0.0),
            p.ceiling.max(0.0),
        )
        .4;
    }
    0
}

/// # Safety
/// All nonempty buffers must point to aligned storage of the stated count
/// for this call. The policy is one initialized value. The scores buffer is
/// separate, writable, and as long as the pair array. No pointer is retained.
#[no_mangle]
pub unsafe extern "C" fn dof_opinion_review_v1(
    policy: *const Policy,
    countries: *const Country,
    slots: i32,
    pairs: *const Pair,
    count: i32,
    scores: *mut f32,
) -> i32 {
    if policy.is_null()
        || countries.is_null()
        || pairs.is_null()
        || scores.is_null()
        || !(1..=1048576).contains(&slots)
        || !(1..=16384).contains(&count)
    {
        return -1;
    }
    unsafe {
        review(
            &*policy,
            std::slice::from_raw_parts(countries, slots as usize),
            std::slice::from_raw_parts(pairs, count as usize),
            std::slice::from_raw_parts_mut(scores, count as usize),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn validates_all_pairs_before_write_and_is_symmetric() {
        let mut p = Policy {
            seed: 3,
            day: 3650,
            shift: 0.12,
            ideology: 15.,
            social: 11.,
            identity: 4.,
            floor: -17.,
            ceiling: 9.,
        };
        let cs = [0x41414100, 0x41414200].map(|tag| Country {
            tag,
            culture: 1,
            faith: 2,
            great: 0,
            economy: 0.,
            authority: 0.,
        });
        let mut pairs = [0, 1].map(|a| Pair {
            a,
            b: 1 - a,
            ab: 0.,
            ba: 0.,
            left: 0.,
            right: 0.,
            bonus: 0.,
            base: 0.,
            against: 0.,
            support: 0.,
        });
        let mut out = [123.; 2];
        for day in [0, 365, 366, 3649, 3650, 36500, i32::MAX] {
            p.day = day;
            assert_eq!(review(&p, &cs, &pairs, &mut out), 0);
            assert_eq!(out[0].to_bits(), out[1].to_bits());
        }
        out.fill(123.);
        pairs[1].b = 2;
        assert_eq!(review(&p, &cs, &pairs, &mut out), -2);
        assert_eq!(out, [123.; 2]);
    }
}
