// SPDX-License-Identifier: GPL-3.0-only
//! Daily national modifiers. Keep source order: adding independently rounded
//! annual totals would change elections, drift and later campaign fingerprints.
//! The caller lends one worker's countries, learned IDs and result rows.
//! Recipe indices order articles inside each book, independently of study order.

mod programs;
use programs::{Government, Programs};

const MAX_SLOTS: usize = 64;
const FORMED: u32 = 1;
const BUDGET_CUT: u32 = 2;
const PEACE_MANDATE: u32 = 4;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Keys {
    count: u32,
    stability: u32,
    radicalism: u32,
    living: u32,
    support: u32,
    reinforcement: u32,
    recruitment: u32,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Term {
    slot: u32,
    value: f32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Country {
    course_end: u32,
    strategy_end: u32,
    cabinet_end: u32,
    terms_end: u32,
    shelves_end: u32,
    selected_end: u32,
    flags: u32,
    cohesion: f32,
    working_share: f32,
    old_excess: f32,
    young_share: f32,
    shelf_fraction: f32,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Shelf {
    left_end: u32,
    right_end: u32,
}

struct Recipes<'a> {
    offsets: &'a [u32],
    terms: &'a [Term],
}

impl Recipes<'_> {
    #[inline]
    fn get(&self, id: u32) -> &[Term] {
        let i = id as usize;
        &self.terms[self.offsets[i] as usize..self.offsets[i + 1] as usize]
    }
}

#[inline]
fn add(out: &mut [f32], terms: &[Term]) {
    for &Term { slot, value } in terms {
        out[slot as usize] += value;
    }
}

struct Book {
    values: [f32; MAX_SLOTS],
    present: u64,
}

impl Book {
    fn fold(&mut self, terms: &[Term]) {
        for &Term { slot, value } in terms {
            self.values[slot as usize] += value;
            self.present |= 1u64 << slot;
        }
    }

    fn read(articles: &mut [u32], recipes: &Recipes) -> Self {
        // An article contributes once if it was learned, even if an old save
        // lists it twice. Articles are folded in the branch's declared order.
        if !articles.is_sorted() {
            articles.sort_unstable();
        }
        let mut book = Self {
            values: [0.; MAX_SLOTS],
            present: 0,
        };
        let mut last = u32::MAX;
        for &id in articles.iter() {
            if id == last {
                continue;
            }
            last = id;
            book.fold(recipes.get(id));
        }
        book
    }

    fn merge(&self, companion: &Self, out: &mut [f32], fraction: f32) {
        let mut keys = self.present | companion.present;
        while keys != 0 {
            let slot = keys.trailing_zeros() as usize;
            let bit = 1u64 << slot;
            keys &= keys - 1;
            let left = self.values[slot];
            let right = companion.values[slot];
            let sum = &mut out[slot];
            // Zero is a possible article total, distinct from a missing key.
            if self.present & bit == 0 {
                *sum += right;
            } else if companion.present & bit == 0 {
                *sum += left;
            } else if fraction >= 1. {
                *sum += left;
                *sum += right;
            } else {
                *sum += left.max(right);
                if fraction > 0. {
                    *sum += fraction * left.min(right);
                }
            }
        }
    }
}

fn society(out: &mut [f32], n: &Country, keys: &Keys) {
    let stability = keys.stability as usize;
    let living = keys.living as usize;
    if n.flags & FORMED != 0 {
        if n.cohesion >= 0.6 {
            out[stability] += 0.0025;
            out[stability] += n.cohesion * 0.0025;
        } else {
            let trouble = 0.6 - n.cohesion;
            out[stability] -= trouble * 0.03;
            out[keys.radicalism as usize] += trouble * 0.035;
        }
    }
    if n.working_share <= 0. {
        return;
    }
    if n.old_excess > 0.005 {
        out[stability] -= n.old_excess * 0.05;
        out[living] -= n.old_excess * 0.04;
    } else if n.young_share > 0.34 {
        out[living] -= 0.004;
        out[stability] += 0.003;
    }
}

struct Sources<'a> {
    recipes: Recipes<'a>,
    programs: Option<Programs<'a>>,
    terms: &'a [Term],
    shelves: &'a [Shelf],
    selected: &'a mut [u32],
}

impl Sources<'_> {
    fn valid(&self, keys: &Keys, nations: &[Country]) -> bool {
        let offsets = self.recipes.offsets;
        if offsets.first() != Some(&0)
            || offsets.last().copied() != Some(self.recipes.terms.len() as u32)
            || !offsets.is_sorted()
            || self
                .programs
                .as_ref()
                .is_some_and(|p| !p.valid_defaults(offsets.len() - 1))
            || self
                .selected
                .iter()
                .any(|&v| v as usize >= offsets.len() - 1)
            || self
                .terms
                .iter()
                .chain(self.recipes.terms)
                .any(|t| t.slot >= keys.count)
        {
            return false;
        }
        let (mut terms, mut shelves, mut selected) = (0, 0, 0);
        for (index, n) in nations.iter().enumerate() {
            if !(terms <= n.course_end
                && n.course_end <= n.strategy_end
                && n.strategy_end <= n.cabinet_end
                && n.cabinet_end <= n.terms_end)
                || shelves > n.shelves_end
                || n.shelves_end as usize > self.shelves.len()
            {
                return false;
            }
            for shelf in &self.shelves[shelves as usize..n.shelves_end as usize] {
                if selected > shelf.left_end || shelf.left_end > shelf.right_end {
                    return false;
                }
                selected = shelf.right_end;
            }
            if selected > n.selected_end
                || self
                    .programs
                    .as_ref()
                    .is_some_and(|p| !p.valid_row(index, selected, n.selected_end))
            {
                return false;
            }
            (terms, shelves, selected) = (n.terms_end, n.shelves_end, n.selected_end);
        }
        terms as usize == self.terms.len()
            && shelves as usize == self.shelves.len()
            && selected as usize == self.selected.len()
    }

    fn evaluate(&mut self, keys: &Keys, nations: &[Country], result: &mut [f32]) {
        let (mut start, mut shelf_start, mut selected) = (0, 0, 0);
        for (index, (n, out)) in nations
            .iter()
            .zip(result.chunks_exact_mut(keys.count as usize))
            .enumerate()
        {
            out.fill(0.);
            add(out, &self.terms[start..n.course_end as usize]);
            society(out, n, keys);
            for &shelf in &self.shelves[shelf_start..n.shelves_end as usize] {
                let middle = shelf.left_end as usize;
                let end = shelf.right_end as usize;
                let left = Book::read(&mut self.selected[selected..middle], &self.recipes);
                let right = Book::read(&mut self.selected[middle..end], &self.recipes);
                left.merge(&right, out, n.shelf_fraction);
                selected = end;
            }
            // Strategic doctrine precedes parliament. Then laws and the agenda
            // precede the grouped cabinet/project effects.
            add(
                out,
                &self.terms[n.course_end as usize..n.strategy_end as usize],
            );
            if n.flags & BUDGET_CUT != 0 {
                out[keys.reinforcement as usize] -= 0.15;
                out[keys.recruitment as usize] -= 0.10;
            }
            if n.flags & PEACE_MANDATE != 0 {
                out[keys.support as usize] -= 0.0005;
            }
            if let Some(programs) = &self.programs {
                selected = programs.apply(index, self.selected, selected, &self.recipes, out);
            }
            add(
                out,
                &self.terms[n.strategy_end as usize..n.cabinet_end as usize],
            );
            // Technologies retain acquisition order, including repeated grants.
            for &id in &self.selected[selected..n.selected_end as usize] {
                add(out, self.recipes.get(id));
            }
            // Temporary spirits, government, ideology and cabinet focus.
            add(
                out,
                &self.terms[n.cabinet_end as usize..n.terms_end as usize],
            );
            (start, shelf_start, selected) = (
                n.terms_end as usize,
                n.shelves_end as usize,
                n.selected_end as usize,
            );
        }
    }
}

unsafe fn borrow<'a, T>(ptr: *const T, count: u32) -> Option<&'a [T]> {
    if count == 0 {
        Some(&[])
    } else if ptr.is_null() || count as usize > isize::MAX as usize / std::mem::size_of::<T>() {
        None
    } else {
        Some(std::slice::from_raw_parts(ptr, count as usize))
    }
}

/// # Safety
/// Each nonempty slice is aligned, initialized and contiguous in one allocation.
/// Keys identifies one initialized record. Selected and result are exclusively
/// writable and disjoint from each other and all read-only buffers. No pointers
/// are retained. The selected article runs may be reordered in place.
#[no_mangle]
#[allow(clippy::too_many_arguments)]
pub unsafe extern "C" fn dof_national_modifiers_v1(
    keys: *const Keys,
    countries: *const Country,
    count: u32,
    terms: *const Term,
    term_count: u32,
    shelves: *const Shelf,
    shelf_count: u32,
    selected: *mut u32,
    selected_count: u32,
    offsets: *const u32,
    offset_count: u32,
    recipes: *const Term,
    recipe_count: u32,
    result: *mut f32,
    result_count: u32,
) -> i32 {
    unsafe {
        dof_national_modifiers_v2(
            keys,
            countries,
            count,
            terms,
            term_count,
            shelves,
            shelf_count,
            selected,
            selected_count,
            offsets,
            offset_count,
            recipes,
            recipe_count,
            result,
            result_count,
            std::ptr::null(),
            std::ptr::null(),
            0,
        )
    }
}

/// # Safety
/// The v1 buffer contract also applies here. A non-null government column
/// contains one record per country. The caller lends both new columns
/// read-only. With both columns absent this evaluates the v1 term stream.
#[no_mangle]
#[allow(clippy::too_many_arguments)]
pub unsafe extern "C" fn dof_national_modifiers_v2(
    keys: *const Keys,
    countries: *const Country,
    count: u32,
    terms: *const Term,
    term_count: u32,
    shelves: *const Shelf,
    shelf_count: u32,
    selected: *mut u32,
    selected_count: u32,
    offsets: *const u32,
    offset_count: u32,
    recipes: *const Term,
    recipe_count: u32,
    result: *mut f32,
    result_count: u32,
    government: *const Government,
    defaults: *const u32,
    categories: u32,
) -> i32 {
    if count == 0 {
        return if result_count == 0 { 0 } else { -1 };
    }
    let Some(keys) = keys.as_ref() else { return -1 };
    if keys.count as usize > MAX_SLOTS
        || [
            keys.stability,
            keys.living,
            keys.radicalism,
            keys.support,
            keys.recruitment,
            keys.reinforcement,
        ]
        .iter()
        .any(|&slot| slot >= keys.count)
        || count.checked_mul(keys.count) != Some(result_count)
        || result.is_null()
        || result_count as usize > isize::MAX as usize / std::mem::size_of::<f32>()
        || (selected_count > 0 && selected.is_null())
        || selected_count as usize > isize::MAX as usize / std::mem::size_of::<u32>()
    {
        return -1;
    }
    let (Some(nations), Some(terms), Some(shelves), Some(offsets), Some(recipes)) = (
        borrow(countries, count),
        borrow(terms, term_count),
        borrow(shelves, shelf_count),
        borrow(offsets, offset_count),
        borrow(recipes, recipe_count),
    ) else {
        return -2;
    };
    let programs = if government.is_null() {
        if !defaults.is_null() || categories != 0 {
            return -2;
        }
        None
    } else {
        let Some(p) = (unsafe { Programs::read(government, count, defaults, categories) }) else {
            return -2;
        };
        Some(p)
    };
    let mut source = Sources {
        programs,
        recipes: Recipes {
            offsets,
            terms: recipes,
        },
        terms,
        shelves,
        selected: if selected_count == 0 {
            &mut []
        } else {
            std::slice::from_raw_parts_mut(selected, selected_count as usize)
        },
    };
    if !source.valid(keys, nations) {
        return -3;
    }
    source.evaluate(
        keys,
        nations,
        std::slice::from_raw_parts_mut(result, result_count as usize),
    );
    0
}

#[cfg(test)]
mod tests {
    use super::*;

    const KEYS: Keys = Keys {
        count: 6,
        stability: 0,
        radicalism: 1,
        living: 2,
        support: 3,
        reinforcement: 4,
        recruitment: 5,
    };
    fn term(slot: u32, value: f32) -> Term {
        Term { slot, value }
    }

    fn run(
        n: &[Country],
        terms: &[Term],
        offsets: &[u32],
        recipes: &[Term],
        shelves: &[Shelf],
        selected: &mut [u32],
        out: &mut [f32],
    ) -> i32 {
        unsafe {
            dof_national_modifiers_v1(
                &KEYS,
                n.as_ptr(),
                n.len() as u32,
                terms.as_ptr(),
                terms.len() as u32,
                shelves.as_ptr(),
                shelves.len() as u32,
                selected.as_mut_ptr(),
                selected.len() as u32,
                offsets.as_ptr(),
                offsets.len() as u32,
                recipes.as_ptr(),
                recipes.len() as u32,
                out.as_mut_ptr(),
                out.len() as u32,
            )
        }
    }

    #[test]
    fn doctrine_order_and_zero_are_distinct_from_tech_grants() {
        let entries = [
            term(0, 1e10),
            term(0, -1e10),
            term(0, 2.),
            term(1, 0.),
            term(0, 1.),
            term(1, -2.),
            term(2, 0.125),
        ];
        let offsets = [0, 1, 2, 4, 6, 7];
        let mut ids = [2, 0, 1, 2, 3, 4, 4];
        let shelves = [Shelf {
            left_end: 4,
            right_end: 5,
        }];
        let mut out = [99.; 6];
        for (f, stability, radicalism) in [(0., 2., 0.), (0.5, 2.5, -1.), (1., 3., -2.)] {
            let n = [Country {
                shelves_end: 1,
                selected_end: 7,
                shelf_fraction: f,
                ..Country::default()
            }];
            assert_eq!(
                run(&n, &[], &offsets, &entries, &shelves, &mut ids, &mut out),
                0
            );
            assert_eq!(out, [stability, radicalism, 0.25, 0., 0., 0.]);
        }
    }

    #[test]
    fn same_source_order_before_and_after_parliament() {
        let terms = [
            term(4, 1e10),
            term(4, -1e10),
            term(3, 0.125),
            term(3, -0.05),
        ];
        let n = [
            Country {
                flags: FORMED | BUDGET_CUT | PEACE_MANDATE,
                working_share: 0.1,
                young_share: 0.4,
                cohesion: 0.8,
                strategy_end: 1,
                cabinet_end: 3,
                terms_end: 4,
                ..Country::default()
            },
            Country {
                course_end: 4,
                strategy_end: 4,
                cabinet_end: 4,
                terms_end: 4,
                working_share: 1.,
                old_excess: 0.25,
                young_share: 0.4,
                ..Country::default()
            },
        ];
        let mut out = [11.; 12];
        assert_eq!(run(&n, &terms, &[0], &[], &[], &mut [], &mut out), 0);
        assert_eq!(
            &out[..6],
            &[
                0.0025 + 0.8 * 0.0025 + 0.003,
                0.,
                -0.004,
                -0.0005 + 0.125 - 0.05,
                0.,
                -0.10
            ]
        );
        assert_eq!(&out[6..], &[-0.25 * 0.05, 0., -0.25 * 0.04, 0., 0., 0.]);
    }

    #[test]
    fn malformed_runs_leave_rows_and_book_order_untouched() {
        let mut out = [23.; 12];
        let mut ids = [1, 0];
        let shelves = [Shelf {
            left_end: 2,
            right_end: 2,
        }];
        let n = [
            Country {
                shelves_end: 1,
                selected_end: 2,
                ..Country::default()
            },
            Country::default(),
        ];
        assert_eq!(
            run(&n, &[], &[0, 0, 0], &[], &shelves, &mut ids, &mut out),
            -3
        );
        assert_eq!(out, [23.; 12]);
        assert_eq!(ids, [1, 0]);
    }
}
