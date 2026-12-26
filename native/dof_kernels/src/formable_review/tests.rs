// SPDX-License-Identifier: GPL-3.0-only
use super::{bridge::dof_formable_review_v1, *};

#[test]
fn exact_cost_politics_succession_and_history_keep_catalogue_order() {
    let c = Cabinet {
        tag: 99,
        predecessor: 12,
        ideology: 14,
        government: 16,
        treasury: 1.0,
        discretionary: 1.0,
        stability: 0.6,
        gdp: 4.0,
        price_floor: 0.0005,
        ..Default::default()
    };
    let founder = Founder {
        cabinet: &c,
        history: &[42],
        identities: &[100, 101],
        holdings: &[],
    };
    let mut projects = [Project::default(); 12];
    let mut ids = Vec::new();
    for (i, p) in projects.iter_mut().enumerate() {
        p.id = 40 + i as i32;
        p.stability = 0.6;
        p.cost_share = 0.25;
        ids.push(12);
        p.supersedes_end = ids.len() as u32;
        ids.push(14);
        p.ideology_end = ids.len() as u32;
        ids.push(16);
        p.government_end = ids.len() as u32;
        ids.extend([102, 101]);
        p.identity_end = ids.len() as u32;
    }
    projects[0].id = 0;
    projects[3].stability = f32::from_bits(0.6f32.to_bits() + 1);
    projects[4].cost_share = f32::from_bits(0.25f32.to_bits() + 1);
    projects[5].restores = 99;
    ids[6 * 5] += 1;
    ids[7 * 5 + 1] += 1;
    ids[8 * 5 + 2] += 1;
    ids[9 * 5 + 4] += 1;
    projects[11].restores = 98;
    let catalogue = Catalogue {
        projects: &projects,
        selectors: &ids,
        regions: &[],
    };
    let mut selected = [-1; 12];
    assert_eq!(catalogue.review(founder, &mut selected), Some(3));
    assert_eq!(&selected[..4], &[1, 10, 11, -1]);
}

#[test]
fn restoration_uses_parent_and_residents_once_across_duplicate_regions() {
    let here = Holding {
        map: 42,
        parent: 7,
        population: 5_000_000_000,
    };
    let away = Holding {
        map: 9,
        parent: 8,
        population: 5_000_000_000,
    };
    let empty = Holding {
        map: 80_000,
        parent: -1,
        population: -1,
    };
    let held = [here, away, empty];
    assert!(ground_qualifies(&held, &[4, 7], 0.5));
    assert!(!ground_qualifies(&held, &[7, 42, 42], 0.51));
    assert!(!ground_qualifies(&held, &[65535, 80_000u32 as u16], 0.));
    assert!(!ground_qualifies(&[], &[7], 0.));
}

#[test]
fn invalid_offsets_overlapping_buffers_and_nonfinite_values_are_rejected() {
    let mut c = Cabinet {
        tag: 10,
        project_count: 1,
        fact_count: 1,
        selector_count: 1,
        stability: 1.,
        ..Default::default()
    };
    let mut p = Project {
        id: 1,
        identity_end: 1,
        ..Default::default()
    };
    let ids = [12i32];
    let run = |c: &Cabinet, p: &Project, result: *mut i32| unsafe {
        dof_formable_review_v1(
            c,
            p,
            ids.as_ptr(),
            std::ptr::null(),
            ids.as_ptr(),
            std::ptr::null(),
            result,
            1,
        )
    };
    let mut out = -1;
    assert_eq!(run(&c, &p, &mut out), 1);
    assert_eq!(out, 0);
    assert_eq!(run(&c, &p, ids.as_ptr().cast_mut()), -1);
    assert_eq!(run(&c, &p, std::ptr::null_mut()), -1);
    c.history_end = 2;
    assert_eq!(run(&c, &p, &mut out), -1);
    c.history_end = 0;
    p.identity_end = u32::MAX;
    assert_eq!(run(&c, &p, &mut out), -1);
    p.identity_end = 1;
    p.cost_share = f32::NAN;
    assert_eq!(run(&c, &p, &mut out), -1);
}
