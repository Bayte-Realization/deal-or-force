# The same two kernels in Nim, on unchecked arrays: no seq, no exceptions, no memory manager.
type
  Entry {.bycopy.} = object
    d: cfloat
    p: int32
  Floats = ptr UncheckedArray[cfloat]
  Ints = ptr UncheckedArray[int32]
  Entries = ptr UncheckedArray[Entry]

proc before(a, b: Entry): bool {.inline.} =
  a.d < b.d or (a.d == b.d and a.p < b.p)

proc push(h: Entries, count: var int32, e: Entry) {.inline.} =
  var i = count
  inc count
  while i > 0:
    let up = (i - 1) shr 1
    if not before(e, h[up]): break
    h[i] = h[up]
    i = up
  h[i] = e

proc pop(h: Entries, count: var int32): Entry {.inline.} =
  result = h[0]
  dec count
  let n = count
  if n > 0:
    let e = h[n]
    var i = 0'i32
    while true:
      var c = i * 2 + 1
      if c >= n: break
      if c + 1 < n and before(h[c + 1], h[c]): inc c
      if not before(h[c], e): break
      h[i] = h[c]
      i = c
    h[i] = e

proc df_run(off, edges: Ints, km: Floats, src: Ints, ns: int32, bound: cfloat,
            dist: Floats, within: Ints, heap: Entries): int32 {.exportc, dynlib, cdecl.} =
  var count = 0'i32
  var reached = 0'i32
  for i in 0'i32 ..< ns:
    dist[src[i]] = 0'f32
    push(heap, count, Entry(d: 0'f32, p: src[i]))
  while count > 0:
    let top = pop(heap, count)
    if top.d > dist[top.p]: continue
    within[reached] = top.p
    inc reached
    for k in off[top.p] ..< off[top.p + 1]:
      let next = edges[k]
      let far = top.d + km[k]
      if far > bound or dist[next] <= far: continue
      dist[next] = far
      push(heap, count, Entry(d: far, p: next))
  reached

proc num_run(n: int32, a, b, c, outp: Floats, edge: cfloat) {.exportc, dynlib, cdecl.} =
  for i in 0'i32 ..< n:
    let m = a[i] * b[i]
    let x = m + c[i]
    outp[i] = if x > edge: x * 0.5'f32 else: x + 1.0'f32
