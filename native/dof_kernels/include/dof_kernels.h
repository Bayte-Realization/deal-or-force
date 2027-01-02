/* SPDX-License-Identifier: GPL-3.0-only */
/* Persistent Native Arena C ABI v1 for Deal or Force */
#ifndef DOF_KERNELS_H
#define DOF_KERNELS_H

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef struct DofProvinceGraph DofProvinceGraph;
typedef struct DofGraphScratch DofGraphScratch;
typedef struct DofRasterBake DofRasterBake;
typedef struct DofTradeArena DofTradeArena;

/* SIMD level returned by dof_kernels_simd_level():
 *   0 = scalar/unknown
 *   1 = x86 SSE2
 *   2 = x86 AVX2
 *   3 = ARM64 NEON
 *   4 = ARM64 NEON + DotProd
 */
uint32_t dof_kernels_abi_version(void);
uint32_t dof_kernels_simd_level(void);
uint32_t dof_kernels_capabilities(void);

/* Capability bit 26. Four province arrays have slots entries, including slot zero.
 * Read coast_count coastal indices. Write held[region_slots], secured[coast_count],
 * shores[coast_count] and one shore_count. Buffers are borrowed and writable
 * buffers may not overlap any other. Return secured count or -1 on error. */
int32_t dof_peace_anchors_v1(uint32_t slots, uint16_t winner, float threshold,
    const uint16_t *regions, const uint16_t *owners, const uint16_t *control,
    const float *occupation, const int32_t *coastal, uint32_t coast_count,
    int32_t *held, uint32_t region_slots, uint16_t *secured, int32_t *shores, uint32_t *shore_count);

/* Passage candidates, capability bit 27. Negative side ids are complemented
   enemies. Negative output rows need a live directional grant. Flags and out
   are writable scratch for nation_count and host_count respectively. */
typedef struct { int32_t nation, map, overlord; } DofPassageHost;
int32_t dof_passage_candidates_v1(const DofPassageHost *hosts, uint32_t host_count,
    const int32_t *sides, uint32_t side_count, const int32_t *grants, uint32_t grant_count,
    int32_t guest, int32_t home, int32_t overlord, uint8_t *flags, uint32_t nation_count, int32_t *out);

/* Capability bit 21. The owned province ids follow the simulation's scan order.
 * Map columns have slots entries. Return distinct adjacent region ids in first
 * encounter order or -1 for invalid inputs. Capacity >= min(slots, 65536).
 * Inputs are borrowed and may not overlap the writable region buffer. */
int32_t dof_graph_kindred_regions_v1(const DofProvinceGraph *graph, uint32_t slots,
    const int32_t *owned, uint32_t count, uint16_t buyer, const uint16_t *owners,
    const uint16_t *states, const uint8_t *water, const uint8_t *destroyed,
    uint16_t *regions, uint32_t capacity);

/* Capability bit 25. Four read-only columns and four mutually exclusive output
 * buffers, all disjoint from the inputs, aligned and initialized until return.
 * The input arrays have slots, slots, rows and rows elements respectively.
 * World and order have capacity (1..65536), districts has slots elements.
 * Set districts[i].first to -1 to skip local sums or reserve lengths[i]
 * elements of local[space] in ascending, disjoint order. used=-1 requests the
 * managed region path for an unknown ID. Returns the distinct world count
 * or -1 for an invalid layout before writing. */
typedef struct DofCensusWorld { int64_t people, largest; int32_t slot, reserved; } DofCensusWorld;
typedef struct DofCensusDistrict { int32_t first, used; } DofCensusDistrict;
typedef struct DofCensusLocal { int64_t people; uint16_t id, pad[3]; } DofCensusLocal;
int32_t dof_demography_census_v1(int32_t slots, const int32_t *offsets, const int32_t *lengths,
    int32_t rows, const uint16_t *ids, const int64_t *sizes, int32_t capacity,
    DofCensusWorld *world, uint16_t *order, DofCensusDistrict *districts,
    int32_t space, DofCensusLocal *local);

/* Capability bit 23. Borrow rows (1..256) initialized elements per aligned
 * column until return. Writes must not overlap any other column. -1 rejects
 * invalid ranges before writing. For shift, -1.0f denotes a target, positive
 * rates move residents. Return 0 if unchanged or 1 + number of appended
 * groups, with source indices and sizes in the corresponding output prefix.
 * Merge returns 0/1 for unchanged/changed without reordering or compacting. */
int32_t dof_cohort_shift_v1(int32_t rows, const uint16_t *religion, const uint16_t *profession,
    const uint8_t *class_sector, const float *rates, int64_t *people, int32_t *sources, int64_t *added);
int32_t dof_cohort_merge_v1(int32_t rows, const uint16_t *culture, const uint16_t *religion,
    const uint16_t *profession, const uint8_t *class_sector, int64_t *people,
    float *employment, float *wealth, float *living, float *radicalism);

/* Capability bit 19. Slices use population row offsets, with separate
 * case-folded culture and faith-family classes. A declaration of 0 means
 * no policy, -1 means no match. An all-zero region leaves its score alone.
 * All input buffers are borrowed, values has slots non-overlapping floats.
 * Returns 0 on success and -1 on invalid dimensions before writing. */
typedef struct DofAlienationRegion { int32_t first, count, culture, faith; } DofAlienationRegion;
int32_t dof_region_alienation_v1(int32_t slots, const DofAlienationRegion *regions,
    int32_t rows, const int64_t *people, const uint16_t *cultures, const uint16_t *religions,
    int32_t culture_count, const int32_t *culture_keys, int32_t faith_count,
    const int32_t *faith_keys, float *values);

/* Capability bit 17. Pass width*height row-major province IDs, zero for water.
 * Edits are ordered, class 0 closes, 1 opens, 2..255 are numbered passages.
 * Traversable rows are [top, bottom). NULL leaves out untouched, do not read it.
 * The returned handle owns all view pointers. Free once after copying. */
typedef struct DofSeaEdit { int32_t pixel, kind; } DofSeaEdit;
typedef struct DofSeaView {
    const int32_t *first, *representative; /* 360*180+1, nodes */
    const int16_t *passage; /* nodes */
    const int32_t *offset, *adjacent, *basin, *sizes; /* nodes+1, links, nodes, basins */
    int32_t nodes, links, basins;
} DofSeaView;
void *dof_sea_graph_build_v1(const uint16_t *raster, uint32_t width, uint32_t height,
    uint32_t top, uint32_t bottom, const DofSeaEdit *edits, uint32_t edit_count, DofSeaView *out);
/* Capability bit 20. Four non-overlapping arrays, each covering slots entries
 * including slot zero. water flags are single bytes. The two writable arrays
 * receive -1 for missing harbours. Ignore outputs on failure. Same ownership
 * and free function as dof_sea_graph_build_v1. */
typedef struct DofHarbourRequest {
    const int32_t *centres;
    const uint8_t *water;
    int32_t *pixels, *nodes;
    uint32_t slots;
    int32_t minimum;
} DofHarbourRequest;
void *dof_sea_graph_with_harbours_v1(const uint16_t *raster, uint32_t width, uint32_t height,
    uint32_t top, uint32_t bottom, const DofSeaEdit *edits, uint32_t count, DofSeaView *out,
    const DofHarbourRequest *ports);
void dof_sea_graph_free_v1(void *handle);

/* Capability bit 13. Owner array contains count+1 entries, starts slot_count+1,
 * IDs count. Zero return means success. Buffers must not overlap. */
int32_t dof_scenario_territories_v1(
    const uint16_t* owners, int32_t count, int32_t slot_count,
    int32_t* starts, int32_t* ids);

DofProvinceGraph* dof_graph_create_v1(
    uint32_t province_count,
    const uint32_t* csr_offsets,
    const uint32_t* csr_edges,
    const float* edge_km,
    uint32_t edge_count,
    const uint32_t* land_offsets,
    const uint32_t* land_edges,
    uint32_t land_edge_count,
    const uint8_t* water,
    const uint8_t* coastal,
    const int32_t* harbour_basin,
    const float* prov_lat,
    const float* prov_lon);

void dof_graph_destroy_v1(DofProvinceGraph* graph);

/* Optional. The three province arrays include index zero. Side 0 is neutral,
 * 1 friendly and 2 hostile. Water and destroyed are live one-byte flags. */
typedef struct DofWholeFront {
    const uint16_t* controllers;
    const uint8_t* water;
    const uint8_t* destroyed;
    const uint8_t* sides;
    int32_t provinces, side_count;
} DofWholeFront;

/* Returns a count in ascending province order, or a negative status. Output
 * must be separate, initialized and large enough for all nonzero IDs. */
int32_t dof_graph_whole_front_v1(
    const DofProvinceGraph* graph, const DofWholeFront* front,
    int32_t* output, int32_t capacity);

/* Bit 30. One nation, positive count, rows sorted by strictly increasing
 * army ID. Four kit costs in order: arms, motor vehicles, steel, electronics.
 * Both writable buffers are non-overlapping. ledger[4] holds available stock
 * on entry, actual spending after float rounding on success. left starts at
 * the daily ceiling, given at zero. Status 0 updates equipment, left, given
 * and ledger. A negative status leaves both buffers unchanged. */
typedef struct DofEquipmentRequest {
    int32_t army_id, army_index;
    float divisions, equipment;
    double left, given;
    float kit[4];
} DofEquipmentRequest;
int32_t dof_equipment_allocate_v1(int32_t count, DofEquipmentRequest* requests, double ledger[4]);

/* Capability bit 22. One ordered list of population groups belonging to a faith.
 * Same-region rows carry the same first row number. Exclusions contain classes
 * integers. Both distinct writable arrays have room for rows elements.
 * Returns count or -1, in which case neither output is used. */
typedef struct DofMovementGroup { int64_t size; int32_t culture, first; } DofMovementGroup;
int32_t dof_movement_support_v1(
    int32_t rows, const DofMovementGroup* groups, int32_t classes, const int32_t* excluded,
    int32_t generation, int32_t* regions, int64_t* totals);

/* Bit 18. Each graph-sized buffer has slots entries, including slot zero.
 * All writable buffers are distinct. Return the number visited or -1 for
 * invalid arguments without changing output. Pass live controller and mask
 * arrays, positive scratch generations, and only the current owner's coasts. */
typedef struct DofSupplyCoast { int32_t province, basin; } DofSupplyCoast;
/* Stable port ranges for one worker slice. offsets has 65537 entries, grouped
 * has count. Returns highest owner code or -1. Only offsets[0..max+1] are set. */
int32_t dof_logistics_coasts_v1(
    const uint16_t* controllers, int32_t slots, const int32_t* coast, const int32_t* basin,
    int32_t count, int32_t* offsets, DofSupplyCoast* grouped, int32_t* basin_slots);
int32_t dof_logistics_network_v1(
    const DofProvinceGraph* graph, int32_t slots, const uint16_t* controllers,
    uint16_t owner, const int32_t* corridors, int32_t corridor_count, int32_t corridor_gen,
    const int32_t* roots, int32_t root_count, const DofSupplyCoast* coasts, int32_t coast_count,
    int32_t* basins, int32_t basin_count, int32_t basin_gen,
    int32_t* reach, int32_t generation, int32_t* queue);
/* queue[0..seed_count) is the ordered, already stamped list of depot roots.
 * distance and source are initialized by the caller at each root. */
int32_t dof_logistics_depots_v1(
    const DofProvinceGraph* graph, int32_t slots, const uint16_t* controllers,
    uint16_t owner, const int32_t* corridors, int32_t corridor_count, int32_t corridor_gen,
    const uint8_t* water, const uint8_t* destroyed, int32_t* queue, int32_t seed_count,
    int32_t* stamp, int32_t generation, int32_t* distance, int32_t* source);

/* Bit 16. slots includes index zero. All work arrays have slots entries,
 * no overlapping writable buffers. access[65536] bit 0 = legal, bit 1 =
 * friendly. Positive stamps are fresh generations for caller-owned scratch.
 * Returns zero on success or -1 before any output was written. */
typedef struct DofBreakoutResult {
    int32_t destination; /* positive goal, zero if no route, -2 if too large */
    int32_t head, tail;   /* remaining queue occupies [head, tail) */
} DofBreakoutResult;
int32_t dof_graph_breakout_v1(
    const DofProvinceGraph* graph, const uint16_t* controllers,
    const uint8_t* water, const uint8_t* destroyed, uint32_t slots,
    const uint8_t* access, uint32_t access_len,
    int32_t start, int32_t depth_limit, int32_t pocket_limit,
    int32_t pocket_stamp, int32_t search_stamp,
    int32_t* pocket, int32_t* visited, int32_t* parent, int32_t* depths,
    int32_t* queue, DofBreakoutResult* result);

DofGraphScratch* dof_graph_scratch_create_v1(uint32_t province_count);
void dof_graph_scratch_destroy_v1(DofGraphScratch* scratch);

int32_t dof_graph_distance_field_v1(
    const DofProvinceGraph* graph,
    DofGraphScratch* scratch,
    const int32_t* sources,
    uint32_t source_count,
    float bound_km,
    int32_t* out_provinces,
    float* out_distances,
    uint32_t out_capacity,
    uint32_t* out_count);

int32_t dof_graph_solve_supply_v1(
    const DofProvinceGraph* graph,
    DofGraphScratch* scratch,
    const uint16_t* controllers,
    uint32_t controller_count,
    const uint16_t* province_to_nation,
    const uint64_t* passable_bits,
    uint32_t passable_word_count,
    uint16_t own_map_index,
    const uint16_t* province_to_state,
    const int32_t* roots,
    uint32_t root_count,
    const int32_t* territory,
    uint32_t territory_count,
    const uint64_t* barracks_state_bits,
    uint32_t barracks_word_count,
    const uint16_t* land_state_ids,
    const int32_t* land_state_counts,
    uint32_t land_state_len,
    const uint16_t* held_state_ids,
    const int32_t* held_state_counts,
    uint32_t held_state_len,
    uint8_t insurgent,
    float forward_depot_held_share,
    const int32_t* army_provinces,
    uint32_t army_count,
    uint8_t* out_army_flags,
    int32_t* out_army_distance,
    int32_t* out_army_source_state);

int32_t dof_graph_owner_components_v1(
    const DofProvinceGraph* graph,
    DofGraphScratch* scratch,
    const uint16_t* owners,
    uint32_t owner_count,
    int32_t* out_labels,
    int32_t* out_members,
    int32_t* out_component_offsets,
    int32_t* out_component_count,
    int32_t* out_member_count);

/* Optional. Inclusive bounds per province ID. Edges: 1 west, 2 east.
 * Grid and table must not overlap. Ignore table on nonzero return. */
typedef struct DofRasterExtent {
    uint16_t min_x, min_y, max_x, max_y;
    uint8_t present, edges;
} DofRasterExtent;

/* Passed by value. cells is width * height, excluding spare grid capacity. */
typedef struct DofRasterShape {
    int32_t cells, width, height;
} DofRasterShape;

int32_t dof_raster_bounds_v2(
    const uint16_t* grid, DofRasterShape shape,
    DofRasterExtent* table, int32_t entries);

DofRasterBake* dof_raster_create_v1(
    uint32_t width,
    uint32_t height,
    const uint16_t* authored_holders,
    const uint16_t* cell_to_province);

void dof_raster_destroy_v1(DofRasterBake* bake);

int32_t dof_raster_bake_frontier_v1(
    DofRasterBake* bake,
    const uint16_t* owners,
    uint32_t owners_len,
    const uint16_t* authored_owners,
    uint32_t authored_owners_len,
    float cap,
    float smoothing,
    uint32_t threads,
    uint8_t* out_bytes,
    uint32_t out_len);

/* Capability bit 6 (64): CPU render-prep overlay packing & political plate painter */
int32_t dof_raster_pack_overlays_v1(
    uint32_t province_count,
    const uint16_t* owners,
    uint32_t owners_len,
    const uint16_t* painted_owners,
    uint32_t painted_owners_len,
    const uint16_t* controllers,
    uint32_t controllers_len,
    const uint32_t* palette_rgba,
    uint32_t palette_len,
    uint8_t occupied_alpha,
    uint16_t unowned_palette_index,
    uint32_t fallback_rgba,
    uint8_t* out_control_rgba,
    uint32_t out_control_len,
    uint8_t* out_owner_rgba,
    uint32_t out_owner_len,
    uint8_t* out_owner_ids_rgba,
    uint32_t out_owner_ids_len,
    int32_t* out_owners_moved);

int32_t dof_raster_paint_plate_v1(
    uint32_t width,
    uint32_t height,
    const uint16_t* source_holders,
    const uint16_t* source_provinces,
    const uint8_t* source_geography,
    const uint16_t* owners,
    uint32_t owners_len,
    const uint16_t* authored_owners,
    uint32_t authored_owners_len,
    const uint32_t* palette_rgba,
    uint32_t palette_len,
    float country_shade,
    float region_shade,
    float inland_shade,
    uint32_t threads,
    uint8_t* out_pixels_rgba,
    uint32_t out_pixels_len);

DofTradeArena* dof_trade_create_v1(uint32_t max_slots);
void dof_trade_destroy_v1(DofTradeArena* arena);

int32_t dof_trade_update_distances_v1(
    DofTradeArena* arena,
    const int32_t* nation_ids,
    const float* lats,
    const float* lons,
    uint32_t nation_count,
    const int32_t* dirty_indices,
    uint32_t dirty_count,
    uint32_t full_rebuild,
    uint32_t stride,
    float* out_dist_table,
    uint32_t out_dist_len);

int32_t dof_trade_compute_affinity_v1(
    DofTradeArena* arena,
    const int32_t* buyer_ids,
    const uint16_t* buyer_map_idx,
    const float* buyer_reach,
    uint32_t buyer_count,
    const int32_t* seller_ids,
    const uint16_t* seller_map_idx,
    const float* seller_reach,
    uint32_t seller_count,
    const float* dist_table,
    uint32_t dist_stride,
    uint32_t dist_nation_count,
    const float* pair_opinion,
    const uint8_t* pair_stance,
    const uint8_t* pair_flags,
    uint32_t pair_stride,
    float half_reach_km,
    float customs_inside,
    float customs_outside,
    float* out_affinity,
    uint32_t out_stride);

/* Strategic depots, capability bit 28. 1..256 rows, no shared buffers or
 * retained pointers. Goods in order: arms, ammunition, oil, steel, vehicles,
 * electronics, food, tanks, artillery, drones, aircraft, missiles.
 * Missing market = zero production, imports, demand and satisfaction.
 * Positive infinity in coverage = omit that entry. Returns count or 0. */
typedef struct {
    float minimum, capture, daily_arms, combat_arms, combat_ammo, ship_ammo;
    float march_fuel, ship_fuel, ship_steel, rations;
    uint32_t market_fuel;
} DofStockpileRules;
typedef struct { float current, production, imports, demand, satisfaction; } DofStockpileMarket;
typedef struct {
    float capacity, spending, arms, refineries, smelters, electronics, farms;
    float divisions, fighting, marching, afloat, naval_combat;
    DofStockpileMarket market[12];
} DofStockpileDepot;
typedef struct { float gain, burn, remaining, coverage; } DofStockpileSupply;
int32_t dof_stockpiles_v1(const DofStockpileRules* rules, const DofStockpileDepot* rows,
    DofStockpileSupply (*output)[12], int32_t count);

/* --- Batched Diplomacy / Opinion Scoring Kernels --- */

/* Social review, capability bit 29. All arrays must remain aligned, valid and
 * disjoint until return. No concurrent writes to inputs or access to outputs.
 * countries, rows, order: slots entries (1..1048576). pairs, targets: count
 * entries (1..4194304). schedule: 2*count entries. weight must be finite.
 * Pairs use distinct zero-based country indices a,b. Flags are bit masks:
 * 1 allied, 2 at war, 4 trade agreement, 8/16 A recognises/designates B,
 * 32/64 B recognises/designates A. Higher bits are reserved and must be zero.
 * Returns the active audience count. The corresponding prefix of order holds
 * country indices in first-seen order (A before B). For country id, rows[id]
 * gives [start,end) in schedule, preserving input order. Entry 2*i means
 * pair i as seen by A (targets[i].ab), 2*i+1 by B (targets[i].ba).
 * -1: bad size or null pointer. -2: bad index, self-pair, flags or weight. */
typedef struct { float economy, authority, living, notoriety; } DofSocialCountry;
typedef struct { uint32_t a, b; float reasons; uint32_t flags; } DofSocialRelation;
typedef struct { uint32_t start, end; } DofSocialAudience;
typedef struct { float ab, ba; } DofSocialTargets;
int32_t dof_social_plan_v1(const DofSocialCountry* countries, int32_t slots,
    const DofSocialRelation* pairs, int32_t count, float weight,
    DofSocialAudience* rows, uint32_t* order, uint32_t* schedule, DofSocialTargets* targets);

/* Dense country IDs. Tag is 1..4 upper-case ASCII bytes in big-endian
 * numeric order, followed by zero padding. Non-overlapping, naturally aligned
 * buffers. The caller retains ownership and provides count output floats. */
typedef struct {
    uint32_t seed;
    int32_t day;
    float shift, ideology, social, identity, floor, ceiling;
} DofOpinionPolicy;
typedef struct {
    uint32_t tag;
    int32_t culture, faith, great;
    float economy, authority;
} DofOpinionCountry;
typedef struct {
    uint32_t a, b;
    float ab, ba, left, right, bonus, base, against, support;
} DofOpinionPair;
int32_t dof_opinion_review_v1(const DofOpinionPolicy* policy,
    const DofOpinionCountry* countries, int32_t slots,
    const DofOpinionPair* pairs, int32_t count, float* scores);

int32_t dof_dip_pair_score_batch_v1(
    uint32_t pair_count,
    const float* left_econ,
    const float* left_auth,
    const float* right_econ,
    const float* right_auth,
    const float* esteem_ab,
    const float* esteem_ba,
    const float* claim_left,
    const float* claim_right,
    const float* claim_bonus,
    const float* bloc_bias,
    const float* base_reason_sum,
    const float* witness_against,
    const float* witness_for,
    const float* identity_affinity,
    const float* strength_ratio,
    const float* fear_reach,
    const uint8_t* pair_flags,
    float ideology_weight,
    float social_weight,
    float geopolitics_ramp,
    float third_party_floor,
    float third_party_ceiling,
    float* out_politics,
    float* out_social,
    float* out_claims,
    float* out_geopolitics,
    float* out_opinion,
    float* out_fear);

int32_t dof_dip_reason_decay_batch_v1(
    uint32_t reason_count,
    const float* base_opinion,
    const int32_t* stacks,
    const float* scale,
    const int32_t* granted_day,
    const int32_t* expires_day,
    const int32_t* decay_days,
    const uint8_t* flags,
    int32_t today,
    float* out_weight,
    uint8_t* out_prune);

int32_t dof_dip_partner_eval_batch_v1(
    uint32_t partner_count,
    const float* opinion,
    const uint8_t* stance,
    const float* bloc_bias,
    const float* trade_dep,
    const uint8_t* flags,
    float reach,
    float base_trade_th,
    float base_pact_th,
    float base_alliance_th,
    int32_t era_mode,
    float friendship_th,
    float rivalry_th,
    float embargo_reconcile_op,
    uint8_t can_mission_budget,
    uint8_t* out_action_mask,
    float* out_trade_th,
    int32_t* out_best_friend_idx,
    int32_t* out_worst_rival_idx);

/* --- Batched Market Clearing Kernels --- */

int32_t dof_market_settle_prices_v1(
    uint32_t good_count,
    uint32_t nation_count,
    uint32_t nation_stride,
    const float* base_price,
    const uint8_t* traded_world_price,
    const float* demand,
    const float* production,
    const float* imports,
    const float* relieved,
    uint8_t adjust_price,
    float import_markup_def,
    float relief_def,
    float price_adjust_speed,
    float* satisfaction,
    float* price,
    float* out_world_scarcity);

int32_t dof_market_clear_nations_v1(
    uint32_t nation_count,
    uint32_t good_count,
    uint32_t good_stride,
    const float* base_price,
    const float* essential_weight,
    const float* tariff_rate,
    const float* production,
    const float* demand,
    const float* imports,
    const float* exports,
    const float* relieved,
    const float* satisfaction,
    const float* price,
    float market_trade_share,
    float gdp_price_share,
    float gdp_price_band,
    float* out_gross_output,
    float* out_real_output,
    float* out_shortage_index,
    float* out_market_access,
    float* out_weekly_trade_balance,
    float* out_weekly_tariff_income);

/* --- Batched Spherical Distance / Range Prefilter Kernels --- */

int32_t dof_distance_haversine_batch_v1(
    float origin_lat,
    float origin_lon,
    const float* target_lats,
    const float* target_lons,
    uint32_t target_count,
    float* out_km);

int32_t dof_distance_within_range_batch_v1(
    float origin_lat,
    float origin_lon,
    const float* target_lats,
    const float* target_lons,
    uint32_t target_count,
    float reach_km,
    int32_t* out_indices,
    float* out_km,
    uint32_t out_capacity,
    uint32_t* out_count);

int32_t dof_distance_pairwise_matrix_v1(
    const float* lats,
    const float* lons,
    uint32_t count,
    uint32_t stride,
    float* out_km);

/* --- Batched Economy & Demography Kernels (Cap bit 7 = 128) --- */

int32_t dof_demo_step_cohorts_batch_v1(
    uint32_t count,
    const float* population,
    const int64_t* review_births,
    const int64_t* review_deaths,
    const float* young_share,
    const float* old_share,
    float maturation_annual,
    float ageing_annual,
    float mortality_old_weight,
    float interval,
    float* out_young,
    float* out_old,
    float* out_working);

/* Optional symbol. Probe it separately from the standard demographic step. */
int32_t dof_historical_cohorts_v1(
    uint32_t count,
    const float* population,
    const int64_t* review_births,
    const int64_t* review_deaths,
    const float* young_share,
    const float* old_share,
    float maturation_annual,
    float ageing_annual,
    float mortality_old_weight,
    float interval,
    float* out_young,
    float* out_old,
    float* out_working);

int32_t dof_demo_aggregate_nations_v1(
    uint32_t nation_count,
    const uint32_t* state_offsets,
    const int64_t* state_pop,
    const float* state_young,
    const float* state_old,
    const int64_t* state_births,
    const int64_t* state_deaths,
    const int64_t* state_migration,
    uint32_t state_count,
    float default_young,
    float default_old,
    float default_working,
    float ref_old,
    float* out_young,
    float* out_old,
    float* out_working,
    float* out_old_excess,
    int64_t* out_births,
    int64_t* out_deaths,
    int64_t* out_migration);

int32_t dof_econ_household_groups_v1(
    uint32_t group_count,
    const int64_t* sizes,
    const uint8_t* is_upper,
    const float* anchor_wealth,
    float* employment,
    float* wealth,
    float* sol,
    float* radicalism,
    float working_share,
    uint8_t need_employment,
    float building_jobs,
    float non_building_jobs_in,
    float annual_conditions,
    float interval,
    float damage,
    float food,
    float energy,
    float medicine,
    float scarcity_tolerance,
    float employment_rate,
    float wealth_rate,
    float nation_sol,
    float state_rad,
    float* out_non_building_jobs,
    float* out_emp_target,
    float* out_basic_needs,
    float* out_stress,
    double* out_living_sum);

int32_t dof_econ_vital_rates_batch_v1(
    uint32_t count,
    const int64_t* pop,
    const float* war_damage,
    const int32_t* hospitals,
    const float* literacy,
    const float* urbanization,
    const float* sol,
    const float* radicalism,
    const float* young_share,
    const float* old_share,
    const float* welfare_spending,
    const float* inflation,
    const float* war_support,
    const float* nation_stability,
    const float* state_stability,
    const float* capital_lat,
    const float* food,
    const float* energy,
    const float* medicine,
    const uint8_t* flags,
    float scarcity_tolerance,
    float birth_base,
    float low_lit_birth,
    float death_base,
    float shortage_death,
    float ref_old,
    float mort_old_weight,
    float interval,
    float* out_birth,
    float* out_death,
    float* out_old_burden,
    int64_t* out_review_births,
    int64_t* out_review_deaths);

#ifdef __cplusplus
}
#endif

#endif /* DOF_KERNELS_H */
