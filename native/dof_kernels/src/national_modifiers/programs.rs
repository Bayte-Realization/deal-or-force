// SPDX-License-Identifier: GPL-3.0-only
//! Policy defaults are common to all countries. A row changes individual
//! categories, may add one agenda, then lists its ruler and cabinet in order.

use super::{add, borrow, Book, Recipes, MAX_SLOTS};

const LAWS: u32 = 1;
const AGENDA: u32 = 2;

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Government {
    changed: u64,
    flags: u32,
    end: u32,
}

const _: () = assert!(size_of::<Government>() == 16);

pub(super) struct Programs<'a> {
    rows: &'a [Government],
    defaults: &'a [u32],
}

impl<'a> Programs<'a> {
    /// # Safety
    /// Pointers refer to properly aligned, initialized slices for this call.
    pub(super) unsafe fn read(
        rows: *const Government,
        count: u32,
        defaults: *const u32,
        categories: u32,
    ) -> Option<Self> {
        if categories > 64 || !rows.is_aligned() || (categories > 0 && !defaults.is_aligned()) {
            return None;
        }
        Some(Self {
            rows: unsafe { borrow(rows, count)? },
            defaults: unsafe { borrow(defaults, categories)? },
        })
    }

    pub(super) fn valid_defaults(&self, recipe_count: usize) -> bool {
        self.defaults.iter().all(|&id| (id as usize) < recipe_count)
    }

    pub(super) fn valid_row(&self, index: usize, first: u32, end: u32) -> bool {
        let row = self.rows[index];
        let choices = row.changed.count_ones() + u32::from(row.flags & AGENDA != 0);
        first <= row.end
            && row.end <= end
            && choices <= row.end - first
            && row.flags & !(LAWS | AGENDA) == 0
            && (row.changed == 0 || row.flags & LAWS != 0)
            && (64 - row.changed.leading_zeros()) as usize <= self.defaults.len()
    }

    /// The caller validates every boundary and recipe before writing a total.
    pub(super) fn apply(
        &self,
        index: usize,
        selected: &[u32],
        start: usize,
        recipes: &Recipes,
        out: &mut [f32],
    ) -> usize {
        let row = self.rows[index];
        let end = row.end as usize;
        let mut next = start;
        if row.flags & LAWS != 0 {
            for (category, &default) in self.defaults.iter().enumerate() {
                let id = if row.changed & (1u64 << category) == 0 {
                    default
                } else {
                    next += 1;
                    selected[next - 1]
                };
                add(out, recipes.get(id));
            }
        }
        if row.flags & AGENDA != 0 {
            add(out, recipes.get(selected[next]));
            next += 1;
        }
        if next < end {
            cabinet(&selected[next..end], recipes, out);
        }
        end
    }
}

// Ministers are one contribution per key, rounded first against each other.
// Appending ungrouped terms would lose small values after a large law.
fn cabinet(selected: &[u32], recipes: &Recipes, out: &mut [f32]) {
    let mut group = Book {
        values: [0.; MAX_SLOTS],
        present: 0,
    };
    for &recipe in selected {
        group.fold(recipes.get(recipe));
    }
    let mut keys = group.present;
    while keys != 0 {
        let slot = keys.trailing_zeros() as usize;
        keys &= keys - 1;
        out[slot] += group.values[slot];
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::national_modifiers::Term;

    #[test]
    fn overwritten_defaults_agenda_and_ministers_have_distinct_rounding() {
        let terms = [1e10, 5., -1e10, 1., 0.125].map(|value| Term { slot: 0, value });
        let recipes = Recipes {
            offsets: &[0, 1, 2, 3, 4, 5],
            terms: &terms,
        };
        let programs = Programs {
            rows: &[
                Government {
                    changed: 2,
                    flags: LAWS | AGENDA,
                    end: 4,
                },
                Government {
                    changed: 0,
                    flags: AGENDA,
                    end: 6,
                },
                Government {
                    changed: 0,
                    flags: 0,
                    end: 8,
                },
            ],
            defaults: &[0, 1, 3],
        };
        let mut out = [0.];
        // Replace +5 with -1e10, then the third default adds 1 and
        // the agenda adds 0.125. The two ministers cancel before publishing.
        let selected = [2, 4, 0, 2, 1, 4, 0, 2];
        assert_eq!(programs.apply(0, &selected, 0, &recipes, &mut out), 4);
        assert_eq!(out, [1.125]);
        assert_eq!(programs.apply(1, &selected, 4, &recipes, &mut out), 6);
        assert_eq!(out, [6.25]);
        assert_eq!(programs.apply(2, &selected, 6, &recipes, &mut out), 8);
        assert_eq!(out, [6.25]);
    }

    #[test]
    fn invalid_or_truncated_override_lists_fail_before_folding() {
        let mut rows = [Government {
            changed: 1u64 << 63,
            flags: LAWS | AGENDA,
            end: 3,
        }];
        let defaults = [0u32; 64];
        let valid = |row: &[_], d: &[u32]| {
            Programs {
                rows: row,
                defaults: d,
            }
            .valid_row(0, 1, 4)
        };
        assert!(valid(&rows, &defaults));
        assert!(!valid(&rows, &defaults[..63]));
        rows[0].end = 2;
        assert!(!valid(&rows, &defaults));
        rows[0].end = 3;
        rows[0].flags = 0;
        assert!(!valid(&rows, &defaults));
        let p = Programs {
            rows: &rows,
            defaults: &[1],
        };
        assert!(!p.valid_defaults(1));
    }
}
