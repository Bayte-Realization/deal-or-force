// Stands in for libmonosgen-2.0.so inside a Godot Android build and starts CoreCLR instead of Mono.
//
// Godot asks libmonosgen-2.0.so for coreclr_initialize / coreclr_create_delegate plus five mono_* functions it needs to
// hand assemblies over from the APK. CoreCLR wants assemblies as files, so this library unpacks them once from
// assets/coreclr.pack inside the APK, and every mono_* entry point below is a stub Godot never reaches.
#include <android/log.h>
#include <dirent.h>
#include <dlfcn.h>
#include <errno.h>
#include <fcntl.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mman.h>
#include <sys/stat.h>
#include <time.h>
#include <unistd.h>
#include <zlib.h>

#define API __attribute__((visibility("default")))
#define LOG(...) __android_log_print(ANDROID_LOG_INFO, "dofclr", __VA_ARGS__)

typedef int (*initialize_t)(const char *, const char *, int, const char **, const char **, void **, unsigned int *);
typedef int (*delegate_t)(void *, unsigned int, const char *, const char *, const char *, void **);
typedef void (*writer_t)(void (*)(const char *));

static void *runtime;
static delegate_t real_create_delegate;

static double now_ms(void) {
    struct timespec t;
    clock_gettime(CLOCK_MONOTONIC, &t);
    return t.tv_sec * 1000.0 + t.tv_nsec / 1e6;
}

static void runtime_error(const char *text) { __android_log_print(ANDROID_LOG_ERROR, "dofclr", "%s", text); }

static void make_path(char *path) {
    for (char *p = path + 1; *p; p++)
        if (*p == '/') { *p = 0; mkdir(path, 0700); *p = '/'; }
    mkdir(path, 0700);
}

static void remove_tree(const char *path) {
    DIR *d = opendir(path);
    if (!d) { unlink(path); return; }
    struct dirent *e;
    char child[2048];
    while ((e = readdir(d))) {
        if (!strcmp(e->d_name, ".") || !strcmp(e->d_name, "..")) continue;
        snprintf(child, sizeof child, "%s/%s", path, e->d_name);
        if (e->d_type == DT_DIR) remove_tree(child); else unlink(child);
    }
    closedir(d);
    rmdir(path);
}

static uint32_t u32(const uint8_t *p) { uint32_t v; memcpy(&v, p, 4); return v; }
static uint16_t u16(const uint8_t *p) { uint16_t v; memcpy(&v, p, 2); return v; }

// Finds a STORED entry in the APK; returns its first byte.
static const uint8_t *find_stored(const uint8_t *z, size_t n, const char *name, size_t *size) {
    if (n < 22) return 0;
    size_t i = n - 22;
    while (u32(z + i) != 0x06054b50) { if (i == 0 || n - i > 66000) return 0; i--; }
    uint32_t count = u16(z + i + 10), at = u32(z + i + 16);
    size_t len = strlen(name);
    for (uint32_t k = 0; k < count && at + 46 <= n && u32(z + at) == 0x02014b50; k++) {
        uint16_t nl = u16(z + at + 28), xl = u16(z + at + 30), cl = u16(z + at + 32);
        if (nl == len && !memcmp(z + at + 46, name, len)) {
            if (u16(z + at + 10) != 0) return 0;
            uint32_t local = u32(z + at + 42);
            *size = u32(z + at + 24);
            return z + local + 30 + u16(z + local + 26) + u16(z + local + 28);
        }
        at += 46 + nl + xl + cl;
    }
    return 0;
}

// coreclr.pack: "DOFC", count, then per file: name length, name, size, packed size, zlib bytes (all little-endian uint32).
static int unpack(const char *apk, const char *dir) {
    int fd = open(apk, O_RDONLY);
    if (fd < 0) { LOG("open %s: %s", apk, strerror(errno)); return 0; }
    struct stat st;
    fstat(fd, &st);
    const uint8_t *z = mmap(0, st.st_size, PROT_READ, MAP_PRIVATE, fd, 0);
    close(fd);
    if (z == MAP_FAILED) { LOG("mmap: %s", strerror(errno)); return 0; }
    size_t size = 0;
    const uint8_t *p = find_stored(z, st.st_size, "assets/coreclr.pack", &size), *end = p + size;
    int ok = p && size > 8 && !memcmp(p, "DOFC", 4);
    if (!ok) LOG("no coreclr.pack in %s", apk);
    uint32_t count = ok ? u32(p + 4) : 0;
    if (ok) p += 8;
    char path[2048];
    for (uint32_t k = 0; ok && k < count; k++) {
        uint32_t nl = u32(p);
        if (nl > 200 || p + 12 + nl > end) { ok = 0; break; }
        snprintf(path, sizeof path, "%s/%.*s", dir, (int)nl, (const char *)p + 4);
        uint32_t bytes = u32(p + 4 + nl), packed = u32(p + 8 + nl);
        p += 12 + nl;
        if (packed > (size_t)(end - p)) { ok = 0; break; }
        // mmap a file of the right size and inflate straight into it.
        int out = open(path, O_RDWR | O_CREAT | O_TRUNC, 0600);
        uint8_t *to = out >= 0 && !ftruncate(out, bytes) ? mmap(0, bytes, PROT_READ | PROT_WRITE, MAP_SHARED, out, 0) : MAP_FAILED;
        uLongf got = bytes;
        if (to == MAP_FAILED || uncompress(to, &got, p, packed) != Z_OK || got != bytes) { LOG("unpack %s: %s", path, strerror(errno)); ok = 0; }
        if (to != MAP_FAILED) munmap(to, bytes);
        if (out >= 0) close(out);
        p += packed;
    }
    munmap((void *)z, st.st_size);
    return ok;
}

// A setting a file outside the app may change: how the runtime works, never what it loads.
static int harmless(const char *name) {
    static const char *const allowed[] = {"DOTNET_GC", "DOTNET_TC_", "DOTNET_Tiered", "DOTNET_ReadyToRun", "DOTNET_EnableWriteXorExecute", "DOF_", "BDOF_"};
    for (size_t k = 0; k < sizeof allowed / sizeof *allowed; k++)
        if (!strncmp(name, allowed[k], strlen(allowed[k])) && !strstr(name, "Path")) return 1;
    return 0;
}

// KEY=VALUE lines: runtime settings from the pack, then overrides adb may put next to the game's external files.
static void read_env(const char *path, int trusted) {
    FILE *f = fopen(path, "r");
    if (!f) return;
    char line[512];
    while (fgets(line, sizeof line, f)) {
        line[strcspn(line, "\r\n")] = 0;
        char *eq = strchr(line, '=');
        if (!eq || line[0] == '#') continue;
        *eq = 0;
        if (!trusted && !harmless(line)) { LOG("setting %s refused", line); continue; }
        if (eq[1]) setenv(line, eq + 1, 1); else unsetenv(line);
        LOG("setting %s=%s", line, eq + 1);
    }
    fclose(f);
}

API int coreclr_initialize(const char *exe, const char *name, int n, const char **k, const char **v, void **handle, unsigned int *domain) {
    (void)exe; (void)name; (void)n; (void)k; (void)v;
    double t0 = now_ms();
    static char lib[1024], apk[1100], package[256], root[560], dir[600], done[700], path[1300];
    Dl_info info;
    if (!dladdr((void *)coreclr_initialize, &info) || !info.dli_fname) return -1;
    snprintf(lib, sizeof lib, "%s", info.dli_fname);
    char *slash = strrchr(lib, '/');
    if (!slash) return -1;
    *slash = 0;
    // The libraries are files of their own (lib/arm64 beside base.apk) or stay inside an APK, the base or an ABI split
    // ("....apk!/lib/arm64-v8a"): the linker opens both, and base.apk with the pack is in the same folder either way.
    const char *inside = strstr(lib, "!/");
    if (inside) {
        int host = (int)(inside - lib);
        while (host > 0 && lib[host] != '/') host--;
        snprintf(apk, sizeof apk, "%.*s/base.apk", host, lib);
    } else snprintf(apk, sizeof apk, "%s/../../base.apk", lib);

    int fd = open("/proc/self/cmdline", O_RDONLY);
    if (fd >= 0) { ssize_t r = read(fd, package, sizeof package - 1); (void)r; close(fd); }
    package[strcspn(package, ":")] = 0;
    const char *forced = getenv("DOF_CLR_ROOT");
    if (forced) snprintf(root, sizeof root, "%s", forced);
    else if (getuid() / 100000) snprintf(root, sizeof root, "/data/user/%u/%s/files/coreclr", (unsigned)(getuid() / 100000), package);
    else snprintf(root, sizeof root, "/data/data/%s/files/coreclr", package);
    struct stat st;
    if (stat(apk, &st)) { LOG("stat %s: %s", apk, strerror(errno)); return -2; }
    snprintf(dir, sizeof dir, "%s/%lld_%lld", root, (long long)st.st_mtime, (long long)st.st_size);
    snprintf(done, sizeof done, "%s/.done", dir);
    if (access(done, F_OK)) {
        remove_tree(root);
        make_path(dir);
        if (!unpack(apk, dir)) return -3;
        fd = open(done, O_WRONLY | O_CREAT, 0600);
        if (fd >= 0) close(fd);
        LOG("unpacked in %.0f ms", now_ms() - t0);
    }

    snprintf(path, sizeof path, "%s/coreclr.env", dir);
    read_env(path, 1);
    snprintf(path, sizeof path, "/storage/emulated/0/Android/data/%s/files/coreclr.env", package);
    read_env(path, 0);

    size_t room = 1 << 16, used = 0;
    char *tpa = malloc(room);
    DIR *d = opendir(dir);
    struct dirent *e;
    while (d && (e = readdir(d))) {
        size_t l = strlen(e->d_name);
        if (l < 5 || strcmp(e->d_name + l - 4, ".dll")) continue;
        size_t need = strlen(dir) + l + 3;
        while (used + need > room) tpa = realloc(tpa, room *= 2);
        used += sprintf(tpa + used, "%s%s/%s", used ? ":" : "", dir, e->d_name);
    }
    if (d) closedir(d);

    snprintf(path, sizeof path, "%s/libcoreclr.so", lib);
    runtime = dlopen(path, RTLD_NOW | RTLD_GLOBAL);
    if (!runtime) { LOG("dlopen: %s", dlerror()); return -4; }
    initialize_t init = (initialize_t)dlsym(runtime, "coreclr_initialize");
    real_create_delegate = (delegate_t)dlsym(runtime, "coreclr_create_delegate");
    writer_t writer = (writer_t)dlsym(runtime, "coreclr_set_error_writer");
    if (!init || !real_create_delegate) { LOG("no hosting calls"); return -5; }
    if (writer) writer(runtime_error);

    char base[700], natives[1100];
    snprintf(base, sizeof base, "%s/", dir);
    snprintf(natives, sizeof natives, "%s/", lib);
    const char *keys[] = {"TRUSTED_PLATFORM_ASSEMBLIES", "APP_PATHS", "NATIVE_DLL_SEARCH_DIRECTORIES", "APP_CONTEXT_BASE_DIRECTORY",
        "RUNTIME_IDENTIFIER", "System.GC.Server", "System.GC.Concurrent", "System.GC.ConserveMemory",
        "System.Reflection.Metadata.MetadataUpdater.IsSupported"};
    const char *values[] = {tpa, base, natives, base, "android-arm64", "false", "true", "2", "false"};
    double t1 = now_ms();
    int r = init(apk, "godot", sizeof keys / sizeof *keys, keys, values, handle, domain);
    LOG("CoreCLR initialize 0x%x: prepared %.0f ms, started %.0f ms", r, t1 - t0, now_ms() - t1);
    if (writer) writer(0);
    free(tpa);
    return r;
}

API int coreclr_create_delegate(void *handle, unsigned int domain, const char *assembly, const char *type, const char *method, void **out) {
    double t = now_ms();
    int r = real_create_delegate ? real_create_delegate(handle, domain, assembly, type, method, out) : -1;
    LOG("delegate %s %s.%s 0x%x in %.0f ms", assembly, type, method, r, now_ms() - t);
    return r;
}

API void mono_install_assembly_preload_hook(void *hook, void *data) { (void)hook; (void)data; }
API const char *mono_assembly_name_get_name(void *name) { (void)name; return ""; }
API const char *mono_assembly_name_get_culture(void *name) { (void)name; return ""; }
API void *mono_image_open_from_data_with_name(char *data, uint32_t size, int copy, int *status, int ref, const char *name) {
    (void)data; (void)size; (void)copy; (void)ref; (void)name;
    if (status) *status = 1;
    return 0;
}
API void *mono_assembly_load_from_full(void *image, const char *name, int *status, int ref) {
    (void)image; (void)name; (void)ref;
    if (status) *status = 1;
    return 0;
}
