// The same two kernels in Zig, strict float mode (the default): no contraction, no reordering.
const Entry = extern struct { d: f32, p: i32 };

inline fn before(a: Entry, b: Entry) bool {
    return a.d < b.d or (a.d == b.d and a.p < b.p);
}

inline fn ix(v: i32) usize {
    return @intCast(v);
}

inline fn push(h: [*]Entry, count: *i32, e: Entry) void {
    var i = count.*;
    count.* += 1;
    while (i > 0) {
        const up = (i - 1) >> 1;
        if (!before(e, h[ix(up)])) break;
        h[ix(i)] = h[ix(up)];
        i = up;
    }
    h[ix(i)] = e;
}

inline fn pop(h: [*]Entry, count: *i32) Entry {
    const top = h[0];
    count.* -= 1;
    const n = count.*;
    if (n > 0) {
        const e = h[ix(n)];
        var i: i32 = 0;
        while (true) {
            var c = i * 2 + 1;
            if (c >= n) break;
            if (c + 1 < n and before(h[ix(c + 1)], h[ix(c)])) c += 1;
            if (!before(h[ix(c)], e)) break;
            h[ix(i)] = h[ix(c)];
            i = c;
        }
        h[ix(i)] = e;
    }
    return top;
}

export fn df_run(off: [*]const i32, edges: [*]const i32, km: [*]const f32, src: [*]const i32, ns: i32, bound: f32, dist: [*]f32, within: [*]i32, heap: [*]Entry) i32 {
    var count: i32 = 0;
    var reached: i32 = 0;
    var i: i32 = 0;
    while (i < ns) : (i += 1) {
        const s = src[ix(i)];
        dist[ix(s)] = 0;
        push(heap, &count, .{ .d = 0, .p = s });
    }
    while (count > 0) {
        const top = pop(heap, &count);
        if (top.d > dist[ix(top.p)]) continue;
        within[ix(reached)] = top.p;
        reached += 1;
        const end = off[ix(top.p + 1)];
        var k = off[ix(top.p)];
        while (k < end) : (k += 1) {
            const next = edges[ix(k)];
            const far = top.d + km[ix(k)];
            if (far > bound or dist[ix(next)] <= far) continue;
            dist[ix(next)] = far;
            push(heap, &count, .{ .d = far, .p = next });
        }
    }
    return reached;
}

export fn num_run(n: i32, a: [*]const f32, b: [*]const f32, c: [*]const f32, out: [*]f32, edge: f32) void {
    var i: usize = 0;
    const m = ix(n);
    while (i < m) : (i += 1) {
        const x = a[i] * b[i] + c[i];
        out[i] = if (x > edge) x * 0.5 else x + 1.0;
    }
}
