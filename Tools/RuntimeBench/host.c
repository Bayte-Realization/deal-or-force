// Runs one managed program on Android under either runtime pack: host <dir> <runtime.so> <app.dll> [args]
// Both libmonosgen-2.0.so and libcoreclr.so export the same hosting calls.
#include <dirent.h>
#include <dlfcn.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

typedef int (*init_t)(const char *, const char *, int, const char **, const char **, void **, unsigned int *);
typedef int (*exec_t)(void *, unsigned int, int, const char **, const char *, unsigned int *);

int main(int argc, char **argv) {
    if (argc < 4) return 2;
    const char *dir = argv[1];
    void *lib = dlopen(argv[2], RTLD_NOW | RTLD_GLOBAL);
    if (!lib) { printf("dlopen: %s\n", dlerror()); return 3; }
    init_t init = (init_t)dlsym(lib, "coreclr_initialize");
    exec_t exec = (exec_t)dlsym(lib, "coreclr_execute_assembly");
    if (!init || !exec) { printf("no hosting calls\n"); return 4; }
    char *tpa = calloc(1, 1 << 20);
    DIR *d = opendir(dir);
    struct dirent *e;
    while ((e = readdir(d))) {
        size_t n = strlen(e->d_name);
        if (n < 4 || strcmp(e->d_name + n - 4, ".dll")) continue;
        strcat(tpa, dir); strcat(tpa, "/"); strcat(tpa, e->d_name); strcat(tpa, ":");
    }
    closedir(d);
    const char *keys[] = {"TRUSTED_PLATFORM_ASSEMBLIES", "APP_PATHS", "NATIVE_DLL_SEARCH_DIRECTORIES", "RUNTIME_IDENTIFIER",
        "System.Globalization.Invariant", "System.Runtime.TieredPGO"};
    const char *values[] = {tpa, dir, dir, "android-arm64", "true", "true"};
    void *handle = 0;
    unsigned int domain = 0, code = 0;
    int r = init(argv[0], "bench", 6, keys, values, &handle, &domain);
    if (r < 0) { printf("initialize 0x%x\n", r); return 5; }
    r = exec(handle, domain, argc - 4, (const char **)(argv + 4), argv[3], &code);
    printf("execute 0x%x exit %u\n", r, code);
    return 0;
}
