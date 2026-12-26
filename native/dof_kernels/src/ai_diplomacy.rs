// SPDX-License-Identifier: GPL-3.0-only
//! Single-ABI batched weekly AI diplomacy precheck and additive pair-scoring kernel.
//!
//! Consumes a per-scan hoisted country table (`AiDipCountry`) once per batch alongside
//! per-actor invariants (`AiDipActor`) and compact per-pair inputs (`AiDipPrecheckPair`).
//! Every floating-point operation matches the managed C# path bit-for-bit under IEEE-754
//! non-FMA semantics (`-fp-contract=off`).

use crate::simd::{clamp01_f32, clamp_f32, m_max_f32, m_min_f32};

pub const POL_IDENTITY_ON: u32 = 1 << 0;
pub const POL_IMAGES_ON: u32 = 1 << 1;
pub const POL_MISSIONS_ENABLED: u32 = 1 << 2;

pub const COUNTRY_FLAG_GREAT_POWER: u32 = 1 << 0;

pub const PF_BORDERS: u32 = 1 << 0;
#[allow(dead_code)]
pub const PF_HAS_RELATION: u32 = 1 << 1;
#[allow(dead_code)]
pub const PF_AWAKE: u32 = 1 << 2;
pub const PF_STAMP_MATCHES: u32 = 1 << 3;
pub const PF_IS_ALLIED: u32 = 1 << 4;
pub const PF_TRUCE_EXPIRED: u32 = 1 << 5;
pub const PF_HELD_BORDER: u32 = 1 << 6;
pub const PF_HELD_ALLIANCE: u32 = 1 << 7;
pub const PF_HELD_FAITH: u32 = 1 << 8;
pub const PF_HELD_FEAR: u32 = 1 << 9;
pub const PF_ANY_DECAY_EXPIRY: u32 = 1 << 10;
pub const PF_SWAY_CHANGED: u32 = 1 << 11;
pub const PF_EMBARGO_BY_US: u32 = 1 << 12;
pub const PF_HAS_MISSION: u32 = 1 << 15;
#[allow(dead_code)]
pub const PF_HAS_CLAIM_OR_HOME: u32 = 1 << 17;
pub const PF_CHECK_FRIENDLY: u32 = 1 << 18;
pub const PF_WANT_ADDITIVES: u32 = 1 << 19;

pub const OUT_UNCHANGED: u32 = 1 << 0;
pub const OUT_FAITH: u32 = 1 << 1;
pub const OUT_ASSESSMENT_DUE: u32 = 1 << 2;
pub const OUT_SKIP_FRIENDLY: u32 = 1 << 3;
pub const OUT_HAS_COMPUTED: u32 = 1 << 4;
pub const OUT_HAS_ADDITIVES: u32 = 1 << 5;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct AiDipPolicy {
    pub seed: u32,
    pub today: i32,
    pub year: i32,
    pub era_mode: i32,
    pub standing_multi_mask: i32,
    pub flags: u32,
    pub era_shift: f32,
    pub ideology_weight: f32,
    pub identity_weight: f32,
    pub social_weight: f32,
    pub intel_error: f32,
    pub intel_inspect: f32,
    pub intel_assess_days: i32,
    pub witness_near_km: f32,
    pub witness_region_km: f32,
    pub fear_far_share: f32,
    pub trade_threshold: f32,
    pub pact_threshold: f32,
    pub alliance_threshold: f32,
    pub friendship_threshold: f32,
    pub embargo_reconcile_op: f32,
    pub aid_friendship_threshold: f32,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct AiDipActor {
    pub actor_id: u32,
    pub my_strength: f32,
    pub sociability: f32,
    pub treasury: f32,
    pub political_points: f32,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct AiDipCountry {
    pub tag: u32,
    pub faith_code: i32,
    pub culture_code: i32,
    pub flags: u32,
    pub econ: f32,
    pub auth: f32,
    pub lat_rad: f32,
    pub lon_rad: f32,
    pub cos_lat: f32,
    pub cached_strength: f32,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct AiDipPrecheckPair {
    pub other_id: u32,
    pub pair_flags: u32,
    pub other_assessed_day: i32,
    pub other_assessed_strength: f32,
    pub intel_network: f32,
    pub opinion: f32,
    pub trade_dep: f32,
    pub held_border_scale: f32,
    pub held_alliance_scale: f32,
    pub held_faith_scale: f32,
    pub held_fear_scale: f32,
    pub esteem_ab: f32,
    pub esteem_ba: f32,
    pub claim_left: f32,
    pub claim_right: f32,
    pub claim_bonus: f32,
    pub stamp_politics: f32,
    pub stamp_identity: f32,
    pub stamp_social: f32,
    pub stamp_claims: f32,
    pub stamp_geopolitics: f32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct AiDipPrecheckOut {
    pub out_flags: u32,
    pub strength: f32,
    pub fear: f32,
    pub politics: f32,
    pub identity: f32,
    pub social: f32,
    pub claims: f32,
    pub geopolitics: f32,
}

#[inline(always)]
fn fnv_mix_byte(h: u32, v: u8) -> u32 {
    (h ^ (v as u32)).wrapping_mul(16777619)
}

#[inline(always)]
fn fnv_mix_u32(h: u32, v: u32) -> u32 {
    let b = v.to_le_bytes();
    let h = fnv_mix_byte(h, b[0]);
    let h = fnv_mix_byte(h, b[1]);
    let h = fnv_mix_byte(h, b[2]);
    fnv_mix_byte(h, b[3])
}

#[inline(always)]
fn fnv_mix_tag(mut h: u32, tag: u32) -> u32 {
    for b in tag.to_be_bytes() {
        if b == 0 {
            break;
        }
        h = fnv_mix_byte(h, b);
    }
    fnv_mix_byte(h, 0x5a)
}

#[inline(always)]
fn geo_phase(pair_hash: u32, epoch: u32, salt: u32) -> f32 {
    let mut v = fnv_mix_u32(fnv_mix_u32(pair_hash, epoch), salt);
    v = (v ^ (v >> 16)).wrapping_mul(0x85eb_ca6b);
    v = (v ^ (v >> 13)).wrapping_mul(0xc2b2_ae35);
    (((v ^ (v >> 16)) & 0x00ff_ffff) as f32 / 16777216.0f32) * 2.0f32 - 1.0f32
}

#[inline(always)]
fn intel_error_roll(seed: u32, viewer: i32, target: i32, year: i32) -> f32 {
    let mut hash = seed.wrapping_mul(2654435761u32)
        ^ (viewer.wrapping_add(1) as u32).wrapping_mul(2246822519u32)
        ^ (target.wrapping_add(1) as u32).wrapping_mul(3266489917u32)
        ^ (year as u32).wrapping_mul(668265263u32);
    hash ^= hash >> 15;
    hash = hash.wrapping_mul(2246822519u32);
    hash ^= hash >> 13;
    hash = hash.wrapping_mul(3266489917u32);
    hash ^= hash >> 16;
    ((hash & 0x00ff_ffff) as f32) / 16777216.0f32
}

#[inline(always)]
#[allow(clippy::too_many_arguments)]
fn fear_reach_km(
    lat1: f32,
    lon1: f32,
    cos1: f32,
    lat2: f32,
    lon2: f32,
    cos2: f32,
    near_km: f32,
    region_km: f32,
    far_share: f32,
) -> f32 {
    let d_lat = lat2 - lat1;
    let d_lon = lon2 - lon1;
    let s_lat = (d_lat / 2.0f32).sin();
    let s_lon = (d_lon / 2.0f32).sin();
    let h = s_lat * s_lat + cos1 * cos2 * s_lon * s_lon;
    let sq = h.sqrt();
    let clamped = if sq > 1.0 { 1.0 } else { sq };
    let km = 2.0f32 * 6371.0f32 * clamped.asin();
    if !km.is_finite() {
        return 1.0f32;
    }
    if km <= near_km {
        return 0.75f32;
    }
    if km <= region_km {
        return 0.4f32;
    }
    far_share
}

#[inline(always)]
fn standing_would_write(
    has_held: bool,
    held_scale: f32,
    present: bool,
    scale: f32,
    bit: i32,
    multi_mask: i32,
) -> bool {
    if !present {
        return has_held;
    }
    if !has_held || held_scale != scale {
        return true;
    }
    (multi_mask & bit) != 0
}

pub fn ai_precheck_batch(
    policy: &AiDipPolicy,
    actor: &AiDipActor,
    countries: &[AiDipCountry],
    pairs: &[AiDipPrecheckPair],
    out: &mut [AiDipPrecheckOut],
) -> Result<(), i32> {
    if out.len() < pairs.len() {
        return Err(-3);
    }
    let actor_idx = actor.actor_id as usize;
    if actor_idx >= countries.len() {
        return Err(-2);
    }
    if pairs.is_empty() {
        return Ok(());
    }

    let ramp = clamp01_f32((policy.today as f32 - 365.0f32) / 1095.0f32);
    let has_ramp = ramp > 0.0f32;
    let a = countries[actor_idx];

    // Pre-validate every pair index and tag requirement before writing any outputs.
    if has_ramp && a.tag == 0 {
        return Err(-2);
    }
    for p in pairs {
        let idx = p.other_id as usize;
        if idx >= countries.len() {
            return Err(-2);
        }
        if has_ramp && p.other_id != actor.actor_id && countries[idx].tag == 0 {
            return Err(-2);
        }
    }

    let identity_on = (policy.flags & POL_IDENTITY_ON) != 0;
    let images_on = (policy.flags & POL_IMAGES_ON) != 0;
    let missions_enabled = (policy.flags & POL_MISSIONS_ENABLED) != 0;
    let has_ideology = policy.ideology_weight > 0.0f32;
    let has_identity_weight = policy.identity_weight > 0.0f32;
    let a_gp = (a.flags & COUNTRY_FLAG_GREAT_POWER) != 0;
    let a_faith_abs = a.faith_code.abs();
    let every = if policy.intel_assess_days > 1 {
        policy.intel_assess_days
    } else {
        1
    };

    let (decade, century, blend, seed_hash) = if has_ramp {
        let days = policy.today as u32;
        let dec = days / 3650;
        let cen = days / 36500;
        let t = (days % 3650) as f32 / 3650.0f32;
        let b = t * t * (3.0f32 - 2.0f32 * t);
        let sh = fnv_mix_u32(2166136261u32, policy.seed);
        (dec, cen, b, sh)
    } else {
        (0u32, 0u32, 0.0f32, 0u32)
    };

    // Hoisted actor-level thresholds for FriendlyMoveCanWrite.
    let reach = clamp_f32(actor.sociability, 0.25f32, 2.5f32);
    let mut trade_th = policy.trade_threshold / reach;
    let mut pact_th = policy.pact_threshold / reach;
    let alliance_th = policy.alliance_threshold / reach;
    if policy.era_mode == 1 {
        trade_th *= 0.88f32;
        pact_th *= 0.90f32;
    } else if policy.era_mode == 2 {
        trade_th *= 1.10f32;
        pact_th *= 1.10f32;
    }
    let can_mission_actor =
        missions_enabled && actor.political_points >= 18.0f32 && actor.treasury >= 0.2f32;
    let far_share = clamp01_f32(policy.fear_far_share);

    for (p, dst) in pairs.iter().zip(out.iter_mut()) {
        let b = countries[p.other_id as usize];
        let pf = p.pair_flags;
        let borders = (pf & PF_BORDERS) != 0;
        let stamp_matches = (pf & PF_STAMP_MATCHES) != 0;
        let allied = (pf & PF_IS_ALLIED) != 0;
        let want_additives = (pf & PF_WANT_ADDITIVES) != 0;

        let faith = identity_on && a.faith_code > 0 && a.faith_code == b.faith_code;
        let can_inspect = actor.actor_id == p.other_id;
        let assessment_due = if can_inspect || p.intel_network >= policy.intel_inspect {
            false
        } else {
            p.other_assessed_day < 0
                || policy.today < p.other_assessed_day
                || (policy.today - p.other_assessed_day) >= every
        };

        let mut would_write = !stamp_matches
            || (pf & PF_TRUCE_EXPIRED) != 0
            || standing_would_write(
                (pf & PF_HELD_BORDER) != 0,
                p.held_border_scale,
                borders,
                1.0f32,
                1,
                policy.standing_multi_mask,
            )
            || standing_would_write(
                (pf & PF_HELD_ALLIANCE) != 0,
                p.held_alliance_scale,
                allied,
                1.0f32,
                2,
                policy.standing_multi_mask,
            )
            || standing_would_write(
                (pf & PF_HELD_FAITH) != 0,
                p.held_faith_scale,
                faith,
                1.0f32,
                4,
                policy.standing_multi_mask,
            )
            || assessment_due;

        let (has_computed, strength, fear) = if assessment_due {
            (true, 0.0f32, 0.0f32)
        } else {
            let est_strength = if can_inspect {
                b.cached_strength
            } else {
                let err_scale = policy.intel_error * (1.0f32 - clamp01_f32(p.intel_network));
                let err_roll = intel_error_roll(
                    policy.seed,
                    actor.actor_id as i32,
                    p.other_id as i32,
                    policy.year,
                );
                let mult = 1.0f32 + err_scale * (2.0f32 * err_roll - 1.0f32);
                let base_str = if p.intel_network >= policy.intel_inspect {
                    b.cached_strength
                } else {
                    p.other_assessed_strength
                };
                base_str * mult
            };
            let sr = est_strength / actor.my_strength;
            let raw_fear = clamp_f32(sr - 1.0f32, 0.0f32, 2.0f32);
            let f_val = if raw_fear == 0.0f32 {
                0.0f32
            } else {
                let mut fr = if borders {
                    1.0f32
                } else {
                    fear_reach_km(
                        a.lat_rad,
                        a.lon_rad,
                        a.cos_lat,
                        b.lat_rad,
                        b.lon_rad,
                        b.cos_lat,
                        policy.witness_near_km,
                        policy.witness_region_km,
                        far_share,
                    )
                };
                if allied {
                    fr *= 0.25f32;
                }
                raw_fear * fr
            };

            if stamp_matches && !would_write {
                if f_val > 0.05f32 {
                    if standing_would_write(
                        (pf & PF_HELD_FEAR) != 0,
                        p.held_fear_scale,
                        true,
                        f_val,
                        8,
                        policy.standing_multi_mask,
                    ) {
                        would_write = true;
                    }
                } else if sr >= 0.95f32 && (pf & PF_HELD_FEAR) != 0 {
                    would_write = true;
                }
                if !would_write && ((pf & PF_ANY_DECAY_EXPIRY) != 0 || (pf & PF_SWAY_CHANGED) != 0)
                {
                    would_write = true;
                }
            }

            (true, sr, f_val)
        };

        let need_additives = (stamp_matches && !would_write) || want_additives;
        let (has_additives, politics, identity, social, claims, geopolitics) = if need_additives {
            let de = a.econ - b.econ;
            let da = a.auth - b.auth;
            let ideol_dist = clamp01_f32((de * de + da * da).sqrt() / 2.8284f32);
            let pol = if has_ideology {
                (0.38f32 - ideol_dist) * policy.ideology_weight
            } else {
                0.0f32
            };

            let mut ident = 0.0f32;
            if has_identity_weight {
                if a.faith_code != 0 && a_faith_abs == b.faith_code.abs() {
                    ident += policy.identity_weight;
                }
                if a.culture_code != 0 && a.culture_code == b.culture_code {
                    ident += policy.identity_weight * 0.5f32;
                }
            }

            let soc = if images_on {
                (p.esteem_ab + p.esteem_ba) * 0.5f32 * policy.social_weight
            } else {
                0.0f32
            };

            let clm = if p.claim_left != 0.0f32 || p.claim_right != 0.0f32 {
                let mx = m_max_f32(p.claim_left, p.claim_right);
                let mn = m_min_f32(p.claim_left, p.claim_right);
                let intensity = clamp01_f32(mx + mn * 0.5f32 + p.claim_bonus);
                -(22.0f32 + 13.0f32 * intensity)
            } else {
                0.0f32
            };

            let mut geo = 0.0f32;
            if has_ramp && !can_inspect {
                let t_min = a.tag.min(b.tag);
                let t_max = a.tag.max(b.tag);
                let key = fnv_mix_tag(fnv_mix_tag(seed_hash, t_min), t_max);
                let now = geo_phase(key, decade, 0xb10c);
                let next = geo_phase(key, decade + 1, 0xb10c);
                let slow = geo_phase(key, century, 0xce47);
                let bias = clamp_f32(
                    (now + (next - now) * blend) * 0.68f32 + slow * 0.32f32 + policy.era_shift,
                    -1.0f32,
                    1.0f32,
                );
                geo = bias * 18.0f32 * ramp;
                if a_gp && (b.flags & COUNTRY_FLAG_GREAT_POWER) != 0 {
                    let gp_dist = if ideol_dist < 1.0f32 {
                        ideol_dist
                    } else {
                        1.0f32
                    };
                    geo -= (8.0f32 + 10.0f32 * gp_dist) * ramp;
                }
            }

            if stamp_matches
                && !would_write
                && (p.stamp_politics != pol
                    || p.stamp_identity != ident
                    || p.stamp_social != soc
                    || p.stamp_claims != clm
                    || p.stamp_geopolitics != geo)
            {
                would_write = true;
            }

            (true, pol, ident, soc, clm, geo)
        } else {
            (false, 0.0f32, 0.0f32, 0.0f32, 0.0f32, 0.0f32)
        };

        let unchanged = stamp_matches && !would_write;

        let mut skip_friendly = false;
        if unchanged && (pf & PF_CHECK_FRIENDLY) != 0 {
            let op = p.opinion;
            // Non-negative opinions are always reviewed. Extra thresholds at
            // +10/+15/+35 cannot change this answer, even with custom policies.
            let can_write = op >= 0.0
                || allied
                || op >= trade_th
                || op >= pact_th
                || op >= alliance_th
                || op >= policy.aid_friendship_threshold
                || ((pf & PF_EMBARGO_BY_US) != 0 && op >= policy.embargo_reconcile_op)
                || (can_mission_actor
                    && op < alliance_th
                    && (pf & PF_HAS_MISSION) == 0
                    && (p.trade_dep > 0.02 || borders));
            skip_friendly = !can_write;
        }

        let mut flags_out = 0u32;
        if unchanged {
            flags_out |= OUT_UNCHANGED;
        }
        if faith {
            flags_out |= OUT_FAITH;
        }
        if assessment_due {
            flags_out |= OUT_ASSESSMENT_DUE;
        }
        if skip_friendly {
            flags_out |= OUT_SKIP_FRIENDLY;
        }
        if has_computed {
            flags_out |= OUT_HAS_COMPUTED;
        }
        if has_additives {
            flags_out |= OUT_HAS_ADDITIVES;
        }

        *dst = AiDipPrecheckOut {
            out_flags: flags_out,
            strength,
            fear,
            politics,
            identity,
            social,
            claims,
            geopolitics,
        };
    }

    Ok(())
}

/// # Safety
/// `policy` and `actor` must be non-null pointers to initialized values.
/// `countries` must point to `country_slots` (`1..=1_048_576`) initialized `AiDipCountry` structs.
/// When `pair_count > 0`, `pairs` and `out` must point to `pair_count` initialized/writable
/// disjoint buffers aligned to their element types and live for the duration of the call.
#[no_mangle]
pub unsafe extern "C" fn dof_dip_ai_precheck_batch_v1(
    policy: *const AiDipPolicy,
    actor: *const AiDipActor,
    countries: *const AiDipCountry,
    country_slots: u32,
    pairs: *const AiDipPrecheckPair,
    pair_count: u32,
    out: *mut AiDipPrecheckOut,
) -> i32 {
    if policy.is_null() || actor.is_null() || countries.is_null() {
        return -1;
    }
    let slots = country_slots as usize;
    if slots == 0 || slots > 1_048_576 {
        return -1;
    }
    let n = pair_count as usize;
    if n == 0 {
        return 0;
    }
    if pairs.is_null() || out.is_null() {
        return -1;
    }
    let p_ref = &*policy;
    let a_ref = &*actor;
    let c_slice = std::slice::from_raw_parts(countries, slots);
    let pair_slice = std::slice::from_raw_parts(pairs, n);
    let out_slice = std::slice::from_raw_parts_mut(out, n);
    match ai_precheck_batch(p_ref, a_ref, c_slice, pair_slice, out_slice) {
        Ok(()) => 0,
        Err(code) => code,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn sample_policy(today: i32) -> AiDipPolicy {
        AiDipPolicy {
            seed: 42,
            today,
            year: today / 365,
            era_mode: 0,
            standing_multi_mask: 0,
            flags: POL_IDENTITY_ON | POL_IMAGES_ON | POL_MISSIONS_ENABLED,
            era_shift: 0.12,
            ideology_weight: 18.0,
            identity_weight: 9.0,
            social_weight: 12.0,
            intel_error: 0.25,
            intel_inspect: 0.35,
            intel_assess_days: 180,
            witness_near_km: 1500.0,
            witness_region_km: 4000.0,
            fear_far_share: 0.15,
            trade_threshold: 10.0,
            pact_threshold: 25.0,
            alliance_threshold: 55.0,
            friendship_threshold: 10.0,
            embargo_reconcile_op: 0.0,
            aid_friendship_threshold: 50.0,
        }
    }

    fn sample_country(
        tag: u32,
        econ: f32,
        auth: f32,
        lat_deg: f32,
        lon_deg: f32,
        faith: i32,
        culture: i32,
        gp: bool,
        str_val: f32,
    ) -> AiDipCountry {
        let rad = std::f32::consts::PI / 180.0;
        let lat_rad = lat_deg * rad;
        AiDipCountry {
            tag,
            faith_code: faith,
            culture_code: culture,
            flags: if gp { COUNTRY_FLAG_GREAT_POWER } else { 0 },
            econ,
            auth,
            lat_rad,
            lon_rad: lon_deg * rad,
            cos_lat: lat_rad.cos(),
            cached_strength: str_val,
        }
    }

    #[test]
    fn rejects_invalid_inputs_without_partial_writes() {
        let policy = sample_policy(3650);
        let actor = AiDipActor {
            actor_id: 0,
            my_strength: 50.0,
            sociability: 1.0,
            treasury: 10.0,
            political_points: 50.0,
        };
        let countries = [
            sample_country(0x41414100, 0.2, -0.1, 48.0, 2.0, 1, 1, true, 50.0),
            sample_country(0, 0.0, 0.0, 52.0, 13.0, 1, 2, false, 80.0), // tag == 0 with ramp > 0
        ];
        let pair = AiDipPrecheckPair {
            other_id: 1,
            pair_flags: PF_WANT_ADDITIVES,
            other_assessed_day: 3600,
            other_assessed_strength: 80.0,
            intel_network: 0.0,
            opinion: 10.0,
            trade_dep: 0.0,
            held_border_scale: 0.0,
            held_alliance_scale: 0.0,
            held_faith_scale: 0.0,
            held_fear_scale: 0.0,
            esteem_ab: 0.0,
            esteem_ba: 0.0,
            claim_left: 0.0,
            claim_right: 0.0,
            claim_bonus: 0.0,
            stamp_politics: 0.0,
            stamp_identity: 0.0,
            stamp_social: 0.0,
            stamp_claims: 0.0,
            stamp_geopolitics: 0.0,
        };
        let sentinel = AiDipPrecheckOut {
            out_flags: 0xDEAD_BEEF,
            strength: 999.0,
            ..Default::default()
        };
        let mut out = [sentinel];
        assert_eq!(
            ai_precheck_batch(&policy, &actor, &countries, &[pair], &mut out),
            Err(-2)
        );
        assert_eq!(out[0].out_flags, 0xDEAD_BEEF);

        // Out-of-bounds other_id
        let mut bad_pair = pair;
        bad_pair.other_id = 5;
        assert_eq!(
            ai_precheck_batch(&policy, &actor, &countries, &[bad_pair], &mut out),
            Err(-2)
        );
        assert_eq!(out[0].out_flags, 0xDEAD_BEEF);

        // Empty batch succeeds
        let mut empty: [AiDipPrecheckOut; 0] = [];
        assert_eq!(
            ai_precheck_batch(&policy, &actor, &countries, &[], &mut empty),
            Ok(())
        );
    }

    #[test]
    fn secular_faith_matches_affinity_but_not_shared_state_faith() {
        let policy = sample_policy(100);
        let actor = AiDipActor {
            actor_id: 0,
            my_strength: 100.0,
            sociability: 1.0,
            treasury: 10.0,
            political_points: 50.0,
        };
        // Both secular (-3): ShareDeclaredFaith must be false, Identity Affinity must include +9.0
        let countries = [
            sample_country(0x46524100, 0.1, -0.2, 48.8, 2.3, -3, 7, false, 100.0),
            sample_country(0x47455200, 0.1, -0.2, 52.5, 13.4, -3, 7, false, 100.0),
        ];
        let pair = AiDipPrecheckPair {
            other_id: 1,
            pair_flags: PF_WANT_ADDITIVES,
            other_assessed_day: 50,
            other_assessed_strength: 100.0,
            intel_network: 0.0,
            opinion: 0.0,
            trade_dep: 0.0,
            held_border_scale: 0.0,
            held_alliance_scale: 0.0,
            held_faith_scale: 0.0,
            held_fear_scale: 0.0,
            esteem_ab: 0.4,
            esteem_ba: 0.2,
            claim_left: 0.5,
            claim_right: 0.2,
            claim_bonus: 0.1,
            stamp_politics: 0.0,
            stamp_identity: 0.0,
            stamp_social: 0.0,
            stamp_claims: 0.0,
            stamp_geopolitics: 0.0,
        };
        let mut out = [AiDipPrecheckOut::default()];
        assert_eq!(
            ai_precheck_batch(&policy, &actor, &countries, &[pair], &mut out),
            Ok(())
        );
        assert_eq!(out[0].out_flags & OUT_FAITH, 0);
        assert_ne!(out[0].out_flags & OUT_HAS_ADDITIVES, 0);
        assert_eq!(out[0].identity.to_bits(), (9.0f32 + 4.5f32).to_bits());
        assert_eq!(
            out[0].social.to_bits(),
            ((0.4f32 + 0.2f32) * 0.5f32 * 12.0f32).to_bits()
        );
        let expected_claims = -(22.0f32 + 13.0f32 * clamp01_f32(0.5f32 + 0.2f32 * 0.5f32 + 0.1f32));
        assert_eq!(out[0].claims.to_bits(), expected_claims.to_bits());
        assert_eq!(out[0].geopolitics.to_bits(), 0.0f32.to_bits());
    }

    #[test]
    fn unchanged_stamp_and_friendly_skip_roundtrip() {
        let policy = sample_policy(7301);
        let actor = AiDipActor {
            actor_id: 0,
            my_strength: 50.0,
            sociability: 1.0,
            treasury: 0.0,
            political_points: 0.0,
        };
        let countries = [
            sample_country(0x54574e00, 0.3, -0.4, 25.0, 121.5, 2, 5, true, 50.0),
            sample_country(0x45303100, -0.2, 0.6, 0.0, 140.0, 2, 6, true, 250.0),
        ];
        // First pass: compute exact additives and fear.
        let mut p = AiDipPrecheckPair {
            other_id: 1,
            pair_flags: PF_HAS_RELATION | PF_AWAKE | PF_IS_ALLIED | PF_WANT_ADDITIVES,
            other_assessed_day: 7301,
            other_assessed_strength: 250.0,
            intel_network: 0.0,
            opinion: -20.0,
            trade_dep: 0.0,
            held_border_scale: 0.0,
            held_alliance_scale: 1.0,
            held_faith_scale: 1.0,
            held_fear_scale: 0.0,
            esteem_ab: 0.1,
            esteem_ba: -0.3,
            claim_left: 0.0,
            claim_right: 0.0,
            claim_bonus: 0.0,
            stamp_politics: 0.0,
            stamp_identity: 0.0,
            stamp_social: 0.0,
            stamp_claims: 0.0,
            stamp_geopolitics: 0.0,
        };
        let mut first = [AiDipPrecheckOut::default()];
        assert_eq!(
            ai_precheck_batch(&policy, &actor, &countries, &[p], &mut first),
            Ok(())
        );
        assert_eq!(first[0].out_flags & OUT_UNCHANGED, 0);
        assert_ne!(first[0].out_flags & OUT_FAITH, 0);
        assert!(first[0].fear > 0.05);

        // Second pass with matching stamp & held standing reasons -> Unchanged!
        p.pair_flags |=
            PF_STAMP_MATCHES | PF_HELD_ALLIANCE | PF_HELD_FAITH | PF_HELD_FEAR | PF_CHECK_FRIENDLY;
        p.held_fear_scale = first[0].fear;
        p.stamp_politics = first[0].politics;
        p.stamp_identity = first[0].identity;
        p.stamp_social = first[0].social;
        p.stamp_claims = first[0].claims;
        p.stamp_geopolitics = first[0].geopolitics;
        let mut second = [AiDipPrecheckOut::default()];
        assert_eq!(
            ai_precheck_batch(&policy, &actor, &countries, &[p], &mut second),
            Ok(())
        );
        assert_ne!(second[0].out_flags & OUT_UNCHANGED, 0);
        // Allied => FriendlyMoveCanWrite returns true => skip_friendly is false
        assert_eq!(second[0].out_flags & OUT_SKIP_FRIENDLY, 0);

        // Non-allied neutral with negative opinion below all thresholds => skip_friendly is true
        p.pair_flags &= !(PF_IS_ALLIED | PF_HELD_ALLIANCE);
        // Recompute fear without allied 0.25x multiplier
        let mut third = [AiDipPrecheckOut::default()];
        assert_eq!(
            ai_precheck_batch(&policy, &actor, &countries, &[p], &mut third),
            Ok(())
        );
        p.held_fear_scale = third[0].fear;
        assert_eq!(
            ai_precheck_batch(&policy, &actor, &countries, &[p], &mut third),
            Ok(())
        );
        assert_ne!(third[0].out_flags & OUT_UNCHANGED, 0);
        assert_ne!(third[0].out_flags & OUT_SKIP_FRIENDLY, 0);
    }
}
