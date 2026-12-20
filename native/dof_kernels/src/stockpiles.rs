// SPDX-License-Identifier: GPL-3.0-only
//! One row is a single country's depots in StrategicStockpiles.TrackedGoods order.
//! No retained pointers. Unit effects and equipment replacement stay with the caller.

const GOODS: usize = 12;

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Rules {
    pub minimum: f32,
    pub capture: f32,
    pub daily_arms: f32,
    pub combat_arms: f32,
    pub combat_ammo: f32,
    pub ship_ammo: f32,
    pub march_fuel: f32,
    pub ship_fuel: f32,
    pub ship_steel: f32,
    pub rations: f32,
    pub market_fuel: u32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Market {
    pub current: f32,
    pub production: f32,
    pub imports: f32,
    pub demand: f32,
    pub satisfaction: f32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Depot {
    pub capacity: f32,
    pub spending: f32,
    pub arms: f32,
    pub refineries: f32,
    pub smelters: f32,
    pub electronics: f32,
    pub farms: f32,
    pub divisions: f32,
    pub fighting: f32,
    pub marching: f32,
    pub afloat: f32,
    pub naval_combat: f32,
    pub market: [Market; GOODS],
}

#[repr(C)]
#[derive(Clone, Copy, Default, Debug)]
pub struct Supply {
    pub gain: f32,
    pub burn: f32,
    pub remaining: f32,
    // Positive infinity means no entry. A rounded 1.000 still counts as an entry.
    pub coverage: f32,
}

#[inline]
fn round3(x: f32) -> f32 {
    if x.abs() < 1e8 {
        (x * 1000.0).round_ties_even() / 1000.0
    } else {
        x
    }
}

#[inline]
fn run(r: &Rules, d: &Depot, result: &mut [Supply; GOODS]) {
    let s = d.spending;
    let basic = r.minimum * s;
    let regular = d.arms * 0.05 * s;
    let f = d.fighting;
    let n = d.naval_combat;
    let product = [
        d.arms * 0.14 * s,
        d.arms * 0.18 * s,
        d.refineries * 0.08 * s,
        d.smelters * 0.12 * s,
        regular,
        d.electronics * 0.10 * s,
        d.farms * 0.09,
        regular,
        regular,
        regular,
        regular,
        regular,
    ];
    let burn = [
        d.divisions * r.daily_arms + f * r.combat_arms,
        d.divisions * 0.004 + f * r.combat_ammo + n * r.ship_ammo,
        d.marching * r.march_fuel + f * 0.025 + d.afloat * r.ship_fuel,
        f * 0.018 + d.afloat * r.ship_steel + n * 0.025,
        d.marching * 0.008 + f * 0.014,
        f * 0.010 + n * 0.015,
        d.divisions * r.rations + d.afloat * 0.005,
        f * 0.010,
        f * 0.014,
        f * 0.022,
        f * 0.004 + n * 0.004,
        f * 0.006 + n * 0.012,
    ];
    for i in 0..GOODS {
        let m = d.market[i];
        let surplus = (m.production + m.imports - m.demand * 0.72).max(0.);
        let mut gain = basic + (surplus / 7.) * r.capture * m.satisfaction;
        gain += product[i];
        if i == 2 && r.market_fuel != 0 {
            gain += burn[i] * m.satisfaction.clamp(0., 1.);
        }
        let available = m.current + gain;
        let cap = d.capacity
            * match i {
                1 | 6 => 1.35,
                0 | 2 | 3 => 1.15,
                _ => 0.85,
            };
        result[i] = Supply {
            gain,
            burn: burn[i],
            remaining: round3((available - burn[i]).max(0.).min(cap)),
            coverage: if burn[i] > 0. && available < burn[i] {
                round3(available / burn[i])
            } else {
                f32::INFINITY
            },
        };
    }
}

/// # Safety
/// The caller provides one rules record, count rows and count arrays of
/// twelve results. Buffers are aligned, nonoverlapping and live for this call.
#[no_mangle]
pub unsafe extern "C" fn dof_stockpiles_v1(
    rules: *const Rules,
    rows: *const Depot,
    output: *mut [Supply; GOODS],
    count: i32,
) -> i32 {
    if !(1..=256).contains(&count) || rules.is_null() || rows.is_null() || output.is_null() {
        return 0;
    }
    let rules = unsafe { &*rules };
    let rows = unsafe { std::slice::from_raw_parts(rows, count as usize) };
    let output = unsafe { std::slice::from_raw_parts_mut(output, count as usize) };
    for (d, result) in rows.iter().zip(output) {
        run(rules, d, result);
    }
    count
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn layout_rounding_and_no_partial_batch() {
        assert_eq!(size_of::<Rules>(), 44);
        assert_eq!(size_of::<Depot>(), 288);
        assert_eq!(size_of::<[Supply; GOODS]>(), 192);
        assert_eq!(round3(305.1735), 305.174);
        assert_eq!(round3(0.0005), 0.);
        assert_eq!(round3(0.0015), 0.002);
        let mut r = [[Supply::default(); GOODS]];
        r[0][0].burn = -3.;
        for n in [-1, 0, 257] {
            assert_eq!(
                unsafe {
                    dof_stockpiles_v1(&Rules::default(), &Depot::default(), r.as_mut_ptr(), n)
                },
                0
            );
        }
        assert_eq!(r[0][0].burn, -3.);
    }
    #[test]
    fn coverage_entry_survives_rounding_to_one() {
        let mut row = Depot {
            divisions: 1.,
            capacity: 10.,
            ..Default::default()
        };
        row.market[6].current = 0.9999;
        let mut result = [Supply::default(); GOODS];
        run(
            &Rules {
                rations: 1.,
                ..Default::default()
            },
            &row,
            &mut result,
        );
        assert_eq!(result[6].coverage, 1.);
        assert_eq!(result[6].remaining, 0.);
    }

    #[test]
    fn market_fuel_rations_and_storage() {
        let rules = Rules {
            market_fuel: 1,
            march_fuel: 1.,
            rations: 1.,
            ..Default::default()
        };
        let mut d = Depot {
            capacity: 100.,
            marching: 8.,
            divisions: 3.,
            ..Default::default()
        };
        d.market[2].satisfaction = 0.25;
        d.market[6].current = 1.;
        d.market[1].current = 500.;
        let mut result = [[Supply::default(); GOODS]; 2];
        assert_eq!(
            unsafe {
                dof_stockpiles_v1(
                    &rules,
                    [d, Depot::default()].as_ptr(),
                    result.as_mut_ptr(),
                    2,
                )
            },
            2
        );
        assert_eq!(result[0][2].gain, 2.);
        assert_eq!(result[0][2].coverage, 0.25);
        assert_eq!(result[0][6].coverage, 0.333);
        assert_eq!(result[0][1].remaining, 135.);
        assert_eq!(result[1][2].gain, 0.);
        assert_eq!(result[1][2].coverage, f32::INFINITY);
    }
}
