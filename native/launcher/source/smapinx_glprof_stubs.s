// SMAPI-NX GL profiler: one trampoline per GL entry point handed to MonoGame. On the thread that first asked for
// GL functions (MonoGame's UI thread) it times the call with the system counter; other threads jump straight through.
// GL calls aren't re-entrant, so one static save slot is enough; the caller's stack (stack-passed arguments) is untouched.
    .text
.macro GLSTUB i
    .global smapinx_glstub_\i
    .type smapinx_glstub_\i, %function
    .balign 16
smapinx_glstub_\i:
    adrp x16, g_glprof_real
    add x16, x16, :lo12:g_glprof_real
    ldr x16, [x16, #(\i*8)]
    mrs x17, tpidrro_el0
    stp x16, x17, [sp, #-16]!       // temporary: real, tls
    adrp x16, g_glprof_main_tls
    ldr x16, [x16, :lo12:g_glprof_main_tls]
    cmp x16, x17
    ldp x16, x17, [sp], #16
    b.ne 1f
    adrp x17, g_glprof_slot
    add x17, x17, :lo12:g_glprof_slot
    str x30, [x17]
    mrs x30, cntpct_el0
    str x30, [x17, #8]
    blr x16
    mrs x9, cntpct_el0
    adrp x10, g_glprof_slot
    add x10, x10, :lo12:g_glprof_slot
    ldr x11, [x10, #8]
    sub x9, x9, x11
    adrp x12, g_glprof_stats
    add x12, x12, :lo12:g_glprof_stats
    add x12, x12, #(\i*16)
    ldp x13, x14, [x12]
    add x13, x13, x9
    add x14, x14, #1
    stp x13, x14, [x12]
    ldr x30, [x10]
    ret
1:  br x16
.endm

    .altmacro
.macro GLSTUBS from, to
    GLSTUB %from
    .if \to-\from
    GLSTUBS %(from+1), \to
    .endif
.endm
    GLSTUBS 0, 63
    GLSTUBS 64, 127
    GLSTUBS 128, 191
    GLSTUBS 192, 255

    .data
    .global g_glprof_stubs
    .balign 8
g_glprof_stubs:
.macro STUBPTR i
    .quad smapinx_glstub_\i
.endm
.macro STUBPTRS from, to
    STUBPTR %from
    .if \to-\from
    STUBPTRS %(from+1), \to
    .endif
.endm
    STUBPTRS 0, 63
    STUBPTRS 64, 127
    STUBPTRS 128, 191
    STUBPTRS 192, 255
