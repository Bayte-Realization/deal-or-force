// SPDX-License-Identifier: GPL-3.0-only
//! Weekly regional secession decisions. Ordered inputs belong to one campaign
//! slice. State transfers and political consequences remain on the host.

mod pressure;

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Registration {
    tag: u32,
    iso: u32,
    map: i32,
}

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Proposal {
    first: u32,
    second: u32,
    avoid: u32,
    prefix: u32,
    first_map: i32,
}

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Identity {
    tag: u32,
    map: i32,
}

const NUMBERS: usize = 99;
const MIXED: usize = 26 * 10;
const MAP_LIMIT: usize = 65535;

fn reserve(bits: &mut [u64], index: usize) {
    bits[index / 64] |= 1 << (index % 64);
}

fn first_free(bits: &[u64], from: usize, end: usize) -> Option<usize> {
    let start_word = from / 64;
    for (index, &occupied) in bits.iter().enumerate().skip(start_word) {
        let mut free = !occupied;
        if index == start_word {
            free &= u64::MAX << (from % 64);
        }
        if free != 0 {
            let slot = 64 * index + free.trailing_zeros() as usize;
            return (slot < end).then_some(slot);
        }
    }
    None
}

fn code(a: u8, b: u8, c: u8) -> u32 {
    u32::from_be_bytes([0, a, b, c])
}

fn number(prefix: u8, index: usize) -> u32 {
    let suffix = (index + 1) as u8;
    code(prefix, b'0' + suffix / 10, b'0' + suffix % 10)
}

// Keep only the positions reachable by this request. A tag and an ISO alias
// have the same authority, including those of a retired or landless country.
struct Choices {
    first: u32,
    second: u32,
    prefix: u8,
    preferred: [u64; (NUMBERS + MIXED).div_ceil(64)],
    remaining: [u64; (26 * NUMBERS).div_ceil(64)],
}

impl Choices {
    fn occupy(&mut self, raw: u32) -> bool {
        if raw == 0 {
            return true;
        }
        if raw & !0x007f_7f7f != 0 {
            return false;
        }
        let [_, a, b, c] = raw.to_be_bytes().map(|x| x.to_ascii_uppercase());
        let key = code(a, b, c);
        if key == self.first {
            self.first = 0;
        }
        if key == self.second {
            self.second = 0;
        }
        if !c.is_ascii_digit() {
            return true;
        }
        let digit = (c - b'0') as usize;
        if b.is_ascii_digit() {
            let value = (b - b'0') as usize * 10 + digit;
            if value == 0 {
                return true;
            }
            if a == self.prefix {
                reserve(&mut self.preferred, value - 1);
            }
            if a.is_ascii_uppercase() {
                reserve(
                    &mut self.remaining,
                    (a - b'A') as usize * NUMBERS + value - 1,
                );
            }
        } else if a == self.prefix && b.is_ascii_uppercase() {
            reserve(
                &mut self.preferred,
                NUMBERS + (b - b'A') as usize * 10 + digit,
            );
        }
        true
    }

    fn choose(&self) -> u32 {
        if self.first != 0 {
            return self.first;
        }
        if self.second != 0 {
            return self.second;
        }
        if let Some(slot) = first_free(&self.preferred, 0, NUMBERS + MIXED) {
            if slot < NUMBERS {
                return number(self.prefix, slot);
            }
            let mixed = slot - NUMBERS;
            return code(
                self.prefix,
                b'A' + (mixed / 10) as u8,
                b'0' + (mixed % 10) as u8,
            );
        }
        match first_free(&self.remaining, 0, 26 * NUMBERS) {
            Some(slot) => number(b'A' + (slot / NUMBERS) as u8, slot % NUMBERS),
            None => 0,
        }
    }
}

fn allocate(proposal: Proposal, roster: &[Registration]) -> Option<Identity> {
    if !(1..MAP_LIMIT as i32).contains(&proposal.first_map)
        || !(1..=127).contains(&proposal.prefix)
        || (proposal.first | proposal.second) & !0x007f_7f7f != 0
    {
        return None;
    }
    let mut choices = Choices {
        first: proposal.first,
        second: proposal.second,
        prefix: proposal.prefix as u8,
        preferred: [0; (NUMBERS + MIXED).div_ceil(64)],
        remaining: [0; (26 * NUMBERS).div_ceil(64)],
    };
    if !choices.occupy(proposal.avoid) {
        return None;
    }
    let mut used = [0u64; MAP_LIMIT.div_ceil(64)];
    for n in roster {
        if !choices.occupy(n.tag) || !choices.occupy(n.iso) {
            return None;
        }
        if (proposal.first_map..MAP_LIMIT as i32).contains(&n.map) {
            reserve(&mut used, n.map as usize);
        }
    }
    Some(Identity {
        tag: choices.choose(),
        map: first_free(&used, proposal.first_map as usize, MAP_LIMIT).unwrap_or(0) as i32,
    })
}

/// One pass over the complete country registry, independent of how many
/// earlier candidate names collide. Zero in a field means that space is full.
///
/// # Safety
/// The caller lends one proposal, count registrations and one exclusive
/// identity output. All are aligned, disjoint and live through this call.
#[no_mangle]
pub unsafe extern "C" fn dof_secession_identity_v1(
    proposal: *const Proposal,
    roster: *const Registration,
    count: i32,
    result: *mut Identity,
) -> i32 {
    if proposal.is_null()
        || roster.is_null()
        || result.is_null()
        || !(1..=1_048_576).contains(&count)
    {
        return -1;
    }
    // SAFETY: See the caller contract. This size cap fits 32-bit isize.
    let (proposal, roster) = unsafe {
        (
            *proposal,
            std::slice::from_raw_parts(roster, count as usize),
        )
    };
    let Some(identity) = allocate(proposal, roster) else {
        return -2;
    };
    // SAFETY: The result is exclusively borrowed for the synchronous call.
    unsafe {
        result.write(identity);
    }
    1
}

#[cfg(test)]
mod tests {
    use super::*;

    fn proposal() -> Proposal {
        Proposal {
            first: code(b'A', b'R', b'A'),
            second: code(b'A', b'A', b'B'),
            avoid: 0,
            prefix: b'A' as u32,
            first_map: 1000,
        }
    }

    fn entry(tag: u32) -> Registration {
        Registration {
            tag,
            ..Registration::default()
        }
    }

    #[test]
    fn layout_and_validation() {
        assert_eq!(std::mem::size_of::<Registration>(), 12);
        assert_eq!(std::mem::size_of::<Proposal>(), 20);
        assert_eq!(std::mem::size_of::<Identity>(), 8);
        let mut result = Identity { tag: 7, map: 8 };
        let row = entry(0xffff_ffff);
        // SAFETY: disjoint live objects. Invalid sizes are rejected before use.
        unsafe {
            assert_eq!(
                dof_secession_identity_v1(&proposal(), &row, -1, &mut result),
                -1
            );
            assert_eq!(
                dof_secession_identity_v1(&proposal(), &row, 1, &mut result),
                -2
            );
        }
        assert_eq!((result.tag, result.map), (7, 8));
    }

    #[test]
    fn candidates_use_both_columns_and_the_reserved_name() {
        let mut p = proposal();
        let roster = [Registration {
            tag: code(b'a', b'r', b'a'),
            iso: code(b'a', b'0', b'1'),
            map: 1000,
        }];
        assert_eq!(allocate(p, &[]).unwrap().tag, p.first);
        assert_eq!(allocate(p, &roster).unwrap().tag, p.second);
        p.avoid = code(b'a', b'a', b'b');
        let id = allocate(p, &roster).unwrap();
        assert_eq!((id.tag, id.map), (number(b'A', 1), 1001));
    }

    #[test]
    fn every_numeric_and_mixed_slot_then_exhaustion() {
        let mut p = proposal();
        p.first = 0;
        p.second = 0;
        let mut roster = vec![];
        for suffix in 0..99 {
            let tag = number(b'A', suffix);
            assert_eq!(allocate(p, &roster).unwrap().tag, tag);
            roster.push(entry(tag));
        }
        for letter in b'A'..=b'Z' {
            for digit in b'0'..=b'9' {
                let tag = code(b'A', letter, digit);
                assert_eq!(allocate(p, &roster).unwrap().tag, tag);
                roster.push(entry(tag));
            }
        }
        assert_eq!(allocate(p, &roster).unwrap().tag, number(b'B', 0));
        for letter in b'B'..=b'Z' {
            for suffix in 0..99 {
                roster.push(entry(number(letter, suffix)));
            }
        }
        assert_eq!(allocate(p, &roster).unwrap().tag, 0);
        roster.swap_remove(1763);
        assert_eq!(allocate(p, &roster).unwrap().tag, number(b'P', 18));
    }

    #[test]
    fn map_space_can_exhaust_independently() {
        let mut roster: Vec<_> = (1000..65535)
            .map(|map| Registration {
                map,
                ..Registration::default()
            })
            .collect();
        let id = allocate(proposal(), &roster).unwrap();
        assert_eq!((id.tag, id.map), (proposal().first, 0));
        roster.pop();
        assert_eq!(allocate(proposal(), &roster).unwrap().map, 65534);
        roster[24].map = 65535;
        assert_eq!(allocate(proposal(), &roster).unwrap().map, 1024);
    }
}
