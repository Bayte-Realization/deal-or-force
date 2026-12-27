// SPDX-License-Identifier: GPL-3.0-only
//! Skilled migration. One forecast covers consecutive source countries.
//! Only the live campaign can settle a household or spend a destination's
//! intake quota. The host discards forecasts superseded by earlier arrivals.

use std::slice::{from_raw_parts as read, from_raw_parts_mut as write};

const WAR: u32 = 1;
const RETENTION: u32 = 2;
const STRICT: u32 = 4;
const COHESION: u32 = 8;
const BARRED: u16 = 1;
const FRIENDLY: u16 = 2;

#[repr(C)]
#[derive(Clone, Copy, Default)]
struct Origin {
    country: i32,
    start: i32,
    end: i32,
    continent: i32,
    faith: i32,
    family: i32,
    primary: i32,
    policies: u32,
    living: f32,
    inflation: f32,
    food: f32,
    destination: i32,
    trade_end: i32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
struct Host {
    country: i32,
    continent: i32,
    faith: i32,
    family: i32,
    start: i32,
    end: i32,
    living: f32,
    stability: f32,
    productivity: f32,
    open_doors: f32,
    labour: f32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
struct Region {
    damage: f32,
    stress: f32,
    stability: f32,
    radicalism: f32,
    employment: f32,
    divergence: f32,
    approval: f32,
    identity: f32,
    living: f32,
    literacy: f32,
    universities: i32,
    labs: i32,
    active: i32,
    pressure: f32,
}

// Two diplomatic flags per host and a one-based local index. Avoid
// retaining a matrix of mostly empty floats as a campaign grows.
#[repr(transparent)]
#[derive(Clone, Copy, Default)]
struct Link(u16);

impl Link {
    fn trade(self, row: &[f32]) -> Option<f32> {
        match (self.0 >> 2) as usize {
            0 => Some(0.0),
            slot => row.get(slot - 1).copied(),
        }
    }
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
struct Rules {
    stability: f32,
    living: f32,
}

#[inline]
fn positive(value: f32) -> f32 {
    // Match MathF.Max(0, x), including either signed zero. An unordered
    // intermediate must reach the nonfinite guard, never become zero.
    if value <= 0.0 {
        0.0
    } else {
        value
    }
}

/// Country terms repeated for every region. Keep separate terms because
/// the order of addition in a saved pressure matters.
struct Policy {
    war: f32,
    inflation: f32,
    famine: f32,
    retention: f32,
    controls: f32,
    education: f32,
    mobility: f32,
}

impl Policy {
    fn of(origin: &Origin) -> Self {
        let strict = origin.policies & STRICT != 0;
        Self {
            war: if origin.policies & WAR != 0 {
                0.18
            } else {
                0.0
            },
            inflation: if origin.inflation > 0.12 {
                (origin.inflation - 0.12).clamp(0.0, 0.40) * 0.25
            } else {
                0.0
            },
            famine: if origin.food < 0.45 {
                (0.45 - origin.food) * 0.65
            } else {
                0.0
            },
            retention: if origin.policies & RETENTION != 0 {
                0.22
            } else {
                0.0
            },
            controls: if strict { 0.18 } else { 0.0 },
            education: if origin.policies & COHESION != 0 {
                0.05
            } else {
                0.0
            },
            mobility: if strict { 0.55 } else { 1.0 },
        }
    }

    fn pressure(&self, region: &Region, rules: Rules) -> f32 {
        if region.active == 0 {
            return 0.0;
        }
        let damage = region.damage.clamp(0.0, 1.0);
        let stress = region.stress.clamp(0.0, 1.0);
        let politics =
            if region.divergence >= 0.45 && region.approval >= 0.0 && region.approval < 0.40 {
                (region.divergence - 0.40) * 0.22
            } else {
                0.0
            };
        let youth = if region.living < 0.42 && region.literacy < 0.72 && stress > 0.15 {
            0.12
        } else {
            0.0
        };
        let refugees = if damage > 0.10 {
            (damage - 0.10) * 0.55
        } else {
            0.0
        };
        let push = self.war
            + damage * 0.45
            + stress * 0.30
            + positive(rules.stability - region.stability) * 0.65
            + positive(region.radicalism - 0.30) * 0.32
            + positive(0.88 - region.employment) * 0.35
            + politics
            + region.identity * 0.18
            + self.inflation
            + youth
            + refugees
            + self.famine;
        let living = positive(region.living - rules.living) * 0.55;
        let campus = (region.universities as f32 * 0.04 + region.labs as f32 * 0.06).min(0.24);
        let anchor = living + campus + self.retention + self.controls + self.education;
        let base =
            0.40 + 0.60 * region.literacy.clamp(0.0, 1.0) + if damage > 0.10 { 0.35 } else { 0.0 };
        let mobility = base * self.mobility;
        (positive(push - anchor) * mobility).clamp(0.0, 1.0)
    }
}

impl Region {
    fn valid(&self) -> bool {
        self.active == 0
            || (self.active == 1
                && self.damage.is_finite()
                && self.stress.is_finite()
                && self.stability.is_finite()
                && self.radicalism.is_finite()
                && self.employment.is_finite()
                && self.divergence.is_finite()
                && self.approval.is_finite()
                && self.identity.is_finite()
                && self.living.is_finite()
                && self.literacy.is_finite())
    }
}

impl Host {
    fn valid(&self, count: usize) -> bool {
        self.start >= 0
            && self.start <= self.end
            && self.end as usize <= count
            && self.living.is_finite()
            && self.stability.is_finite()
            && self.productivity.is_finite()
            && self.open_doors.is_finite()
            && self.labour.is_finite()
    }

    fn affinity(&self, from: &Origin, peoples: &[i32]) -> f32 {
        // The ids are assigned with the campaign's case-insensitive
        // comparer. A denomination or an older alias may share a family.
        let faith = from.faith >= 0 && (self.faith == from.faith || self.family == from.family);
        let culture = from.primary >= 0
            && peoples[self.start as usize..self.end as usize].contains(&from.primary);
        if faith || culture {
            0.16
        } else {
            0.0
        }
    }

    fn score(&self, from: &Origin, link: Link, trade: f32, peoples: &[i32]) -> f32 {
        let continent = if from.continent == self.continent {
            0.18
        } else {
            0.0
        };
        let friendly = if link.0 & FRIENDLY != 0 { 0.12 } else { 0.0 };
        (self.living - from.living) * 1.35
            + self.stability
            + trade * 0.85
            + continent
            + friendly
            + self.productivity
            + self.affinity(from, peoples)
            + self.open_doors
            + self.labour
    }
}

fn choose(
    origin: &Origin,
    hosts: &[Host],
    links: &[Link],
    peoples: &[i32],
    trades: &[f32],
) -> Option<i32> {
    let mut best = -1;
    let mut score = 0.12;
    let cutoff = origin.living + 0.05;
    for (slot, (host, &link)) in hosts.iter().zip(links).enumerate() {
        if host.country == origin.country || host.living <= cutoff || link.0 & BARRED != 0 {
            continue;
        }
        let pull = host.score(origin, link, link.trade(trades)?, peoples);
        // Keep the first candidate in campaign order on an exact tie.
        if pull > score {
            score = pull;
            best = slot as i32;
        }
    }
    Some(best)
}

fn forecast(
    origins: &mut [Origin],
    regions: &mut [Region],
    hosts: &[Host],
    links: &[Link],
    peoples: &[i32],
    trades: &[f32],
    rules: Rules,
) -> bool {
    if !rules.stability.is_finite()
        || !rules.living.is_finite()
        || hosts.iter().any(|h| !h.valid(peoples.len()))
        || regions.iter().any(|r| !r.valid())
    {
        return false;
    }
    let mut cursor = 0;
    let mut next_trade = 0;
    for (country, row) in origins.iter_mut().zip(links.chunks_exact(hosts.len())) {
        if country.start as usize != cursor
            || country.end <= country.start
            || country.end as usize > regions.len()
            || country.policies > 15
            || !country.living.is_finite()
            || !country.inflation.is_finite()
            || !country.food.is_finite()
        {
            return false;
        }
        let Some(partners) = trades.get(next_trade..country.trade_end as usize) else {
            return false;
        };
        next_trade = country.trade_end as usize;
        let policy = Policy::of(country);
        let mut pressured = false;
        for region in &mut regions[cursor..country.end as usize] {
            region.pressure = policy.pressure(region, rules);
            if !region.pressure.is_finite() {
                return false;
            }
            pressured |= region.pressure >= 0.08;
        }
        cursor = country.end as usize;
        country.destination = if pressured {
            let Some(chosen) = choose(country, hosts, row, peoples, partners) else {
                return false;
            };
            chosen
        } else {
            -1
        };
    }
    cursor == regions.len() && next_trade == trades.len()
}

#[repr(C)]
pub struct Frame {
    origins: *mut Origin,
    regions: *mut Region,
    hosts: *const Host,
    links: *const Link,
    peoples: *const i32,
    trades: *const f32,
    origin_count: i32,
    region_count: i32,
    host_count: i32,
    link_count: i32,
    people_count: i32,
    trade_count: i32,
    rules: Rules,
}

impl Frame {
    fn separate_buffers(&self) -> Option<bool> {
        use crate::buffers::{separate, Span};
        let writes = [
            Span::of(self.origins, self.origin_count)?,
            Span::of(self.regions, self.region_count)?,
        ];
        let reads = [
            Span::of(self, 1)?,
            Span::of(self.hosts, self.host_count)?,
            Span::of(self.links, self.link_count)?,
            Span::of(self.peoples, self.people_count)?,
            Span::of(self.trades, self.trade_count)?,
        ];
        Some(separate(&writes, &reads))
    }
}

/// Return the number of source countries reviewed. A negative result
/// invalidates the entire forecast, including any earlier region writes.
///
/// # Safety
/// All buffers must be aligned, non-overlapping and valid for the specified
/// lengths. The caller grants exclusive access to origins and regions until
/// this call returns. No world reference is shared or retained.
#[no_mangle]
pub unsafe extern "C" fn dof_brain_drain_v1(frame: *const Frame) -> i32 {
    if !crate::buffers::valid_slice(frame, 1) {
        return -1;
    }
    let f = unsafe { &*frame };
    if !f.separate_buffers().unwrap_or(false)
        || !(0..=f.link_count).contains(&f.trade_count)
        || !(1..=65536).contains(&f.origin_count)
        || !(1..=65536).contains(&f.host_count)
        || !(1..=1_048_576).contains(&f.region_count)
        || !(0..=1_048_576).contains(&f.people_count)
        || !(1..=1_048_576).contains(&f.link_count)
        || f.origin_count.checked_mul(f.host_count) != Some(f.link_count)
    {
        return -1;
    }
    // SAFETY: the count caps keep all byte lengths representable on 32-bit
    // targets. Buffer lifetimes, lengths and isolation are the host contract.
    let ok = unsafe {
        forecast(
            write(f.origins, f.origin_count as usize),
            write(f.regions, f.region_count as usize),
            read(f.hosts, f.host_count as usize),
            read(f.links, f.link_count as usize),
            if f.people_count == 0 {
                &[]
            } else {
                read(f.peoples, f.people_count as usize)
            },
            if f.trade_count == 0 {
                &[]
            } else {
                read(f.trades, f.trade_count as usize)
            },
            f.rules,
        )
    };
    if ok {
        f.origin_count
    } else {
        -2
    }
}

#[cfg(test)]
mod tests;
