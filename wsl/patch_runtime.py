# SMAPI-NX patches for the mono-nx dotnet_runtime fork (idempotent). Run from the dotnet_runtime folder.
import io
def patch(path, old, new, tag):
    s = io.open(path, encoding='utf-8').read()
    if tag in s:
        print('already patched:', path); return
    assert old in s, ('pattern not found', path, old[:60])
    io.open(path, 'w', encoding='utf-8').write(s.replace(old, new, 1))
    print('patched:', path)

# 1. POSIX semantics for the emulated TLS: destructors only run for non-NULL values. Without this, a thread that
#    detached from mono (TLS value reset to NULL) hits g_assert(info) in unregister_thread when it exits.
patch('src/mono/mono/utils/mono-tls.c',
'''			void* value = tls->items[i];
			tls->items[i] = NULL;
			tls->bitmap &= ~KEY(i);
			g_destructors[i](value);''',
'''			void* value = tls->items[i];
			tls->items[i] = NULL;
			tls->bitmap &= ~KEY(i);
			if (!value) // SMAPI-NX: POSIX skips destructors for NULL values
				continue;
			g_destructors[i](value);''', 'SMAPI-NX: POSIX skips')

# 2. Release build: Console isn't referenced by System.Net.Sockets.
patch('src/libraries/System.Net.Sockets/src/System/Net/Sockets/SocketAsyncEngine.Libnx.cs',
'''                Console.WriteLine(str);''',
'''                System.Diagnostics.Debug.WriteLine(str); // SMAPI-NX: Console is not referenced here (Release build)''',
'SMAPI-NX: Console is not referenced')

# 3. Mixed mode (AOT + interpreter, MONO_AOT_MODE_INTERP): AOT-only paths write jump tables etc. into ordinary heap
#    memory and call the write-enable helpers, which on libnx only know JIT areas. Treat it like full AOT: no translation.
patch('src/mono/mono/utils/mono-codeman.c',
'''guint8* mono_codeman_enable_write_ex (void* address, const char* trace_line)
{
	// Some AOT code paths seem to end up calling this function, in that case don't perform translation
	// In the optimal case just return the address.
	if (mono_aot_mode == MONO_AOT_MODE_FULL)''',
'''guint8* mono_codeman_enable_write_ex (void* address, const char* trace_line)
{
	// Some AOT code paths seem to end up calling this function, in that case don't perform translation
	// In the optimal case just return the address.
	if (mono_aot_mode == MONO_AOT_MODE_FULL || mono_aot_mode == MONO_AOT_MODE_INTERP) // SMAPI-NX: mixed mode''',
'SMAPI-NX: mixed mode')
patch('src/mono/mono/utils/mono-codeman.c',
'''guint8* mono_codeman_disable_write_ex (void* address, const char* trace_line)
{	
	if (mono_aot_mode == MONO_AOT_MODE_FULL)''',
'''guint8* mono_codeman_disable_write_ex (void* address, const char* trace_line)
{	
	if (mono_aot_mode == MONO_AOT_MODE_FULL || mono_aot_mode == MONO_AOT_MODE_INTERP) // SMAPI-NX: mixed mode (disable)''',
'SMAPI-NX: mixed mode (disable)')

# 4. Diagnostics: SMAPINX_EXCTRACE=1 logs the AOT/JIT method and offset of every corlib exception throw (token path).
patch('src/mono/mono/mini/exceptions-arm64.c',
'''		ex_token_index = GPOINTER_TO_UINT32 (arg);
		ex_token = MONO_TOKEN_TYPE_DEF | ex_token_index;
		exc = (MonoObject*)mono_exception_from_token (mono_defaults.corlib, ex_token);''',
'''		ex_token_index = GPOINTER_TO_UINT32 (arg);
		ex_token = MONO_TOKEN_TYPE_DEF | ex_token_index;
		if (g_hasenv ("SMAPINX_EXCTRACE")) { // SMAPI-NX: exception trace
			MonoJitInfo *tji = mono_jit_info_table_find_internal ((gpointer)pc, TRUE, TRUE);
			MonoMethod *tm = tji ? mono_jit_info_get_method (tji) : NULL;
			char *tn = tm ? mono_method_full_name (tm, TRUE) : NULL;
			g_warning ("SMAPI-NX corlib throw token 0x%x at %p in %s +0x%x", ex_token, (gpointer)pc, tn ? tn : "?", tji ? (int)((guint8*)pc - (guint8*)tji->code_start) : -1);
			g_free (tn);
		}
		exc = (MonoObject*)mono_exception_from_token (mono_defaults.corlib, ex_token);''',
'SMAPI-NX: exception trace')

# 5. Mixed mode: interpreted code calls AOT methods through a gsharedvt_out_sig wrapper for the callee signature. Only
#    wrappers for signatures seen at AOT time exist; for others, interpret the callee instead of asserting at call time.
patch('src/mono/mono/mini/interp/transform.c',
'''		if (addr && is_ok (error)) {
			MonoAotMethodFlags flags = mono_aot_get_method_flags (addr);
			if (!(flags & MONO_AOT_METHOD_FLAG_INTERP_ENTRY_ONLY))
				return TRUE;
		}''',
'''		if (addr && is_ok (error)) {
			MonoAotMethodFlags flags = mono_aot_get_method_flags (addr);
			if (!(flags & MONO_AOT_METHOD_FLAG_INTERP_ENTRY_ONLY)) {
				// SMAPI-NX: the call needs an AOT gsharedvt_out_sig wrapper for this signature
				ERROR_DECL (werror);
				MonoMethod *wrapper = mini_get_gsharedvt_out_sig_wrapper (mono_method_signature_internal (method));
				gpointer waddr = mono_jit_compile_method_jit_only (wrapper, werror);
				if (waddr && is_ok (werror))
					return TRUE;
				mono_error_cleanup (werror);
				return FALSE;
			}
		}
		mono_error_cleanup (error);''',
'SMAPI-NX: the call needs an AOT gsharedvt_out_sig')

# 6. Mixed mode: AOT code can create a delegate from a bare function pointer (ldftn result) that points to an interp
#    entry trampoline. Those are not in the JIT info table, so mono_delegate_ctor could not find the method. Keep a
#    map trampoline -> method and use it there.
patch('src/mono/mono/mini/mini-runtime.c',
'''char*
mono_get_delegate_virtual_invoke_impl_name''',
'''// SMAPI-NX: interp entry trampolines (interp_create_method_pointer) -> method
static GHashTable *smapinx_interp_entries;
static mono_mutex_t smapinx_interp_entries_lock;
static gint32 smapinx_interp_entries_state;

static void
smapinx_interp_entries_init (void)
{
	if (mono_atomic_load_i32 (&smapinx_interp_entries_state) == 2)
		return;
	if (mono_atomic_cas_i32 (&smapinx_interp_entries_state, 1, 0) == 0) {
		mono_os_mutex_init (&smapinx_interp_entries_lock);
		smapinx_interp_entries = g_hash_table_new (NULL, NULL);
		mono_atomic_store_i32 (&smapinx_interp_entries_state, 2);
	} else {
		while (mono_atomic_load_i32 (&smapinx_interp_entries_state) != 2)
			mono_thread_info_yield ();
	}
}

void smapinx_register_interp_entry (gpointer addr, MonoMethod *method);
void
smapinx_register_interp_entry (gpointer addr, MonoMethod *method)
{
	smapinx_interp_entries_init ();
	mono_os_mutex_lock (&smapinx_interp_entries_lock);
	g_hash_table_insert (smapinx_interp_entries, addr, method);
	mono_os_mutex_unlock (&smapinx_interp_entries_lock);
}

MonoMethod* smapinx_lookup_interp_entry (gpointer addr);
MonoMethod*
smapinx_lookup_interp_entry (gpointer addr)
{
	MonoMethod *m;
	smapinx_interp_entries_init ();
	mono_os_mutex_lock (&smapinx_interp_entries_lock);
	m = (MonoMethod*)g_hash_table_lookup (smapinx_interp_entries, addr);
	mono_os_mutex_unlock (&smapinx_interp_entries_lock);
	return m;
}

char*
mono_get_delegate_virtual_invoke_impl_name''', 'SMAPI-NX: interp entry trampolines (interp_create_method_pointer)')
patch('src/mono/mono/mini/mini-runtime.c',
'''				method = mono_jit_info_get_method (ji);
				g_assert (!mono_class_is_gtd (method->klass));
			}
		}
	}''',
'''				method = mono_jit_info_get_method (ji);
				g_assert (!mono_class_is_gtd (method->klass));
			}
		}
		if (!method) { // SMAPI-NX: lookup interp entry trampoline
			extern MonoMethod* smapinx_lookup_interp_entry (gpointer addr);
			method = smapinx_lookup_interp_entry (lookup_addr);
		}
	}''', 'SMAPI-NX: lookup interp entry')
patch('src/mono/mono/mini/interp/interp.c',
'''	addr = mono_create_ftnptr_arg_trampoline (ftndesc, entry_wrapper);

	mono_memory_barrier ();
	imethod->jit_entry = addr;''',
'''	addr = mono_create_ftnptr_arg_trampoline (ftndesc, entry_wrapper);
	{
		extern void smapinx_register_interp_entry (gpointer addr, MonoMethod *method); // SMAPI-NX
		smapinx_register_interp_entry (addr, method);
	}

	mono_memory_barrier ();
	imethod->jit_entry = addr;''', 'SMAPI-NX\n		smapinx_register_interp_entry')

# 7. Diagnostics for delegates whose target cannot be found (instead of a bare assertion).
patch('src/mono/mono/mini/mini-runtime.c',
'''	if (mono_use_interpreter) {
		g_assert (method || del->interp_method);''',
'''	if (mono_use_interpreter) {
		if (!method && !del->interp_method) { // SMAPI-NX: delegate target diagnostics
			g_warning ("SMAPI-NX: delegate ctor: no method for addr %p (delegate %s)", addr, m_class_get_name (mono_handle_class (delegate)));
			mono_print_thread_dump (NULL);
		}
		g_assert (method || del->interp_method);''', 'SMAPI-NX: delegate target diagnostics')

# 8. Mixed mode: never route runtime-implemented methods (delegate .ctor/Invoke) to AOT code. The interpreter's own
#    delegate handling expects interpreter function pointers (InterpMethod*), AOT code does not.
patch('src/mono/mono/mini/interp/transform.c',
'''	if (!mono_jit_call_can_be_supported_by_interp (method, sig, mono_llvm_only))
		return FALSE;

	MonoAotModule *amodule''',
'''	if (!mono_jit_call_can_be_supported_by_interp (method, sig, mono_llvm_only))
		return FALSE;
	if (method->iflags & METHOD_IMPL_ATTRIBUTE_RUNTIME) // SMAPI-NX: runtime-implemented
		return FALSE;

	MonoAotModule *amodule''', 'SMAPI-NX: runtime-implemented')

# 9. Diagnostics: managed stack dump (interp + AOT frames) to the debug log.
patch('src/mono/mono/mini/mini-runtime.c',
'''char*
mono_get_delegate_virtual_invoke_impl_name''',
'''static gboolean
smapinx_dump_frame (MonoStackFrameInfo *frame, MonoContext *ctx, gpointer data)
{
	MonoMethod *m = frame->method ? frame->method : (frame->ji ? mono_jit_info_get_method (frame->ji) : NULL);
	if (m) {
		char *n = mono_method_full_name (m, TRUE);
		g_warning ("SMAPI-NX   at %s [%s]", n, frame->type == FRAME_TYPE_INTERP ? "interp" : "native");
		g_free (n);
	}
	return FALSE;
}

void smapinx_dump_stack (void); // SMAPI-NX: stack dump
void
smapinx_dump_stack (void)
{
	mono_walk_stack_with_ctx (smapinx_dump_frame, NULL, MONO_UNWIND_NONE, NULL);
}

char*
mono_get_delegate_virtual_invoke_impl_name''', 'SMAPI-NX: stack dump')
patch('src/mono/mono/mini/mini-runtime.c',
'''			mono_print_thread_dump (NULL);''',
'''			{ extern void smapinx_dump_stack (void); smapinx_dump_stack (); }''', 'extern void smapinx_dump_stack')

# 10. Mixed mode: a delegate ctor reached from AOT code (e.g. reflection: Activator.CreateInstance(typeof(Func<..>),
#     target, ptr)) with a function pointer made by interpreted code (an InterpMethod*): let the interpreter build it.
patch('src/mono/mono/mini/mini-runtime.c',
'''		if (!method && !del->interp_method) { // SMAPI-NX: delegate target diagnostics''',
'''		if (!method && !del->interp_method && addr) { // SMAPI-NX: interpreter function pointer
			mini_get_interp_callbacks ()->delegate_ctor (MONO_HANDLE_CAST (MonoObject, delegate), target, addr, error);
			return;
		}
		if (!method && !del->interp_method) { // SMAPI-NX: delegate target diagnostics''', 'SMAPI-NX: interpreter function pointer')

# 11. Mixed mode + Harmony: methods patched at runtime ("redirected") must run in the interpreter, also when their
#     callers are AOT code. smapinx_aot_redirect (MonoMethod*) marks the method, then retargets every place that
#     already holds its AOT code address (AOT GOT/PLT slots, class vtables) to an interpreter entry. Lookups after
#     that (mono_aot_get_method, interp JIT calls) no longer return the AOT code.
patch('src/mono/mono/mini/mini-runtime.c',
'''static gboolean
smapinx_dump_frame (MonoStackFrameInfo *frame, MonoContext *ctx, gpointer data)''',
'''// SMAPI-NX: redirected (runtime-patched) methods
static GHashTable *smapinx_redirected;
static mono_mutex_t smapinx_redirected_lock;
static gint32 smapinx_redirected_count;

gboolean smapinx_is_redirected (MonoMethod *m);
gboolean
smapinx_is_redirected (MonoMethod *m)
{
	gboolean res;
	if (G_LIKELY (mono_atomic_load_i32 (&smapinx_redirected_count) == 0))
		return FALSE;
	mono_os_mutex_lock (&smapinx_redirected_lock);
	res = g_hash_table_lookup (smapinx_redirected, m) != NULL;
	mono_os_mutex_unlock (&smapinx_redirected_lock);
	return res;
}

typedef struct { gpointer old_code, new_code; int count; } SmapinxRetarget;

static void
smapinx_retarget_class (gpointer value, gpointer user_data)
{
	MonoClass *klass = (MonoClass*)value;
	SmapinxRetarget *r = (SmapinxRetarget*)user_data;
	MonoVTable *vt = m_class_get_runtime_vtable (klass);
	if (!vt)
		return;
	int n = m_class_get_vtable_size (klass);
	for (int i = 0; i < n; i++) {
		if (vt->vtable [i] == r->old_code) {
			vt->vtable [i] = r->new_code;
			r->count++;
		}
	}
}

extern int smapinx_aot_retarget (gpointer old_code, gpointer new_code);

// Returns the interpreter entry used for the method (or NULL when it has no AOT code); *count = retargeted slots.
gpointer smapinx_aot_redirect (MonoMethod *m, int *count);
gpointer
smapinx_aot_redirect (MonoMethod *m, int *count)
{
	ERROR_DECL (error);
	*count = 0;
	if (mono_atomic_cas_i32 (&smapinx_redirected_count, 0, 0) == 0 && !smapinx_redirected) {
		static gint32 init_state;
		if (mono_atomic_cas_i32 (&init_state, 1, 0) == 0) {
			mono_os_mutex_init (&smapinx_redirected_lock);
			smapinx_redirected = g_hash_table_new (NULL, NULL);
			mono_memory_barrier ();
			mono_atomic_store_i32 (&init_state, 2);
		}
		while (mono_atomic_load_i32 (&init_state) != 2)
			mono_thread_info_yield ();
	}
	gpointer old_code = NULL;
	if (!smapinx_is_redirected (m)) {
		extern gpointer smapinx_aot_peek_method (MonoMethod *method);
		old_code = smapinx_aot_peek_method (m);
	}
	mono_os_mutex_lock (&smapinx_redirected_lock);
	g_hash_table_insert (smapinx_redirected, m, m);
	mono_os_mutex_unlock (&smapinx_redirected_lock);
	mono_atomic_inc_i32 (&smapinx_redirected_count);
	if (!old_code)
		return NULL;

	gpointer entry = mini_get_interp_callbacks ()->create_method_pointer (m, TRUE, error);
	if (!entry || !is_ok (error)) {
		g_warning ("SMAPI-NX: redirect: no interpreter entry for %s", mono_error_get_message (error));
		mono_error_cleanup (error);
		return NULL;
	}

	*count += smapinx_aot_retarget (old_code, entry);

	SmapinxRetarget r = { old_code, entry, 0 };
	GPtrArray *assemblies = mono_alc_get_all_loaded_assemblies ();
	for (guint i = 0; i < assemblies->len; i++) {
		MonoImage *image = mono_assembly_get_image_internal ((MonoAssembly*)g_ptr_array_index (assemblies, i));
		if (!image)
			continue;
		mono_image_lock (image);
		mono_internal_hash_table_apply (&image->class_cache, smapinx_retarget_class, &r);
		mono_image_unlock (image);
	}
	g_ptr_array_free (assemblies, TRUE);
	*count += r.count;
	return entry;
}

static gboolean
smapinx_dump_frame (MonoStackFrameInfo *frame, MonoContext *ctx, gpointer data)''', 'SMAPI-NX: redirected (runtime-patched) methods')

patch('src/mono/mono/mini/mini-runtime.c',
'''	if (mono_ee_features.force_use_interpreter && !jit_only)
		use_interp = TRUE;''',
'''	if (mono_ee_features.force_use_interpreter && !jit_only)
		use_interp = TRUE;
	if (!jit_only && !use_interp && mono_use_interpreter) { // SMAPI-NX: redirected method
		extern gboolean smapinx_is_redirected (MonoMethod *m);
		if (smapinx_is_redirected (method))
			use_interp = TRUE;
	}''', 'SMAPI-NX: redirected method')

patch('src/mono/mono/mini/aot-runtime.c',
'''mono_aot_get_method (MonoMethod *method, MonoError *error)
{
	MonoClass *klass = method->klass;
	MonoMethod *orig_method = method;
	guint32 method_index;
	MonoImage *image = m_class_get_image (klass);
	guint8 *code = NULL;
	gboolean cache_result = FALSE;
	ERROR_DECL (inner_error);

	error_init (error);
''',
'''mono_aot_get_method (MonoMethod *method, MonoError *error)
{
	MonoClass *klass = method->klass;
	MonoMethod *orig_method = method;
	guint32 method_index;
	MonoImage *image = m_class_get_image (klass);
	guint8 *code = NULL;
	gboolean cache_result = FALSE;
	ERROR_DECL (inner_error);

	error_init (error);

	{ // SMAPI-NX: redirected methods have no AOT code
		extern gboolean smapinx_is_redirected (MonoMethod *m);
		if (smapinx_is_redirected (method))
			return NULL;
	}
''', 'SMAPI-NX: redirected methods have no AOT code')

patch('src/mono/mono/mini/aot-runtime.c',
'''gpointer
mono_aot_plt_resolve (gpointer aot_module, host_mgreg_t *regs, guint8 *code, MonoError *error)
{
#ifdef MONO_ARCH_AOT_SUPPORTED''',
'''// SMAPI-NX: replace an already resolved code address in the GOT/PLT slots of all AOT modules
int smapinx_aot_retarget (gpointer old_code, gpointer new_code);
typedef struct { gpointer old_code, new_code; int count; } SmapinxGotRetarget;
static void
smapinx_aot_retarget_module (gpointer key, gpointer value, gpointer user_data)
{
	MonoAotModule *amodule = (MonoAotModule*)value;
	SmapinxGotRetarget *r = (SmapinxGotRetarget*)user_data;
	if (!amodule || !amodule->got)
		return;
	gpointer *got = (gpointer*)amodule->got;
	guint32 n = amodule->info.got_size / sizeof (gpointer); // bytes; includes the PLT slots
	for (guint32 i = 0; i < n; i++) {
		if (got [i] == r->old_code) {
			got [i] = r->new_code;
			r->count++;
		}
	}
}
// SMAPI-NX: AOT code address of a non-generic method without loading it (static AOT fills amodule->methods at init)
gpointer smapinx_aot_peek_method (MonoMethod *method);
gpointer
smapinx_aot_peek_method (MonoMethod *method)
{
	MonoImage *image = m_class_get_image (method->klass);
	MonoAotModule *amodule = image->aot_module;
	if (!amodule || amodule == AOT_MODULE_NOT_FOUND || !amodule->methods)
		return NULL;
	if (method->is_inflated || method->wrapper_type != MONO_WRAPPER_NONE || mono_method_check_context_used (method) || method->is_generic || mono_class_is_gtd (method->klass))
		return NULL;
	guint32 index = mono_metadata_token_index (method->token) - 1;
	if (index >= amodule->info.nmethods || amodule->methods [index] == GINT_TO_POINTER (-1))
		return NULL;
	return MINI_ADDR_TO_FTNPTR ((guint8*)amodule->methods [index]);
}

int
smapinx_aot_retarget (gpointer old_code, gpointer new_code)
{
	SmapinxGotRetarget r = { old_code, new_code, 0 };
	mono_aot_lock ();
	if (aot_modules)
		g_hash_table_foreach (aot_modules, smapinx_aot_retarget_module, &r);
	mono_aot_unlock ();
	return r.count;
}

gpointer
mono_aot_plt_resolve (gpointer aot_module, host_mgreg_t *regs, guint8 *code, MonoError *error)
{
#ifdef MONO_ARCH_AOT_SUPPORTED''', 'SMAPI-NX: replace an already resolved code address')

patch('src/mono/mono/mini/interp/transform.c',
'''	if (method->iflags & METHOD_IMPL_ATTRIBUTE_RUNTIME) // SMAPI-NX: runtime-implemented
		return FALSE;''',
'''	if (method->iflags & METHOD_IMPL_ATTRIBUTE_RUNTIME) // SMAPI-NX: runtime-implemented
		return FALSE;
	{ // SMAPI-NX: redirected methods stay in the interpreter
		extern gboolean smapinx_is_redirected (MonoMethod *m);
		if (smapinx_is_redirected (method))
			return FALSE;
	}''', 'SMAPI-NX: redirected methods stay in the interpreter')

patch('src/mono/mono/mini/interp/interp.c',
'''	gpointer addr = mono_jit_compile_method_jit_only (method, error);
	return_if_nok (error);
	g_assert (addr);''',
'''	gpointer addr;
	{ // SMAPI-NX: a redirected method is called through its interpreter entry
		extern gboolean smapinx_is_redirected (MonoMethod *m);
		if (smapinx_is_redirected (method))
			addr = mini_get_interp_callbacks ()->create_method_pointer (method, TRUE, error);
		else
			addr = mono_jit_compile_method_jit_only (method, error);
	}
	return_if_nok (error);
	g_assert (addr);''', 'SMAPI-NX: a redirected method is called through')

# 12. AOT compiler (libnx target): keep each module's method address table (a table of `b` instructions) in .text next
#     to its code. In .data.rel.ro it lands after ALL modules' code, out of the +-128 MB branch range once the
#     launcher links more than ~128 MB of AOT code (R_AARCH64_CALL26 "relocation truncated to fit").
patch('src/mono/mono/mini/aot-compiler.c',
'''	sprintf (symbol, "method_addresses");
	if (acfg->flags & MONO_AOT_FILE_FLAG_CODE_EXEC_ONLY) {
		/* Emit the method address table as a table of pointers */
		emit_section_change (acfg, ".data", 0);
	} else {
		emit_section_change (acfg, RODATA_REL_SECT, !!is_func);
	}''',
'''	sprintf (symbol, "method_addresses");
	if (acfg->flags & MONO_AOT_FILE_FLAG_CODE_EXEC_ONLY) {
		/* Emit the method address table as a table of pointers */
		emit_section_change (acfg, ".data", 0);
	} else {
#ifdef TARGET_LIBNX
		emit_section_change (acfg, ".text", 0); // SMAPI-NX: branch table stays in range of its code
#else
		emit_section_change (acfg, RODATA_REL_SECT, !!is_func);
#endif
	}''', 'SMAPI-NX: branch table stays in range')

# 13. smapinx_aot_redirect is called from a foreign icall (the thread is in GC-safe/BLOCKING state there): switch to
#     GC-unsafe mode around the runtime work (coop mutexes, class/vtable walks).
patch('src/mono/mono/mini/mini-runtime.c',
'''gpointer smapinx_aot_redirect (MonoMethod *m, int *count);
gpointer
smapinx_aot_redirect (MonoMethod *m, int *count)
{''',
'''static gpointer smapinx_aot_redirect_internal (MonoMethod *m, int *count);
gpointer smapinx_aot_redirect (MonoMethod *m, int *count);
gpointer
smapinx_aot_redirect (MonoMethod *m, int *count) // SMAPI-NX: GC-unsafe wrapper
{
	gpointer res;
	MONO_ENTER_GC_UNSAFE;
	res = smapinx_aot_redirect_internal (m, count);
	MONO_EXIT_GC_UNSAFE;
	return res;
}

static gpointer
smapinx_aot_redirect_internal (MonoMethod *m, int *count)
{''', 'SMAPI-NX: GC-unsafe wrapper')

# 14. Mixed mode: an AOT module that doesn't match its assembly (other game/SMAPI/mod version than it was compiled
#     from) or whose dependency is out of date is skipped; the interpreter runs that assembly. Full AOT aborts here.
patch('src/mono/mono/mini/aot-runtime.c',
'''	if (!usable) {
		if (mono_aot_only) {
			g_error ("Failed to load AOT module '%s' while running in aot-only mode: %s.\\n", found_aot_name, msg);''',
'''	if (!usable) {
		if (mono_aot_only && mono_aot_mode == MONO_AOT_MODE_INTERP) { // SMAPI-NX: mixed mode falls back to the interpreter
			g_warning ("SMAPI-NX: AOT module '%s' not used (%s); interpreting it", found_aot_name, msg);
		} else if (mono_aot_only) {
			g_error ("Failed to load AOT module '%s' while running in aot-only mode: %s.\\n", found_aot_name, msg);''',
'SMAPI-NX: mixed mode falls back to the interpreter')
patch('src/mono/mono/mini/aot-runtime.c',
'''		if (mono_aot_only && (mono_aot_mode != MONO_AOT_MODE_LLVMONLY_INTERP))
			g_error ("Failed to load AOT module '%s' while running in aot-only mode because a dependency cannot be found or it is out of date.\\n", found_aot_name);''',
'''		if (mono_aot_only && (mono_aot_mode == MONO_AOT_MODE_INTERP)) // SMAPI-NX: out-of-date dependency in mixed mode
			g_warning ("SMAPI-NX: AOT module '%s' not used (a dependency is out of date); interpreting it", found_aot_name);
		else if (mono_aot_only && (mono_aot_mode != MONO_AOT_MODE_LLVMONLY_INTERP))
			g_error ("Failed to load AOT module '%s' while running in aot-only mode because a dependency cannot be found or it is out of date.\\n", found_aot_name);''',
'SMAPI-NX: out-of-date dependency in mixed mode')

# 15. Mixed mode: let interpreted code call AOT code of generic instances (jit_call). Upstream excludes inflated
#     methods outside llvm-only mode, so one interpreted frame (a Harmony patch, a lambda, a generic virtual call
#     that landed in the interpreter) made every generic callee below it run in the interpreter, even though the AOT
#     modules contain the instance or its shared version (e.g. Dictionary<string, X>, Content Patcher's
#     EditDataPatch.Edit<Dictionary<string,string>>). Shared code gets a static rgctx trampoline; gsharedvt code and
#     methods without AOT code stay in the interpreter. SMAPINX_NO_GENERIC_JITCALL=1 restores upstream behaviour.
patch('src/mono/mono/mini/mini-runtime.c',
'''	if (!is_llvm_only && method->is_inflated)
		return FALSE;''',
'''	if (!is_llvm_only && method->is_inflated) { // SMAPI-NX: generic instances allowed (checked in mono_interp_jit_call_supported)
		static int smapinx_generic_jitcall = -1;
		if (smapinx_generic_jitcall < 0)
			smapinx_generic_jitcall = g_getenv ("SMAPINX_NO_GENERIC_JITCALL") ? 0 : 1;
		if (!smapinx_generic_jitcall || method->is_generic || mono_class_is_gtd (method->klass))
			return FALSE;
	}''',
'SMAPI-NX: generic instances allowed')
patch('src/mono/mono/mini/interp/transform.c',
'''		gpointer addr = mono_aot_get_method (method, error);
		if (addr && is_ok (error)) {
			MonoAotMethodFlags flags = mono_aot_get_method_flags (addr);
			if (!(flags & MONO_AOT_METHOD_FLAG_INTERP_ENTRY_ONLY)) {''',
'''		gpointer addr = mono_aot_get_method (method, error);
		if (addr && is_ok (error) && method->is_inflated) { // SMAPI-NX: generic instance: only normal or shared code, not gsharedvt
			MonoJitInfo *gji = mini_jit_info_table_find (addr);
			if (!gji || mini_jit_info_is_gsharedvt (gji) || (mono_aot_get_method_flags (addr) & MONO_AOT_METHOD_FLAG_GSHAREDVT_VARIABLE))
				addr = NULL;
		}
		if (addr && is_ok (error)) {
			MonoAotMethodFlags flags = mono_aot_get_method_flags (addr);
			if (!(flags & MONO_AOT_METHOD_FLAG_INTERP_ENTRY_ONLY)) {''',
'SMAPI-NX: generic instance: only normal or shared code')
patch('src/mono/mono/mini/interp/interp.c',
'''		else
			addr = mono_jit_compile_method_jit_only (method, error);
	}
	return_if_nok (error);
	g_assert (addr);''',
'''		else
			addr = mono_jit_compile_method_jit_only (method, error);
	}
	return_if_nok (error);
	g_assert (addr);
	if (method->is_inflated && !mono_llvm_only) { // SMAPI-NX: shared generic code needs its rgctx argument
		MonoJitInfo *gji = mini_jit_info_table_find (addr);
		if (gji && mono_jit_info_get_generic_sharing_context (gji) && mono_method_needs_static_rgctx_invoke (method, TRUE))
			addr = mono_create_static_rgctx_trampoline (method, addr);
	}''',
'SMAPI-NX: shared generic code needs its rgctx argument')

# 16. Interpreter entry profiler (enabled by the file /switch/smapi-nx/interpprof): time spent in code that native code
#     calls into the interpreter (AOT -> interp transitions), per method. Shows which interpreted code is hot.
_p = 'src/mono/mono/mini/interp/interp.c'
_s = io.open(_p, encoding='utf-8').read()
if 'smapinx_interp_prof_begin' not in _s:
    _old = '\tmono_interp_exec_method (&frame, context, NULL);'
    assert _s.count(_old) >= 3, 'interp entry pattern'
    _s = _s.replace(_old, '\t{ // SMAPI-NX: interpreter entry profiler\n\t\textern guint64 smapinx_interp_prof_begin (void); extern void smapinx_interp_prof_end (void *imethod, guint64 t0);\n\t\tguint64 smapinx_t0 = smapinx_interp_prof_begin ();\n\t\tmono_interp_exec_method (&frame, context, NULL);\n\t\tif (smapinx_t0) smapinx_interp_prof_end (frame.imethod, smapinx_t0);\n\t}')
    io.open(_p, 'w', encoding='utf-8').write(_s)
    print('patched:', _p, '(entry profiler)')
else:
    print('already patched:', _p, '(entry profiler)')

# 17. Native-original stubs: SmapiNx.Boot replaces the copied original body of a Harmony replacement (prefix/postfix
#     patches without transpilers) with a call to a stub DynamicMethod; the interpreter calls the stub through jit_call
#     with the address of the original method's AOT code. The patched method's own body then runs as native code
#     instead of in the interpreter.
patch('src/mono/mono/mini/interp/transform.c',
'''	if (!mono_jit_call_can_be_supported_by_interp (method, sig, mono_llvm_only))
		return FALSE;
	if (method->iflags & METHOD_IMPL_ATTRIBUTE_RUNTIME) // SMAPI-NX: runtime-implemented''',
'''	{ // SMAPI-NX: native-original stub (always called through jit_call)
		extern gpointer smapinx_native_stub_addr (MonoMethod *m);
		if (smapinx_native_stub_addr (method)) {
			ERROR_DECL (werror);
			MonoMethod *wrapper = mini_get_gsharedvt_out_sig_wrapper (mono_method_signature_internal (method));
			gpointer waddr = mono_jit_compile_method_jit_only (wrapper, werror);
			gboolean ok = waddr && is_ok (werror);
			mono_error_cleanup (werror);
			return ok;
		}
	}
	if (!mono_jit_call_can_be_supported_by_interp (method, sig, mono_llvm_only))
		return FALSE;
	if (method->iflags & METHOD_IMPL_ATTRIBUTE_RUNTIME) // SMAPI-NX: runtime-implemented''',
'SMAPI-NX: native-original stub (always called')
patch('src/mono/mono/mini/interp/interp.c',
'''		extern gboolean smapinx_is_redirected (MonoMethod *m);
		if (smapinx_is_redirected (method))
			addr = mini_get_interp_callbacks ()->create_method_pointer (method, TRUE, error);''',
'''		extern gboolean smapinx_is_redirected (MonoMethod *m);
		extern gpointer smapinx_native_stub_addr (MonoMethod *m);
		gpointer stub_addr = smapinx_native_stub_addr (method); // SMAPI-NX: native-original stub -> original AOT code
		if (stub_addr)
			addr = stub_addr;
		else if (smapinx_is_redirected (method))
			addr = mini_get_interp_callbacks ()->create_method_pointer (method, TRUE, error);''',
'SMAPI-NX: native-original stub -> original AOT code')
patch('src/mono/mono/mini/interp/transform.c',
'''	MonoMethodHeaderSummary header;

	if (td->disable_inlining)
		return FALSE;
''',
'''	MonoMethodHeaderSummary header;

	if (td->disable_inlining)
		return FALSE;
	{ // SMAPI-NX: never inline a native-original stub (its IL is only a placeholder)
		extern gpointer smapinx_native_stub_addr (MonoMethod *m);
		if (smapinx_native_stub_addr (method))
			return FALSE;
	}
''',
'SMAPI-NX: never inline a native-original stub')

# 18. Weak defaults for the launcher hooks of patches 16/17, so builds without the SMAPI-NX launcher (the AOT cross
#     compiler links the runtime too) still link. The launcher's definitions replace them.
_p = 'src/mono/mono/mini/mini-runtime.c'
_s = io.open(_p, encoding='utf-8').read()
if 'SMAPI-NX: weak hook defaults' not in _s:
    _s += '''

/* SMAPI-NX: weak hook defaults (the launcher defines the real ones) */
__attribute__((weak)) gpointer smapinx_native_stub_addr (MonoMethod *m) { (void)m; return NULL; }
__attribute__((weak)) guint64 smapinx_interp_prof_begin (void) { return 0; }
__attribute__((weak)) void smapinx_interp_prof_end (void *imethod, guint64 t0) { (void)imethod; (void)t0; }
'''
    io.open(_p, 'w', encoding='utf-8').write(_s)
    print('patched:', _p, '(weak hooks)')

# 19. LLVM AOT for the Switch: static modules are linked into a PIE (NRO), so LLVM code must be position independent.
patch('src/mono/mono/mini/aot-compiler.c',
'''	if (acfg->aot_opts.static_link)
		g_string_append_printf (acfg->llc_args, " -relocation-model=static");
	else
		g_string_append_printf (acfg->llc_args, " -relocation-model=pic");''',
'''	if (acfg->aot_opts.static_link && !g_getenv ("SMAPINX_LLVM_PIC")) // SMAPI-NX: PIE executable on Switch
		g_string_append_printf (acfg->llc_args, " -relocation-model=static");
	else
		g_string_append_printf (acfg->llc_args, " -relocation-model=pic");''',
'SMAPI-NX: PIE executable on Switch')

# 15. JIT mode (launcher file /switch/smapi-nx/jit sets SMAPINX_JIT=1, MONO_AOT_MODE_NORMAL; libnx JIT from patch_jit.py):
#     a) accept the turbo's full-AOT images in normal (JIT) mode;
#     b) smapinx_jit_redirect: Harmony replacement JIT-compiled, AOT slots / vtables retargeted to it, an already
#        JIT-compiled original gets a branch to it; c) later compiles of the original return the replacement's code.
patch('src/mono/mono/mini/aot-runtime.c',
'''	if (!mono_aot_only && full_aot) {''',
'''	if (!mono_aot_only && full_aot && !g_hasenv ("SMAPINX_JIT")) { // SMAPI-NX: JIT mode uses the full-AOT turbo images''',
'SMAPI-NX: JIT mode uses the full-AOT')

patch('src/mono/mono/mini/mini-runtime.c',
'''	if (!use_interp && mono_interp_only_classes) {''',
'''	if (!use_interp && !mono_use_interpreter) { // SMAPI-NX: JIT-mode redirect (also jit_only: PLT/trampoline resolution)
		extern gpointer smapinx_jit_redirect_code (MonoMethod *m);
		gpointer rc = smapinx_jit_redirect_code (method);
		if (rc)
			return rc;
	}
	if (!use_interp && mono_interp_only_classes) {''',
'SMAPI-NX: JIT-mode redirect')

patch('src/mono/mono/mini/mini-runtime.c',
'''static gboolean
smapinx_dump_frame (MonoStackFrameInfo *frame, MonoContext *ctx, gpointer data)''',
'''// SMAPI-NX: JIT mode redirect (orig -> JIT code of the Harmony replacement)
static GHashTable *smapinx_jit_codes;

gpointer smapinx_jit_redirect_code (MonoMethod *m);
gpointer
smapinx_jit_redirect_code (MonoMethod *m)
{
	gpointer res = NULL;
	if (G_LIKELY (mono_atomic_load_i32 (&smapinx_redirected_count) == 0) || !smapinx_jit_codes)
		return NULL;
	mono_os_mutex_lock (&smapinx_redirected_lock);
	res = g_hash_table_lookup (smapinx_jit_codes, m);
	mono_os_mutex_unlock (&smapinx_redirected_lock);
	return res;
}

static int
smapinx_retarget_all (gpointer old_code, gpointer new_code)
{
	int n = smapinx_aot_retarget (old_code, new_code);
	SmapinxRetarget r = { old_code, new_code, 0 };
	GPtrArray *assemblies = mono_alc_get_all_loaded_assemblies ();
	for (guint i = 0; i < assemblies->len; i++) {
		MonoImage *image = mono_assembly_get_image_internal ((MonoAssembly*)g_ptr_array_index (assemblies, i));
		if (!image)
			continue;
		mono_image_lock (image);
		mono_internal_hash_table_apply (&image->class_cache, smapinx_retarget_class, &r);
		mono_image_unlock (image);
	}
	g_ptr_array_free (assemblies, TRUE);
	return n + r.count;
}

static void
smapinx_write_branch (gpointer at, gpointer target)
{
	// ldr x16, #8 ; br x16 ; .quad target
	guint32 *w = (guint32*)mono_codeman_enable_write_ex (at, "smapinx_jit_redirect");
	w [0] = 0x58000050;
	w [1] = 0xd61f0200;
	*(gpointer*)(w + 2) = target;
	mono_codeman_disable_write_ex (w, "smapinx_jit_redirect");
	mono_arch_flush_icache ((guint8*)at, 16);
}

gpointer smapinx_jit_redirect (MonoMethod *orig, MonoMethod *repl, int *count);
gpointer
smapinx_jit_redirect (MonoMethod *orig, MonoMethod *repl, int *count)
{
	ERROR_DECL (error);
	*count = 0;
	// make sure the shared table and lock exist (same init as smapinx_aot_redirect)
	if (!smapinx_redirected) {
		static gint32 init_state;
		if (mono_atomic_cas_i32 (&init_state, 1, 0) == 0) {
			mono_os_mutex_init (&smapinx_redirected_lock);
			smapinx_redirected = g_hash_table_new (NULL, NULL);
			smapinx_jit_codes = g_hash_table_new (NULL, NULL);
			mono_memory_barrier ();
			mono_atomic_store_i32 (&init_state, 2);
		}
		while (mono_atomic_load_i32 (&init_state) != 2)
			mono_thread_info_yield ();
	}
	if (!smapinx_jit_codes) {
		mono_os_mutex_lock (&smapinx_redirected_lock);
		if (!smapinx_jit_codes)
			smapinx_jit_codes = g_hash_table_new (NULL, NULL);
		mono_os_mutex_unlock (&smapinx_redirected_lock);
	}
	gpointer code = mono_jit_compile_method (repl, error);
	if (!code || !is_ok (error)) {
		g_warning ("SMAPI-NX: JIT redirect: replacement failed to compile: %s", mono_error_get_message (error));
		mono_error_cleanup (error);
		return NULL;
	}
	gpointer prev = smapinx_jit_redirect_code (orig);
	gpointer aot_code = NULL, jit_code = NULL;
	if (!prev) {
		extern gpointer smapinx_aot_peek_method (MonoMethod *method);
		aot_code = smapinx_aot_peek_method (orig);
		if (!aot_code)
			jit_code = mono_jit_find_compiled_method_with_jit_info (orig, NULL);
	}
	mono_os_mutex_lock (&smapinx_redirected_lock);
	g_hash_table_insert (smapinx_redirected, orig, orig);
	g_hash_table_insert (smapinx_jit_codes, orig, code);
	mono_os_mutex_unlock (&smapinx_redirected_lock);
	mono_atomic_inc_i32 (&smapinx_redirected_count);
	if (prev && prev != code) {
		// repatch (Harmony re-generates the replacement): slots and branches that lead to the old replacement
		*count += smapinx_retarget_all (prev, code);
		smapinx_write_branch (prev, code);
	} else if (aot_code) {
		*count += smapinx_retarget_all (aot_code, code);
	} else if (jit_code && jit_code != code) {
		smapinx_write_branch (jit_code, code);
		*count += 1;
	}
	return code;
}

static gboolean
smapinx_dump_frame (MonoStackFrameInfo *frame, MonoContext *ctx, gpointer data)''',
'SMAPI-NX: JIT mode redirect (orig')

# 16. Redirected methods get no AOT code from token / vtable lookups either (vtable slots are filled through
#     mono_aot_get_method_from_token, which only has the token): the slot then gets a trampoline → compile path → redirect.
patch('src/mono/mono/mini/mini-runtime.c',
'''gboolean smapinx_is_redirected (MonoMethod *m);
gboolean
smapinx_is_redirected (MonoMethod *m)
{''',
'''gboolean smapinx_any_redirected (void); // SMAPI-NX: any redirected method
gboolean
smapinx_any_redirected (void)
{
	return mono_atomic_load_i32 (&smapinx_redirected_count) != 0;
}

gboolean smapinx_is_redirected (MonoMethod *m);
gboolean
smapinx_is_redirected (MonoMethod *m)
{''', 'SMAPI-NX: any redirected method')
s = io.open('src/mono/mono/mini/aot-runtime.c', encoding='utf-8').read()
if 'SMAPI-NX: redirected token' not in s:
    old = '''mono_aot_get_method_from_token (MonoImage *image, guint32 token, MonoError *error)
{'''
    new = old + '''
	{ // SMAPI-NX: redirected token
		extern gboolean smapinx_any_redirected (void);
		extern gboolean smapinx_is_redirected (MonoMethod *m);
		if (smapinx_any_redirected () && mono_metadata_token_table (token) == MONO_TABLE_METHOD) {
			ERROR_DECL (rerr);
			MonoMethod *rm = mono_get_method_checked (image, token, NULL, NULL, rerr);
			mono_error_cleanup (rerr);
			if (rm && smapinx_is_redirected (rm))
				return NULL;
		}
	}'''
    assert s.count(old) >= 1, 'from_token not found'
    s = s.replace(old, new)  # both definitions (with and without DISABLE_AOT)
    io.open('src/mono/mono/mini/aot-runtime.c', 'w', encoding='utf-8').write(s)
    print('patched: aot-runtime.c (redirected token)')

# 17. JIT mode: delegates made by JIT code with the inline ctor (handle_delegate_ctor) copy invoke_impl from a delegate
#     trampoline info where it is still NULL; JIT callers handle that, AOT code calls [invoke_impl] directly → PC 0.
#     In JIT mode use the regular ctor (mono_delegate_ctor sets invoke_impl to the delegate trampoline).
import re as _re
_p = 'src/mono/mono/mini/method-to-ir.c'
_s = io.open(_p, encoding='utf-8').read()
if 'SMAPI-NX: no inline delegate ctor' not in _s:
    _m = _re.search(r'\nhandle_delegate_ctor \([^)]*\)\n\{\n', _s)
    assert _m, 'handle_delegate_ctor not found'
    _s = _s[:_m.end()] + '\tif (g_hasenv ("SMAPINX_JIT")) // SMAPI-NX: no inline delegate ctor (AOT callers need invoke_impl)\n\t\treturn NULL;\n' + _s[_m.end():]
    io.open(_p, 'w', encoding='utf-8').write(_s)
    print('patched:', _p)
