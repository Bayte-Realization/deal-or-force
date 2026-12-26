// SPDX-License-Identifier: GPL-3.0-only
//! Ordered first pass over the projects a cabinet may consider. The host
//! interns selectors with its own ordinal case rules, and remains responsible
//! for partner consent, scoring and the ordinary founding command.

mod bridge;
mod homeland;
#[cfg(test)]
mod tests;

/// The four selector lists of one definition follow one another in the same
/// slab. The optional region list is separate and shared by every claimant.
#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Project {
    id: i32,
    restores: i32,
    supersedes_end: u32,
    ideology_end: u32,
    government_end: u32,
    identity_end: u32,
    regions_end: u32,
    stability: f32,
    cost_share: f32,
}

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Cabinet {
    tag: i32,
    predecessor: i32,
    ideology: i32,
    government: i32,
    project_count: i32,
    selector_count: i32,
    region_count: i32,
    history_end: i32,
    fact_count: i32,
    holding_count: i32,
    stability: f32,
    gdp: f32,
    treasury: f32,
    discretionary: f32,
    price_floor: f32,
    ground_share: f32,
}

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Holding {
    map: i32,
    parent: i32,
    population: i64,
}

const _: () = assert!(size_of::<Project>() == 36);
const _: () = assert!(size_of::<Cabinet>() == 64);
const _: () = assert!(size_of::<Holding>() == 16);

impl Holding {
    fn on_ground(&self, ground: &[u16]) -> bool {
        let matches = |id| u16::try_from(id).is_ok_and(|region| ground.contains(&region));
        matches(self.map) || matches(self.parent)
    }
}

/// A breakaway must have real residents on the old ground. The two region
/// ids may refer to the same parent and never count the population twice.
fn ground_qualifies(holdings: &[Holding], ground: &[u16], share: f32) -> bool {
    if ground.is_empty() {
        return false;
    }
    let mut total = 0i64;
    let mut home = 0i64;
    for region in holdings {
        let people = region.population.max(0);
        total = total.wrapping_add(people);
        if region.on_ground(ground) {
            home = home.wrapping_add(people);
        }
    }
    home > 0 && home as f64 >= total as f64 * share as f64
}

struct Selectors<'a> {
    supersedes: &'a [i32],
    ideologies: &'a [i32],
    governments: &'a [i32],
    identities: &'a [i32],
    ground: &'a [u16],
}

struct Founder<'a> {
    cabinet: &'a Cabinet,
    history: &'a [i32],
    identities: &'a [i32],
    holdings: &'a [Holding],
}

impl Cabinet {
    fn valid(&self) -> bool {
        self.stability.is_finite()
            && self.gdp.is_finite()
            && self.treasury.is_finite()
            && self.discretionary.is_finite()
            && self.price_floor.is_finite()
            && self.ground_share.is_finite()
    }

    fn can_pay(&self, project: &Project) -> bool {
        let price = self.price_floor.max(self.gdp * project.cost_share);
        self.treasury >= price && self.discretionary >= price
    }
}

impl Founder<'_> {
    fn considers(&self, project: &Project, rules: Selectors<'_>) -> bool {
        let c = self.cabinet;
        if project.id == 0
            || c.stability < project.stability
            || self.history.contains(&project.id)
            || (c.predecessor != 0 && !rules.supersedes.contains(&c.predecessor))
            || !c.can_pay(project)
        {
            return false;
        }
        if (!rules.ideologies.is_empty() && !rules.ideologies.contains(&c.ideology))
            || (!rules.governments.is_empty() && !rules.governments.contains(&c.government))
            || (project.restores != 0 && project.restores == c.tag)
        {
            return false;
        }
        // Restorations have only primary cultures in the identity list.
        // Authored projects can also admit a tag, a family or a faith.
        if rules
            .identities
            .iter()
            .any(|id| self.identities.contains(id))
        {
            return true;
        }
        project.restores != 0 && ground_qualifies(self.holdings, rules.ground, c.ground_share)
    }
}

struct Catalogue<'a> {
    projects: &'a [Project],
    selectors: &'a [i32],
    regions: &'a [u16],
}

impl Catalogue<'_> {
    fn review(&self, founder: Founder<'_>, output: &mut [i32]) -> Option<i32> {
        if output.len() < self.projects.len() || !founder.cabinet.valid() {
            return None;
        }
        let mut count = 0;
        let mut offset = 0;
        let mut first_region = 0;
        for (index, p) in self.projects.iter().enumerate() {
            if !p.stability.is_finite() || !p.cost_share.is_finite() {
                return None;
            }
            let prior = p.supersedes_end as usize;
            let ideology = p.ideology_end as usize;
            let government = p.government_end as usize;
            let identity = p.identity_end as usize;
            let regions = p.regions_end as usize;
            let rules = Selectors {
                supersedes: self.selectors.get(offset..prior)?,
                ideologies: self.selectors.get(prior..ideology)?,
                governments: self.selectors.get(ideology..government)?,
                identities: self.selectors.get(government..identity)?,
                ground: self.regions.get(first_region..regions)?,
            };
            offset = identity;
            first_region = regions;
            if founder.considers(p, rules) {
                output[count] = index as i32;
                count += 1;
            }
        }
        // Even a truncated project list must consume its complete slabs.
        if offset != self.selectors.len() || first_region != self.regions.len() {
            return None;
        }
        Some(count as i32)
    }
}
