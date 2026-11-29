// The same two kernels in Odin, on multi-pointers: no bounds checks, no context, no allocator.
package kernel

Entry :: struct { d: f32, p: i32 }

@(private) before :: #force_inline proc "contextless" (a, b: Entry) -> bool {
	return a.d < b.d || (a.d == b.d && a.p < b.p)
}

@(private) push :: #force_inline proc "contextless" (h: [^]Entry, count: ^i32, e: Entry) {
	i := count^
	count^ += 1
	for i > 0 {
		up := (i - 1) >> 1
		if !before(e, h[up]) do break
		h[i] = h[up]
		i = up
	}
	h[i] = e
}

@(private) pop :: #force_inline proc "contextless" (h: [^]Entry, count: ^i32) -> Entry {
	top := h[0]
	count^ -= 1
	n := count^
	if n > 0 {
		e := h[n]
		i: i32 = 0
		for {
			c := i * 2 + 1
			if c >= n do break
			if c + 1 < n && before(h[c + 1], h[c]) do c += 1
			if !before(h[c], e) do break
			h[i] = h[c]
			i = c
		}
		h[i] = e
	}
	return top
}

@(export, link_name="df_run")
df_run :: proc "c" (off, edges: [^]i32, km: [^]f32, src: [^]i32, ns: i32, bound: f32, dist: [^]f32, within: [^]i32, heap: [^]Entry) -> i32 {
	count, reached: i32
	for i in 0 ..< ns {
		dist[src[i]] = 0
		push(heap, &count, Entry{0, src[i]})
	}
	for count > 0 {
		top := pop(heap, &count)
		if top.d > dist[top.p] do continue
		within[reached] = top.p
		reached += 1
		for k in off[top.p] ..< off[top.p + 1] {
			next := edges[k]
			far := top.d + km[k]
			if far > bound || dist[next] <= far do continue
			dist[next] = far
			push(heap, &count, Entry{far, next})
		}
	}
	return reached
}

@(export, link_name="num_run")
num_run :: proc "c" (n: i32, a, b, c, out: [^]f32, edge: f32) {
	for i in 0 ..< n {
		x := a[i] * b[i]
		x += c[i]
		out[i] = x * 0.5 if x > edge else x + 1
	}
}
