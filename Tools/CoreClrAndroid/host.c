// Does what Godot does with libmonosgen-2.0.so, from adb shell, so the shim can be checked without installing anything.
#include <dlfcn.h>
#include <stdio.h>

typedef int (*initialize_t)(const char *, const char *, int, const char **, const char **, void **, unsigned int *);
typedef int (*delegate_t)(void *, unsigned int, const char *, const char *, const char *, void **);

int main(int argc, char **argv) {
    if (argc < 3) return 2;
    void *lib = dlopen(argv[1], RTLD_NOW);
    if (!lib) { printf("dlopen: %s\n", dlerror()); return 3; }
    const char *names[] = {"coreclr_initialize", "coreclr_create_delegate", "mono_install_assembly_preload_hook", "mono_assembly_name_get_name",
        "mono_assembly_name_get_culture", "mono_image_open_from_data_with_name", "mono_assembly_load_from_full"};
    for (int i = 0; i < 7; i++) if (!dlsym(lib, names[i])) { printf("missing %s\n", names[i]); return 4; }
    void *handle = 0, *start = 0;
    unsigned int domain = 0;
    int r = ((initialize_t)dlsym(lib, "coreclr_initialize"))(0, 0, 0, 0, 0, &handle, &domain);
    printf("initialize 0x%x\n", r);
    if (r) return 5;
    r = ((delegate_t)dlsym(lib, "coreclr_create_delegate"))(handle, domain, argv[2], "GodotPlugins.Game.Main", "InitializeFromGameProject", &start);
    printf("delegate 0x%x %s\n", r, start ? "ready" : "null");
    return start ? 0 : 6;
}
