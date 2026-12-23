#include <switch.h>
#include <io_util.h>
// SMAPI-NX: vendored from mono-nx (MIT, exelix11), see LICENSE.mono-nx; changes marked SMAPI-NX.

// Store the values here for debugging since we can't print during heap init
static intptr_t mono_heap_start, mono_heap_end, libnx_heap_start, libnx_heap_end;

void heap_debug()
{
    io_debugf("libnx heap: %p-%p (%zu MB)", 
        (void*)libnx_heap_start, (void*)libnx_heap_end, (size_t)(libnx_heap_end - libnx_heap_start) / 1024 / 1024);
    io_debugf("mono heap: %p-%p (%zu MB)", 
        (void*)mono_heap_start, (void*)mono_heap_end, (size_t)(mono_heap_end - mono_heap_start) / 1024 / 1024);
}

// Custom symbol exported by mono
void mono_nx_fakemmap_init(intptr_t memory_start, intptr_t memory_end);

// Heap init code for libnx, except we steal half the memory from newlib for the custom mono fake mmap allocator.
void __libnx_initheap(void)
{
    void*  addr;
    size_t size = 0;
    size_t mem_available = 0, mem_used = 0;
    extern size_t __nx_heap_size;

    if (envHasHeapOverride()) {
        addr = envGetHeapOverrideAddr();
        size = envGetHeapOverrideSize();
    }
    else {
        if (__nx_heap_size==0) {
            svcGetInfo(&mem_available, InfoType_TotalMemorySize, CUR_PROCESS_HANDLE, 0);
            svcGetInfo(&mem_used, InfoType_UsedMemorySize, CUR_PROCESS_HANDLE, 0);
            if (mem_available > mem_used+0x200000)
                size = (mem_available - mem_used - 0x200000) & ~0x1FFFFF;
            if (size==0)
                size = 0x2000000*16;
        }
        else {
            size = __nx_heap_size;
        }

        Result rc = svcSetHeapSize(&addr, size);

        if (R_FAILED(rc))
            diagAbortWithResult(MAKERESULT(Module_Libnx, LibnxError_HeapAllocFailed));
    }

	// Give libnx half the heap and mono the other half, Align the mono side to 32MB (SMAPI-NX, was 4MB): mono aligns its allocations relative to this address, and the GC nursery must be aligned to its own size.
    // TODO: Consider a better split for this. In practice it's compilcated because mono might allocate internal data structures via malloc, any mesa/opengl allocations are also handled by libnx.
	// SMAPI-NX: native gets the larger share. Stardew + mods ran out of native heap (Mesa textures, interpreter
	// code, mono metadata) at 50/50 while the managed side still had room. Tune with SMAPINX_NATIVE_HEAP_PERCENT.
#ifndef SMAPINX_NATIVE_HEAP_PERCENT
#define SMAPINX_NATIVE_HEAP_PERCENT 60
#endif
	size_t newlib_size = size / 100 * SMAPINX_NATIVE_HEAP_PERCENT;
	mono_heap_start = (((intptr_t)addr + newlib_size) + (0x2000000 - 1)) & ~(intptr_t)(0x2000000 - 1);
	mono_heap_end   = (intptr_t)addr + size;

    libnx_heap_start = (intptr_t)addr;
    libnx_heap_end = mono_heap_start;

    // Newlib
    extern char* fake_heap_start;
    extern char* fake_heap_end;

    fake_heap_start = (char*)libnx_heap_start;
    fake_heap_end   = (char*)libnx_heap_end;

    // Note that even tho we set the pointers newlib's heap is still not ready cause libnx hasn't called the thread init function yet. We can't use malloc yet.
	mono_nx_fakemmap_init(mono_heap_start, mono_heap_end);
}
// SMAPI-NX: heap bounds for diagnostics
size_t smapinx_native_heap_size(void) { return (size_t)(libnx_heap_end - libnx_heap_start); }
size_t smapinx_managed_heap_size(void) { return (size_t)(mono_heap_end - mono_heap_start); }
