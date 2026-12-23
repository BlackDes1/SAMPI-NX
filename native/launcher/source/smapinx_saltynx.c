// SMAPI-NX: SaltyNX compatibility (FPSLocker, Status Monitor Overlay).
// SaltyNX does not inject its Core into homebrew started by title takeover (process "hbloader"), so the overlays see
// no game. This module does the Core's NX-FPS part itself: it reserves a block in SaltyNX's shared memory (same IPC as
// the Core, named port "SaltySD"), writes the frame statistics there on every SDL_GL_SwapWindow and applies the FPS
// target set in FPSLocker (swap interval for 1/2, 1/3 of the refresh rate, otherwise a wait before the swap).
// Only the data layout and the IPC protocol of SaltyNX are reproduced, no code. Without SaltyNX nothing happens.
// File /switch/smapi-nx/no-saltynx: off.
#include <switch.h>
#include <string.h>
#include <unistd.h>
#include <stdbool.h>
#include "io_util.h"

// NxFpsSharedBlock of SaltyNX (saltysd_core/source/NX-FPS-Common.hpp), 310 bytes, packed
typedef struct __attribute__((packed))
{
    u32 MAGIC;  // 0x465053
    u8 FPS;
    float FPSavg;
    bool pluginActive;
    u8 FPSlocked;
    u8 FPSmode;  // swap interval
    u8 ZeroSync;
    u8 patchApplied;
    u8 API;  // 2 = EGL
    u32 FPSticks[10];
    u8 Buffers, SetBuffers, ActiveBuffers, SetActiveBuffers;
    u8 displaySync;
    u16 renderCalls[8][3];
    u16 viewportCalls[8][3];
    bool forceOriginalRefreshRate, dontForce60InDocked, forceSuspend;
    u8 currentRefreshRate;
    float readSpeedPerSecond;
    u8 FPSlockedDocked;
    u64 frameNumber;
    s8 expectedSetBuffers;
    u8 perfCounters[136];
} NxFpsBlock;
_Static_assert(sizeof(NxFpsBlock) == 310, "SaltyNX NxFpsSharedBlock layout");

#define SHMEM_SIZE 0x1000
enum { CMD_END_SESSION = 0, CMD_CHECK_SHMEM = 6, CMD_GET_SHMEM_HANDLE = 7 };

static volatile NxFpsBlock *g_block;
static SharedMemory g_shm;
static int g_state;  // 0 not started, 1 starting, 2 active, 3 off

static Result saltysd_cmd(Service *s, u32 cmd, const void *in, u32 in_size, void *out, u32 out_size, Handle *out_handle)
{
    return serviceDispatchImpl(s, cmd, in, in_size, out, out_size,
        (SfDispatchParams){ .in_send_pid = true, .out_handle_attrs = { out_handle ? SfOutHandleAttr_HipcCopy : SfOutHandleAttr_None },
                            .out_handles = out_handle });
}

static void saltynx_connect(void *arg)
{
    (void)arg;
    Handle port = 0;
    Result rc = 0;
    // the port takes one session at a time (overlays such as Status Monitor connect too): retry for up to a minute
    for (int i = 0; i < 600; i++)
    {
        rc = svcConnectToNamedPort(&port, "SaltySD");
        if (R_SUCCEEDED(rc)) break;
        if (rc == KERNELRESULT(NotFound)) break;  // SaltyNX not installed
        if (rc == 0x10801) break;  // LimitReached: this process may not open more sessions (title takeover), won't change
        svcSleepThread(100000000ull);
    }
    if (R_FAILED(rc))
    {
        g_state = 3;
        // LimitReached (0x10801) comes from this process' session limit, not from the port
        Handle limit = 0; s64 cur = -1, max = -1;
        if (envIsSyscallHinted(0x30) && envIsSyscallHinted(0x31) &&
            R_SUCCEEDED(svcGetInfo((u64 *)&limit, InfoType_ResourceLimit, INVALID_HANDLE, 0)) && limit)
        {
            svcGetResourceLimitCurrentValue(&cur, limit, LimitableResource_Sessions);
            svcGetResourceLimitLimitValue(&max, limit, LimitableResource_Sessions);
            svcCloseHandle(limit);
        }
        io_debugf("SaltyNX: not running (0x%x), sessions %lld/%lld", rc, (long long)cur, (long long)max);
        return;
    }

    Service s;
    serviceCreate(&s, port);
    u64 size = sizeof(NxFpsBlock), offset = (u64)-1;
    Handle shm = 0;
    rc = saltysd_cmd(&s, CMD_CHECK_SHMEM, &size, sizeof(size), &offset, sizeof(offset), NULL);
    if (R_SUCCEEDED(rc))
        rc = saltysd_cmd(&s, CMD_GET_SHMEM_HANDLE, NULL, 0, NULL, 0, &shm);
    saltysd_cmd(&s, CMD_END_SESSION, NULL, 0, NULL, 0, NULL);
    serviceClose(&s);

    if (R_FAILED(rc) || offset == (u64)-1 || offset + sizeof(NxFpsBlock) > SHMEM_SIZE || !shm)
    {
        g_state = 3;
        io_debugf("SaltyNX: no shared memory block (rc 0x%x, offset %lld)", rc, (long long)offset);
        return;
    }
    shmemLoadRemote(&g_shm, shm, SHMEM_SIZE, Perm_Rw);
    rc = shmemMap(&g_shm);
    if (R_FAILED(rc)) { g_state = 3; io_debugf("SaltyNX: shmemMap failed (0x%x)", rc); return; }
    volatile NxFpsBlock *b = (volatile NxFpsBlock *)((u8 *)shmemGetAddr(&g_shm) + offset);
    b->API = 2;
    b->FPSmode = 1;
    b->expectedSetBuffers = -1;
    b->MAGIC = 0x465053;
    __atomic_thread_fence(__ATOMIC_SEQ_CST);
    g_block = b;
    g_state = 2;
    io_debugf("SaltyNX: FPS statistics for FPSLocker / Status Monitor active (block at %lld)", (long long)offset);
}

// ---- frame hook: P/Invoke SDL_GL_SwapWindow resolves here (dl_shim_SDL2.c)
extern void SDL_GL_SwapWindow(void *window);
extern int SDL_GL_SetSwapInterval(int interval);

static u64 g_frame_end, g_second_start, g_frame_avg;
static u8 g_frames_in_second, g_tick_index, g_interval = 1;
static s64 g_wait_ticks;
static Thread g_connect_thread;

void smapinx_gl_swap_window(void *window)
{
    if (g_state == 0)
    {
        g_state = 1;
        if (access("/switch/smapi-nx/no-saltynx", F_OK) == 0) g_state = 3;
        else
        {
            extern int smapinx_spare_core(void);
            if (R_FAILED(threadCreate(&g_connect_thread, saltynx_connect, NULL, NULL, 0x4000, 0x2C, smapinx_spare_core())) ||
                R_FAILED(threadStart(&g_connect_thread)))
                g_state = 3;
        }
    }
    volatile NxFpsBlock *b = g_block;
    if (!b)
    {
        SDL_GL_SwapWindow(window);
        return;
    }

    // FPS target from FPSLocker (separate values for handheld and docked)
    u32 lock = appletGetOperationMode() == AppletOperationMode_Console ? b->FPSlockedDocked : b->FPSlocked;
    u32 rr = b->currentRefreshRate ? b->currentRefreshRate : 60;
    u8 interval = 1;
    if (lock && lock < rr)
    {
        u32 threshold = rr;
        if (lock <= rr / 4) { interval = 4; threshold = rr / 4; }
        else if (lock <= rr / 3) { interval = 3; threshold = rr / 3; }
        else if (lock <= rr / 2) { interval = 2; threshold = rr / 2; }
        g_wait_ticks = lock != threshold ? (s64)(19200000 / lock) - 6000 : 0;
    }
    else g_wait_ticks = 0;
    if (interval != g_interval && SDL_GL_SetSwapInterval(interval) == 0)
        g_interval = interval;
    b->FPSmode = g_interval;
    while (g_wait_ticks && (s64)(armGetSystemTick() - g_frame_end) < g_wait_ticks)
        svcSleepThread(500000);

    SDL_GL_SwapWindow(window);

    u64 now = armGetSystemTick();
    if (!g_second_start) g_second_start = g_frame_end = now;
    u64 delta = now - g_frame_end;
    b->FPSticks[g_tick_index] = (u32)delta;
    g_tick_index = (g_tick_index + 1) % 10;
    g_frame_avg = g_frame_avg ? (9 * g_frame_avg + delta) / 10 : delta;
    if (g_frame_avg) b->FPSavg = 19200000.0f / (float)g_frame_avg;
    g_frame_end = now;
    b->frameNumber++;
    g_frames_in_second++;
    if (now - g_second_start >= 19200000)
    {
        b->FPS = g_frames_in_second;
        g_frames_in_second = 0;
        g_second_start = now;
    }
    b->pluginActive = true;
}
