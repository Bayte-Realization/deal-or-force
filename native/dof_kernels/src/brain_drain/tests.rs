use super::*;

fn region() -> Region {
    Region {
        living: 0.5,
        employment: 0.9,
        stability: 0.6,
        literacy: 1.0,
        active: 1,
        ..Region::default()
    }
}

fn here() -> Origin {
    Origin {
        country: 0,
        end: 1,
        living: 0.3,
        food: 1.0,
        faith: -1,
        primary: -1,
        ..Origin::default()
    }
}

fn host(country: i32) -> Host {
    Host {
        country,
        living: 0.65,
        faith: 8,
        family: 2,
        ..Host::default()
    }
}

fn thresholds() -> Rules {
    Rules {
        stability: 0.48,
        living: 0.52,
    }
}

#[test]
fn equality_is_not_a_border_crossing() {
    let source = here();
    let mut hosts = [host(0), host(4), host(1), host(3)];
    hosts[1].living = source.living + 0.05;
    let mut links = [Link::default(); 4];
    links[1] = Link(1 << 2);
    assert_eq!(choose(&source, &hosts, &links, &[], &[5.0]), Some(2));
    links[3].0 = FRIENDLY;
    assert_eq!(choose(&source, &hosts, &links, &[], &[5.0]), Some(3));
    links[3].0 |= BARRED;
    assert_eq!(choose(&source, &hosts, &links, &[], &[5.0]), Some(2));
    links[2].0 = BARRED;
    assert_eq!(choose(&source, &hosts, &links, &[], &[5.0]), Some(-1));
}

#[test]
fn every_trade_index_is_local_to_its_sender_and_preserves_flags() {
    let source = here();
    let hosts = [host(1), host(2), host(3)];
    let links = [Link(2 << 2), Link((1 << 2) | BARRED), Link(FRIENDLY)];
    assert_eq!(choose(&source, &hosts, &links, &[], &[10.0, 0.3]), Some(0));
    assert_eq!(choose(&source, &hosts, &links, &[], &[10.0, 0.01]), Some(2));
    assert_eq!(choose(&source, &hosts, &links, &[], &[10.0]), None);
    let mut full = vec![0.0; 8192];
    let last = Link((8192 << 2) | FRIENDLY);
    full[8191] = f32::from_bits(0x3eaa_aaab);
    assert_eq!(last.trade(&full).map(f32::to_bits), Some(0x3eaa_aaab));
}

#[test]
fn co_religionists_and_a_shared_people_are_one_bonus() {
    let mut source = here();
    let mut destination = host(8);
    destination.end = 3;
    let peoples = [21, 4, 36];
    assert_eq!(destination.affinity(&source, &peoples), 0.0);
    source.faith = 7;
    source.family = 2;
    assert_eq!(destination.affinity(&source, &peoples), 0.16);
    source.primary = 4;
    assert_eq!(destination.affinity(&source, &peoples), 0.16);
    source.faith = -1;
    assert_eq!(destination.affinity(&source, &peoples), 0.16);
    source.primary = -1;
    assert_eq!(destination.affinity(&source, &peoples), 0.0);
}

#[test]
fn war_moves_households_but_controls_and_campuses_retain_them() {
    let mut from = here();
    let mut state = region();
    let rules = thresholds();
    assert_eq!(Policy::of(&from).pressure(&state, rules), 0.0);
    from.policies = WAR;
    assert_eq!(Policy::of(&from).pressure(&state, rules), 0.18);
    from.policies = WAR | STRICT;
    assert_eq!(Policy::of(&from).pressure(&state, rules), 0.0);
    from.policies = WAR;
    state.universities = 10;
    assert_eq!(Policy::of(&from).pressure(&state, rules), 0.0);
    state.damage = 1.0;
    assert_eq!(Policy::of(&from).pressure(&state, rules), 1.0);
    state.active = 0;
    assert_eq!(Policy::of(&from).pressure(&state, rules), 0.0);
}

#[test]
fn each_eligible_origin_ranks_its_own_row() {
    let mut sources = [
        here(),
        Origin {
            country: 1,
            start: 1,
            end: 3,
            ..here()
        },
    ];
    let mut states = [region(); 3];
    states[2].stress = 1.0;
    let hosts = [host(2), host(3)];
    let mut links = [Link::default(); 4];
    links[2].0 = BARRED;
    assert!(forecast(
        &mut sources,
        &mut states,
        &hosts,
        &links,
        &[],
        &[],
        thresholds()
    ));
    assert_eq!(sources[0].destination, -1);
    assert_eq!(sources[1].destination, 1);
    assert_eq!(states[2].pressure, 0.30);
    sources[1].start = 0;
    assert!(!forecast(
        &mut sources,
        &mut states,
        &hosts,
        &links,
        &[],
        &[],
        thresholds()
    ));
}

#[test]
fn dimensions_and_untrusted_inputs_are_checked_before_publication() {
    assert_eq!(std::mem::size_of::<Origin>(), 52);
    assert_eq!(std::mem::size_of::<Host>(), 44);
    assert_eq!(std::mem::size_of::<Region>(), 56);
    assert_eq!(std::mem::size_of::<Link>(), 2);
    let mut country = here();
    let mut state = region();
    let mut destination = host(1);
    let link = Link::default();
    let mut frame = Frame {
        origins: &mut country,
        regions: &mut state,
        hosts: &destination,
        links: &link,
        peoples: std::ptr::null(),
        trades: std::ptr::null(),
        origin_count: 1,
        region_count: 1,
        host_count: 1,
        link_count: 1,
        people_count: 0,
        trade_count: 0,
        rules: thresholds(),
    };
    // SAFETY: all arrays are disjoint, aligned and in scope for the calls.
    assert_eq!(unsafe { dof_brain_drain_v1(&frame) }, 1);
    frame.trade_count = 1;
    assert_eq!(unsafe { dof_brain_drain_v1(&frame) }, -1);
    frame.trade_count = 0;
    frame.link_count = 0;
    assert_eq!(unsafe { dof_brain_drain_v1(&frame) }, -1);
    frame.link_count = 1;
    destination.end = 2;
    frame.hosts = &destination;
    assert_eq!(unsafe { dof_brain_drain_v1(&frame) }, -2);
    destination.end = 0;
    frame.hosts = &destination;
    state.damage = f32::NAN;
    frame.regions = &mut state;
    assert_eq!(unsafe { dof_brain_drain_v1(&frame) }, -2);
}
