// SMAPI-NX: extra P/Invoke libraries for the PC game on libnx (second mono dl fallback,
// registered after mono-nx's dlshim).
//  - libdl.so.2 dlopen/dlsym/dlerror: MonoGame's FuncLoader loads SDL2/OpenAL itself; we map
//    those names onto mono-nx's static dlshim libraries.
//  - libc uname: MonoGame detects Linux from utsname.sysname.
//  - liblwjgl_lz4: the game's LWJGL-style LZ4 entry points (network compression), on liblz4.
#include <lz4.h>
#include <stdint.h>
#include <string.h>
#include "core.h"
#include "dl_shim.h"

#define H_LIBC ((void *)(intptr_t)0xABD00001)
#define H_LZ4  ((void *)(intptr_t)0xABD00002)

static const char *base_name(const char *path)
{
    const char *b = path;
    for (const char *p = path; *p; p++)
        if (*p == '/' || *p == '\\')
            b = p + 1;
    return b;
}

static int starts(const char *s, const char *prefix) { return strncmp(s, prefix, strlen(prefix)) == 0; }

static void *smapinx_load(const char *name, int flags, char **err, void *user_data)
{
    if (!name)
        return NULL;
    const char *b = base_name(name);
    if (starts(b, "libdl") || !strcmp(b, "libc") || starts(b, "libc.so"))
        return H_LIBC;
    if (starts(b, "liblwjgl_lz4"))
        return H_LZ4;
    if (starts(b, "libSDL2") || !strcmp(b, "SDL2.dll"))
        return dlshim_loadLibrary("SDL2", flags, err, user_data);
    if (starts(b, "libopenal") || starts(b, "soft_oal") || !strcmp(b, "openal"))
        return dlshim_loadLibrary("openal32.dll", flags, err, user_data);
    return NULL;
}

static const char *last_error = "";

static void *sym(void *handle, const char *name);

static void *my_dlopen(const char *name, int flags)
{
    char *err = NULL;
    void *h = smapinx_load(name, flags, &err, NULL);
    if (!h)
        h = dlshim_loadLibrary(name, flags, &err, NULL);
    last_error = h ? "" : "SMAPI-NX: library not available on Switch";
    io_debugf("[smapinx] dlopen(%s) -> %p", name ? name : "(null)", h);
    return h;
}

static void *my_dlsym(void *handle, const char *name)
{
    void *s = sym(handle, name);
    last_error = s ? "" : "SMAPI-NX: symbol not found";
    return s;
}

static const char *my_dlerror(void) { return last_error; }

static int my_uname(char *buf)
{
    // struct utsname (glibc): 6 fields of 65 bytes. MonoGame passes an 8 KB buffer.
    memset(buf, 0, 65 * 6);
    strcpy(buf, "Linux");
    strcpy(buf + 65, "switch");
    strcpy(buf + 65 * 4, "smapi-nx");
    strcpy(buf + 65 * 5, "aarch64");
    return 0;
}

static int lz4_bound(void *env, void *cls, int size) { return LZ4_compressBound(size); }
static int lz4_compress(void *env, void *cls, const char *src, char *dst, int src_size, int dst_cap)
{
    return LZ4_compress_default(src, dst, src_size, dst_cap);
}
static int lz4_decompress(void *env, void *cls, const char *src, char *dst, int src_size, int dst_cap)
{
    return LZ4_decompress_safe(src, dst, src_size, dst_cap);
}

static void *sym(void *handle, const char *name)
{
    if (!handle || !name)
        return NULL;
    if (handle == H_LIBC) {
        if (!strcmp(name, "dlopen")) return (void *)my_dlopen;
        if (!strcmp(name, "dlsym")) return (void *)my_dlsym;
        if (!strcmp(name, "dlerror")) return (void *)my_dlerror;
        if (!strcmp(name, "uname")) return (void *)my_uname;
        return NULL;
    }
    if (handle == H_LZ4) {
        if (!strcmp(name, "Java_org_lwjgl_util_lz4_LZ4_LZ4_1compressBound")) return (void *)lz4_bound;
        if (!strcmp(name, "Java_org_lwjgl_util_lz4_LZ4_nLZ4_1compress_1default")) return (void *)lz4_compress;
        if (!strcmp(name, "Java_org_lwjgl_util_lz4_LZ4_nLZ4_1decompress_1safe")) return (void *)lz4_decompress;
        return NULL;
    }
    return dlshim_getSymbol(handle, name, NULL, NULL);
}

static void *smapinx_sym(void *handle, const char *name, char **err, void *user_data) { return sym(handle, name); }

void smapinx_register_dl(void)
{
    mono_dl_fallback_register(smapinx_load, smapinx_sym, NULL, NULL);
}
