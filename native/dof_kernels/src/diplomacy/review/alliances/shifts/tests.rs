// SPDX-License-Identifier: GPL-3.0-only
use super::*;
use super::super::graph::{Member, HUMAN_A, HUMAN_B};
use super::super::tests::project;

fn rules() -> Policy {
    Policy { day: 730, cooldown: 180, observer: 0, threshold: -35.0, alliance_opinion: 34.0 }
}

fn ally(a: u32, b: u32) -> Relationship {
    Relationship {
        pair: Pair { a, b, flags: ALLIED | LIVING_A | LIVING_B },
        last: -1,
        broken_by: -1,
        opinion: 50.0,
        ..Relationship::default()
    }
}

fn review(policy: &Policy, rows: &[Relationship], members: &[Member]) -> Vec<Decision> {
    project(8, 2, rows, members, |frame| unsafe { dof_alliance_shifts_v1(policy, frame) })
}

#[test]
fn protecting_a_country_ends_at_commit_but_not_at_delivery() {
    let mut rows = [ally(0, 2), Relationship { broken_by: 1, ..ally(0, 1) }];
    let parties = [Member { country: 1, side: 0 }, Member { country: 2, side: 1 }];
    let result = review(&rules(), &rows, &parties);
    assert_eq!((result[0].row, result[0].cause, result[0].actor), (1, GUARANTEE, 0));
    assert_eq!((result[1].row, result[1].cause), (0, 0));
    rows[1].pair.flags |= HUMAN_B;
    let result = review(&rules(), &rows, &parties);
    assert_eq!((result[1].cause, result[1].actor), (FRIEND, 0));
    let observer = Policy { observer: 1, ..rules() };
    let result = review(&observer, &rows, &parties);
    assert_eq!(result[0].cause, 0);
    assert_eq!(result[1].cause, FRIEND);
}

#[test]
fn unilateral_guarantees_and_smallest_living_victim_decide_the_speaker() {
    let mut rows = [ally(1, 0), ally(2, 0), ally(1, 3)];
    rows[1].pair.flags = GUARANTEES_B | LIVING_A | LIVING_B | PENDING;
    rows[2].pair.flags = GUARANTEES_A | LIVING_A | LIVING_B | PENDING;
    let parties = [
        Member { country: 1, side: 0 }, Member { country: 2, side: 1 },
        Member { country: 0, side: 2 }, Member { country: 3, side: 3 },
    ];
    let result = review(&rules(), &rows, &parties);
    assert_eq!(result.len(), 1);
    assert_eq!((result[0].cause, result[0].actor), (FRIEND, 0));
    rows[1].pair.flags &= !LIVING_A;
    let result = review(&rules(), &rows, &parties);
    assert_eq!((result[0].cause, result[0].actor), (FRIEND, 1));
    rows[2].pair.flags = GUARANTEES_B | LIVING_A | LIVING_B | PENDING;
    assert_eq!(review(&rules(), &rows, &parties)[0].cause, 0);
}

#[test]
fn priorities_cooldowns_and_partner_order_are_strict() {
    let mut rows = [ally(6, 0), ally(2, 4), ally(3, 5), ally(1, 7), ally(0, 1)];
    rows[0].pair.flags |= LOST_B | WITHDRAWN;
    rows[1].pair.flags |= LOST_B;
    rows[1].opinion = -80.0;
    rows[2].last = 551; // One day before the cooldown ends.
    rows[3].last = 550;
    rows[3].opinion = -35.0;
    rows[4].pair.flags |= HUMAN_A | HUMAN_B;
    rows[4].opinion = -100.0;
    let result = review(&rules(), &rows, &[]);
    assert_eq!(result.len(), 4);
    assert_eq!((result[0].row, result[0].cause), (4, 0));
    assert_eq!((result[1].row, result[1].cause), (3, OPINION));
    assert_eq!((result[2].cause, result[2].actor), (LAND, 4));
    assert_eq!((result[3].row, result[3].cause, result[3].actor), (0, GUARANTEE, 6));
}

#[test]
fn opinion_is_measured_without_the_alliance_and_keeps_guarantee_protection() {
    let policy = rules();
    let mut row = ally(3, 0);
    row.pair.flags |= ALLIANCE_REASON | INWARD_A | OUTWARD_B;
    row.opinion = 34.0;
    assert!(row.estranged(&policy));
    row.pair.flags |= GUARANTEED;
    assert!(!row.estranged(&policy));
    row.pair.flags &= !(GUARANTEED | INWARD_A);
    row.politics = 0.45;
    assert!(row.estranged(&policy));
    row.opinion = 49.0;
    row.realignment = -0.40;
    assert!(!row.estranged(&policy));
    row.opinion = 48.99;
    assert!(row.estranged(&policy));
    assert!(!row.estranged(&Policy { day: 729, ..rules() }));
    row.opinion = -1.0;
    row.pair.flags |= GUARANTEED;
    assert!(row.estranged(&policy));
}
