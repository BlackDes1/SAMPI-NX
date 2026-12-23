// SMAPI-NX: performance helpers.
//  - Interpreter warm-up statistics: mono_interp_transform_method (IL -> interpreter code, once per method and again
//    when a hot method tiers up) is wrapped (-Wl,--wrap=mono_interp_transform_method) to count calls and time.
//  - Native PNG decoding for SMAPI/Content Patcher: stb_image instead of the managed StbImageSharp decoder, which runs
//    in the interpreter and is very slow for large mod images.
#include <switch.h>
#include <stdlib.h>
#include <string.h>
#include <mono/metadata/object.h>
#include <mono/utils/mono-error.h>
#include <mono/metadata/appdomain.h>

#define STBI_ONLY_PNG
#define STBI_NO_STDIO
#define STB_IMAGE_IMPLEMENTATION
#include "stb_image.h"

// ---- interpreter transform statistics
extern void __real_mono_interp_transform_method(void *imethod, void *context, MonoError *error);

static volatile s64 g_transforms, g_transform_ticks;

// per assembly (image): which code still runs in the interpreter, and what its first-call compile costs
#include <mono/metadata/class.h>
#include <mono/metadata/image.h>
#include <mono/metadata/debug-helpers.h>
#include <mono/metadata/assembly.h>
#include <stdio.h>
#define IMG_SLOTS 96
static struct { MonoImage *image; s64 count, ticks; } g_img[IMG_SLOTS];
static Mutex g_img_lock;

// ---- learned warm list: methods whose interpreter compile took >= 1 ms. SmapiNx.Runtime (InterpDetour.WarmSave)
// takes them, turns them into reflection descriptors and saves them; on the next start they're compiled at the title
// screen instead of on their first call during play.
#define WARM_MAX 8192
static MonoMethod *g_warm[WARM_MAX];
static int g_warm_count, g_warm_taken;
static Mutex g_warm_lock;

static void smapinx_warm_record(MonoMethod *m, MonoImage *img, u64 ticks)
{
    (void)img;
    if (!m || armTicksToNs(ticks) < 1000000ull)
        return;
    mutexLock(&g_warm_lock);
    int found = 0;
    for (int i = 0; i < g_warm_count && !found; i++)
        found = g_warm[i] == m;
    if (!found && g_warm_count < WARM_MAX)
        g_warm[g_warm_count++] = m;
    mutexUnlock(&g_warm_lock);
}

// icall InterpDetour::TakeSlowMethods() -> MonoMethod* of the methods recorded since the last call
MonoArray *smapinx_take_slow_methods(void)
{
    mutexLock(&g_warm_lock);
    int n = g_warm_count - g_warm_taken;
    MonoArray *arr = mono_array_new(mono_domain_get(), mono_get_int64_class(), n);
    for (int i = 0; i < n; i++)
        mono_array_set(arr, int64_t, i, (int64_t)(intptr_t)g_warm[g_warm_taken + i]);
    g_warm_taken = g_warm_count;
    mutexUnlock(&g_warm_lock);
    return arr;
}

// icall InterpDetour::MethodClassType(IntPtr method) -> MonoType* of the method's class (for RuntimeTypeHandle)
void *smapinx_method_class_type(MonoMethod *m)
{
    return m ? mono_class_get_type(mono_method_get_class(m)) : NULL;
}

void __wrap_mono_interp_transform_method(void *imethod, void *context, MonoError *error)
{
    u64 start = armGetSystemTick();
    __real_mono_interp_transform_method(imethod, context, error);
    u64 t = armGetSystemTick() - start;
    __atomic_add_fetch(&g_transform_ticks, (s64)t, __ATOMIC_RELAXED);
    __atomic_add_fetch(&g_transforms, 1, __ATOMIC_RELAXED);
    MonoMethod *m = imethod ? *(MonoMethod **)imethod : NULL;  // InterpMethod.method is the first field
    MonoImage *img = m ? mono_class_get_image(mono_method_get_class(m)) : NULL;
    // SMAPINX_INTERPTRACE=<assembly name>: log the first 400 methods of that assembly that the interpreter compiles
    static int trace_state; static const char *trace_name; static int traced;
    if (!trace_state) { trace_name = getenv("SMAPINX_INTERPTRACE"); trace_state = trace_name ? 1 : 2; }
    if (trace_state == 1 && img && traced < 400 && !strcmp(mono_image_get_name(img), trace_name))
    {
        extern void io_debugf(const char *fmt, ...);
        char *full = mono_method_full_name(m, 1);
        io_debugf("[interp] %s (%lld us)", full ? full : "?", (long long)(armTicksToNs(t) / 1000));
        traced++;
        free(full);  // eglib allocates with malloc
    }
    // SMAPINX_INTERPTRACE=slow:<ms>: log every compile (any assembly) that took at least <ms> milliseconds
    if (trace_state == 1 && !strncmp(trace_name, "slow:", 5) && traced < 3000 && armTicksToNs(t) >= (u64)atoi(trace_name + 5) * 1000000ull)
    {
        extern void io_debugf(const char *fmt, ...);
        char *full = mono_method_full_name(m, 1);
        io_debugf("[interp-slow] %s: %s (%lld us)", img ? mono_image_get_name(img) : "?", full ? full : "?", (long long)(armTicksToNs(t) / 1000));
        traced++;
        free(full);
    }
    mutexLock(&g_img_lock);
    for (int i = 0; i < IMG_SLOTS; i++)
        if (g_img[i].image == img || !g_img[i].image) { g_img[i].image = img; g_img[i].count++; g_img[i].ticks += (s64)t; break; }
    mutexUnlock(&g_img_lock);
    smapinx_warm_record(m, img, t);
}

// icall SmapiNx.Runtime.InterpDetour::InterpByAssembly() -> "name count ms; ..." (top 10 by time) since the last call
MonoString *smapinx_interp_by_assembly(void)
{
    char buf[1024]; size_t n = 0; buf[0] = 0;
    mutexLock(&g_img_lock);
    for (int k = 0; k < 10; k++)
    {
        int best = -1;
        for (int i = 0; i < IMG_SLOTS && g_img[i].image; i++)
            if (g_img[i].count && (best < 0 || g_img[i].ticks > g_img[best].ticks)) best = i;
        if (best < 0) break;
        const char *name = g_img[best].image ? mono_image_get_name(g_img[best].image) : "?";
        n += snprintf(buf + n, sizeof(buf) - n, "%s%s %lld (%lld ms)", n ? ", " : "", name ? name : "?",
                      (long long)g_img[best].count, (long long)(armTicksToNs((u64)g_img[best].ticks) / 1000000));
        g_img[best].count = 0; g_img[best].ticks = 0;
        if (n >= sizeof(buf) - 64) break;
    }
    for (int i = 0; i < IMG_SLOTS && g_img[i].image; i++) { g_img[i].count = 0; g_img[i].ticks = 0; }
    mutexUnlock(&g_img_lock);
    return mono_string_new(mono_domain_get(), buf);
}

// icall SmapiNx.Runtime.InterpDetour::InterpStats(out long count, out long microseconds)
void smapinx_interp_stats(s64 *count, s64 *micros)
{
    *count = g_transforms;
    *micros = (s64)armTicksToNs((u64)g_transform_ticks) / 1000;
}

// ---- native PNG decode
// icall StardewModdingAPI.Framework.ContentManagers.ManagedImageDecoder::NativeDecode(byte[] file, out int w, out int h)
// returns a malloc'd buffer of premultiplied RGBA8 pixels (IntPtr), or 0 on failure.
void *smapinx_png_decode(MonoArray *file, int *w, int *h)
{
    *w = *h = 0;
    if (!file) return NULL;
    uintptr_t len = mono_array_length(file);
    const stbi_uc *data = (const stbi_uc *)mono_array_addr_with_size(file, 1, 0);
    int ch;
    stbi_uc *px = stbi_load_from_memory(data, (int)len, w, h, &ch, 4);
    if (!px) return NULL;
    size_t n = (size_t)*w * (size_t)*h;
    for (size_t i = 0; i < n; i++)  // premultiply like SMAPI/XNA (fully transparent -> 0)
    {
        stbi_uc *p = px + i * 4;
        unsigned a = p[3];
        if (a == 0) { p[0] = p[1] = p[2] = 0; }
        else if (a != 255)
        {
            p[0] = (stbi_uc)((p[0] * a + 127) / 255);
            p[1] = (stbi_uc)((p[1] * a + 127) / 255);
            p[2] = (stbi_uc)((p[2] * a + 127) / 255);
        }
    }
    return px;
}

// icall ...ManagedImageDecoder::NativeCopy(IntPtr pixels, Color[] dest): copy (4 bytes per Color) and free.
void smapinx_png_copy(void *pixels, MonoArray *dest)
{
    if (!pixels) return;
    if (dest)
        memcpy(mono_array_addr_with_size(dest, 4, 0), pixels, mono_array_length(dest) * 4);
    stbi_image_free(pixels);
}

// ---- interpreter entry profiler (runtime patch 16; enabled by the file /switch/smapi-nx/interpprof)
static int g_iprof = -1;
#define IPROF_SLOTS 4096
static struct { void *imethod; u64 ticks; u32 calls; } g_iprof_tab[IPROF_SLOTS];
static Mutex g_iprof_lock;

u64 smapinx_interp_prof_begin(void)
{
    if (g_iprof < 0) {
        FILE *f = fopen("/switch/smapi-nx/interpprof", "r");
        g_iprof = f != NULL;
        if (f) fclose(f);
    }
    return g_iprof ? armGetSystemTick() : 0;
}

void smapinx_interp_prof_end(void *imethod, u64 t0)
{
    u64 t = armGetSystemTick() - t0;
    unsigned h = (unsigned)(((uintptr_t)imethod >> 4) * 2654435761u) % IPROF_SLOTS;
    mutexLock(&g_iprof_lock);
    for (int i = 0; i < 64; i++) {
        unsigned k = (h + i) % IPROF_SLOTS;
        if (g_iprof_tab[k].imethod == imethod || !g_iprof_tab[k].imethod) {
            g_iprof_tab[k].imethod = imethod; g_iprof_tab[k].ticks += t; g_iprof_tab[k].calls++;
            break;
        }
    }
    mutexUnlock(&g_iprof_lock);
}

// icall InterpDetour::InterpProf() -> top interpreted entry points since the last call: "Class.method ms/calls; ..."
MonoString *smapinx_interp_prof(void)
{
    char buf[1600]; size_t n = 0; buf[0] = 0;
    if (g_iprof != 1)
        return mono_string_new(mono_domain_get(), "");
    static struct { void *imethod; u64 ticks; u32 calls; } snap[IPROF_SLOTS];
    mutexLock(&g_iprof_lock);
    memcpy(snap, g_iprof_tab, sizeof(snap));
    memset(g_iprof_tab, 0, sizeof(g_iprof_tab));
    mutexUnlock(&g_iprof_lock);
    u64 freq = armGetSystemTickFreq();
    for (int k = 0; k < 16; k++) {
        int best = -1;
        for (int i = 0; i < IPROF_SLOTS; i++)
            if (snap[i].imethod && snap[i].ticks && (best < 0 || snap[i].ticks > snap[best].ticks)) best = i;
        if (best < 0) break;
        MonoMethod *m = *(MonoMethod **)snap[best].imethod;
        n += snprintf(buf + n, sizeof(buf) - n, "%s%s.%s %llu ms/%u", k ? "; " : "", m ? mono_class_get_name(mono_method_get_class(m)) : "?",
                      m ? mono_method_get_name(m) : "?", (unsigned long long)(snap[best].ticks * 1000 / freq), snap[best].calls);
        snap[best].ticks = 0;
        if (n >= sizeof(buf) - 120) break;
    }
    return mono_string_new(mono_domain_get(), buf);
}

// ---- JIT compile statistics (JIT mode): mono's profiler JIT events feed the same counters and warm list as the
// interpreter transform wrapper above, so the HITCH lines show "jit N methods X ms" and slow compiles (>= 1 ms) are
// learned for the background warm-up (SmapiNx.Runtime InterpDetour.WarmSave/WarmJit).
#include <mono/metadata/profiler.h>
struct _MonoProfiler { int unused; };
static struct _MonoProfiler g_jit_prof;
static __thread u64 t_jit_start[8];
static __thread int t_jit_depth;

static void smapinx_jit_begin(MonoProfiler *p, MonoMethod *m)
{
    (void)p; (void)m;
    int d = t_jit_depth++;
    if (d < 8) t_jit_start[d] = armGetSystemTick();
}

static void smapinx_jit_end(MonoMethod *m, int ok)
{
    int d = --t_jit_depth;
    if (d < 0) { t_jit_depth = 0; return; }
    if (d >= 8) return;
    u64 t = armGetSystemTick() - t_jit_start[d];
    // nested compiles (a cctor run while compiling) are inside the outer time: count the time once
    if (d == 0) __atomic_add_fetch(&g_transform_ticks, (s64)t, __ATOMIC_RELAXED);
    __atomic_add_fetch(&g_transforms, 1, __ATOMIC_RELAXED);
    if (!ok || !m) return;
    smapinx_warm_record(m, NULL, t);
    // SMAPINX_JITTRACE=slow:<ms> (mono-options.txt): log every JIT compile that took at least <ms> milliseconds
    static int trace_ms = -1;
    if (trace_ms < 0) { const char *e = getenv("SMAPINX_JITTRACE"); trace_ms = e && !strncmp(e, "slow:", 5) ? atoi(e + 5) : 0; }
    if (trace_ms > 0 && armTicksToNs(t) >= (u64)trace_ms * 1000000ull)
    {
        extern void io_debugf(const char *fmt, ...);
        char *full = mono_method_full_name(m, 1);
        MonoImage *img = mono_class_get_image(mono_method_get_class(m));
        io_debugf("[jit-slow] %s: %s (%lld us) %p", img ? mono_image_get_name(img) : "?", full ? full : "?", (long long)(armTicksToNs(t) / 1000), m);
        free(full);
    }
}

static void smapinx_jit_done(MonoProfiler *p, MonoMethod *m, MonoJitInfo *ji) { (void)p; (void)ji; smapinx_jit_end(m, 1); }
static void smapinx_jit_failed(MonoProfiler *p, MonoMethod *m) { (void)p; smapinx_jit_end(m, 0); }

void smapinx_jit_profiler_install(void)
{
    MonoProfilerHandle h = mono_profiler_create(&g_jit_prof);
    mono_profiler_set_jit_begin_callback(h, smapinx_jit_begin);
    mono_profiler_set_jit_done_callback(h, smapinx_jit_done);
    mono_profiler_set_jit_failed_callback(h, smapinx_jit_failed);
}

// icall InterpDetour::JitCompile(IntPtr method): JIT-compile a method now (RuntimeHelpers.PrepareMethod is not
// implemented by mono). Returns 1 when native code exists afterwards. Used by the background JIT warm-up.
extern void *mono_compile_method(MonoMethod *method);
int smapinx_jit_compile(MonoMethod *m)
{
    void *code = m ? mono_compile_method(m) : NULL;
    static int trace = -1;
    if (trace < 0) trace = getenv("SMAPINX_JITTRACE") != NULL;
    if (trace && m)
    {
        extern void io_debugf(const char *fmt, ...);
        char *full = mono_method_full_name(m, 1);
        io_debugf("[jit-warm] %s %p -> %p", full ? full : "?", m, code);
        free(full);
    }
    return code ? 1 : 0;
}
