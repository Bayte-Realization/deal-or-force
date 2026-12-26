// SPDX-License-Identifier: GPL-3.0-only
//! Weekly escalation. Evaluate independent pressure inputs in bulk and keep
//! live diplomatic and military consequences in the campaign's original order.

/// Existing disputes and neighbouring pairs overlap. Collapse them before
/// the host creates missing relations, preserving signed Int64 key order.
///
/// # Safety
/// The caller lends count aligned, initialized i64 keys exclusively until
/// return. Only the returned prefix contains the ordered, unique schedule.
#[no_mangle]
pub unsafe extern "C" fn dof_escalation_order_v1(keys: *mut i64, count: i32) -> i32 {
    if keys.is_null() || !(1..=4_194_304).contains(&count) {
        return -1;
    }
    // SAFETY: See the caller contract. The count cap fits isize on all targets.
    let keys = unsafe { std::slice::from_raw_parts_mut(keys, count as usize) };
    keys.sort_unstable();
    let mut next = 1;
    for i in 1..keys.len() {
        if keys[i] != keys[next - 1] {
            keys[next] = keys[i];
            next += 1;
        }
    }
    next as i32
}

const WAR: u32 = 1;
const BORDER: u32 = 1 << 1;
const RIVAL: u32 = 1 << 2;
const ALLY: u32 = 1 << 3;
const PACT: u32 = 1 << 4;
const TRADE: u32 = 1 << 5;
const GUARANTEE: u32 = 1 << 6;
const SUBJECT: u32 = 1 << 7;
const TALKS: u32 = 1 << 8;
const TRUCE: u32 = 1 << 9;
const REFUSAL: u32 = 1 << 10;
const CLAIM: u32 = 1 << 11;
const QUARREL: u32 = 1 << 12;
const DEFER: u32 = 1 << 13;

const CLASHES: i32 = 3;
const AT_WAR: i32 = 4;

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Rules {
    day: i32,
    days: i32,
    seed: u32,
    cooldown: i32,
    border_after: i32,
    global: f32,
    grievance_fade: f32,
    baseline_fade: f32,
    rise: f32,
    fall: f32,
    friction: f32,
    crisis: f32,
    clashes: f32,
    hysteresis: f32,
    hostility: f32,
    grievance: f32,
    lost: f32,
    rivalry: f32,
    proxy: f32,
    ideology: f32,
    border: f32,
    distant: f32,
    alliance: f32,
    pact: f32,
    trade: f32,
    talks: f32,
    rivalry_threshold: f32,
    incident: f32,
    era: f32,
    border_chance: f32,
    losses: f32,
    support: f32,
}

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Pair {
    a: i32,
    b: i32,
    flags: u32,
    stage: i32,
    stage_day: i32,
    // Refusal, land claim, rivalry and hostile border, in precedence order.
    stamps: [i32; 4],
    tension: f32,
    baseline: f32,
    anchor: f32,
    structural: f32,
    opinion: f32,
    grievance_a: f32,
    grievance_b: f32,
    lost: f32,
    proxy: f32,
    alignment: f32,
    economy_a: f32,
    authority_a: f32,
    economy_b: f32,
    authority_b: f32,
}

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Incident {
    weight: f32,
    stage: i32,
    max_stage: i32,
    flags: u32,
}

#[derive(Clone, Copy, Default)]
#[repr(C)]
struct Path {
    tension: f32,
    losses: f32,
    support: f32,
    stage: i32,
    // One-based catalogue positions. No naval lookup unless a roll passed.
    ordinary: i32,
    naval: i32,
    actions: u32,
}

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Outcome {
    grievance_a: f32,
    grievance_b: f32,
    baseline: f32,
    anchor: f32,
    cause: i32,
    check_deterrence: i32,
    normal: Path,
    deterred: Path,
}

impl Rules {
    fn valid(&self) -> bool {
        self.day > 0
            && self.days > 0
            && [
                self.global,
                self.grievance_fade,
                self.baseline_fade,
                self.rise,
                self.fall,
                self.friction,
                self.crisis,
                self.clashes,
                self.hysteresis,
                self.hostility,
                self.grievance,
                self.lost,
                self.rivalry,
                self.proxy,
                self.ideology,
                self.border,
                self.distant,
                self.alliance,
                self.pact,
                self.trade,
                self.talks,
                self.rivalry_threshold,
                self.incident,
                self.era,
                self.border_chance,
                self.losses,
                self.support,
            ]
            .into_iter()
            .all(f32::is_finite)
    }

    fn line(&self, stage: i32) -> f32 {
        match stage {
            1 => self.friction,
            2 => self.crisis,
            CLASHES => self.clashes,
            _ => 0.0,
        }
    }

    // Preserve both loops, including when a mod places lines out of order.
    fn stage(&self, current: i32, tension: f32) -> i32 {
        let mut stage = current.clamp(0, CLASHES);
        while stage < CLASHES && tension >= self.line(stage + 1) {
            stage += 1;
        }
        let hysteresis = self.hysteresis.max(0.0);
        while stage > 0 && tension < self.line(stage) - hysteresis {
            stage -= 1;
        }
        stage
    }
}

impl Pair {
    fn has(&self, mask: u32) -> bool {
        self.flags & mask != 0
    }

    fn valid(&self) -> bool {
        self.flags == DEFER
            || (self.flags < DEFER
                && self.a >= 0
                && self.a < self.b
                && [
                    self.tension,
                    self.baseline,
                    self.anchor,
                    self.structural,
                    self.opinion,
                    self.grievance_a,
                    self.grievance_b,
                    self.lost,
                    self.proxy,
                    self.alignment,
                    self.economy_a,
                    self.economy_b,
                    self.authority_a,
                    self.authority_b,
                ]
                .into_iter()
                .all(f32::is_finite))
    }

    // The pair and date have their own replay die. Never consume the campaign stream.
    fn roll(&self, r: &Rules, salt: u32) -> f32 {
        let mut h = r.seed.wrapping_mul(2654435761);
        h ^= (self.a as u32)
            .wrapping_mul(2246822519)
            .wrapping_add(0x9e3779b9);
        h = h.rotate_left(13).wrapping_mul(5).wrapping_add(0xe6546b64);
        h ^= (self.b as u32).wrapping_mul(3266489917);
        h = h.rotate_left(11).wrapping_mul(5).wrapping_add(0x52dce729);
        h ^= (r.day as u32).wrapping_mul(668265263);
        h ^= salt.wrapping_mul(374761393);
        h = (h ^ (h >> 15)).wrapping_mul(2246822519);
        h = (h ^ (h >> 13)).wrapping_mul(3266489917);
        ((h ^ (h >> 16)) & 0x00ff_ffff) as f32 / 16777216.0
    }

    fn multiplier(&self, r: &Rules) -> f32 {
        let mut factor = if self.has(BORDER) {
            r.border
        } else {
            r.distant
        };
        if self.has(ALLY) {
            factor *= r.alliance;
        }
        if self.has(PACT) {
            factor *= r.pact;
        }
        if self.has(TRADE) {
            factor *= r.trade;
        }
        if self.has(GUARANTEE) {
            factor *= 0.4;
        }
        if self.has(SUBJECT) {
            factor *= 0.2;
        }
        factor
    }

    fn pressure(&self, r: &Rules, out: &mut Outcome) -> f32 {
        let gap_x = self.economy_a - self.economy_b;
        let gap_y = self.authority_a - self.authority_b;
        let distance = ((gap_x * gap_x + gap_y * gap_y).sqrt() / 2.8284).clamp(0.0, 1.0);
        let ideology = distance * r.ideology * if self.opinion < 0.0 { 1.0 } else { 0.3 };
        let hostility = (-self.opinion).max(0.0) * r.hostility;
        let grievance = out.grievance_a.max(out.grievance_b) * r.grievance;
        let lost = (self.lost * r.lost).min(40.0);
        let rivalry = if self.has(RIVAL) { r.rivalry } else { 0.0 };
        let proxy = self.proxy * r.proxy;
        let factor = self.multiplier(r);
        let bilateral = self.alignment * -5.5 * factor;
        let reasons = self.structural.max(0.0) * factor.max((factor * 2.0).min(1.0))
            + (hostility + grievance + lost + rivalry + proxy + ideology) * factor;
        // A historical anchor first measures the pressure with zero baseline.
        // A divided strait uses live intelligence and is handled by the host.
        let target = |base: f32| (reasons + base + r.global + bilateral + 0.0).clamp(0.0, 100.0);
        if self.anchor >= 0.0 {
            out.baseline = self.anchor - target(0.0);
            out.anchor = -1.0;
        } else if out.baseline != 0.0 {
            out.baseline *= r.baseline_fade;
            if out.baseline.abs() < 0.05 {
                out.baseline = 0.0;
            }
        }
        let goal = target(out.baseline);
        let share = if goal > self.tension { r.rise } else { r.fall };
        let mut tension = self.tension + (goal - self.tension) * share;
        if self.has(TALKS) {
            tension -= r.talks * r.days as f32 / 7.0;
        }
        tension = tension.clamp(0.0, 100.0);
        if self.has(QUARREL) {
            let causes = [
                self.has(REFUSAL),
                self.has(CLAIM) || lost > 0.01,
                self.has(RIVAL),
                !self.has(RIVAL) && self.has(BORDER) && self.opinion <= r.rivalry_threshold,
            ];
            let mut held = false;
            for (i, active) in causes.into_iter().enumerate() {
                if !active {
                    continue;
                }
                let stamp = self.stamps[i];
                held |= stamp > 0;
                if out.cause == 0 && (stamp <= 0 || r.day.wrapping_sub(stamp) >= r.cooldown.max(1))
                {
                    out.cause = i as i32 + 1;
                }
            }
            if held && (1..=CLASHES).contains(&self.stage) {
                let floor = r.line(self.stage);
                if tension < floor {
                    tension = floor;
                }
            }
        }
        tension
    }

    fn path(&self, rules: &Rules, incidents: &[Incident], tension: f32, blocked: bool) -> Path {
        let stage = rules.stage(self.stage, tension);
        let stage = if blocked { stage.min(2) } else { stage };
        let mut path = Path {
            tension,
            stage,
            ..Path::default()
        };
        if stage == 0 {
            return path;
        }
        let days = rules.days as f32;
        let border = self.has(BORDER);
        if stage == CLASHES {
            let weeks = days / 7.0;
            let heat = 1.0 + (tension - rules.clashes).max(0.0) / 25.0;
            path.losses = rules.losses * weeks * heat * if border { 1.0 } else { 0.35 };
            path.support = rules.support * weeks;
            let since = if self.stage == stage {
                self.stage_day
            } else {
                rules.day
            };
            if border
                && rules.border_chance > 0.0
                && rules.day.wrapping_sub(since) >= rules.border_after
                && !self.has(TRUCE | ALLY | PACT | TALKS | SUBJECT)
                && self.roll(rules, 0x60d) < rules.border_chance * days / 7.0
            {
                path.actions |= 2;
            }
        }
        let heat = tension / 100.0;
        let chance = rules.incident * heat * heat * (if border { 1.0 } else { 0.4 }) * days / 7.0
            * rules.era
            * (1.0 - self.alignment * 0.25);
        if self.roll(rules, 11) < chance {
            let pick = self.roll(rules, 23);
            path.ordinary = select(incidents, stage, border, false, pick);
            path.naval = select(incidents, stage, border, true, pick);
            let wa = 5.0 + self.faded(self.grievance_a, rules) + self.authority_a.max(0.0) * 10.0;
            let wb = 5.0 + self.faded(self.grievance_b, rules) + self.authority_b.max(0.0) * 10.0;
            if self.roll(rules, 37) * (wa + wb) < wa {
                path.actions |= 1;
            }
        }
        path
    }

    fn faded(&self, value: f32, rules: &Rules) -> f32 {
        let aged = value * rules.grievance_fade;
        if aged < 0.01 {
            0.0
        } else {
            aged
        }
    }

    fn review(&self, rules: &Rules, incidents: &[Incident]) -> Outcome {
        if self.flags == DEFER {
            return Outcome::default();
        }
        let mut result = Outcome {
            grievance_a: self.faded(self.grievance_a, rules),
            grievance_b: self.faded(self.grievance_b, rules),
            baseline: self.baseline,
            anchor: self.anchor,
            ..Outcome::default()
        };
        if self.has(WAR) {
            result.anchor = -1.0;
            result.normal.tension = 100.0;
            result.normal.stage = AT_WAR;
            return result;
        }
        let tension = self.pressure(rules, &mut result);
        result.normal = self.path(rules, incidents, tension, false);
        if tension >= rules.clashes && self.stage <= CLASHES {
            result.check_deterrence = 1;
            result.deterred = self.path(rules, incidents, rules.clashes - 0.5, true);
        }
        result
    }
}

fn select(list: &[Incident], stage: i32, border: bool, naval: bool, roll: f32) -> i32 {
    let fits = |item: &Incident| {
        item.weight > 0.0
            && item.stage <= stage
            && stage <= item.max_stage
            && (item.flags & 1 == 0 || border)
            && (item.flags & 2 == 0 || naval)
    };
    let mut total = 0.0;
    for item in list {
        if fits(item) {
            total += item.weight;
        }
    }
    if total <= 0.0 {
        return 0;
    }
    let mut pick = roll * total;
    let mut last = 0;
    for (i, item) in list.iter().enumerate() {
        if fits(item) {
            last = i as i32 + 1;
            pick -= item.weight;
            if pick <= 0.0 {
                break;
            }
        }
    }
    last
}

/// One complete review slice. Results are scratch only; a negative status
/// asks the host to replay the untouched slice through its managed path.
///
/// # Safety
/// All pointers must be aligned and disjoint. The caller lends one rules
/// value, count pairs, entries incidents and exclusive space for count outcomes
/// for the duration of this synchronous call. An empty catalogue may be null.
#[no_mangle]
pub unsafe extern "C" fn dof_escalation_review_v1(
    rules: *const Rules,
    pairs: *const Pair,
    count: i32,
    catalogue: *const Incident,
    entries: i32,
    outcomes: *mut Outcome,
) -> i32 {
    if rules.is_null()
        || pairs.is_null()
        || outcomes.is_null()
        || !(1..=4096).contains(&count)
        || !(0..=65536).contains(&entries)
        || (entries > 0 && catalogue.is_null())
    {
        return -1;
    }
    // SAFETY: See the caller contract. The count bounds cover 32-bit isize as well.
    let (rules, pairs, list, out) = unsafe {
        use std::slice::{from_raw_parts as read, from_raw_parts_mut as write};
        (
            &*rules,
            read(pairs, count as usize),
            if entries == 0 {
                &[][..]
            } else {
                read(catalogue, entries as usize)
            },
            write(outcomes, count as usize),
        )
    };
    if !rules.valid()
        || pairs.iter().any(|row| !row.valid())
        || list
            .iter()
            .any(|item| item.flags > 3 || !item.weight.is_finite())
    {
        return -2;
    }
    for (input, output) in pairs.iter().zip(out) {
        *output = input.review(rules, list);
        if !output.normal.tension.is_finite() || !output.baseline.is_finite() {
            return -3;
        }
    }
    count
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn signed_schedule_keeps_one_visit_per_dispute() {
        let mut keys = [24, i64::MAX, 24, 0, -1, 0, 0, i64::MIN];
        // SAFETY: All slots are initialized and exclusively borrowed.
        let count = unsafe { dof_escalation_order_v1(keys.as_mut_ptr(), keys.len() as i32) };
        assert_eq!(count, 5);
        assert_eq!(keys[..5], [i64::MIN, -1, 0, 24, i64::MAX]);
    }

    fn rules() -> Rules {
        Rules {
            day: 73054,
            days: 7,
            seed: 1729,
            cooldown: 120,
            border_after: 60,
            grievance_fade: 0.5,
            baseline_fade: 0.5,
            rise: 1.0,
            fall: 1.0,
            friction: 25.0,
            crisis: 50.0,
            clashes: 70.0,
            hysteresis: 6.0,
            hostility: 0.25,
            grievance: 0.5,
            lost: 12.0,
            rivalry: 10.0,
            proxy: 10.0,
            ideology: 8.0,
            border: 1.0,
            distant: 0.5,
            alliance: 0.15,
            pact: 0.6,
            trade: 0.85,
            talks: 2.5,
            rivalry_threshold: -20.0,
            era: 1.0,
            losses: 12.0,
            support: 0.001,
            ..Rules::default()
        }
    }

    fn pair() -> Pair {
        Pair {
            a: 2,
            b: 7,
            anchor: -1.0,
            ..Pair::default()
        }
    }

    #[test]
    fn ordered_hysteresis_including_war_exit() {
        let r = rules();
        assert_eq!(r.stage(0, 70.0), CLASHES);
        assert_eq!(r.stage(AT_WAR, 64.0), CLASHES);
        assert_eq!(r.stage(3, 63.999), 2);
        assert_eq!(r.stage(3, 44.0), 2);
        assert_eq!(r.stage(3, 19.0), 1);
        assert_eq!(r.stage(3, 18.999), 0);
        let custom = Rules {
            friction: 72.0,
            crisis: 38.0,
            ..r
        };
        assert_eq!(custom.stage(0, 70.0), 0);
        assert_eq!(custom.stage(3, 40.0), 2);
    }

    #[test]
    fn anchor_fade_talks_and_occupied_war() {
        let r = rules();
        let input = Pair {
            anchor: 65.0,
            baseline: -300.0,
            structural: 30.0,
            flags: BORDER | TALKS,
            grievance_a: 0.0199,
            grievance_b: 20.0,
            opinion: -20.0,
            ..pair()
        };
        let result = input.review(&r, &[]);
        assert_eq!((result.grievance_a, result.grievance_b), (0.0, 10.0));
        assert_eq!((result.anchor, result.baseline), (-1.0, 25.0));
        assert_eq!((result.normal.tension, result.normal.stage), (62.5, 2));
        let next = Pair {
            anchor: -1.0,
            baseline: -0.099,
            ..input
        }
        .review(&r, &[]);
        assert_eq!((next.baseline, next.normal.tension), (0.0, 37.5));
        let war = Pair {
            flags: WAR,
            ..input
        }
        .review(&r, &[]);
        assert_eq!(
            (war.baseline, war.anchor, war.grievance_b),
            (-300.0, -1.0, 10.0)
        );
        assert_eq!(
            (war.normal.tension, war.normal.stage, war.check_deterrence),
            (100.0, AT_WAR, 0)
        );
    }

    #[test]
    fn held_rung_and_independent_cause_clocks() {
        let r = rules();
        let mut input = Pair {
            flags: QUARREL | RIVAL | CLAIM | REFUSAL | BORDER,
            stage: 2,
            stamps: [r.day - 119, r.day - 120, 0, 0],
            ..pair()
        };
        let outcome = input.review(&r, &[]);
        assert_eq!(
            (outcome.cause, outcome.normal.stage, outcome.normal.tension),
            (2, 2, 50.0)
        );
        input.stamps[0] -= 1;
        assert_eq!(input.review(&r, &[]).cause, 1);
        input.flags &= !QUARREL;
        let closed = input.review(&r, &[]);
        assert_eq!((closed.cause, closed.normal.stage), (0, 0));
    }

    #[test]
    fn opposing_fire_decisions_share_one_pressure_calculation() {
        let r = Rules {
            border_chance: 1.0,
            incident: 10.0,
            ..rules()
        };
        let input = Pair {
            flags: BORDER,
            structural: 95.0,
            stage: 3,
            stage_day: r.day - 60,
            ..pair()
        };
        let at_sea = Incident {
            weight: 1.,
            stage: 2,
            max_stage: 3,
            flags: 2,
        };
        let outcome = input.review(&r, &[at_sea]);
        assert_eq!(outcome.check_deterrence, 1);
        assert_eq!(
            (
                outcome.normal.stage,
                outcome.normal.losses,
                outcome.normal.support
            ),
            (3, 24.0, 0.001)
        );
        assert_eq!((outcome.normal.ordinary, outcome.normal.naval), (0, 1));
        assert_ne!(outcome.normal.actions & 2, 0);
        assert_eq!(
            (outcome.deterred.stage, outcome.deterred.tension),
            (2, 69.5)
        );
        assert_eq!(
            (outcome.deterred.losses, outcome.deterred.actions & 2),
            (0.0, 0)
        );
        let fresh = Pair { stage: 2, ..input }.review(&r, &[]);
        assert_eq!(fresh.normal.actions & 2, 0);
        let truce = Pair {
            flags: BORDER | TRUCE,
            ..input
        }
        .review(&r, &[]);
        assert_eq!(truce.normal.actions & 2, 0);
    }

    #[test]
    fn catalogue_order_and_inclusive_weight_boundary() {
        let any = Incident {
            weight: 1.0,
            stage: 1,
            max_stage: 2,
            flags: 0,
        };
        let entries = [
            any,
            Incident {
                flags: 1,
                weight: 3.0,
                ..any
            },
            Incident { flags: 2, ..any },
        ];
        assert_eq!(select(&entries, 1, true, false, 0.25), 1);
        assert_eq!(select(&entries, 1, true, false, 0.251), 2);
        assert_eq!(select(&entries, 2, false, true, 0.75), 3);
        assert_eq!(select(&entries, 3, true, true, 0.5), 0);
    }

    #[test]
    fn abi_and_whole_input_validation() {
        use std::mem::size_of;
        assert_eq!(size_of::<Rules>(), 128);
        assert_eq!(size_of::<Pair>(), 92);
        assert_eq!(size_of::<Incident>(), 16);
        assert_eq!(size_of::<Path>(), 28);
        assert_eq!(size_of::<Outcome>(), 80);
        let r = rules();
        let mut rows = [
            pair(),
            Pair {
                lost: f32::NAN,
                ..pair()
            },
        ];
        let mut out = [Outcome {
            cause: 88,
            ..Outcome::default()
        }; 2];
        let run = |input: &[Pair; 2], results: &mut [Outcome; 2]| {
            // SAFETY: These two-element arrays do not alias and the catalogue is empty.
            unsafe {
                dof_escalation_review_v1(
                    &r,
                    input.as_ptr(),
                    2,
                    std::ptr::null(),
                    0,
                    results.as_mut_ptr(),
                )
            }
        };
        assert_eq!(run(&rows, &mut out), -2);
        assert_eq!(out[0].cause, 88);
        rows[1] = Pair {
            flags: DEFER,
            ..Pair::default()
        };
        assert_eq!(run(&rows, &mut out), 2);
        assert_eq!(out[0].cause, 0);
    }
}
