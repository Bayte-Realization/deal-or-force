// One stopwatch for every native library: driver <library> <graph.bin> [core]
#include <math.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#ifdef _WIN32
#include <windows.h>
static double now_us(void) {
    LARGE_INTEGER f, t;
    QueryPerformanceFrequency(&f);
    QueryPerformanceCounter(&t);
    return (double)t.QuadPart * 1e6 / (double)f.QuadPart;
}
static void *lib_open(const char *p) { return (void *)LoadLibraryA(p); }
static void *lib_sym(void *l, const char *n) { return (void *)GetProcAddress((HMODULE)l, n); }
static void pin(int core) {
    SetThreadAffinityMask(GetCurrentThread(), (DWORD_PTR)1 << core);
    SetPriorityClass(GetCurrentProcess(), HIGH_PRIORITY_CLASS);
}
#else
#define _GNU_SOURCE
#include <dlfcn.h>
#include <sched.h>
#include <time.h>
#include <unistd.h>
static double now_us(void) {
    struct timespec t;
    clock_gettime(CLOCK_MONOTONIC, &t);
    return t.tv_sec * 1e6 + t.tv_nsec / 1e3;
}
static void *lib_open(const char *p) { return dlopen(p, RTLD_NOW); }
static void *lib_sym(void *l, const char *n) { return dlsym(l, n); }
static void pin(int core) {
    (void)core; // the caller uses taskset
}
#endif

typedef struct { float d; int32_t p; } Entry;
typedef int32_t (*df_t)(const int32_t *, const int32_t *, const float *, const int32_t *, int32_t, float, float *, int32_t *, Entry *);
typedef void (*num_t)(int32_t, const float *, const float *, const float *, float *, float);

static int cmp(const void *a, const void *b) {
    double x = *(const double *)a, y = *(const double *)b;
    return x < y ? -1 : x > y;
}
static uint64_t fnv(const void *data, size_t n, uint64_t h) {
    const uint8_t *p = (const uint8_t *)data;
    for (size_t i = 0; i < n; i++) { h ^= p[i]; h *= 1099511628211ULL; }
    return h;
}

int main(int argc, char **argv) {
    if (argc < 3) return 2;
    pin(argc > 3 ? atoi(argv[3]) : 4);
    // Let the governor bring the core up before anything is timed.
    volatile double spin = 0;
    for (double until = now_us() + 700000; now_us() < until;) for (int i = 0; i < 1000; i++) spin += i * 0.5;
    void *lib = lib_open(argv[1]);
    if (!lib) { printf("cannot open %s\n", argv[1]); return 3; }
    df_t df = (df_t)lib_sym(lib, "df_run");
    num_t num = (num_t)lib_sym(lib, "num_run");
    if (!df || !num) { printf("missing symbol in %s\n", argv[1]); return 4; }
    FILE *f = fopen(argv[2], "rb");
    int32_t head[3];
    fread(head, 4, 3, f);
    int32_t n = head[1], m = head[2];
    int32_t *off = malloc((n + 1) * 4), *edges = malloc(m * 4);
    float *km = malloc(m * 4);
    fread(off, 4, n + 1, f);
    fread(edges, 4, m, f);
    fread(km, 4, m, f);
    int32_t sets;
    fread(&sets, 4, 1, f);
    float *dist = malloc(n * 4);
    int32_t *within = malloc(n * 4);
    Entry *heap = malloc((m + 1024) * sizeof(Entry));
    enum { RUNS = 400 };
    static double t[RUNS];
    float bounds[3] = {1600.0f, 1600.0f, 600.0f};
    for (int s = 0; s < sets; s++) {
        int32_t ns;
        fread(&ns, 4, 1, f);
        int32_t *src = malloc(ns * 4);
        fread(src, 4, ns, f);
        int32_t reached = 0;
        for (int r = -100; r < RUNS; r++) {
            for (int32_t i = 0; i < n; i++) dist[i] = INFINITY;
            double a = now_us();
            reached = df(off, edges, km, src, ns, bounds[s], dist, within, heap);
            double b = now_us();
            if (r >= 0) t[r] = b - a;
        }
        uint64_t h = fnv(within, reached * 4, fnv(dist, n * 4, 14695981039346656037ULL));
        qsort(t, RUNS, sizeof(double), cmp);
        printf("df%d reached=%d min=%.1f med=%.1f p90=%.1f us hash=%016llx\n", s, reached, t[0], t[RUNS / 2], t[RUNS * 9 / 10], (unsigned long long)h);
    }
    fclose(f);
    int32_t q = 200000;
    float *a = malloc(q * 4), *b = malloc(q * 4), *c = malloc(q * 4), *out = malloc(q * 4);
    uint32_t x = 12345;
    for (int32_t i = 0; i < q; i++) {
        x = x * 1664525u + 1013904223u; a[i] = (float)(x >> 8) / 16777216.0f;
        x = x * 1664525u + 1013904223u; b[i] = (float)(x >> 8) / 16777216.0f * 3.0f;
        x = x * 1664525u + 1013904223u; c[i] = (float)(x >> 8) / 16777216.0f - 0.5f;
    }
    for (int r = -100; r < RUNS; r++) {
        double s0 = now_us();
        num(q, a, b, c, out, 0.75f);
        double s1 = now_us();
        if (r >= 0) t[r] = s1 - s0;
    }
    qsort(t, RUNS, sizeof(double), cmp);
    printf("num min=%.1f med=%.1f p90=%.1f us hash=%016llx\n", t[0], t[RUNS / 2], t[RUNS * 9 / 10], (unsigned long long)fnv(out, q * 4, 14695981039346656037ULL));
    return 0;
}
