// The same two kernels in Rust. Raw pointers at the border, unchecked inside: what C does.
#![crate_type = "cdylib"]

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Entry {
    d: f32,
    p: i32,
}

#[inline(always)]
fn before(a: Entry, b: Entry) -> bool {
    a.d < b.d || (a.d == b.d && a.p < b.p)
}

#[inline(always)]
unsafe fn push(h: *mut Entry, count: &mut i32, e: Entry) {
    let mut i = *count;
    *count += 1;
    while i > 0 {
        let up = (i - 1) >> 1;
        if !before(e, *h.add(up as usize)) {
            break;
        }
        *h.add(i as usize) = *h.add(up as usize);
        i = up;
    }
    *h.add(i as usize) = e;
}

#[inline(always)]
unsafe fn pop(h: *mut Entry, count: &mut i32) -> Entry {
    let top = *h;
    *count -= 1;
    let n = *count;
    if n > 0 {
        let e = *h.add(n as usize);
        let mut i = 0i32;
        loop {
            let mut c = i * 2 + 1;
            if c >= n {
                break;
            }
            if c + 1 < n && before(*h.add(c as usize + 1), *h.add(c as usize)) {
                c += 1;
            }
            if !before(*h.add(c as usize), e) {
                break;
            }
            *h.add(i as usize) = *h.add(c as usize);
            i = c;
        }
        *h.add(i as usize) = e;
    }
    top
}

#[no_mangle]
pub unsafe extern "C" fn df_run(
    off: *const i32, edges: *const i32, km: *const f32, src: *const i32, ns: i32, bound: f32,
    dist: *mut f32, within: *mut i32, heap: *mut Entry,
) -> i32 {
    let mut count = 0i32;
    let mut reached = 0i32;
    for i in 0..ns as usize {
        let s = *src.add(i);
        *dist.add(s as usize) = 0.0;
        push(heap, &mut count, Entry { d: 0.0, p: s });
    }
    while count > 0 {
        let top = pop(heap, &mut count);
        if top.d > *dist.add(top.p as usize) {
            continue;
        }
        *within.add(reached as usize) = top.p;
        reached += 1;
        let end = *off.add(top.p as usize + 1);
        let mut k = *off.add(top.p as usize);
        while k < end {
            let next = *edges.add(k as usize);
            let far = top.d + *km.add(k as usize);
            k += 1;
            if far > bound || *dist.add(next as usize) <= far {
                continue;
            }
            *dist.add(next as usize) = far;
            push(heap, &mut count, Entry { d: far, p: next });
        }
    }
    reached
}

#[no_mangle]
pub unsafe extern "C" fn num_run(n: i32, a: *const f32, b: *const f32, c: *const f32, out: *mut f32, edge: f32) {
    let n = n as usize;
    let a = std::slice::from_raw_parts(a, n);
    let b = std::slice::from_raw_parts(b, n);
    let c = std::slice::from_raw_parts(c, n);
    let out = std::slice::from_raw_parts_mut(out, n);
    for i in 0..n {
        let x = a[i] * b[i] + c[i];
        out[i] = if x > edge { x * 0.5 } else { x + 1.0 };
    }
}
