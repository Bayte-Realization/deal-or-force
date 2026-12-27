// SPDX-License-Identifier: GPL-3.0-only
use super::*;
use super::super::tests::project;

fn rules() -> Policy {
    Policy { day: 140, interval: 7, grace: 90, rupture: 56, response: 1.0, threshold: 0.4 }
}

fn ally(a: u32, b: u32) -> Relationship {
    Relationship {
        pair: Pair { a, b, flags: ALLIED },
        last: 133,
        cohesion: 0.5,
        ..Relationship::default()
    }
}

fn assess(policy: &Policy, rows: &[Relationship]) -> Vec<Decision> {
    project(6, 0, rows, &[], |frame| unsafe { dof_alliance_review_v1(policy, frame) })
}

#[test]
fn earlier_rupture_removes_the_conflict_for_the_next_pair() {
    let mut rows = [
        ally(2, 0),
        Relationship { opinion: -100.0, strained: 49, ..ally(1, 0) },
        Relationship { pair: Pair { a: 2, b: 1, flags: RIVAL }, ..Relationship::default() },
    ];
    let result = assess(&rules(), &rows);
    assert_eq!(result.len(), 2);
    assert_eq!((result[0].row, result[0].action), (1, RUPTURE));
    assert_eq!((result[1].row, result[1].action), (0, STEADY));
    assert_eq!(result[1].cohesion.to_bits(), 0.55_f32.to_bits());
    rows[1].pair.flags |= HUMAN_A | HUMAN_B;
    let protected = assess(&rules(), &rows);
    assert_eq!(protected[0].action, STRAINED);
    assert_eq!(protected[1].action, STRAINED);
    assert_eq!(protected[1].cohesion.to_bits(), (0.55_f32 - 0.25).to_bits());
}

#[test]
fn due_grace_and_strain_boundaries_use_the_same_day() {
    let rows = [
        Relationship { last: -1, ..ally(0, 1) },
        Relationship { last: 134, ..ally(0, 2) },
        Relationship { since: 51, strained: 49, opinion: -100.0, ..ally(0, 3) },
        Relationship { since: 50, strained: 49, opinion: -100.0, ..ally(0, 4) },
        Relationship { strained: 49, ..ally(0, 5) },
    ];
    let policy = Policy { threshold: 0.55, ..rules() };
    let result = assess(&policy, &rows);
    assert_eq!(result.len(), 4);
    assert_eq!(result[0].action, FIRST_REVIEW);
    assert_eq!((result[1].action, result[1].strained), (STRAINED, 56));
    assert_eq!(result[2].action, RUPTURE);
    assert_eq!((result[3].action, result[3].strained), (STEADY, 0));
}

#[test]
fn additive_order_and_response_are_bit_exact() {
    let mut pair = ally(3, 5);
    pair.pair.flags |= REFUSED_CALL | TRADE | PACT | EMBARGO;
    pair.opinion = 111.0;
    pair.trust = 0.137;
    pair.politics = 0.55;
    pair.overstretch = 0.27;
    pair.notoriety = 63.0;
    pair.cohesion = 0.658;
    let policy = Policy { response: 0.12, ..rules() };
    let mut target = 0.55_f32 + pair.trust;
    target += 100.0 * 0.004;
    target += -pair.politics * 0.26 - 0.12;
    target += -(pair.notoriety / 100.0) * 0.25;
    target += -pair.overstretch * 0.18;
    target -= 0.22;
    target += 0.08;
    target += 0.05;
    target -= 0.35;
    let expected = pair.cohesion + (target - pair.cohesion) * policy.response;
    let output = assess(&policy, &[pair]);
    assert_eq!(output[0].cohesion.to_bits(), expected.to_bits());
}

#[test]
fn rejected_input_is_never_an_empty_success() {
    let policy = rules();
    let rows = [Relationship { opinion: f32::NAN, ..ally(0, 1) }];
    project(2, 0, &rows, &[], |frame| unsafe {
        assert_eq!(dof_alliance_review_v1(&policy, frame), -1);
        assert_eq!(dof_alliance_review_v1(std::ptr::null(), frame), -1);
        assert_eq!(dof_alliance_review_v1(&policy, std::ptr::null()), -1);
        0
    });
}
