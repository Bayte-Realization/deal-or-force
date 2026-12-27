// SPDX-License-Identifier: GPL-3.0-only
use super::graph::{Edge, Graph, Member, Pair, ALLIED, LIVING_A, LIVING_B};
use super::Frame;

pub(super) fn project<R, D: Default + Clone>(
    countries: i32,
    wars: i32,
    rows: &[R],
    members: &[Member],
    call: impl FnOnce(&Frame<R, D>) -> i32,
) -> Vec<D> {
    let count = rows.len() as i32;
    let mut output = vec![D::default(); rows.len()];
    let mut links = vec![u32::MAX; (countries + 3 * count) as usize];
    let mut maps = vec![u64::MAX; (countries * 2 * ((wars + 63) / 64) + count) as usize];
    let frame = Frame {
        countries,
        count,
        wars,
        members: members.len() as i32,
        link_words: links.len() as i32,
        map_words: maps.len() as i32,
        rows: rows.as_ptr(),
        decisions: output.as_mut_ptr(),
        parties: members.as_ptr(),
        links: links.as_mut_ptr(),
        maps: maps.as_mut_ptr(),
    };
    let n = call(&frame);
    assert!((0..=count).contains(&n));
    output.truncate(n as usize);
    output
}

impl Edge for Pair {
    fn pair(&self) -> Pair {
        *self
    }
}

#[test]
fn aliased_buffers_are_rejected_before_borrowing() {
    let rows = [Pair {
        a: 0,
        b: 1,
        flags: ALLIED,
    }];
    let mut links = [0_u32; 5];
    let mut maps = [0_u64; 1];
    let mut decision = 0_u32;
    let policy = 1_u32;
    let mut frame = Frame {
        countries: 2,
        count: 1,
        wars: 0,
        members: 0,
        link_words: 5,
        map_words: 1,
        rows: rows.as_ptr(),
        decisions: &mut decision,
        parties: std::ptr::null(),
        links: links.as_mut_ptr(),
        maps: maps.as_mut_ptr(),
    };
    assert!(frame.valid(&policy));
    assert!(!frame.valid(frame.links));
    frame.decisions = frame.links.wrapping_add(2);
    assert!(!frame.valid(&policy));
    frame.decisions = rows.as_ptr().cast_mut().cast();
    assert!(!frame.valid(&policy));
    frame.decisions = &mut decision;
    frame.map_words = -1;
    assert!(!frame.valid(&policy));
}

#[test]
fn shared_service_and_hostility_span_multiple_war_words() {
    let rows = [Pair {
        a: 0,
        b: 1,
        flags: ALLIED | LIVING_A | LIVING_B,
    }];
    let mut links = [0; 5];
    let mut words = [0; 9];
    let members = [
        Member {
            country: 0,
            side: 128,
        },
        Member {
            country: 1,
            side: 128,
        },
        Member {
            country: 1,
            side: 129,
        },
        Member {
            country: 0,
            side: 1,
        },
        Member {
            country: 1,
            side: 1,
        },
    ];
    let graph = Graph::build(2, 65, &rows, &members[..3], &mut links, &mut words).unwrap();
    // Being listed on both sides of that same war is not joint service.
    assert!(!graph.fighting_together(rows[0]));
    let graph = Graph::build(2, 65, &rows, &members, &mut links, &mut words).unwrap();
    assert!(graph.fighting_together(rows[0]));
    let graph = Graph::build(2, 65, &rows, &[], &mut links, &mut words).unwrap();
    assert!(!graph.fighting_together(rows[0]));
}

#[test]
fn invalid_dimensions_and_people_cannot_address_the_ledger() {
    let pair = Pair {
        a: 0,
        b: 1,
        flags: ALLIED,
    };
    let mut links = [0; 5];
    let mut words = [0; 5];
    let absent = [Member {
        country: 2,
        side: 0,
    }];
    let bad_side = [Member {
        country: 1,
        side: 2,
    }];
    assert!(Graph::build(2, 1, &[pair], &[], &mut links[..4], &mut words).is_none());
    assert!(Graph::build(2, 1, &[pair], &[], &mut links, &mut words[..4]).is_none());
    assert!(Graph::build(2, 1, &[pair], &absent, &mut links, &mut words).is_none());
    assert!(Graph::build(2, 1, &[pair], &bad_side, &mut links, &mut words).is_none());
    let invalid = Pair {
        b: u32::MAX,
        ..pair
    };
    assert!(Graph::build(2, 1, &[invalid], &[], &mut links, &mut words).is_none());
    let duplicate = Pair { b: 0, ..pair };
    assert!(Graph::build(2, 1, &[duplicate], &[], &mut links, &mut words).is_none());
}
