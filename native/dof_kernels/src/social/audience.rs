// SPDX-License-Identifier: GPL-3.0-only
//! A narrative can be about a known country or movement without any
//! diplomatic tie. Settle the active stories of one audience in order.
//! The caller tests current awake and dormant ties before packing rows.

use super::{base, history::Belief, target, Country};
use std::slice::{from_raw_parts as read, from_raw_parts_mut as write};

#[repr(C)]
#[derive(Clone, Copy)]
struct Story {
    subject: Country,
    // Use the same recognition/designation bits as the relationship pass.
    flags: u32,
}

impl Story {
    fn score(&self, audience: &Country, weight: f32) -> Option<f32> {
        // No opinion reasons, alliance, war or trade terms are due on
        // this pair. Yesterday's reputation never feeds back into affinity.
        if self.flags & !(8 | 16) != 0 {
            return None;
        }
        let affinity = base(audience, &self.subject, weight, 0.0);
        Some(target(affinity, &self.subject, self.flags, 0))
    }
}

#[repr(C)]
pub struct Narratives {
    subjects: *const Story,
    beliefs: *mut Belief,
    audience: Country,
    count: i32,
    day: i32,
    minimum: i32,
    weight: f32,
}

fn respond(frame: &Narratives, subjects: &[Story], beliefs: &mut [Belief]) -> bool {
    let minimum = frame.minimum.max(1);
    for (story, image) in subjects.iter().zip(beliefs) {
        let Some(score) = story.score(&frame.audience, frame.weight) else {
            return false;
        };
        if !image.narrative(score, frame.day, minimum) {
            return false;
        }
    }
    true
}

/// Resolve affinity, recognition, notoriety, the incident response,
/// entrenchment and fading in one synchronous call. The host publishes
/// only a complete page. A negative result invalidates all scratch rows.
///
/// # Safety
/// The frame and both arrays must be aligned, live, and mutually disjoint.
/// Subjects and exclusive beliefs each have count initialized entries.
#[no_mangle]
pub unsafe extern "C" fn dof_social_narratives_v1(frame: *const Narratives) -> i32 {
    // SAFETY: the caller guarantees a readable frame or a null pointer.
    let Some(frame) = (unsafe { frame.as_ref() }) else {
        return -1;
    };
    if !(1..=65536).contains(&frame.count)
        || frame.day < 0
        || !frame.weight.is_finite()
        || frame.subjects.is_null()
        || frame.beliefs.is_null()
    {
        return -1;
    }
    // SAFETY: see the FFI contract and checked dimensions above.
    let ok = unsafe {
        respond(
            frame,
            read(frame.subjects, frame.count as usize),
            write(frame.beliefs, frame.count as usize),
        )
    };
    if ok {
        frame.count
    } else {
        -2
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn public_recognition_and_designation_follow_the_same_order_as_relations() {
        let here = Country {
            economy: -0.75,
            authority: 0.8,
            living: 0.5,
            notoriety: 0.0,
        };
        let other = Country {
            economy: 1.0,
            authority: -0.2,
            living: 0.75,
            notoriety: 500.0,
        };
        for flags in [0, 8, 16, 24] {
            let story = Story {
                subject: other,
                flags,
            };
            let mut expected = (other.living - 0.5) * 0.15 - 0.4;
            if flags & 8 != 0 {
                expected += 0.25;
            }
            if flags & 16 != 0 {
                expected -= 0.4;
            }
            assert_eq!(
                story.score(&here, 0.0).unwrap().to_bits(),
                expected.to_bits()
            );
            let expected = target(base(&here, &other, 23.75, 0.0), &other, flags, 0);
            assert_eq!(
                story.score(&here, 23.75).unwrap().to_bits(),
                expected.to_bits()
            );
        }
        assert_eq!(
            Story {
                subject: other,
                flags: 1
            }
            .score(&here, 20.0),
            None
        );
    }

    #[test]
    fn a_nonpositive_review_interval_invalidates_the_page() {
        let country = Country {
            economy: 0.0,
            authority: 0.0,
            living: 0.5,
            notoriety: 0.0,
        };
        let subjects = [Story {
            subject: country,
            flags: 0,
        }; 2];
        let mut beliefs = [Belief::default(); 2];
        let input = Narratives {
            subjects: subjects.as_ptr(),
            beliefs: beliefs.as_mut_ptr(),
            audience: country,
            count: 2,
            day: 1,
            minimum: 0,
            weight: 5.0,
        };
        // SAFETY: the two disjoint arrays live for the complete call.
        assert_eq!(unsafe { dof_social_narratives_v1(&input) }, -2);
    }
}
