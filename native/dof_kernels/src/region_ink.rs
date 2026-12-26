// SPDX-License-Identifier: GPL-3.0-only
//! Project rotated region names, reserve their ink in candidate order and
//! advance visibility. The caller still owns text shaping and the scene.
//! No Godot handles, pointers to asynchronous state or global scratch.

use std::{ptr, slice};

const MAX_LABELS: usize = 48;
const MAX_TAKEN: usize = 16384;
const INVALID: i32 = -1;
const NON_FINITE: i32 = -2;

type Point = [f32; 3];
type Rect = [f32; 4];

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Frame {
    eye: Point,
    right: Point,
    up: Point,
    back: Point,
    camera: Point,
    front: Point,
    row_x: [f32; 4],
    row_y: [f32; 4],
    row_w: [f32; 4],
    width: f32,
    height: f32,
    near: f32,
    step: f32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Candidate {
    corners: [Point; 4],
    previous: f32,
    target: f32,
}

#[repr(C)]
#[derive(Clone, Copy, Default, PartialEq, Debug)]
pub struct Placement {
    rect: Rect,
    opacity: f32,
    target: f32,
}

fn sub(v: Point, origin: Point) -> Point {
    [v[0] - origin[0], v[1] - origin[1], v[2] - origin[2]]
}

fn dot(a: Point, b: Point) -> f32 {
    a[0] * b[0] + a[1] * b[1] + a[2] * b[2]
}

fn project_row(row: [f32; 4], v: Point) -> f32 {
    row[0] * v[0] + row[1] * v[1] + row[2] * v[2] + row[3]
}

impl Frame {
    fn valid(&self) -> bool {
        self.width > 0.0
            && self.height > 0.0
            && self.near > 0.0
            && self.step >= 0.0
            && [self.width, self.height, self.near, self.step]
                .iter()
                .all(|n| n.is_finite())
            && [
                self.eye,
                self.right,
                self.up,
                self.back,
                self.camera,
                self.front,
            ]
            .iter()
            .flatten()
            .all(|n| n.is_finite())
            && [self.row_x, self.row_y, self.row_w]
                .iter()
                .flatten()
                .all(|n| n.is_finite())
    }

    fn bounds(&self, label: &Candidate) -> Result<Rect, i32> {
        let mut min = [f32::MAX; 2];
        let mut max = [f32::MIN; 2];
        for point in label.corners {
            if !point.iter().all(|n| n.is_finite()) {
                return Err(NON_FINITE);
            }
            if dot(self.front, sub(point, self.camera)) < self.near {
                // Preserve the existing near-plane sentinel for a clipped corner.
                return Ok([-10000.0, -10000.0, 1.0, 1.0]);
            }
            let delta = sub(point, self.eye);
            let local = [
                dot(self.right, delta),
                dot(self.up, delta),
                dot(self.back, delta),
            ];
            let w = project_row(self.row_w, local);
            if !w.is_finite() || w.abs() < 0.00001 {
                return Err(NON_FINITE);
            }
            let screen = [
                (project_row(self.row_x, local) / w * 0.5 + 0.5) * self.width,
                (-project_row(self.row_y, local) / w * 0.5 + 0.5) * self.height,
            ];
            for i in 0..2 {
                if !screen[i].is_finite() {
                    return Err(NON_FINITE);
                }
                min[i] = min[i].min(screen[i]);
                max[i] = max[i].max(screen[i]);
            }
        }
        let rect = [
            min[0] - 4.0,
            min[1] - 4.0,
            max[0] - min[0] + 8.0,
            max[1] - min[1] + 8.0,
        ];
        if rect.iter().all(|v| v.is_finite()) {
            Ok(rect)
        } else {
            Err(NON_FINITE)
        }
    }
}

fn overlaps(a: Rect, b: Rect) -> bool {
    a[0] < b[0] + b[2] && a[0] + a[2] > b[0] && a[1] < b[1] + b[3] && a[1] + a[3] > b[1]
}

fn opacity(previous: f32, target: f32, step: f32) -> f32 {
    if (previous - target).abs() <= step {
        target
    } else if previous < target {
        previous + step
    } else {
        previous - step
    }
}

fn place(
    frame: &Frame,
    labels: &[Candidate],
    obstacles: &[Rect],
    out: &mut [Placement],
) -> Result<(), i32> {
    if !frame.valid() || !obstacles.iter().flatten().all(|n| n.is_finite()) {
        return Err(NON_FINITE);
    }
    let mut placed = [[0.0; 4]; MAX_LABELS];
    let mut used = 0;
    for (label, result) in labels.iter().zip(out) {
        let mut target = label.target;
        let old = label.previous;
        if !(0.0..=1.0).contains(&old) || !(0.0..=1.0).contains(&target) {
            return Err(INVALID);
        }
        let mut rect = [0.0; 4];
        if target > 0.01 {
            rect = frame.bounds(label)?;
            if obstacles
                .iter()
                .chain(&placed[..used])
                .any(|&r| overlaps(rect, r))
            {
                target = 0.0;
            }
        }
        let opacity = opacity(old, target, frame.step);
        // Fading labels remain drawn without blocking a higher-priority neighbour.
        if opacity > 0.01 && target > 0.01 {
            placed[used] = rect;
            used += 1;
        }
        *result = Placement {
            rect,
            opacity,
            target,
        };
    }
    Ok(())
}

/// # Safety
/// Caller provides one readable camera, count candidates, taken readable
/// rectangles (nullable only when empty), and count writable disjoint rows.
/// All pointers are aligned and stay live for the duration of this call.
#[no_mangle]
pub unsafe extern "C" fn dof_region_ink_v1(
    camera: *const Frame,
    labels: *const Candidate,
    count: u32,
    obstacles: *const Rect,
    taken: u32,
    output: *mut Placement,
) -> i32 {
    if camera.is_null()
        || labels.is_null()
        || output.is_null()
        || count == 0
        || count as usize > MAX_LABELS
        || taken as usize > MAX_TAKEN
        || (taken != 0 && obstacles.is_null())
    {
        return INVALID;
    }
    let view = unsafe { &*camera };
    let input = unsafe { slice::from_raw_parts(labels, count as usize) };
    let blocked = if taken == 0 {
        &[][..]
    } else {
        unsafe { slice::from_raw_parts(obstacles, taken as usize) }
    };
    let mut staged = [Placement::default(); MAX_LABELS];
    if let Err(code) = place(view, input, blocked, &mut staged) {
        return code;
    }
    unsafe {
        ptr::copy_nonoverlapping(staged.as_ptr(), output, input.len());
    }
    count as i32
}

#[cfg(test)]
mod tests {
    use super::*;
    fn view() -> Frame {
        Frame {
            right: [1., 0., 0.],
            up: [0., 1., 0.],
            back: [0., 0., 1.],
            front: [0., 0., -1.],
            width: 800.,
            height: 600.,
            near: 0.1,
            step: 0.2,
            row_x: [1., 0., 0., 0.],
            row_y: [0., 1., 0., 0.],
            row_w: [0., 0., 0., 1.],
            ..Frame::default()
        }
    }
    fn word() -> Candidate {
        Candidate {
            corners: [
                [-0.25, -0.5, -1.],
                [0.25, -0.5, -1.],
                [-0.25, 0.5, -1.],
                [0.25, 0.5, -1.],
            ],
            previous: 0.,
            target: 0.6,
        }
    }
    #[test]
    fn layout_is_stable_and_edges_may_touch() {
        let mut output = [Placement::default(); 2];
        let mut latter = word();
        latter.previous = 0.5;
        place(
            &view(),
            &[word(), latter],
            &[[504., 0., 10., 600.]],
            &mut output,
        )
        .unwrap();
        assert_eq!(output[0].rect, [296., 146., 208., 308.]);
        assert_eq!(output[0].opacity, 0.2);
        assert_eq!(output[1].target, 0.);
        assert_eq!(output[1].opacity, 0.3);
        place(&view(), &[word()], &[[503.5, 0., 10., 600.]], &mut output).unwrap();
        assert_eq!(output[0].target, 0.);
        assert_eq!(output[0].opacity, 0.);
    }
    #[test]
    fn bad_last_candidate_cannot_publish_a_prefix() {
        let marker = Placement {
            target: 42.,
            ..Placement::default()
        };
        let mut output = [marker; 2];
        let mut input = [word(); 2];
        input[1].corners[3][0] = f32::NAN;
        let code = unsafe {
            dof_region_ink_v1(
                &view(),
                input.as_ptr(),
                2,
                ptr::null(),
                0,
                output.as_mut_ptr(),
            )
        };
        assert_eq!(code, NON_FINITE);
        assert_eq!(output, [marker; 2]);
        assert_eq!(std::mem::size_of::<Frame>(), 136);
        assert_eq!(std::mem::size_of::<Candidate>(), 56);
        assert_eq!(std::mem::size_of::<Placement>(), 24);
    }
    #[test]
    fn camera_offset_and_perspective_leave_screen_centre_at_focus() {
        let mut frame = view();
        frame.eye = [1., 0., 0.];
        frame.row_w = [0., 0., -1., 0.];
        let mut item = word();
        for p in &mut item.corners {
            p[0] += 1.;
            p[2] = -2.;
        }
        assert_eq!(frame.bounds(&item).unwrap(), [346., 221., 108., 158.]);
        item.corners[0][2] = -0.05;
        assert_eq!(frame.bounds(&item).unwrap(), [-10000., -10000., 1., 1.]);
    }
}
