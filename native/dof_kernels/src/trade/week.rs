// SPDX-License-Identifier: GPL-3.0-only
//! A commodity's ordinary order book and the transport/diplomacy scores for
//! sellers that a buyer can actually meet. All storage belongs to this call.
//! The campaign processes supply guarantees and materializes routes itself.

mod affinity;
mod offers;
mod settlement;

const MIN_ORDER: f32 = 0.0001;

use crate::buffers::{overlaps, valid_slice};
