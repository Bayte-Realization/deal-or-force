// The two kernels in C. Every other language here is written to do exactly this, step for step.
#include <stdint.h>
#if defined(_WIN32)
#define API __declspec(dllexport)
#else
#define API __attribute__((visibility("default")))
#endif

typedef struct { float d; int32_t p; } Entry;

static inline int before(Entry a, Entry b) { return a.d < b.d || (a.d == b.d && a.p < b.p); }

static inline void push(Entry *h, int32_t *count, Entry e) {
    int32_t i = (*count)++;
    while (i > 0) {
        int32_t up = (i - 1) >> 1;
        if (!before(e, h[up])) break;
        h[i] = h[up];
        i = up;
    }
    h[i] = e;
}

static inline Entry pop(Entry *h, int32_t *count) {
    Entry top = h[0];
    int32_t n = --(*count);
    if (n > 0) {
        Entry e = h[n];
        int32_t i = 0;
        for (;;) {
            int32_t c = i * 2 + 1;
            if (c >= n) break;
            if (c + 1 < n && before(h[c + 1], h[c])) c++;
            if (!before(h[c], e)) break;
            h[i] = h[c];
            i = c;
        }
        h[i] = e;
    }
    return top;
}

// dist arrives filled with infinity. Returns how many provinces were reached, in the order reached.
API int32_t df_run(const int32_t *off, const int32_t *edges, const float *km, const int32_t *src,
                   int32_t ns, float bound, float *dist, int32_t *within, Entry *heap) {
    int32_t count = 0, reached = 0;
    for (int32_t i = 0; i < ns; i++) {
        dist[src[i]] = 0.0f;
        Entry e = {0.0f, src[i]};
        push(heap, &count, e);
    }
    while (count > 0) {
        Entry top = pop(heap, &count);
        if (top.d > dist[top.p]) continue;
        within[reached++] = top.p;
        int32_t end = off[top.p + 1];
        for (int32_t k = off[top.p]; k < end; k++) {
            int32_t next = edges[k];
            float far = top.d + km[k];
            if (far > bound || dist[next] <= far) continue;
            dist[next] = far;
            Entry e = {far, next};
            push(heap, &count, e);
        }
    }
    return reached;
}

// A plain pass over arrays, the other shape of work a day of the world is made of.
API void num_run(int32_t n, const float *a, const float *b, const float *c, float *out, float edge) {
    for (int32_t i = 0; i < n; i++) {
        float x = a[i] * b[i];
        x = x + c[i];
        out[i] = x > edge ? x * 0.5f : x + 1.0f;
    }
}
