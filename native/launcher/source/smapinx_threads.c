// SMAPI-NX: thread placement. libnx's pthread_create (newlib glue) creates every thread with
// threadCreate(..., prio 0x3B, cpuid -2), i.e. on the process' default core (core 0) at a LOWER priority than the main
// thread. Mono's helper threads, the OpenAL/SDL audio mixer, Mesa worker threads and SMAPI's background threads then
// all compete with the game's main thread for core 0 and only run when it yields, while cores 1 and 2 stay idle.
// Linked with -Wl,--wrap=threadCreate: such threads are spread over cores 1 and 2 instead; the main thread keeps
// core 0 for itself. Disable with the file /switch/smapi-nx/single-core.
#include <switch.h>
#include <stdio.h>
#include <unistd.h>
#include "core.h"

Result __real_threadCreate(Thread *t, ThreadFunc entry, void *arg, void *stack_mem, size_t stack_sz, int prio, int cpuid);

static int g_mode = -1;  // -1 unknown, 0 off, 1 spread
static int g_next;
static int g_spread_count, g_failed_count;
static u64 g_process_mask;  // cores this process may use (svcGetInfo CoreMask)
static int g_bg_cores = 2;  // background cores: 1-2, or 1-3 when the process may use core 3

// Core 3 is shared with the system (its threads preempt ours there), so it only gets helper threads, never the game
// thread. File /switch/smapi-nx/no-core3: stay on cores 1-2.
static void smapinx_threads_init(void)
{
    g_mode = access("/switch/smapi-nx/single-core", F_OK) == 0 ? 0 : 1;
    if (R_FAILED(svcGetInfo(&g_process_mask, InfoType_CoreMask, CUR_PROCESS_HANDLE, 0)))
        g_process_mask = 0x7;
    if ((g_process_mask & 0x8) && access("/switch/smapi-nx/no-core3", F_OK) != 0)
        g_bg_cores = 3;
}

/// <summary>Core 3 if this process may use it (else core 2): for background work such as the JIT warm-up.</summary>
int smapinx_spare_core(void)
{
    if (g_mode < 0) smapinx_threads_init();
    return g_bg_cores == 3 ? 3 : 2;
}

Result __wrap_threadCreate(Thread *t, ThreadFunc entry, void *arg, void *stack_mem, size_t stack_sz, int prio, int cpuid)
{
    if (g_mode < 0)
        smapinx_threads_init();

    if (cpuid == -2 && g_mode == 1)
    {
        int core = 1 + (int)(__atomic_fetch_add(&g_next, 1, __ATOMIC_RELAXED) % (unsigned)g_bg_cores);
        Result rc = __real_threadCreate(t, entry, arg, stack_mem, stack_sz, prio, core);
        if (R_SUCCEEDED(rc))
        {
            // allow the kernel to move it between the background cores (never onto the game's core 0)
            if (R_FAILED(svcSetThreadCoreMask(t->handle, core, g_bg_cores == 3 ? 0xE : 0x6)))
                g_failed_count++;
            g_spread_count++;
            return rc;
        }
        g_failed_count++;
    }
    return __real_threadCreate(t, entry, arg, stack_mem, stack_sz, prio, cpuid);
}

// Diagnostics (icall): number of threads moved to cores 1/2, and failures.
void smapinx_thread_stats(int *spread, int *failed)
{
    *spread = g_spread_count;
    *failed = g_failed_count;
}

// icall InterpDetour::CoreInfo() -> process core mask (low 8 bits) | background core count << 8
int smapinx_core_info(void)
{
    if (g_mode < 0) smapinx_threads_init();
    return (int)(g_process_mask & 0xFF) | (g_bg_cores << 8);
}

// icall: 1 = docked (TV), 0 = handheld.
int smapinx_operation_mode(void)
{
    return appletGetOperationMode() == AppletOperationMode_Console ? 1 : 0;
}
