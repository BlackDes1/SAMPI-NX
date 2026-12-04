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

Result __wrap_threadCreate(Thread *t, ThreadFunc entry, void *arg, void *stack_mem, size_t stack_sz, int prio, int cpuid)
{
    if (g_mode < 0)
        g_mode = access("/switch/smapi-nx/single-core", F_OK) == 0 ? 0 : 1;

    if (cpuid == -2 && g_mode == 1)
    {
        int core = 1 + (__atomic_fetch_add(&g_next, 1, __ATOMIC_RELAXED) & 1);
        Result rc = __real_threadCreate(t, entry, arg, stack_mem, stack_sz, prio, core);
        if (R_SUCCEEDED(rc))
        {
            // allow the kernel to move it between cores 1 and 2 (never onto the game's core 0)
            if (R_FAILED(svcSetThreadCoreMask(t->handle, core, 0x6)))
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

// icall: 1 = docked (TV), 0 = handheld.
int smapinx_operation_mode(void)
{
    return appletGetOperationMode() == AppletOperationMode_Console ? 1 : 0;
}
