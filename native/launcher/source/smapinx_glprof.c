// SMAPI-NX GL profiler (enabled by the file /switch/smapi-nx/glprof): MonoGame gets its GL entry points through
// SDL_GL_GetProcAddress; hand it timing trampolines (smapinx_glprof_stubs.S) instead of the driver functions.
#include <switch.h>
#include <stdio.h>
#include <string.h>
#include <stdlib.h>
#include <mono/metadata/object.h>
#include <mono/metadata/appdomain.h>

#define GLPROF_MAX 256
void *g_glprof_real[GLPROF_MAX];
uint64_t g_glprof_stats[GLPROF_MAX][2];  // ticks, calls (written by the stubs)
uint64_t g_glprof_slot[2];
uint64_t g_glprof_main_tls;
extern void *g_glprof_stubs[GLPROF_MAX];
static char g_names[GLPROF_MAX][48];
static int g_count, g_enabled = -1;
static uint64_t g_last[GLPROF_MAX][2];

extern void *SDL_GL_GetProcAddress(const char *proc);

void *smapinx_gl_getprocaddress(const char *proc)
{
    void *real = SDL_GL_GetProcAddress(proc);
    if (g_enabled < 0)
    {
        FILE *f = fopen("/switch/smapi-nx/glprof", "r");
        g_enabled = f != NULL;
        if (f) fclose(f);
    }
    if (!g_enabled || !real || !proc)
        return real;
    for (int i = 0; i < g_count; i++)
        if (strcmp(g_names[i], proc) == 0)
            return g_glprof_stubs[i];
    if (g_count >= GLPROF_MAX)
        return real;
    if (!g_glprof_main_tls)
        __asm__ volatile("mrs %0, tpidrro_el0" : "=r"(g_glprof_main_tls));
    int i = g_count;
    strncpy(g_names[i], proc, sizeof(g_names[i]) - 1);
    g_glprof_real[i] = real;
    __asm__ volatile("dmb ish" ::: "memory");
    g_count++;
    return g_glprof_stubs[i];
}

// icall SmapiNx.Runtime.InterpDetour::GlStats() -> "total X ms (N calls): name ms/calls; ..." since the last call
MonoString *smapinx_gl_stats(void)
{
    char buf[1400]; size_t n = 0; buf[0] = 0;
    if (g_enabled != 1)
        return mono_string_new(mono_domain_get(), "");
    uint64_t freq = armGetSystemTickFreq(), total = 0, calls = 0;
    uint64_t d[GLPROF_MAX][2];
    for (int i = 0; i < g_count; i++)
    {
        d[i][0] = g_glprof_stats[i][0] - g_last[i][0];
        d[i][1] = g_glprof_stats[i][1] - g_last[i][1];
        g_last[i][0] = g_glprof_stats[i][0];
        g_last[i][1] = g_glprof_stats[i][1];
        total += d[i][0]; calls += d[i][1];
    }
    n += snprintf(buf + n, sizeof(buf) - n, "total %llu ms (%llu calls)", (unsigned long long)(total * 1000 / freq), (unsigned long long)calls);
    for (int k = 0; k < 14; k++)
    {
        int best = -1;
        for (int i = 0; i < g_count; i++)
            if (d[i][0] > 0 && (best < 0 || d[i][0] > d[best][0]))
                best = i;
        if (best < 0) break;
        n += snprintf(buf + n, sizeof(buf) - n, "; %s %llu ms/%llu", g_names[best], (unsigned long long)(d[best][0] * 1000 / freq), (unsigned long long)d[best][1]);
        d[best][0] = 0;
        if (n >= sizeof(buf) - 64) break;
    }
    return mono_string_new(mono_domain_get(), buf);
}
