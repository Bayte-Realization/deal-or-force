// SPDX-License-Identifier: GPL-3.0-only
use super::{bridge::dof_trade_settlement_v1, *};

fn frame(buyers: i32, sellers: i32, exceptions: i32) -> Frame {
    Frame {
        buyers,
        sellers,
        exceptions,
        stride: sellers,
        cells: buyers * sellers,
        deliveries: buyers + sellers,
        ration: f32::INFINITY,
        alert_factor: 1.,
        grey_access: 0.34,
        world_access: 1.,
        partner_weight: 0.5,
        relief_weight: 0.5,
        base_price: 1.,
    }
}

fn buyer(row: i32, demand: f32) -> Buyer {
    Buyer {
        nation: 501 + row,
        row,
        demand,
        access: 1.,
        ceiling: 1.,
        limit: 1.,
        priority: 1.,
        ..Default::default()
    }
}

fn seller(column: i32, capacity: f32) -> Seller {
    Seller {
        nation: 101 + column,
        column,
        capacity,
        price: 1.,
        access: 1.,
        ..Default::default()
    }
}

#[test]
fn ties_and_partial_purchases_preserve_seat_order_across_buyers() {
    let orders = [buyer(1, 4.), buyer(0, 4.)];
    let stock = [seller(2, 3.), seller(1, 2.), seller(0, 7.)];
    let q = Queue {
        frame: &frame(2, 3, 0),
        buyers: &orders,
        sellers: &stock,
        affinity: &[1.; 6],
        exceptions: &[],
    };
    let mut receipts = [Receipt::default(); 2];
    let mut sales = [Delivery::default(); 5];
    assert_eq!(q.clear(&mut receipts, &mut sales), Some(4));
    assert_eq!(receipts.map(|r| r.delivery_end), [2, 4]);
    assert_eq!(receipts.map(|r| r.grey), [-1., -1.]);
    assert_eq!(
        sales.map(|r| (r.seat, r.volume)),
        [(0, 3.), (1, 1.), (1, 1.), (2, 3.), (0, 0.)]
    );
    assert_eq!(stock[1].capacity, 2.);
}

#[test]
fn a_refused_price_still_counts_toward_available_capacity() {
    let mut f = frame(1, 3, 1);
    f.alert_factor = 0.8;
    f.ration = 0.5;
    let mut request = buyer(0, 12.);
    request.guaranteed = 2.;
    request.priority = 0.75;
    request.max_price = 1.5;
    request.has_settings = 1;
    request.exceptions = 1;
    let mut expensive = seller(1, 3.);
    expensive.price = 1.6;
    let q = Queue {
        frame: &f,
        buyers: &[request],
        sellers: &[seller(0, 3.), expensive, seller(2, 3.)],
        affinity: &[-1., 1., 1.],
        exceptions: &[Exception {
            flags: BLOCKED,
            blocked_reach: 1.,
            ..Default::default()
        }],
    };
    let mut receipts = [Receipt::default(); 1];
    let mut sales = [Delivery::default(); 4];
    assert_eq!(q.clear(&mut receipts, &mut sales), Some(1));
    let target: f32 = 10. * (1. - 0.35 * (3. / 9.)) * 0.8;
    let bought = target * 0.75 * 0.5;
    assert_eq!(sales[0].seat, 2);
    assert_eq!(sales[0].volume.to_bits(), bought.to_bits());
    assert_eq!(
        receipts[0].grey.to_bits(),
        ((target - bought) * 0.34).to_bits()
    );
}

#[test]
fn earlier_exhaustion_cannot_shift_a_later_partners_tariff() {
    let mut second = buyer(1, 2.);
    second.exceptions = 0b101;
    let q = Queue {
        frame: &frame(2, 3, 2),
        buyers: &[buyer(0, 1.), second],
        sellers: &[seller(0, 1.), seller(1, 3.), seller(2, 3.)],
        affinity: &[1.; 6],
        exceptions: &[
            Exception {
                flags: AGREEMENT,
                preference: 1.,
                cut: 0.1,
                ..Default::default()
            },
            Exception {
                flags: AGREEMENT,
                preference: 1.,
                cut: 0.7,
                ..Default::default()
            },
        ],
    };
    let mut receipts = [Receipt::default(); 2];
    let mut sales = [Delivery::default(); 5];
    assert_eq!(q.clear(&mut receipts, &mut sales), Some(2));
    assert_eq!((sales[1].seat, sales[1].cut), (2, 0.7));
}

#[test]
fn strongest_seller_first_and_no_trade_with_oneself() {
    let mut domestic = seller(0, 100.);
    domestic.nation = 501;
    let mut high_floor = seller(1, 100.);
    high_floor.has_settings = 1;
    high_floor.min_price = 2.;
    let q = Queue {
        frame: &frame(1, 4, 0),
        buyers: &[buyer(0, 4.)],
        sellers: &[domestic, high_floor, seller(2, 3.), seller(3, 3.)],
        affinity: &[8., 4., 1., 2.],
        exceptions: &[],
    };
    let mut receipts = [Receipt::default(); 1];
    let mut sales = [Delivery::default(); 5];
    assert_eq!(q.clear(&mut receipts, &mut sales), Some(2));
    assert_eq!((sales[0].seat, sales[0].volume), (3, 3.));
    assert_eq!((sales[1].seat, sales[1].volume), (2, 1.));
}

#[test]
fn ffi_rejects_malformed_ranges_missing_weights_and_aliased_scratch() {
    let mut f = frame(1, 1, 0);
    let mut order = buyer(0, 3.);
    let stock = seller(0, 4.);
    let mut receipt = Receipt::default();
    let mut entries = [Delivery::default(); 2];
    let call = |f: &Frame, b: &Buyer, affinity: f32, r: *mut Receipt, d: *mut Delivery| unsafe {
        dof_trade_settlement_v1(f, b, &stock, &affinity, std::ptr::null(), r, d)
    };
    assert_eq!(call(&f, &order, 1., &mut receipt, entries.as_mut_ptr()), 1);
    assert_eq!(
        call(&f, &order, -1., &mut receipt, entries.as_mut_ptr()),
        -1
    );
    assert_eq!(
        call(
            &f,
            &order,
            1.,
            entries.as_mut_ptr().cast(),
            entries.as_mut_ptr()
        ),
        -1
    );
    assert_eq!(
        call(&f, &order, 1., std::ptr::null_mut(), entries.as_mut_ptr()),
        -1
    );
    f.deliveries = 1;
    assert_eq!(call(&f, &order, 1., &mut receipt, entries.as_mut_ptr()), -1);
    f.deliveries = 2;
    order.row = 1;
    assert_eq!(call(&f, &order, 1., &mut receipt, entries.as_mut_ptr()), -1);
    order.row = 0;
    order.demand = f32::NAN;
    assert_eq!(call(&f, &order, 1., &mut receipt, entries.as_mut_ptr()), -1);
    order.demand = 1.;
    order.exceptions = 1;
    assert_eq!(call(&f, &order, 1., &mut receipt, entries.as_mut_ptr()), -1);
}
