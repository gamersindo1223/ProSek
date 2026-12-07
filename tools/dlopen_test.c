// Probe whether a shared library loads on the device and, if it does, whether
// the Cubism Core entry points resolve. Built for Android x86_64/arm64 with the
// NDK and run from /data/local/tmp, which is how the P/Invoke failure on the
// emulator was diagnosed without rebuilding the player each time.
#include <dlfcn.h>
#include <stdio.h>

int main(int argc, char **argv)
{
    if (argc < 2)
    {
        fprintf(stderr, "usage: dlopen_test <path-or-name> [symbol...]\n");
        return 2;
    }
    void *h = dlopen(argv[1], RTLD_NOW);
    if (h == NULL)
    {
        printf("dlopen(%s) FAILED: %s\n", argv[1], dlerror());
        return 1;
    }
    printf("dlopen(%s) ok\n", argv[1]);
    for (int i = 2; i < argc; i++)
    {
        void *s = dlsym(h, argv[i]);
        printf("  %-28s %s\n", argv[i], s ? "found" : dlerror());
    }
    return 0;
}
