// Runs a .NET program on the Mono runtime inside ADOFAI, with the game's own class libraries and
// without starting the game. A standalone Mono cannot load them: each runtime needs its own mscorlib.
//
// usage: GameMonoHost <libmonobdwgc-2.0.dylib> <assembly folders, separated by ':'> <program.exe> [arguments]
#include <dlfcn.h>
#include <stdio.h>

int main(int argc, char **argv) {
  if (argc < 4) {
    fprintf(stderr, "usage: %s <mono library> <assembly folders> <program> [arguments]\n", argv[0]);
    return 2;
  }
  void *runtime = dlopen(argv[1], RTLD_NOW | RTLD_GLOBAL);
  if (!runtime) {
    fprintf(stderr, "%s\n", dlerror());
    return 2;
  }
  void (*set_assemblies_path)(const char *) = dlsym(runtime, "mono_set_assemblies_path");
  int (*run)(int, char **) = dlsym(runtime, "mono_main");
  if (!set_assemblies_path || !run) {
    fprintf(stderr, "This Mono library cannot run programs.\n");
    return 2;
  }
  set_assemblies_path(argv[2]);
  return run(argc - 2, argv + 2);
}
