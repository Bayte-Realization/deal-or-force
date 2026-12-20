// SPDX-License-Identifier: GPL-3.0-or-later
//! One country's durable-equipment claims, in ascending army ID order.
//! The caller resolves templates, daily ceilings and military access before pinning.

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
