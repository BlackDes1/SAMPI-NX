// SMAPI-NX: method redirection for the mono interpreter ("interp detour").
//
// Harmony needs to replace the body of an existing method with a generated replacement. The mono
// interpreter executes InterpMethod records (code + data items). Callers, vtables and delegates
// hold pointers to the original's InterpMethod, so we keep that record and copy the compiled
// state of the replacement into it ("body swap"). The replacement is transformed in optimized
// mode first, so its code has no tier-up patchpoints that would recompile the original IL.
//
// Known limits: callers that already inlined the original keep the old body; frames currently
// executing the original finish with the old code.
#include <switch.h>
#include <mono/jit/jit.h>
#include <mono/metadata/loader.h>
#include <mono/metadata/object.h>
#include <mono/utils/mono-error.h>
#include <stdint.h>
#include <string.h>
#include "core.h"

// Mirror of struct InterpMethod from exelix11/dotnet_runtime (branch libnx),
// src/mono/mono/mini/interp/interp-internals.h. Checked at runtime against the MonoMethod.
typedef struct InterpMethodNX InterpMethodNX;
struct InterpMethodNX {
    MonoMethod *method;
    InterpMethodNX *next_jit_code_hash;
    unsigned short *code;
    void *func;
    void *clauses;
    void **data_items;
    uint32_t *local_offsets;
    uint32_t *arg_offsets;
    uint32_t *clause_data_offsets;
    void *jit_call_info;
    void *jit_entry;
    void *llvmonly_unbox_entry;
    void *rtype;
    void **param_types;
    void *jinfo;
    void *ftndesc;
    void *ftndesc_unbox;
    void *del_info;
    uint32_t locals_size;
    uint32_t alloca_size;
    int num_clauses;
    int transformed;
    unsigned int param_count;
    unsigned int hasthis;
    int prof_flags;
    int code_type;
    int ref_slot_offset;
    int swift_error_offset;
    void *ref_slots;
    int32_t entry_count;
    InterpMethodNX *optimized_imethod;
    int *patchpoint_data;
    unsigned int init_locals : 1;
    unsigned int vararg : 1;
    unsigned int optimized : 1;
    unsigned int needs_thread_attach : 1;
    unsigned int is_invoke : 1;
    unsigned int is_verbose : 1;
};

extern InterpMethodNX *mono_interp_get_imethod(MonoMethod *method);
extern void mono_interp_transform_method(InterpMethodNX *imethod, void *context, MonoError *error);
extern void *smapinx_aot_redirect(MonoMethod *m, int *count);  // runtime patch 11 (wsl/patch_runtime.py)

static int check_layout(InterpMethodNX *im, MonoMethod *m)
{
    MonoMethodSignature *sig = mono_method_signature(m);
    if (!im || im->method != m || !sig)
        return 0;
    return im->param_count == mono_signature_get_param_count(sig)
        && im->hasthis == (unsigned)(mono_signature_is_instance(sig) ? 1 : 0);
}

static void copy_body(InterpMethodNX *dst, const InterpMethodNX *src)
{
    dst->data_items = src->data_items;
    dst->clauses = src->clauses;
    dst->num_clauses = src->num_clauses;
    dst->local_offsets = src->local_offsets;
    dst->arg_offsets = src->arg_offsets;
    dst->clause_data_offsets = src->clause_data_offsets;
    dst->jinfo = src->jinfo;
    dst->locals_size = src->locals_size;
    dst->alloca_size = src->alloca_size;
    dst->code_type = src->code_type;
    dst->ref_slot_offset = src->ref_slot_offset;
    dst->swift_error_offset = src->swift_error_offset;
    dst->ref_slots = src->ref_slots;
    dst->patchpoint_data = src->patchpoint_data;
    dst->init_locals = src->init_locals;
    dst->optimized = 1;  // never tier up: that would recompile the original IL
    __atomic_thread_fence(__ATOMIC_SEQ_CST);
    dst->code = src->code;
    dst->transformed = 1;
    __atomic_thread_fence(__ATOMIC_SEQ_CST);
}

// icall SmapiNx.Runtime.InterpDetour::Redirect(IntPtr original, IntPtr replacement) -> int
// Arguments are MonoMethod* (RuntimeMethodHandle.Value). Returns 0 on success, < 0 on error.
static int32_t smapinx_redirect_unsafe(MonoMethod *orig, MonoMethod *repl);

// The icall is a foreign (GC-safe) call: the transform and the AOT redirect need GC-unsafe (running) mode.
extern void *mono_threads_enter_gc_unsafe_region(void **stackdata);
extern void mono_threads_exit_gc_unsafe_region(void *cookie, void **stackdata);
// icall InterpDetour::Pretransform(IntPtr method): compile a method for the interpreter now (background thread), so its
// first call doesn't stall the game. Returns microseconds spent, 0 if it was already compiled, <0 on error.
int smapinx_jit_mode = 0; // SMAPI-NX: launcher file /switch/smapi-nx/jit (main.c)
extern void *smapinx_jit_redirect(MonoMethod *orig, MonoMethod *repl, int *count);  // runtime patch 15
static int64_t smapinx_pretransform_unsafe(MonoMethod *m)
{
    if (!m || smapinx_jit_mode)
        return -1;
    InterpMethodNX *im = mono_interp_get_imethod(m);
    if (!check_layout(im, m))
        return -2;
    if (im->transformed)
        return 0;
    u64 t0 = armGetSystemTick();
    im->optimized = 1;
    MonoError error;
    mono_error_init(&error);
    mono_interp_transform_method(im, NULL, &error);
    if (!mono_error_ok(&error)) {
        mono_error_cleanup(&error);
        return -3;
    }
    return (int64_t)(armTicksToNs(armGetSystemTick() - t0) / 1000);
}

static int64_t smapinx_pretransform(MonoMethod *m)
{
    void *stackdata;
    void *cookie = mono_threads_enter_gc_unsafe_region(&stackdata);
    int64_t r = smapinx_pretransform_unsafe(m);
    mono_threads_exit_gc_unsafe_region(cookie, &stackdata);
    return r;
}

int64_t smapinx_pretransform_method(MonoMethod *m) { return smapinx_pretransform(m); }

static int32_t smapinx_redirect(MonoMethod *orig, MonoMethod *repl)
{
    void *stackdata;
    void *cookie = mono_threads_enter_gc_unsafe_region(&stackdata);
    int32_t r = smapinx_redirect_unsafe(orig, repl);
    mono_threads_exit_gc_unsafe_region(cookie, &stackdata);
    return r;
}

static int32_t smapinx_redirect_unsafe(MonoMethod *orig, MonoMethod *repl)
{
    if (!orig || !repl)
        return -1;
    if (smapinx_jit_mode) {
        int n = 0;
        void *code = smapinx_jit_redirect(orig, repl, &n);
        io_debugf("[smapinx] jit redirect: %s.%s -> %p, %d slots", mono_class_get_name(mono_method_get_class(orig)), mono_method_get_name(orig), code, n);
        return code ? 0 : -5;
    }
    InterpMethodNX *o = mono_interp_get_imethod(orig);
    InterpMethodNX *r = mono_interp_get_imethod(repl);
    if (!check_layout(o, orig) || !check_layout(r, repl)) {
        io_debugf("[smapinx] redirect: InterpMethod layout check failed");
        return -2;
    }
    if (o->param_count + o->hasthis != r->param_count + r->hasthis) {
        io_debugf("[smapinx] redirect: argument count mismatch %s", mono_method_get_name(orig));
        return -3;
    }
    if (!r->transformed) {
        r->optimized = 1;
        MonoError error;
        mono_error_init(&error);
        mono_interp_transform_method(r, NULL, &error);
        if (!mono_error_ok(&error)) {
            io_debugf("[smapinx] redirect: transform failed: %s", mono_error_get_message(&error));
            mono_error_cleanup(&error);
            return -4;
        }
    } else if (r->patchpoint_data && !r->optimized) {
        io_debugf("[smapinx] redirect: replacement already ran unoptimized; tier-up may undo patch");
    }
    copy_body(o, r);
    if (o->optimized_imethod && o->optimized_imethod != o)
        copy_body(o->optimized_imethod, r);
    // Mixed mode: if the original has AOT code, its callers in AOT code and vtables must use the interpreter now.
    int retargeted = 0;
    io_debugf("[smapinx] redirect: %s.%s ...", mono_class_get_name(mono_method_get_class(orig)), mono_method_get_name(orig));
    void *entry = smapinx_aot_redirect(orig, &retargeted);
    if (entry) {
        if (o->jit_call_info)
            *(void **)o->jit_call_info = entry;  // JitCallInfo.addr (interpreted callers that already call it as AOT)
        io_debugf("[smapinx] redirect: %s.%s was AOT code, %d slots retargeted", mono_class_get_name(mono_method_get_class(orig)), mono_method_get_name(orig), retargeted);
    }
    return 0;
}

static int32_t smapinx_available(void) { return 1; }

#include <malloc.h>
extern size_t smapinx_native_heap_size(void);
extern size_t smapinx_managed_heap_size(void);

// icall SmapiNx.Runtime.InterpDetour::NativeHeapInfo(out long used, out long size, out long managedSize)
static void smapinx_heap_info(int64_t *used, int64_t *size, int64_t *managed_size)
{
    struct mallinfo mi = mallinfo();
    *used = (int64_t)mi.uordblks;
    *size = (int64_t)smapinx_native_heap_size();
    *managed_size = (int64_t)smapinx_managed_heap_size();
}

extern void mono_threads_request_thread_dump(void);
extern void mono_threads_perform_thread_dump(void);

// icall SmapiNx.Runtime.InterpDetour::DumpThreads(): managed stacks of all threads to the debug output
static void smapinx_dump_threads(void)
{
    io_debugf("[smapinx] thread dump begin");
    mono_threads_request_thread_dump();
    mono_threads_perform_thread_dump();
    io_debugf("[smapinx] thread dump end");
}

extern int smapinx_operation_mode(void);
extern void smapinx_interp_stats(long long *count, long long *micros);
extern void *smapinx_png_decode(void *file, int *w, int *h);
extern void smapinx_png_copy(void *pixels, void *dest);
extern void smapinx_thread_stats(int *spread, int *failed);
extern MonoString *smapinx_interp_by_assembly(void);

static void smapinx_set_cpu_boost(int32_t on)
{
    static int last = -1;
    if (on == last) return;
    last = on;
    appletSetCpuBoostMode(on ? ApmCpuBoostMode_FastLoad : ApmCpuBoostMode_Normal);
}

void smapinx_register_icalls(void)
{
    mono_add_internal_call("SmapiNx.Runtime.InterpDetour::SetCpuBoost", (const void *)smapinx_set_cpu_boost);
    mono_add_internal_call("SmapiNx.Runtime.InterpDetour::DumpThreads", (const void *)smapinx_dump_threads);
    mono_add_internal_call("SmapiNx.Runtime.InterpDetour::OperationMode", (const void *)smapinx_operation_mode);
    mono_add_internal_call("SmapiNx.Runtime.InterpDetour::InterpStats", (const void *)smapinx_interp_stats);
    mono_add_internal_call("SmapiNx.Runtime.InterpDetour::InterpByAssembly", (const void *)smapinx_interp_by_assembly);
    mono_add_internal_call("SmapiNx.Runtime.InterpDetour::Pretransform", (const void *)smapinx_pretransform);
    { extern MonoArray *smapinx_take_slow_methods(void); extern void *smapinx_method_class_type(MonoMethod *);
      mono_add_internal_call("SmapiNx.Runtime.InterpDetour::TakeSlowMethods", (const void *)smapinx_take_slow_methods);
      mono_add_internal_call("SmapiNx.Runtime.InterpDetour::MethodClassType", (const void *)smapinx_method_class_type);
      extern int32_t smapinx_register_native_stub(MonoMethod *, MonoMethod *);
      mono_add_internal_call("SmapiNx.Runtime.InterpDetour::RegisterNativeStub", (const void *)smapinx_register_native_stub);
      extern MonoString *smapinx_interp_prof(void);
      mono_add_internal_call("SmapiNx.Runtime.InterpDetour::InterpProf", (const void *)smapinx_interp_prof); }
    { extern MonoString *smapinx_gl_stats(void); mono_add_internal_call("SmapiNx.Runtime.InterpDetour::GlStats", (const void *)smapinx_gl_stats); }
    mono_add_internal_call("StardewModdingAPI.Framework.ContentManagers.ManagedImageDecoder::NativeDecode", (const void *)smapinx_png_decode);
    mono_add_internal_call("StardewModdingAPI.Framework.ContentManagers.ManagedImageDecoder::NativeCopy", (const void *)smapinx_png_copy);
    mono_add_internal_call("SmapiNx.Runtime.InterpDetour::ThreadStats", (const void *)smapinx_thread_stats);
    { extern int smapinx_core_info(void); mono_add_internal_call("SmapiNx.Runtime.InterpDetour::CoreInfo", (const void *)smapinx_core_info); }
    { extern int smapinx_jit_compile(MonoMethod *); mono_add_internal_call("SmapiNx.Runtime.InterpDetour::JitCompile", (const void *)smapinx_jit_compile); }
    mono_add_internal_call("SmapiNx.Runtime.InterpDetour::Redirect", (const void *)smapinx_redirect);
    mono_add_internal_call("SmapiNx.Runtime.InterpDetour::NativeAvailable", (const void *)smapinx_available);
    mono_add_internal_call("SmapiNx.Runtime.InterpDetour::NativeHeapInfo", (const void *)smapinx_heap_info);
}

// ---- native-original stubs (runtime patch 17)
extern void *mono_aot_get_method(MonoMethod *method, MonoError *error);
#define NSTUB_MAX 2048
static struct { MonoMethod *stub; void *addr; } g_nstubs[NSTUB_MAX];
static volatile int g_nstub_count;

void *smapinx_native_stub_addr(MonoMethod *m)
{
    int n = g_nstub_count;
    for (int i = 0; i < n; i++)
        if (g_nstubs[i].stub == m)
            return g_nstubs[i].addr;
    return NULL;
}

static int32_t smapinx_register_native_stub_unsafe(MonoMethod *stub, MonoMethod *orig)
{
    if (!stub || !orig || g_nstub_count >= NSTUB_MAX)
        return 0;
    MonoError error;
    mono_error_init(&error);
    void *addr = mono_aot_get_method(orig, &error);
    if (!mono_error_ok(&error)) { mono_error_cleanup(&error); return 0; }
    if (!addr)
        return 0;
    // the interpreter calls AOT code through a gsharedvt out wrapper for the signature; without one in the AOT
    // images (full AOT can't create it), the stub can't be used
    extern MonoMethod *mini_get_gsharedvt_out_sig_wrapper(MonoMethodSignature *sig);
    extern void *mono_jit_compile_method_jit_only(MonoMethod *method, MonoError *error);
    MonoMethod *wrapper = mini_get_gsharedvt_out_sig_wrapper(mono_method_signature(stub));
    mono_error_init(&error);
    void *waddr = wrapper ? mono_jit_compile_method_jit_only(wrapper, &error) : NULL;
    if (!mono_error_ok(&error)) { mono_error_cleanup(&error); return 0; }
    if (!waddr)
        return 0;
    g_nstubs[g_nstub_count].stub = stub;
    g_nstubs[g_nstub_count].addr = addr;
    __atomic_store_n(&g_nstub_count, g_nstub_count + 1, __ATOMIC_RELEASE);
    return 1;
}

// icall InterpDetour::RegisterNativeStub(IntPtr stub, IntPtr original): 1 if the original has AOT code to call
int32_t smapinx_register_native_stub(MonoMethod *stub, MonoMethod *orig)
{
    void *stackdata;
    void *cookie = mono_threads_enter_gc_unsafe_region(&stackdata);
    int32_t r = smapinx_register_native_stub_unsafe(stub, orig);
    mono_threads_exit_gc_unsafe_region(cookie, &stackdata);
    return r;
}
