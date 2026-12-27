// SPDX-License-Identifier: GPL-3.0-only
//! The two ordered partnership reviews use the same compact diplomatic graph.
//! Only the caller owns buffers. No campaign state survives an invocation.

use crate::buffers::{separate, valid_slice, Span};
use std::slice;

mod graph;
mod maintenance;
mod shifts;

use graph::{Edge, Graph, Member};

#[repr(C)]
pub struct Frame<R, D> {
    countries: i32,
    count: i32,
    wars: i32,
    members: i32,
    link_words: i32,
    map_words: i32,
    rows: *const R,
    decisions: *mut D,
    parties: *const Member,
    links: *mut u32,
    maps: *mut u64,
}

impl<R, D> Frame<R, D> {
    fn valid<P>(&self, policy: *const P) -> bool {
        (1..=65_536).contains(&self.countries)
            && (1..=524_288).contains(&self.count)
            && (0..=4_096).contains(&self.wars)
            && (0..=1_048_576).contains(&self.members)
            && (1..=2_097_152).contains(&self.link_words)
            && (1..=2_097_152).contains(&self.map_words)
            && self.separate_buffers(policy).unwrap_or(false)
    }

    fn separate_buffers<P>(&self, policy: *const P) -> Option<bool> {
        let writes = [
            Span::of(self.decisions, self.count)?,
            Span::of(self.links, self.link_words)?,
            Span::of(self.maps, self.map_words)?,
        ];
        let reads = [
            Span::of(self, 1)?,
            Span::of(policy, 1)?,
            Span::of(self.rows, self.count)?,
            Span::of(self.parties, self.members)?,
        ];
        Some(separate(&writes, &reads))
    }
}

/// # Safety
/// The caller pins a frame, its read-only inputs and distinct initialized
/// output and workspace arrays for the lengths in the frame. The arrays must
/// not alias each other. The caller ignores all output on a negative result.
unsafe fn run<P, R: Edge, D>(
    policy: *const P,
    frame: *const Frame<R, D>,
    plan: impl FnOnce(&P, &[R], &mut Graph<'_>, &mut [D]) -> Option<usize>,
) -> i32 {
    if !valid_slice(frame, 1) {
        return -1;
    }
    let frame = unsafe { &*frame };
    if !frame.valid(policy) {
        return -1;
    }
    let rows = unsafe { slice::from_raw_parts(frame.rows, frame.count as usize) };
    let parties = if frame.members == 0 {
        &[]
    } else {
        unsafe { slice::from_raw_parts(frame.parties, frame.members as usize) }
    };
    let links = unsafe { slice::from_raw_parts_mut(frame.links, frame.link_words as usize) };
    let maps = unsafe { slice::from_raw_parts_mut(frame.maps, frame.map_words as usize) };
    let Some(mut graph) = Graph::build(
        frame.countries as usize,
        frame.wars as usize,
        rows,
        parties,
        links,
        maps,
    ) else {
        return -1;
    };
    let output = unsafe { slice::from_raw_parts_mut(frame.decisions, frame.count as usize) };
    plan(unsafe { &*policy }, rows, &mut graph, output).map_or(-1, |count| count as i32)
}

#[cfg(test)]
mod tests;
