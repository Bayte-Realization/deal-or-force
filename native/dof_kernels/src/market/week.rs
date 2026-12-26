// SPDX-License-Identifier: GPL-3.0-only
//! A complete market week or one already-priced range of countries.
//! All storage belongs to the calling
//! campaign. Inputs are in nation-major catalogue order so both sums retain
//! the sequential order of the two separate kernels.
use super::{clamp01_f32, clamp_f32, lerp_clamped_f32, max0_f32, scarcity};

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Quote {
    production: f32,
    demand: f32,
    imports: f32,
    exports: f32,
    price: f32,
    // Relief has no remaining consumer after pricing and customs.
    relieved_to_satisfaction: f32,
    stock: f32,
    drawn: f32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Good {
    base: f32,
    weight: f32,
    traded: u32,
    demand: f32,
    production: f32,
    wanted: f32,
    spare: f32,
    world_price: f32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Nation {
    tariff: f32,
    gross: f32,
    real: f32,
    shortage: f32,
    trade: f32,
    duties: f32,
    stock_sales: f32,
}

#[repr(C)]
pub struct Rules {
    release: f32,
    markup: f32,
    relief: f32,
    speed: f32,
    gdp_share: f32,
    gdp_band: f32,
    trade_share: f32,
}

// StableMath.Round(value, 4) deliberately scales in single precision.
#[inline]
fn stock_round(value: f32) -> f32 {
    if value.abs() < 1e8 {
        (value * 10_000.0).round_ties_even() / 10_000.0
    } else {
        value
    }
}

fn settle(rules: &Rules, goods: &mut [Good], nations: &mut [Nation], quotes: &mut [Quote]) {
    let count = goods.len();
    let share = clamp01_f32(rules.release);
    for good in &mut *goods {
        good.demand = 0.0;
        good.production = 0.0;
        good.wanted = 0.0;
        good.spare = 0.0;
    }

    // Only the post-trade deficit can draw reserves. Accumulate world totals
    // after that draw, while the same quote is in cache.
    for row in quotes.chunks_exact_mut(count) {
        for (q, g) in row.iter_mut().zip(&mut *goods) {
            q.drawn = 0.0;
            if q.stock > 0.0 {
                let gap = q.demand - q.production - q.imports;
                let draw = gap * share;
                if draw > 0.0 {
                    q.drawn = q.stock.min(draw);
                    q.production += q.drawn;
                    q.stock = stock_round(q.stock - q.drawn);
                }
            }
            g.demand += q.demand;
            g.production += q.production;
            if q.demand > q.production {
                g.wanted += q.demand - q.production;
            } else {
                g.spare += q.production - q.demand;
            }
        }
    }
    for g in &mut *goods {
        g.world_price = g.base * scarcity(g.demand, g.production, g.wanted, g.spare, g.traded != 0);
    }
    finish::<false>(rules, goods, nations, quotes, &[]);
}

// On an interactive step the existing price bands can yield to the player.
// Consume the committed prices and satisfaction for this range as-is; drawing
// a stock or adjusting a price a second time would change the next week.
fn finish<const PRICED: bool>(
    rules: &Rules,
    goods: &[Good],
    nations: &mut [Nation],
    quotes: &mut [Quote],
    satisfaction: &[f32],
) {
    let count = goods.len();
    let mut weight = 0.0;
    for good in goods {
        weight += good.weight;
    }
    let speed = clamp01_f32(rules.speed);
    let gdp_share = clamp01_f32(rules.gdp_share);
    let band = max0_f32(rules.gdp_band);
    let low = max0_f32(1.0 - band);
    let high = 1.0 + band;
    for (ni, (row, n)) in quotes.chunks_exact_mut(count).zip(nations).enumerate() {
        let mut gross = 0.0;
        let mut real = 0.0;
        let mut shortages = 0.0;
        let mut trade = 0.0;
        let mut duties = 0.0;
        let mut stock_sales = 0.0f32;
        for (gi, (q, g)) in row.iter_mut().zip(goods.iter()).enumerate() {
            let rel = q.relieved_to_satisfaction;
            let sat = if PRICED {
                satisfaction[ni * count + gi]
            } else {
                let sat = if q.demand <= 0.001 {
                    1.0
                } else {
                    clamp01_f32((q.production + q.imports) / q.demand)
                };
                let local = 1.0 + (1.0 - sat) * 1.40;
                let markup = if q.imports > 0.001 {
                    1.0 + (rules.markup - 1.0)
                        * (1.0 - clamp01_f32(rules.relief * clamp01_f32(rel / q.imports)))
                } else {
                    1.0
                };
                let from = if q.price <= 0.0 { g.base } else { q.price };
                q.price = lerp_clamped_f32(from, g.world_price * local * markup, speed);
                q.relieved_to_satisfaction = sat;
                sat
            };

            shortages += (1.0 - sat) * g.weight;
            trade += (q.exports - q.imports) * q.price;
            duties += max0_f32(q.imports - rel) * q.price * n.tariff;
            let price = clamp_f32(q.price, g.base * low, g.base * high);
            let unit_value = g.base + gdp_share * (price - g.base);
            let made = q.production - q.drawn;
            let domestic = max0_f32(q.demand - q.imports) + q.exports;
            let sold = if made < domestic {
                made
            } else if made.is_nan() || domestic.is_nan() {
                f32::NAN
            } else {
                domestic
            };
            gross += sold * unit_value;
            real += made * g.base;
            if q.drawn > 0.0 {
                stock_sales += q.drawn * unit_value;
            }
        }
        n.gross = gross;
        n.real = real;
        n.shortage = if weight <= 0.0 {
            0.0
        } else {
            clamp01_f32(shortages / weight)
        };
        n.trade = trade * rules.trade_share;
        n.duties = duties * rules.trade_share;
        n.stock_sales = if stock_sales.is_finite() {
            stock_sales
        } else {
            0.0
        };
    }
}

/// # Safety
/// All nonempty inputs must point to separate, aligned, initialized arrays of
/// the stated lengths (one Rules). Goods, nations and quotes are exclusively
/// writable for the duration of this call. No pointer is retained.
#[no_mangle]
pub unsafe extern "C" fn dof_market_week_v1(
    rules: *const Rules,
    goods: *mut Good,
    good_count: u32,
    nations: *mut Nation,
    nation_count: u32,
    quotes: *mut Quote,
    quote_count: u32,
) -> i32 {
    run(
        rules,
        goods,
        good_count,
        nations,
        nation_count,
        quotes,
        quote_count,
        std::ptr::null(),
    )
}

/// # Safety
/// Same buffer contract as dof_market_week_v1. Satisfaction is read-only
/// and covers quote_count additional contiguous, aligned f32 values.
#[no_mangle]
#[allow(clippy::too_many_arguments)]
pub unsafe extern "C" fn dof_market_clear_stock_v1(
    rules: *const Rules,
    goods: *mut Good,
    good_count: u32,
    nations: *mut Nation,
    nation_count: u32,
    quotes: *mut Quote,
    quote_count: u32,
    satisfaction: *const f32,
) -> i32 {
    if satisfaction.is_null() {
        return -1;
    }
    run(
        rules,
        goods,
        good_count,
        nations,
        nation_count,
        quotes,
        quote_count,
        satisfaction,
    )
}

#[allow(clippy::too_many_arguments)]
unsafe fn run(
    rules: *const Rules,
    goods: *mut Good,
    good_count: u32,
    nations: *mut Nation,
    nation_count: u32,
    quotes: *mut Quote,
    quote_count: u32,
    satisfaction: *const f32,
) -> i32 {
    let gc = good_count as usize;
    let nc = nation_count as usize;
    let total = quote_count as usize;
    if gc == 0
        || nc == 0
        || gc.checked_mul(nc) != Some(total)
        || total > isize::MAX as usize / std::mem::size_of::<Quote>()
    {
        return -2;
    }
    if rules.is_null() || goods.is_null() || nations.is_null() || quotes.is_null() {
        return -1;
    }
    let goods = std::slice::from_raw_parts_mut(goods, gc);
    let nations = std::slice::from_raw_parts_mut(nations, nc);
    let quotes = std::slice::from_raw_parts_mut(quotes, total);
    if satisfaction.is_null() {
        settle(&*rules, goods, nations, quotes);
    } else {
        finish::<true>(
            &*rules,
            goods,
            nations,
            quotes,
            std::slice::from_raw_parts(satisfaction, total),
        );
    }
    0
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn week_reuses_dirty_buffers_and_draws_only_the_post_trade_gap() {
        let mut rules = Rules {
            release: 0.75,
            markup: 1.15,
            relief: 0.4,
            speed: 0.37,
            gdp_share: 0.25,
            gdp_band: 0.6,
            trade_share: 0.35,
        };
        let mut goods = [
            Good {
                base: 2.0,
                weight: 0.9,
                traded: 1,
                ..Good::default()
            },
            Good {
                base: 3.0,
                weight: 0.1,
                ..Good::default()
            },
        ];
        let mut nations = [
            Nation {
                tariff: 0.04,
                ..Nation::default()
            },
            Nation::default(),
        ];
        let mut quotes = [
            Quote {
                demand: 9.0,
                production: 1.0,
                imports: 4.0,
                stock: 5.0,
                ..Quote::default()
            },
            Quote {
                demand: 8.0,
                production: 8.0,
                stock: 1.0,
                ..Quote::default()
            },
            Quote {
                demand: 3.0,
                production: 10.0,
                exports: 4.0,
                ..Quote::default()
            },
            Quote {
                demand: 3.0,
                production: 1.0,
                stock: 0.25,
                ..Quote::default()
            },
        ];
        let input = quotes;
        settle(&rules, &mut goods, &mut nations, &mut quotes);
        assert_eq!(quotes[0].drawn, 3.0);
        assert_eq!(quotes[0].stock, 2.0);
        assert_eq!(quotes[0].production, 4.0);
        assert_eq!(quotes[0].relieved_to_satisfaction, 8.0 / 9.0);
        assert_eq!(quotes[1].drawn, 0.0);
        assert_eq!(quotes[3].drawn, 0.25);
        assert_eq!(quotes[3].stock, 0.0);
        assert_eq!(nations[0].real, 26.0);
        let expected = nations;
        let mut priced = quotes;
        let sat = quotes.map(|q| q.relieved_to_satisfaction);
        for (q, original) in priced.iter_mut().zip(&input) {
            q.relieved_to_satisfaction = original.relieved_to_satisfaction;
        }
        finish::<true>(&rules, &goods, &mut nations, &mut priced, &sat);
        for (n, original) in nations.iter().zip(&expected) {
            assert_eq!(n.stock_sales.to_bits(), original.stock_sales.to_bits());
            assert_eq!(n.gross.to_bits(), original.gross.to_bits());
            assert_eq!(n.shortage.to_bits(), original.shortage.to_bits());
            assert_eq!(n.duties.to_bits(), original.duties.to_bits());
        }
        assert_eq!(priced[0].stock.to_bits(), quotes[0].stock.to_bits());
        assert_eq!(priced[0].price.to_bits(), quotes[0].price.to_bits());
        assert_eq!(stock_round(0.03125), 0.0312);
        assert_eq!(stock_round(0.09375), 0.0938);
        assert_eq!(stock_round(1e8), 1e8);

        rules.release = 0.0;
        quotes = input;
        settle(&rules, &mut goods, &mut nations, &mut quotes);
        assert_eq!(quotes[0].drawn, 0.0);
        assert_eq!(quotes[0].stock, 5.0);
        assert_eq!(quotes[0].relieved_to_satisfaction, 5.0 / 9.0);
        assert_eq!(nations[0].stock_sales, 0.0);
        assert_eq!(goods[0].demand, 12.0);
    }

    #[test]
    fn one_snapshot_matches_the_two_ordered_kernels() {
        // Odd dimensions exercise both vectorized bodies and scalar tails in
        // the independent kernels. The complete week packs only nation rows.
        use super::super::{clear_nations_batch, settle_prices_batch};
        const N: usize = 17;
        const G: usize = 13;
        let rules = Rules {
            release: 0.63,
            markup: 1.16,
            relief: 0.41,
            speed: 0.52,
            gdp_share: 0.3,
            gdp_band: 0.45,
            trade_share: 0.6,
        };
        let mut goods: [Good; G] = std::array::from_fn(|i| Good {
            base: (i + 1) as f32 * 0.017,
            weight: (i % 4) as f32 * 0.25,
            traded: (i % 2) as u32,
            ..Good::default()
        });
        let mut nations: [Nation; N] = std::array::from_fn(|i| Nation {
            tariff: (i % 5) as f32 * 0.037,
            ..Nation::default()
        });
        let input: [Quote; G * N] = std::array::from_fn(|i| Quote {
            demand: ((i * 13) % 29) as f32 * 0.7,
            production: ((i * 7) % 19) as f32 * 1.2,
            imports: (i % 6) as f32 * 0.6,
            exports: (i % 3) as f32 * 0.9,
            relieved_to_satisfaction: (i % 5) as f32 * 0.33,
            price: (i % 17) as f32 * 0.051,
            stock: (i % 4) as f32 * 2.7,
            drawn: 0.0,
        });
        let mut actual = input;
        settle(&rules, &mut goods, &mut nations, &mut actual);
        let mut reference = input;
        for q in &mut reference {
            q.drawn = q
                .stock
                .min(max0_f32(q.demand - q.production - q.imports) * rules.release);
            q.production += q.drawn;
        }
        let price_order: [Quote; G * N] = std::array::from_fn(|i| reference[i % N * G + i / N]);
        let mut sat = [0.0; G * N];
        let mut price = price_order.map(|q| q.price);
        settle_prices_batch(
            G,
            N,
            N,
            &goods.map(|g| g.base),
            &goods.map(|g| g.traded as u8),
            &price_order.map(|q| q.demand),
            &price_order.map(|q| q.production),
            &price_order.map(|q| q.imports),
            &price_order.map(|q| q.relieved_to_satisfaction),
            true,
            rules.markup,
            rules.relief,
            rules.speed,
            &mut sat,
            &mut price,
            &mut [],
        )
        .unwrap();
        let mut by_nation = [0.0; G * N];
        for (i, q) in reference.iter_mut().enumerate() {
            let j = i % G * N + i / G;
            q.price = price[j];
            by_nation[i] = sat[j];
            assert_eq!(q.drawn.to_bits(), actual[i].drawn.to_bits());
            assert_eq!(q.price.to_bits(), actual[i].price.to_bits());
            assert_eq!(
                sat[j].to_bits(),
                actual[i].relieved_to_satisfaction.to_bits()
            );
        }
        let [mut gross, mut real, mut shortage, mut access, mut trade, mut duties] = [[0.0; N]; 6];
        clear_nations_batch(
            N,
            G,
            G,
            &goods.map(|g| g.base),
            &goods.map(|g| g.weight),
            &nations.map(|n| n.tariff),
            &reference.map(|q| q.production - q.drawn),
            &reference.map(|q| q.demand),
            &reference.map(|q| q.imports),
            &reference.map(|q| q.exports),
            &reference.map(|q| q.relieved_to_satisfaction),
            &by_nation,
            &reference.map(|q| q.price),
            rules.trade_share,
            rules.gdp_share,
            rules.gdp_band,
            &mut gross,
            &mut real,
            &mut shortage,
            &mut access,
            &mut trade,
            &mut duties,
        )
        .unwrap();
        for (i, n) in nations.iter().enumerate() {
            assert_eq!(n.gross.to_bits(), gross[i].to_bits());
            assert_eq!(n.real.to_bits(), real[i].to_bits());
            assert_eq!(n.shortage.to_bits(), shortage[i].to_bits());
            assert_eq!(n.trade.to_bits(), trade[i].to_bits());
            assert_eq!(n.duties.to_bits(), duties[i].to_bits());
        }
    }

    #[test]
    fn week_refuses_incomplete_or_null_tables_before_writes() {
        use std::ptr::{null, null_mut};
        assert_eq!(std::mem::size_of::<Quote>(), 32);
        assert_eq!(std::mem::size_of::<Good>(), 32);
        assert_eq!(std::mem::size_of::<Nation>(), 28);
        assert_eq!(std::mem::size_of::<Rules>(), 28);
        // All cases reject before a slice is formed.
        unsafe {
            for (g, n, len, error) in [
                (0, 1, 0, -2),
                (3, 1, 2, -2),
                (u32::MAX, 2, 1, -2),
                (3, 2, 6, -1),
            ] {
                assert_eq!(
                    dof_market_week_v1(null(), null_mut(), g, null_mut(), n, null_mut(), len),
                    error
                );
            }
        }
    }
}
