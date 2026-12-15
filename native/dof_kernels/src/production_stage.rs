// SPDX-License-Identifier: GPL-3.0-only
//! Resident whole-stage production engine (`ProductionChains` + `ProductionMethods` deltas).
//!
//! Uploaded ONCE per `ProductionChains._catalogVersion` into a persistent `OnceLock<RwLock<ProductionCatalogArena>>`
//! so per-tick evaluation performs zero recipe marshaling. Each parallel chunk invokes
//! `eval_chunk` once for `N` nations + `S` states using flat CSR buffers and strict IEEE-754
//! left-to-right non-FMA arithmetic matching `ProductionChains.cs` bit-for-bit.

use crate::simd::{clamp01_f32, max0_f32};
use std::cell::RefCell;
use std::sync::{Arc, OnceLock, RwLock};

pub const SLOT_POPULATION: usize = 0;
pub const SLOT_URBANIZATION: usize = 1;
pub const SLOT_STANDARD_OF_LIVING: usize = 2;
pub const SLOT_EXTRACTION_EFFICIENCY: usize = 3;
pub const SLOT_OUTPUT_FACTOR: usize = 4;
pub const SLOT_PROJECTS: usize = 5;
pub const SLOT_DIVISIONS: usize = 6;
pub const SLOT_DIVISIONS_AT_WAR: usize = 7;
pub const SLOT_HULLS: usize = 8;
pub const SLOT_GDP: usize = 9;
pub const SLOT_ARMS_PRODUCTIVITY: usize = 10;
pub const SLOT_TIMBER_YIELD: usize = 11;
pub const SLOT_PRODUCTION_CAPACITY: usize = 12;
pub const SLOT_INCOME: usize = 13;
pub const FIXED_SLOTS: usize = 14;

pub const MAX_SLOT_COUNT: usize = 4096;

#[repr(C)]
#[derive(Clone, Copy, Debug)]
pub struct CompiledRecipeDesc {
    pub good: u16,
    pub _pad0: u16,
    pub out_start: u32,
    pub out_end: u32,
    pub dem_start: u32,
    pub dem_end: u32,
    pub need_start: u32,
    pub need_end: u32,
    pub shortfall_start: u32,
    pub shortfall_end: u32,
}

#[repr(C)]
#[derive(Clone, Copy, Debug)]
pub struct CompiledTermDesc {
    pub weight: f32,
    pub fac_start: u32,
    pub fac_len: u16,
    pub is_intermediate: u8,
    pub _pad0: u8,
}

#[repr(C)]
#[derive(Clone, Copy, Debug)]
pub struct CompiledGoodFloor {
    pub good: u16,
    pub _pad0: u16,
    pub floor: f32,
}

#[repr(C)]
#[derive(Clone, Copy, Debug)]
pub struct ProductionMethodOp {
    pub building: u16,
    pub good: u16,
    /// 0 = DemandClamp (`demand[g] = max0(demand[g] + (staffed * a) * b)`),
    /// 1 = DemandAdd (`demand[g] += staffed * a`),
    /// 2 = BonusOutput (`produced = max0(((staffed * a) * b) * c); prod[g] += produced; bonus += produced * max0(price[g])`)
    pub kind: u8,
    pub _pad0: [u8; 3],
    pub a: f32,
    pub b: f32,
    pub c: f32,
}

#[repr(C)]
#[derive(Clone, Copy, Debug)]
pub struct ProductionNationDesc {
    pub state_start: u32,
    pub state_end: u32,
    pub method_op_start: u32,
    pub method_op_end: u32,
    pub alloc_converted: i32,
    pub alloc_raw_civ: i32,
    pub alloc_conv_mil: i32,
    pub has_lines: i32,
    pub has_method_factors: i32,
    pub income_factor: f32,
    pub projects: f32,
    pub divisions: f32,
    pub divisions_at_war: f32,
    pub hulls: f32,
    pub gdp: f32,
    pub prod_capacity: f32,
    pub arms_productivity: f32,
}

#[repr(C)]
#[derive(Clone, Copy, Debug)]
pub struct ProductionStateDesc {
    pub bld_start: u32,
    pub bld_end: u32,
    pub dep_start: u32,
    pub dep_end: u32,
    pub pop_m: f32,
    pub urban: f32,
    pub sol: f32,
    pub out_factor: f32,
}

struct ProductionCatalogArena {
    version: u32,
    slot_count: usize,
    building_kinds: usize,
    commodity_kinds: usize,
    bld_agriculture: usize,
    bld_civilian: usize,
    bld_infrastructure: usize,
    bld_extraction: usize,
    bld_arms: usize,
    used_raw: Vec<u16>,
    used_staffed: Vec<u16>,
    used_deposits: Vec<u16>,
    regional_recipes: Vec<CompiledRecipeDesc>,
    national_recipes: Vec<CompiledRecipeDesc>,
    terms: Vec<CompiledTermDesc>,
    term_factors: Vec<u16>,
    needs: Vec<CompiledGoodFloor>,
    shortfalls: Vec<CompiledGoodFloor>,
}

static CATALOG_ARENA: OnceLock<RwLock<Option<Arc<ProductionCatalogArena>>>> = OnceLock::new();

fn catalog_lock() -> &'static RwLock<Option<Arc<ProductionCatalogArena>>> {
    CATALOG_ARENA.get_or_init(|| RwLock::new(None))
}

#[derive(Default)]
struct EvalScratch {
    slots: Vec<f32>,
    raw_counts: Vec<i32>,
    eff_units: Vec<f32>,
    dep_vals: Vec<f32>,
    touched_blds: Vec<u16>,
    touched_deps: Vec<u16>,
    reg_factor_offsets: Vec<u32>,
    reg_factors: Vec<f32>,
}

impl EvalScratch {
    fn prepare(
        &mut self,
        slot_count: usize,
        building_kinds: usize,
        commodity_kinds: usize,
        reg_len: usize,
    ) {
        if self.slots.len() < slot_count {
            self.slots.resize(slot_count, 0.0f32);
        }
        if self.raw_counts.len() < building_kinds {
            self.raw_counts.resize(building_kinds, 0);
        }
        if self.eff_units.len() < building_kinds {
            self.eff_units.resize(building_kinds, 0.0f32);
        }
        if self.dep_vals.len() < commodity_kinds {
            self.dep_vals.resize(commodity_kinds, 0.0f32);
        }
        if self.reg_factor_offsets.len() < reg_len + 1 {
            self.reg_factor_offsets.resize(reg_len + 1, 0);
        }
    }
}

thread_local! {
    static EVAL_SCRATCH: RefCell<EvalScratch> = RefCell::new(EvalScratch::default());
}

#[allow(clippy::too_many_arguments)]
pub fn upload_catalog(
    version: u32,
    slot_count: usize,
    building_kinds: usize,
    commodity_kinds: usize,
    bld_agriculture: usize,
    bld_civilian: usize,
    bld_infrastructure: usize,
    bld_extraction: usize,
    bld_arms: usize,
    used_raw: &[u16],
    used_staffed: &[u16],
    used_deposits: &[u16],
    regional_recipes: &[CompiledRecipeDesc],
    national_recipes: &[CompiledRecipeDesc],
    terms: &[CompiledTermDesc],
    term_factors: &[u16],
    needs: &[CompiledGoodFloor],
    shortfalls: &[CompiledGoodFloor],
) -> Result<(), i32> {
    let expected_slots = FIXED_SLOTS
        .checked_add(building_kinds.checked_mul(2).ok_or(-2)?)
        .and_then(|v| v.checked_add(commodity_kinds))
        .ok_or(-2)?;
    if slot_count != expected_slots || slot_count > MAX_SLOT_COUNT {
        return Err(-2);
    }
    if bld_agriculture >= building_kinds
        || bld_civilian >= building_kinds
        || bld_infrastructure >= building_kinds
        || bld_extraction >= building_kinds
        || bld_arms >= building_kinds
    {
        return Err(-2);
    }
    for &k in used_raw {
        if (k as usize) >= building_kinds {
            return Err(-3);
        }
    }
    for &k in used_staffed {
        if (k as usize) >= building_kinds {
            return Err(-3);
        }
    }
    for &g in used_deposits {
        if (g as usize) >= commodity_kinds {
            return Err(-3);
        }
    }
    for term in terms {
        let start = term.fac_start as usize;
        let end = start.checked_add(term.fac_len as usize).ok_or(-4)?;
        if end > term_factors.len() {
            return Err(-4);
        }
    }
    for &slot in term_factors {
        if (slot as usize) >= slot_count {
            return Err(-4);
        }
    }
    let validate_recipes = |list: &[CompiledRecipeDesc]| -> Result<(), i32> {
        for r in list {
            if r.out_start > r.out_end || (r.out_end as usize) > terms.len() {
                return Err(-5);
            }
            if r.dem_start > r.dem_end || (r.dem_end as usize) > terms.len() {
                return Err(-5);
            }
            if r.need_start > r.need_end || (r.need_end as usize) > needs.len() {
                return Err(-5);
            }
            if r.shortfall_start > r.shortfall_end || (r.shortfall_end as usize) > shortfalls.len()
            {
                return Err(-5);
            }
        }
        Ok(())
    };
    validate_recipes(regional_recipes)?;
    validate_recipes(national_recipes)?;

    let arena = Arc::new(ProductionCatalogArena {
        version,
        slot_count,
        building_kinds,
        commodity_kinds,
        bld_agriculture,
        bld_civilian,
        bld_infrastructure,
        bld_extraction,
        bld_arms,
        used_raw: used_raw.to_vec(),
        used_staffed: used_staffed.to_vec(),
        used_deposits: used_deposits.to_vec(),
        regional_recipes: regional_recipes.to_vec(),
        national_recipes: national_recipes.to_vec(),
        terms: terms.to_vec(),
        term_factors: term_factors.to_vec(),
        needs: needs.to_vec(),
        shortfalls: shortfalls.to_vec(),
    });

    // Atomic swap of immutable Arc<(version, catalog)> under write lock.
    let mut guard = catalog_lock().write().map_err(|_| -9)?;
    *guard = Some(arena);
    Ok(())
}

#[inline(always)]
fn eval_term(term: &CompiledTermDesc, term_factors: &[u16], slots: &[f32]) -> f32 {
    let mut v = term.weight;
    let start = term.fac_start as usize;
    let end = start + (term.fac_len as usize);
    for &slot in &term_factors[start..end] {
        v *= slots[slot as usize];
    }
    v
}

#[inline(always)]
fn eval_terms_sum(terms: &[CompiledTermDesc], term_factors: &[u16], slots: &[f32]) -> f32 {
    let mut total = 0.0f32;
    for term in terms {
        total += eval_term(term, term_factors, slots);
    }
    total
}

#[inline(always)]
fn supplied(good: u16, floor: f32, quote_present: &[u8], quote_sat: &[f32]) -> f32 {
    let g = good as usize;
    if g < quote_present.len() && quote_present[g] != 0 {
        let sat = clamp01_f32(quote_sat[g]);
        floor + ((1.0f32 - floor) * sat)
    } else {
        1.0f32
    }
}

#[allow(clippy::too_many_arguments)]
pub fn eval_chunk(
    expected_catalog_version: u32,
    good_stride: usize,
    bld_stride: usize,
    nations: &[ProductionNationDesc],
    states: &[ProductionStateDesc],
    bld_kind: &[u16],
    bld_raw_count: &[i32],
    bld_eff_units: &[f32],
    dep_good: &[u16],
    dep_val: &[f32],
    method_factors: &[f32],
    method_ops: &[ProductionMethodOp],
    line_civ_frac: &[f32],
    line_mil_frac: &[f32],
    quote_present: &[u8],
    quote_price: &[f32],
    quote_sat: &[f32],
    quote_supply_resp: &[f32],
    out_state_gross: &mut [f32],
    out_state_burn: &mut [f32],
    out_nation_prod: &mut [f32],
    out_nation_demand: &mut [f32],
) -> Result<(), i32> {
    let nation_count = nations.len();
    let state_count = states.len();
    if nation_count == 0 {
        return Ok(());
    }

    // Clone immutable Arc under a brief read lock and drop the guard immediately so
    // chunk evaluation never holds RwLock across work or observes torn catalog swaps.
    let arena = {
        let guard = catalog_lock().read().map_err(|_| -9)?;
        match guard.as_ref() {
            Some(a) if a.version == expected_catalog_version => Arc::clone(a),
            _ => return Err(-10),
        }
    };

    if arena.regional_recipes.is_empty() && arena.national_recipes.is_empty() {
        return Ok(());
    }

    let ng = nation_count.checked_mul(good_stride).ok_or(-2)?;
    let nb = nation_count.checked_mul(bld_stride).ok_or(-2)?;
    if bld_kind.len() != bld_raw_count.len()
        || bld_kind.len() != bld_eff_units.len()
        || dep_good.len() != dep_val.len()
        || quote_present.len() < ng
        || quote_price.len() < ng
        || quote_sat.len() < ng
        || quote_supply_resp.len() < ng
        || out_state_gross.len() < state_count
        || out_state_burn.len() < state_count
        || out_nation_prod.len() < ng
        || out_nation_demand.len() < ng
    {
        return Err(-2);
    }

    let slot_count = arena.slot_count;
    let building_kinds = arena.building_kinds;
    let commodity_kinds = arena.commodity_kinds;
    let civ_slot = FIXED_SLOTS + arena.bld_civilian;
    let mil_slot = FIXED_SLOTS + arena.bld_arms;
    let raw_base = FIXED_SLOTS + building_kinds;
    let dep_base = FIXED_SLOTS + building_kinds * 2;

    out_nation_prod[..ng].fill(0.0f32);
    out_nation_demand[..ng].fill(0.0f32);

    EVAL_SCRATCH.with(|cell| {
        let mut scratch = cell.borrow_mut();
        scratch.prepare(
            slot_count,
            building_kinds,
            commodity_kinds,
            arena.regional_recipes.len(),
        );

        let EvalScratch {
            slots,
            raw_counts,
            eff_units,
            dep_vals,
            touched_blds,
            touched_deps,
            reg_factor_offsets,
            reg_factors,
        } = &mut *scratch;

        // Ensure clean state on entry (every state clears its own touched indices on exit).
        raw_counts[..building_kinds].fill(0);
        eff_units[..building_kinds].fill(0.0f32);
        dep_vals[..commodity_kinds].fill(0.0f32);

        for (ni, nation) in nations.iter().enumerate() {
            let st_start = nation.state_start as usize;
            let st_end = nation.state_end as usize;
            if st_start > st_end || st_end > state_count {
                return Err(-3);
            }
            let mop_start = nation.method_op_start as usize;
            let mop_end = nation.method_op_end as usize;
            if mop_start > mop_end || mop_end > method_ops.len() {
                return Err(-3);
            }

            let has_lines = nation.has_lines != 0;
            let has_methods = nation.has_method_factors != 0;
            let g_off = ni * good_stride;
            let b_off = ni * bld_stride;
            if has_lines && (line_civ_frac.len() < ng || line_mil_frac.len() < ng) {
                return Err(-2);
            }
            if has_methods && method_factors.len() < nb {
                return Err(-2);
            }

            let n_present = &quote_present[g_off..g_off + good_stride];
            let n_price = &quote_price[g_off..g_off + good_stride];
            let n_sat = &quote_sat[g_off..g_off + good_stride];
            let n_supply_resp = &quote_supply_resp[g_off..g_off + good_stride];
            let n_prod = &mut out_nation_prod[g_off..g_off + good_stride];
            let n_demand = &mut out_nation_demand[g_off..g_off + good_stride];
            let n_mops = &method_ops[mop_start..mop_end];

            // Precompute regional recipe output factors once per nation (matching PrepareRegions).
            if !arena.regional_recipes.is_empty() && st_start < st_end {
                reg_factors.clear();
                for (ri, recipe) in arena.regional_recipes.iter().enumerate() {
                    reg_factor_offsets[ri] = reg_factors.len() as u32;
                    let g = recipe.good as usize;
                    if g >= good_stride || n_present[g] == 0 {
                        continue;
                    }
                    if recipe.out_start == recipe.out_end {
                        continue;
                    }
                    for need in &arena.needs[recipe.need_start as usize..recipe.need_end as usize] {
                        reg_factors.push(supplied(need.good, need.floor, n_present, n_sat));
                    }
                    if recipe.shortfall_start == recipe.shortfall_end {
                        reg_factors.push(n_supply_resp[g]);
                    }
                    for lack in &arena.shortfalls
                        [recipe.shortfall_start as usize..recipe.shortfall_end as usize]
                    {
                        reg_factors
                            .push(supplied(lack.good, lack.floor, n_present, n_sat) - 1.0f32);
                    }
                }
                reg_factor_offsets[arena.regional_recipes.len()] = reg_factors.len() as u32;

                let n_line_civ = if has_lines {
                    &line_civ_frac[g_off..g_off + good_stride]
                } else {
                    &[]
                };
                let n_line_mil = if has_lines {
                    &line_mil_frac[g_off..g_off + good_stride]
                } else {
                    &[]
                };
                let n_method_f = if has_methods {
                    &method_factors[b_off..b_off + bld_stride]
                } else {
                    &[]
                };

                let do_convert = nation.alloc_converted > 0 && nation.alloc_raw_civ > 0;
                let civ_keep_mul = if do_convert {
                    1.0f32 - (nation.alloc_converted as f32) / (nation.alloc_raw_civ as f32)
                } else {
                    1.0f32
                };
                let mil_add_mul = if do_convert {
                    (nation.alloc_conv_mil as f32) / (nation.alloc_raw_civ as f32)
                } else {
                    0.0f32
                };

                let ext_method = if has_methods && arena.bld_extraction < bld_stride {
                    n_method_f[arena.bld_extraction]
                } else {
                    1.0f32
                };

                // Evaluate states in exact ascending index order.
                for si in st_start..st_end {
                    let st = &states[si];
                    let b_start = st.bld_start as usize;
                    let b_end = st.bld_end as usize;
                    let d_start = st.dep_start as usize;
                    let d_end = st.dep_end as usize;
                    if b_start > b_end
                        || b_end > bld_kind.len()
                        || d_start > d_end
                        || d_end > dep_good.len()
                    {
                        // Clean up before returning error.
                        for &k in touched_blds.iter() {
                            raw_counts[k as usize] = 0;
                            eff_units[k as usize] = 0.0f32;
                        }
                        touched_blds.clear();
                        for &g in touched_deps.iter() {
                            dep_vals[g as usize] = 0.0f32;
                        }
                        touched_deps.clear();
                        return Err(-4);
                    }

                    // Unpack sparse buildings & deposits for this state.
                    touched_blds.clear();
                    for bi in b_start..b_end {
                        let k = bld_kind[bi] as usize;
                        if k < building_kinds {
                            raw_counts[k] = bld_raw_count[bi];
                            eff_units[k] = bld_eff_units[bi];
                            touched_blds.push(k as u16);
                        }
                    }
                    touched_deps.clear();
                    for di in d_start..d_end {
                        let g = dep_good[di] as usize;
                        if g < commodity_kinds {
                            dep_vals[g] = dep_val[di];
                            touched_deps.push(g as u16);
                        }
                    }

                    // FillRegion (matching ProductionChains.cs:649-689).
                    slots[0..FIXED_SLOTS].fill(0.0f32);
                    slots[civ_slot] = 0.0f32;
                    slots[mil_slot] = 0.0f32;

                    let out_factor = st.out_factor;
                    slots[SLOT_POPULATION] = st.pop_m;
                    slots[SLOT_URBANIZATION] = st.urban;
                    slots[SLOT_STANDARD_OF_LIVING] = st.sol;
                    slots[SLOT_OUTPUT_FACTOR] = out_factor;
                    slots[SLOT_INCOME] = nation.income_factor;

                    for &k in &arena.used_raw {
                        let ku = k as usize;
                        slots[raw_base + ku] = eff_units[ku];
                    }
                    if has_methods {
                        for &k in &arena.used_staffed {
                            let ku = k as usize;
                            let mf = if ku < bld_stride {
                                n_method_f[ku]
                            } else {
                                1.0f32
                            };
                            slots[FIXED_SLOTS + ku] = (slots[raw_base + ku] * out_factor) * mf;
                        }
                    } else {
                        for &k in &arena.used_staffed {
                            let ku = k as usize;
                            slots[FIXED_SLOTS + ku] = slots[raw_base + ku] * out_factor;
                        }
                    }
                    for &g in &arena.used_deposits {
                        let gu = g as usize;
                        slots[dep_base + gu] = dep_vals[gu];
                    }

                    let infrastructure = eff_units[arena.bld_infrastructure];
                    let extraction = eff_units[arena.bld_extraction];
                    let agriculture = eff_units[arena.bld_agriculture];
                    slots[SLOT_EXTRACTION_EFFICIENCY] = ((0.32f32
                        + ((extraction * 0.72f32) * ext_method))
                        + (infrastructure * 0.11f32))
                        * out_factor;
                    slots[SLOT_TIMBER_YIELD] =
                        (0.55f32 + ((agriculture * out_factor) * 0.06f32)) + (extraction * 0.20f32);

                    // War industry conversion (ProductionChains.cs:621-627).
                    if do_convert {
                        let civilian = slots[civ_slot];
                        slots[civ_slot] = civilian * civ_keep_mul;
                        slots[mil_slot] += civilian * mil_add_mul;
                    }

                    // Regional recipes (ProductionChains.cs:826-896).
                    let civ_base = if has_lines { slots[civ_slot] } else { 0.0f32 };
                    let mil_base = if has_lines { slots[mil_slot] } else { 0.0f32 };
                    let mut gross_value = 0.0f32;
                    let mut intermediate_burn = 0.0f32;

                    for (ri, recipe) in arena.regional_recipes.iter().enumerate() {
                        let g = recipe.good as usize;
                        if g >= good_stride || n_present[g] == 0 {
                            continue;
                        }
                        if has_lines {
                            slots[civ_slot] = civ_base * n_line_civ[g];
                            slots[mil_slot] = mil_base * n_line_mil[g];
                        }
                        if recipe.out_start < recipe.out_end {
                            let mut output = eval_terms_sum(
                                &arena.terms[recipe.out_start as usize..recipe.out_end as usize],
                                &arena.term_factors,
                                slots,
                            );
                            let f_start = reg_factor_offsets[ri] as usize;
                            let f_end = reg_factor_offsets[ri + 1] as usize;
                            for &factor in &reg_factors[f_start..f_end] {
                                output *= factor;
                            }
                            if recipe.shortfall_start == recipe.shortfall_end {
                                output = max0_f32(output);
                            }
                            n_prod[g] += output;
                            gross_value += output * max0_f32(n_price[g]);
                        }
                        if has_lines {
                            slots[civ_slot] = civ_base;
                            slots[mil_slot] = mil_base;
                        }
                        if recipe.dem_start < recipe.dem_end {
                            let mut demand = 0.0f32;
                            let mut units = 0.0f32;
                            for term in
                                &arena.terms[recipe.dem_start as usize..recipe.dem_end as usize]
                            {
                                let amount = eval_term(term, &arena.term_factors, slots);
                                demand += amount;
                                if term.is_intermediate != 0 {
                                    units += max0_f32(amount);
                                }
                            }
                            n_demand[g] += max0_f32(demand);
                            let price = max0_f32(n_price[g]);
                            if price > 0.0f32 {
                                intermediate_burn += units * price;
                            }
                        }
                    }

                    let mut gross = max0_f32(gross_value);

                    // ApplyRegionMethodDeltas (ProductionMethods.cs:312-367), exact interleaved order!
                    if !n_mops.is_empty() && out_factor > 0.0f32 {
                        let mut bonus_value = 0.0f32;
                        for op in n_mops {
                            let b = op.building as usize;
                            if b >= building_kinds {
                                continue;
                            }
                            let raw_count = raw_counts[b];
                            if raw_count <= 0 {
                                continue;
                            }
                            let g = op.good as usize;
                            if g >= good_stride || n_present[g] == 0 {
                                continue;
                            }
                            let staffed = (raw_count as f32) * out_factor;
                            match op.kind {
                                0 => {
                                    let delta = (staffed * op.a) * op.b;
                                    n_demand[g] = max0_f32(n_demand[g] + delta);
                                }
                                1 => {
                                    n_demand[g] += staffed * op.a;
                                }
                                2 => {
                                    let produced = max0_f32(((staffed * op.a) * op.b) * op.c);
                                    n_prod[g] += produced;
                                    bonus_value += produced * max0_f32(n_price[g]);
                                }
                                _ => {}
                            }
                        }
                        gross += bonus_value;
                    }

                    out_state_gross[si] = gross;
                    out_state_burn[si] = intermediate_burn;

                    // Clear only touched sparse slots in O(nnz).
                    for &k in touched_blds.iter() {
                        raw_counts[k as usize] = 0;
                        eff_units[k as usize] = 0.0f32;
                    }
                    touched_blds.clear();
                    for &g in touched_deps.iter() {
                        dep_vals[g as usize] = 0.0f32;
                    }
                    touched_deps.clear();
                }
            }

            // National recipes (ProductionChains.cs:802-815).
            if !arena.national_recipes.is_empty() {
                slots[..slot_count].fill(0.0f32);
                slots[SLOT_PROJECTS] = nation.projects;
                slots[SLOT_DIVISIONS] = nation.divisions;
                slots[SLOT_DIVISIONS_AT_WAR] = nation.divisions_at_war;
                slots[SLOT_HULLS] = nation.hulls;
                slots[SLOT_GDP] = nation.gdp;
                slots[SLOT_PRODUCTION_CAPACITY] = nation.prod_capacity;
                slots[SLOT_ARMS_PRODUCTIVITY] = nation.arms_productivity;

                for recipe in &arena.national_recipes {
                    let g = recipe.good as usize;
                    if g >= good_stride || n_present[g] == 0 {
                        continue;
                    }
                    if recipe.out_start < recipe.out_end {
                        let mut output = eval_terms_sum(
                            &arena.terms[recipe.out_start as usize..recipe.out_end as usize],
                            &arena.term_factors,
                            slots,
                        );
                        for need in
                            &arena.needs[recipe.need_start as usize..recipe.need_end as usize]
                        {
                            output *= supplied(need.good, need.floor, n_present, n_sat);
                        }
                        if recipe.shortfall_start == recipe.shortfall_end {
                            output *= n_supply_resp[g];
                        }
                        for lack in &arena.shortfalls
                            [recipe.shortfall_start as usize..recipe.shortfall_end as usize]
                        {
                            output *= supplied(lack.good, lack.floor, n_present, n_sat) - 1.0f32;
                        }
                        if recipe.shortfall_start == recipe.shortfall_end {
                            output = max0_f32(output);
                        }
                        n_prod[g] += output;
                    }
                    if recipe.dem_start < recipe.dem_end {
                        let dem = eval_terms_sum(
                            &arena.terms[recipe.dem_start as usize..recipe.dem_end as usize],
                            &arena.term_factors,
                            slots,
                        );
                        n_demand[g] += max0_f32(dem);
                    }
                }
            }
        }

        Ok(())
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    // Both fixtures replace the process-wide catalog. Keep their setup and
    // assertions together even when cargo test schedules the tests in parallel.
    static CATALOG_FIXTURE: std::sync::Mutex<()> = std::sync::Mutex::new(());

    #[test]
    fn production_stage_upload_conversion_lines_shortfall_burn_and_methods() {
        let _fixture = CATALOG_FIXTURE.lock().unwrap();
        let building_kinds = 16usize;
        let commodity_kinds = 8usize;
        let slot_count = FIXED_SLOTS + building_kinds * 2 + commodity_kinds;
        let bld_agri = 0usize;
        let bld_civ = 1usize;
        let bld_infra = 2usize;
        let bld_ext = 6usize;
        let bld_arms = 8usize;

        let staffed = |k: usize| (FIXED_SLOTS + k) as u16;
        let raw = |k: usize| (FIXED_SLOTS + building_kinds + k) as u16;
        let dep = |g: usize| (FIXED_SLOTS + building_kinds * 2 + g) as u16;

        // Terms:
        // 0: staffed(civ) * 2.0 (output for good 0)
        // 1: staffed(arms) * 3.0 (output for good 1)
        // 2: pop * sol * 1.5 (non-intermediate demand for good 0)
        // 3: staffed(civ) * 0.5 (intermediate demand for good 2)
        // 4: dep(3) * extraction_efficiency * 1.2 (output for good 3)
        // 5: staffed(agri) * 4.0 (shortfall penalty recipe on good 0)
        // 6: divisions_at_war * 0.8 (national demand on good 1)
        // 7: prod_capacity * arms_productivity * 0.25 (national output on good 1)
        let term_factors: Vec<u16> = vec![
            staffed(bld_civ),
            staffed(bld_arms),
            SLOT_POPULATION as u16,
            SLOT_STANDARD_OF_LIVING as u16,
            staffed(bld_civ),
            dep(3),
            SLOT_EXTRACTION_EFFICIENCY as u16,
            staffed(bld_agri),
            SLOT_DIVISIONS_AT_WAR as u16,
            SLOT_PRODUCTION_CAPACITY as u16,
            SLOT_ARMS_PRODUCTIVITY as u16,
        ];
        let terms = vec![
            CompiledTermDesc {
                weight: 2.0,
                fac_start: 0,
                fac_len: 1,
                is_intermediate: 1,
                _pad0: 0,
            },
            CompiledTermDesc {
                weight: 3.0,
                fac_start: 1,
                fac_len: 1,
                is_intermediate: 1,
                _pad0: 0,
            },
            CompiledTermDesc {
                weight: 1.5,
                fac_start: 2,
                fac_len: 2,
                is_intermediate: 0,
                _pad0: 0,
            },
            CompiledTermDesc {
                weight: 0.5,
                fac_start: 4,
                fac_len: 1,
                is_intermediate: 1,
                _pad0: 0,
            },
            CompiledTermDesc {
                weight: 1.2,
                fac_start: 5,
                fac_len: 2,
                is_intermediate: 1,
                _pad0: 0,
            },
            CompiledTermDesc {
                weight: 4.0,
                fac_start: 7,
                fac_len: 1,
                is_intermediate: 1,
                _pad0: 0,
            },
            CompiledTermDesc {
                weight: 0.8,
                fac_start: 8,
                fac_len: 1,
                is_intermediate: 0,
                _pad0: 0,
            },
            CompiledTermDesc {
                weight: 0.25,
                fac_start: 9,
                fac_len: 2,
                is_intermediate: 1,
                _pad0: 0,
            },
        ];
        let needs = vec![CompiledGoodFloor {
            good: 2,
            _pad0: 0,
            floor: 0.4,
        }];
        let shortfalls = vec![CompiledGoodFloor {
            good: 2,
            _pad0: 0,
            floor: 0.2,
        }];

        let regional_recipes = vec![
            // Good 0: out=[0], needs=[0], dem=[2]
            CompiledRecipeDesc {
                good: 0,
                _pad0: 0,
                out_start: 0,
                out_end: 1,
                dem_start: 2,
                dem_end: 3,
                need_start: 0,
                need_end: 1,
                shortfall_start: 0,
                shortfall_end: 0,
            },
            // Good 1: out=[1], dem=[]
            CompiledRecipeDesc {
                good: 1,
                _pad0: 0,
                out_start: 1,
                out_end: 2,
                dem_start: 0,
                dem_end: 0,
                need_start: 0,
                need_end: 0,
                shortfall_start: 0,
                shortfall_end: 0,
            },
            // Good 2: out=[], dem=[3] (intermediate burn!)
            CompiledRecipeDesc {
                good: 2,
                _pad0: 0,
                out_start: 0,
                out_end: 0,
                dem_start: 3,
                dem_end: 4,
                need_start: 0,
                need_end: 0,
                shortfall_start: 0,
                shortfall_end: 0,
            },
            // Good 3: out=[4], dem=[]
            CompiledRecipeDesc {
                good: 3,
                _pad0: 0,
                out_start: 4,
                out_end: 5,
                dem_start: 0,
                dem_end: 0,
                need_start: 0,
                need_end: 0,
                shortfall_start: 0,
                shortfall_end: 0,
            },
            // Good 0 shortfall penalty: out=[5], shortfalls=[0] (negative allowed!)
            CompiledRecipeDesc {
                good: 0,
                _pad0: 0,
                out_start: 5,
                out_end: 6,
                dem_start: 0,
                dem_end: 0,
                need_start: 0,
                need_end: 0,
                shortfall_start: 0,
                shortfall_end: 1,
            },
        ];
        let national_recipes = vec![CompiledRecipeDesc {
            good: 1,
            _pad0: 0,
            out_start: 7,
            out_end: 8,
            dem_start: 6,
            dem_end: 7,
            need_start: 0,
            need_end: 0,
            shortfall_start: 0,
            shortfall_end: 0,
        }];

        let used_raw = [bld_agri as u16, bld_civ as u16, bld_arms as u16];
        let used_staffed = [bld_agri as u16, bld_civ as u16, bld_arms as u16];
        let used_deposits = [3u16];
        let _ = raw(bld_infra);

        upload_catalog(
            42,
            slot_count,
            building_kinds,
            commodity_kinds,
            bld_agri,
            bld_civ,
            bld_infra,
            bld_ext,
            bld_arms,
            &used_raw,
            &used_staffed,
            &used_deposits,
            &regional_recipes,
            &national_recipes,
            &terms,
            &term_factors,
            &needs,
            &shortfalls,
        )
        .unwrap();

        let nations = [ProductionNationDesc {
            state_start: 0,
            state_end: 1,
            method_op_start: 0,
            method_op_end: 2,
            alloc_converted: 20,
            alloc_raw_civ: 100,
            alloc_conv_mil: 7,
            has_lines: 1,
            has_method_factors: 1,
            income_factor: 1.0,
            projects: 2.0,
            divisions: 10.0,
            divisions_at_war: 10.0,
            hulls: 4.0,
            gdp: 500.0,
            prod_capacity: 12.0,
            arms_productivity: 1.1,
        }];
        let states = [ProductionStateDesc {
            bld_start: 0,
            bld_end: 5,
            dep_start: 0,
            dep_end: 1,
            pop_m: 4.0,
            urban: 0.6,
            sol: 0.5,
            out_factor: 1.25,
        }];
        let bld_k = [
            bld_agri as u16,
            bld_civ as u16,
            bld_infra as u16,
            bld_ext as u16,
            bld_arms as u16,
        ];
        let bld_raw = [3i32, 10, 4, 2, 5];
        let bld_eff = [3.0f32, 9.5, 4.0, 2.0, 5.0];
        let dep_g = [3u16];
        let dep_v = [2.5f32];
        let mut method_f = vec![1.0f32; building_kinds];
        method_f[bld_civ] = 1.2f32;
        method_f[bld_ext] = 1.1f32;
        let method_ops = [
            ProductionMethodOp {
                building: bld_civ as u16,
                good: 2,
                kind: 1,
                _pad0: [0; 3],
                a: 0.14,
                b: 0.0,
                c: 0.0,
            },
            ProductionMethodOp {
                building: bld_civ as u16,
                good: 3,
                kind: 2,
                _pad0: [0; 3],
                a: 0.1,
                b: 0.8,
                c: 1.05,
            },
        ];
        let mut line_civ = vec![1.0f32; commodity_kinds];
        let mut line_mil = vec![1.0f32; commodity_kinds];
        line_civ[0] = 0.75f32;
        line_mil[1] = 0.60f32;

        let quote_present = [1u8; 8];
        let quote_price = [0.02f32, 0.08, 0.04, 0.05, 0.01, 0.01, 0.01, 0.01];
        let quote_sat = [1.0f32, 1.0, 0.5, 1.0, 1.0, 1.0, 1.0, 1.0];
        let quote_sr = [1.1f32, 0.9, 1.0, 1.05, 1.0, 1.0, 1.0, 1.0];

        let mut out_gross = [0.0f32; 1];
        let mut out_burn = [0.0f32; 1];
        let mut out_prod = [0.0f32; 8];
        let mut out_dem = [0.0f32; 8];

        eval_chunk(
            42,
            commodity_kinds,
            building_kinds,
            &nations,
            &states,
            &bld_k,
            &bld_raw,
            &bld_eff,
            &dep_g,
            &dep_v,
            &method_f,
            &method_ops,
            &line_civ,
            &line_mil,
            &quote_present,
            &quote_price,
            &quote_sat,
            &quote_sr,
            &mut out_gross,
            &mut out_burn,
            &mut out_prod,
            &mut out_dem,
        )
        .unwrap();

        // Hand-verified reference matching exact IEEE-754 non-FMA order:
        let civ_staffed_pre = (9.5f32 * 1.25f32) * 1.2f32;
        let arms_staffed_pre = 5.0f32 * 1.25f32;
        let agri_staffed = 3.0f32 * 1.25f32;
        let civ_conv = civ_staffed_pre * (1.0f32 - 20.0f32 / 100.0f32);
        let arms_conv = arms_staffed_pre + (civ_staffed_pre * (7.0f32 / 100.0f32));

        let sup2_need = 0.4f32 + ((1.0f32 - 0.4f32) * 0.5f32);
        let sup2_lack = (0.2f32 + ((1.0f32 - 0.2f32) * 0.5f32)) - 1.0f32;
        let out0_pos = ((2.0f32 * (civ_conv * 0.75f32)) * sup2_need) * 1.1f32;
        let out0_lack = (4.0f32 * agri_staffed) * sup2_lack; // negative!
        assert!(out0_lack < 0.0f32);
        assert_eq!(out_prod[0].to_bits(), (out0_pos + out0_lack).to_bits());

        let out1_reg = (3.0f32 * (arms_conv * 0.60f32)) * 0.9f32;
        let out1_nat = ((0.25f32 * 12.0f32) * 1.1f32) * 0.9f32;
        assert_eq!(out_prod[1].to_bits(), (out1_reg + out1_nat).to_bits());
        assert_eq!(out_dem[1].to_bits(), (0.8f32 * 10.0f32).to_bits());

        // Demand for good 2 uses RESTORED civ_conv (not line-scaled!) + method op ExtraInput (raw 10 * 1.25 * 0.14)
        let dem2_reg = 0.5f32 * civ_conv;
        let dem2_method = (10.0f32 * 1.25f32) * 0.14f32;
        assert_eq!(out_dem[2].to_bits(), (dem2_reg + dem2_method).to_bits());
        assert_eq!(out_burn[0].to_bits(), (dem2_reg * 0.04f32).to_bits());

        // Version mismatch returns -10 cleanly.
        let err = eval_chunk(
            999,
            commodity_kinds,
            building_kinds,
            &nations,
            &states,
            &bld_k,
            &bld_raw,
            &bld_eff,
            &dep_g,
            &dep_v,
            &method_f,
            &method_ops,
            &line_civ,
            &line_mil,
            &quote_present,
            &quote_price,
            &quote_sat,
            &quote_sr,
            &mut out_gross,
            &mut out_burn,
            &mut out_prod,
            &mut out_dem,
        );
        assert_eq!(err, Err(-10));
    }

    #[test]
    fn production_stage_atomic_arc_swap_and_rejects_invalid_bounds() {
        let _fixture = CATALOG_FIXTURE.lock().unwrap();
        let building_kinds = 16usize;
        let commodity_kinds = 8usize;
        let slot_count = FIXED_SLOTS + building_kinds * 2 + commodity_kinds;
        let term_factors = [SLOT_POPULATION as u16];
        let terms = [CompiledTermDesc {
            weight: 1.0,
            fac_start: 0,
            fac_len: 1,
            is_intermediate: 0,
            _pad0: 0,
        }];
        let regional = [CompiledRecipeDesc {
            good: 0,
            _pad0: 0,
            out_start: 0,
            out_end: 1,
            dem_start: 0,
            dem_end: 0,
            need_start: 0,
            need_end: 0,
            shortfall_start: 0,
            shortfall_end: 0,
        }];

        upload_catalog(
            101,
            slot_count,
            building_kinds,
            commodity_kinds,
            0,
            1,
            2,
            6,
            8,
            &[],
            &[],
            &[],
            &regional,
            &[],
            &terms,
            &term_factors,
            &[],
            &[],
        )
        .unwrap();

        // Hold an Arc snapshot of version 101 while swapping atomically to version 102.
        let held_101 = {
            let guard = catalog_lock().read().unwrap();
            Arc::clone(guard.as_ref().unwrap())
        };
        assert_eq!(held_101.version, 101);

        upload_catalog(
            102,
            slot_count,
            building_kinds,
            commodity_kinds,
            0,
            1,
            2,
            6,
            8,
            &[],
            &[],
            &[],
            &regional,
            &[],
            &terms,
            &term_factors,
            &[],
            &[],
        )
        .unwrap();

        // Old snapshot remains intact; live lock now exposes 102 atomically.
        assert_eq!(held_101.version, 101);
        let live_ver = catalog_lock().read().unwrap().as_ref().unwrap().version;
        assert_eq!(live_ver, 102);

        // Invalid slot_count > MAX_SLOT_COUNT must be rejected without mutating active version 102.
        assert_eq!(
            upload_catalog(
                103,
                MAX_SLOT_COUNT + 1,
                building_kinds,
                commodity_kinds,
                0,
                1,
                2,
                6,
                8,
                &[],
                &[],
                &[],
                &regional,
                &[],
                &terms,
                &term_factors,
                &[],
                &[],
            ),
            Err(-2)
        );
        // Out-of-range term_factors slot must be rejected without mutating version 102.
        let bad_factors = [slot_count as u16];
        assert_eq!(
            upload_catalog(
                104,
                slot_count,
                building_kinds,
                commodity_kinds,
                0,
                1,
                2,
                6,
                8,
                &[],
                &[],
                &[],
                &regional,
                &[],
                &terms,
                &bad_factors,
                &[],
                &[],
            ),
            Err(-4)
        );
        // Reversed recipe slice bounds must be rejected without mutating version 102.
        let bad_recipe = [CompiledRecipeDesc {
            good: 0,
            _pad0: 0,
            out_start: 1,
            out_end: 0,
            dem_start: 0,
            dem_end: 0,
            need_start: 0,
            need_end: 0,
            shortfall_start: 0,
            shortfall_end: 0,
        }];
        assert_eq!(
            upload_catalog(
                105,
                slot_count,
                building_kinds,
                commodity_kinds,
                0,
                1,
                2,
                6,
                8,
                &[],
                &[],
                &[],
                &bad_recipe,
                &[],
                &terms,
                &term_factors,
                &[],
                &[],
            ),
            Err(-5)
        );
        assert_eq!(
            catalog_lock().read().unwrap().as_ref().unwrap().version,
            102
        );
    }
}
