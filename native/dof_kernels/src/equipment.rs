// SPDX-License-Identifier: GPL-3.0-or-later
//! National durable-equipment queues, each issued in ascending army ID order.
//! The caller resolves templates and military access before pinning.

#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct EquipmentRequest {
    army_id: i32,
    army_index: i32,
    divisions: f32,
    equipment: f32,
    left: f64,
    given: f64,
    kit: [f32; 4],
}

const _: () = assert!(std::mem::size_of::<EquipmentRequest>() == 48);

#[inline]
fn valid(rows: &[EquipmentRequest], stock: &[f64; 4]) -> bool {
    if !stock.iter().all(|x| x.is_finite() && *x >= 0.0) {
        return false;
    }
    let mut prior = i32::MIN;
    for (idx, row) in rows.iter().enumerate() {
        if (idx > 0 && row.army_id <= prior)
            || !row.divisions.is_finite()
            || row.divisions <= 0.0
            || !row.equipment.is_finite()
            || row.equipment >= 1.0
            || !(0.0..=f64::from(f32::MAX)).contains(&row.left)
            || row.given != 0.0
            || !row.kit.iter().all(|x| x.is_finite() && *x >= 0.0)
            || !row.kit.iter().any(|x| *x > 0.0)
        {
            return false;
        }
        prior = row.army_id;
    }
    true
}

#[inline]
fn accrue(totals: &mut [f64; 4], units: f64, kit: &[f32; 4]) {
    // Multiply the share by divisions before multiplying by the item price.
    for g in 0..4 {
        totals[g] += units * f64::from(kit[g]);
    }
}

fn distribute(rows: &mut [EquipmentRequest], ledger: &mut [f64; 4]) {
    let mut stock = *ledger;
    for _ in 0..4 {
        let mut demand = [0.0; 4];
        for r in rows.iter_mut() {
            if (0..4).any(|g| r.kit[g] > 0.0 && stock[g] <= 1e-8) {
                r.left = 0.0;
            }
            accrue(&mut demand, r.left * f64::from(r.divisions), &r.kit);
        }

        // The four limits are constant throughout this round. If the remainder
        // is fully funded the next round would contain only zero claims.
        let mut ratio = [1.0; 4];
        for g in 0..4 {
            if demand[g] > 0.0 && stock[g] < demand[g] {
                ratio[g] = stock[g] / demand[g];
            }
        }
        if ratio == [1.0; 4] {
            for r in rows.iter_mut() {
                r.given += r.left;
                r.left = 0.0;
            }
            break;
        }

        let mut progress = 0.0;
        let mut spent = [0.0; 4];
        for r in rows.iter_mut() {
            let mut share = 1.0_f64;
            for (i, &limit) in ratio.iter().enumerate() {
                if r.kit[i] > 0.0 {
                    share = share.min(limit);
                }
            }
            let given = r.left * share;
            r.given += given;
            r.left -= given;
            progress += given;
            accrue(&mut spent, given * f64::from(r.divisions), &r.kit);
        }
        for g in 0..4 {
            stock[g] = (stock[g] - spent[g]).max(0.0);
        }
        if progress <= 1e-10 {
            break;
        }
    }

    *ledger = [0.0; 4];
    for r in rows {
        let before = r.equipment;
        let mut after = (before + r.given as f32).min(1.0);
        if f64::from(after) - f64::from(before) > r.given {
            after = after.next_down();
        }
        // The subtraction is single precision in the campaign. Debit only the
        // actual increase, accumulating the four amounts in double precision.
        let delta = after - before;
        if delta > 0.0 {
            r.equipment = after;
            accrue(ledger, f64::from(delta) * f64::from(r.divisions), &r.kit);
        }
    }
}

/// Returns 0 on success. Negative results leave both buffers untouched so the
/// caller can run the managed allocator for e.g. malformed mod inputs.
///
/// # Safety
/// The caller exclusively pins an aligned array of count initialized rows and a
/// non-overlapping initialized array of four f64 values for the entire call.
/// The latter contains available stock on entry and actual expenditure on return.
#[no_mangle]
pub unsafe extern "C" fn dof_equipment_allocate_v1(
    count: i32,
    requests: *mut EquipmentRequest,
    ledger: *mut [f64; 4],
) -> i32 {
    if count <= 0
        || count as usize > isize::MAX as usize / std::mem::size_of::<EquipmentRequest>()
        || requests.is_null()
        || !requests.is_aligned()
        || ledger.is_null()
        || !ledger.is_aligned()
    {
        return -1;
    }
    // SAFETY: pinned buffers and non-overlap are required by the ABI contract.
    let rows = unsafe { std::slice::from_raw_parts_mut(requests, count as usize) };
    let ledger = unsafe { &mut *ledger };
    if !valid(rows, ledger) {
        return -2;
    }
    distribute(rows, ledger);
    0
}

/// A formation eligible for delivery. The host resolves terrain, command
/// authority and the authored kit. Owner is an index into this call's depots.
#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct DailyClaim {
    army_id: i32,
    army_index: i32,
    owner: u32,
    combat: u32,
    divisions: f32,
    equipment: f32,
    supply: f32,
    priority: f32,
    kit: [f32; 4],
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct DailyDepot {
    stock: [f64; 4],
    spending: f32,
    electronics: f32,
    nation_id: i32,
    first: u32,
    end: u32,
    rate: f32,
}

#[repr(C)]
pub struct DeliveryRates {
    daily: f32,
    baseline: f32,
    combat: f32,
}

const _: () = assert!(std::mem::size_of::<DailyClaim>() == 48);
const _: () = assert!(std::mem::size_of::<DailyDepot>() == 56);
const _: () = assert!(std::mem::size_of::<DeliveryRates>() == 12);

fn distribute_day(
    rates: &DeliveryRates,
    claims: &[DailyClaim],
    depots: &mut [DailyDepot],
    rows: &mut [EquipmentRequest],
) -> bool {
    if !rates.daily.is_finite()
        || !rates.baseline.is_finite()
        || !rates.combat.is_finite()
        || claims.len() != rows.len()
        || depots.iter().any(|d| {
            !d.spending.is_finite()
                || !d.electronics.is_finite()
                || d.stock.iter().any(|&item| !item.is_finite() || item < 0.0)
        })
        || claims.iter().any(|c| {
            c.owner as usize >= depots.len()
                || c.combat > 1
                || !(c.divisions > 0.0 && c.divisions.is_finite())
                || !c.equipment.is_finite()
                || c.equipment >= 1.0
                || !c.supply.is_finite()
                || !c.priority.is_finite()
                || c.priority < 0.0
                || c.kit.iter().any(|&item| !item.is_finite() || item < 0.0)
                || !c.kit.iter().any(|&item| item > 0.0)
        })
    {
        return false;
    }

    // Count, prefix and scatter directly into the caller's result space. No
    // pair of small countries ever competes for the same stock or rounding.
    let baseline = rates.baseline.max(0.01);
    let combat = rates.combat.clamp(0., 1.);
    for depot in depots.iter_mut() {
        let funding = (depot.spending / baseline).clamp(0., 2.5);
        let quality = (0.35 + 0.65 * depot.electronics).clamp(0.35, 1.);
        depot.rate = rates.daily.max(0.) * funding * quality;
        depot.end = 0;
    }
    for claim in claims {
        depots[claim.owner as usize].end += 1;
    }
    let mut first = 0;
    for depot in depots.iter_mut() {
        let count = depot.end;
        depot.first = first;
        depot.end = first;
        first += count;
    }
    for claim in claims {
        let depot = &mut depots[claim.owner as usize];
        let limit = depot.rate
            * claim.supply.clamp(0., 1.)
            * claim.priority
            * if claim.combat != 0 { combat } else { 1. };
        rows[depot.end as usize] = EquipmentRequest {
            army_id: claim.army_id,
            army_index: claim.army_index,
            divisions: claim.divisions,
            equipment: claim.equipment,
            left: if limit.is_finite() {
                f64::from(limit.min(1. - claim.equipment))
            } else {
                0.
            },
            given: 0.,
            kit: claim.kit,
        };
        depot.end += 1;
    }

    // Validate every queue before debiting even the first one. Equal army
    // IDs in different queues are legal. Within one queue they need the
    // managed list's tie handling.
    for depot in depots.iter() {
        let queue = &mut rows[depot.first as usize..depot.end as usize];
        if queue.windows(2).any(|w| w[0].army_id >= w[1].army_id) {
            queue.sort_unstable_by_key(|r| r.army_id);
            if queue.windows(2).any(|w| w[0].army_id == w[1].army_id) {
                return false;
            }
        }
    }
    for depot in depots {
        distribute(
            &mut rows[depot.first as usize..depot.end as usize],
            &mut depot.stock,
        );
    }
    true
}

/// One world day. Negative status leaves all input claims and depot balances
/// untouched. Output rows and the three scratch fields of each depot must be
/// ignored on failure.
///
/// # Safety
/// All buffers are aligned, initialized and contiguous for the supplied
/// lengths. Rates points to one record. Rows and depots are exclusive and
/// disjoint from all other inputs. Each distinct owner has its own depot.
/// No pointers are retained.
#[no_mangle]
pub unsafe extern "C" fn dof_equipment_queues_v1(
    rates: *const DeliveryRates,
    claims: *const DailyClaim,
    count: i32,
    depots: *mut DailyDepot,
    owners: i32,
    output: *mut EquipmentRequest,
    capacity: i32,
) -> i32 {
    if count <= 0
        || owners <= 0
        || count > capacity
        || count as usize > isize::MAX as usize / std::mem::size_of::<DailyClaim>()
        || owners as usize > isize::MAX as usize / std::mem::size_of::<DailyDepot>()
        || rates.is_null()
        || !rates.is_aligned()
        || claims.is_null()
        || !claims.is_aligned()
        || depots.is_null()
        || !depots.is_aligned()
        || output.is_null()
        || !output.is_aligned()
    {
        return -1;
    }
    // SAFETY: the ABI requires initialized disjoint buffers as documented above.
    let rates = unsafe { &*rates };
    let claims = unsafe { std::slice::from_raw_parts(claims, count as usize) };
    let depots = unsafe { std::slice::from_raw_parts_mut(depots, owners as usize) };
    let rows = unsafe { std::slice::from_raw_parts_mut(output, count as usize) };
    if !distribute_day(rates, claims, depots, rows) {
        return -2;
    }
    0
}

#[cfg(test)]
mod daily_tests {
    use super::*;
    const RATES: DeliveryRates = DeliveryRates {
        daily: 0.25,
        baseline: 1.,
        combat: 0.5,
    };
    fn claim(owner: u32, army: i32, trucks: f32) -> DailyClaim {
        DailyClaim {
            owner,
            army_id: army,
            divisions: 1.,
            equipment: 0.5,
            supply: 1.,
            priority: 1.,
            kit: [1., trucks, 0., 0.],
            ..DailyClaim::default()
        }
    }
    fn depot(arms: f64, vehicles: f64) -> DailyDepot {
        DailyDepot {
            stock: [arms, vehicles, 0., 0.],
            spending: 1.,
            electronics: 1.,
            ..DailyDepot::default()
        }
    }
    fn output() -> EquipmentRequest {
        EquipmentRequest {
            army_id: 0,
            army_index: 0,
            divisions: 0.,
            equipment: 0.,
            left: 0.,
            given: 0.,
            kit: [0.; 4],
        }
    }

    #[test]
    fn interleaved_small_owners_keep_their_own_remainders() {
        let claims = [
            claim(0, 3, 0.),
            claim(1, 1, 1.),
            claim(0, 2, 1.),
            claim(2, 1, 0.),
            claim(0, 1, 1.),
        ];
        let mut balances = [
            depot(0.4375, 0.25),
            depot(0., 10.),
            depot(10., 0.),
            depot(1., 1.),
        ];
        let mut rows = [output(); 5];
        assert!(distribute_day(&RATES, &claims, &mut balances, &mut rows));
        assert_eq!(rows.map(|r| r.army_id), [1, 2, 3, 1, 1]);
        assert_eq!(
            rows.map(|r| r.given),
            [0.125, 0.125, 0.1875_f64.next_down(), 0., 0.25]
        );
        assert_eq!(balances[0].stock, [0.4374999403953552, 0.25, 0., 0.]);
        assert_eq!(balances[1].stock, [0.; 4]);
        assert_eq!(balances[2].stock, [0.25, 0., 0., 0.]);
        assert_eq!(balances[3].stock, [0.; 4]);
    }

    #[test]
    fn combat_funding_and_supply_are_multiplied_before_distribution() {
        let mut balances = [depot(10., 0.)];
        balances[0].spending = 0.5;
        balances[0].electronics = 0.25;
        let mut claims = [claim(0, 1, 0.)];
        claims[0].combat = 1;
        claims[0].priority = 1.5;
        claims[0].supply = 0.75;
        let mut rows = [output()];
        assert!(distribute_day(&RATES, &claims, &mut balances, &mut rows));
        let expected = 0.25_f32 * 0.5 * (0.35 + 0.65 * 0.25) * 0.75 * 1.5 * 0.5;
        assert_eq!(rows[0].given, f64::from(expected));
    }

    #[test]
    fn malformed_later_queue_cannot_debit_an_earlier_country() {
        let claims = [claim(0, 1, 0.), claim(1, 2, 0.), claim(1, 2, 1.)];
        let mut balances = [depot(1., 1.), depot(2., 2.)];
        let mut rows = [output(); 3];
        assert!(!distribute_day(&RATES, &claims, &mut balances, &mut rows));
        assert_eq!(balances[0].stock, [1., 1., 0., 0.]);
        assert_eq!(balances[1].stock, [2., 2., 0., 0.]);
        let rc = unsafe {
            dof_equipment_queues_v1(
                &RATES,
                claims.as_ptr(),
                3,
                balances.as_mut_ptr(),
                2,
                rows.as_mut_ptr(),
                2,
            )
        };
        assert_eq!(rc, -1);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn claim(army_id: i32, kit: [f32; 4]) -> EquipmentRequest {
        EquipmentRequest {
            army_id,
            army_index: 9,
            divisions: 1.0,
            equipment: 0.5,
            left: 0.25,
            given: 0.0,
            kit,
        }
    }

    #[test]
    fn shortage_is_proportional_and_remainder_goes_to_unblocked_claims() {
        let mut rows = [
            claim(1, [1.0, 1.0, 0.0, 0.0]),
            claim(2, [1.0, 1.0, 0.0, 0.0]),
            claim(3, [1.0, 0.0, 0.0, 0.0]),
        ];
        let mut ledger = [0.4375, 0.25, 0.0, 0.0];
        distribute(&mut rows, &mut ledger);
        // The second round subtracts the spent 7/48 before adding its residual.
        // Grouping these terms algebraically would overcharge one equipment ULP.
        assert_eq!(
            rows.map(|r| r.given),
            [0.125, 0.125, 0.1875_f64.next_down()]
        );
        assert_eq!(
            rows[2].equipment.to_bits(),
            0.6875_f32.next_down().to_bits()
        );
        assert_eq!(ledger, [0.4374999403953552, 0.25, 0.0, 0.0]);
    }

    #[test]
    fn never_charge_an_ulp_above_the_depot_grant() {
        let mut row = claim(1, [1.0, 0.0, 0.0, 0.0]);
        let ulp = f64::from(0.5_f32.next_up() - 0.5);
        row.left = ulp * 0.75;
        let mut ledger = [1.0; 4];
        distribute(std::slice::from_mut(&mut row), &mut ledger);
        assert_eq!(row.equipment, 0.5);
        assert_eq!(ledger, [0.0; 4]);
    }

    #[test]
    fn threshold_is_inclusive() {
        let mut rows = [claim(1, [0.0, 0.0, 0.0, 1.0])];
        let mut stock = [1.0, 1.0, 1.0, 1e-8];
        distribute(&mut rows, &mut stock);
        assert_eq!(rows[0].given, 0.0);
        assert_eq!(stock, [0.0; 4]);
    }

    #[test]
    fn refuse_duplicate_ids_and_nonfinite_input_before_any_mutation() {
        let mut rows = [claim(1, [1.0; 4]); 2];
        let mut stock = [1.0; 4];
        let prior = rows;
        // SAFETY: both arrays are local, initialized and disjoint.
        assert_eq!(
            unsafe { dof_equipment_allocate_v1(2, rows.as_mut_ptr(), &mut stock) },
            -2
        );
        assert_eq!(rows, prior);
        assert_eq!(stock, [1.0; 4]);
        rows[1].army_id = 2;
        rows[1].kit[1] = f32::NAN;
        // SAFETY: both arrays are local, initialized and disjoint.
        assert_eq!(
            unsafe { dof_equipment_allocate_v1(2, rows.as_mut_ptr(), &mut stock) },
            -2
        );
        assert_eq!(rows[0], prior[0]);
        assert_eq!(stock, [1.0; 4]);
        // SAFETY: invalid count must be rejected before dereferencing the null pointers.
        assert_eq!(
            unsafe { dof_equipment_allocate_v1(0, std::ptr::null_mut(), std::ptr::null_mut()) },
            -1
        );
    }
}
