// SMAPI-NX launcher, based on mono-nx native/interpreter/source/main.c (MIT, exelix11).
#include "core.h"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>
#include <sys/stat.h>
#include <switch.h>

extern void smapinx_register_icalls(void);
extern void smapinx_register_dl(void);

// AOT modules are registered by smapinx_aot_register() from a generated file linked into turbo/AOT builds
// (aot_register.c, see wsl/gen_aot_register.sh). Weak: plain builds run everything in the interpreter.
extern int smapinx_aot_register(void) __attribute__((weak));
extern const char *mono_interp_opts_string; // mono interp.c, read by mono_ee_interp_init

int main(int argc, char *argv[])
{
    // Needed when using minimal ICU data to reduce the size of the binary.
    //setenv("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT", "1", 1);

    // PC game data (saves, config, error logs) under the SMAPI-NX folder.
    setenv("HOME", "/switch/smapi-nx/home", 0);
    setenv("XDG_CONFIG_HOME", "/switch/smapi-nx/home/.config", 0);
    setenv("XDG_DATA_HOME", "/switch/smapi-nx/home/.local/share", 0);
    setenv("TMPDIR", "/tmp", 0);
    mkdir("/tmp", 0777); // Harmony/MonoMod and the BCL expect a temp folder
    mkdir("/switch/smapi-nx/home", 0777);
    setenv("SMAPI_NX", "1", 1);
    // CPU boost (1785 MHz) while the game starts; SmapiNx.Boot turns it off once the game is idle. File no-boost: off.
    { FILE *nb = fopen("/switch/smapi-nx/game/no-boost", "r"); if (nb) fclose(nb); else appletSetCpuBoostMode(ApmCpuBoostMode_FastLoad); }
    // GC: concurrent marking of the old generation on the background cores (shorter pauses), and a 32 MB nursery: one
    // collection per ~15 s of play instead of one per 2 s, each of which could cost a frame. The nursery must be aligned
    // to its size, see heap.c. Override with MONO_GC_PARAMS (mono-options.txt).
    setenv("MONO_GC_PARAMS", "major=marksweep-conc,nursery-size=32m", 0);
    // Harmony/MonoMod: generate replacements as DynamicMethods. mono exempts them from access checks;
    // Cecil-generated DMD assemblies fail on protected members (mono ignores IgnoresAccessChecksTo there).
    setenv("MONOMOD_DMDType", "dynamicmethod", 0);

    // The window size (1280x720 handheld, 1920x1080 docked) is set by SDL when SmapiNx.Boot creates the game window.

    // Stardew + SMAPI needs most of the console's memory: applet mode (album / hbmenu without title takeover)
    // only has ~400 MB.
    {
        AppletType type = appletGetAppletType();
        if (type != AppletType_Application && type != AppletType_SystemApplication && access("/switch/smapi-nx/allow-applet", F_OK) != 0)
        {
            fatal_error("SMAPI-NX needs full memory. Start it with title takeover: hold R while launching any game, then pick smapi_nx in the Homebrew Menu. (Applet mode from the album is not enough.)");
            return 1;
        }
    }

    // Self-contained install (/switch/smapi-nx/config.ini + /switch/smapi-nx/mono) or a shared mono-nx /mono install.
    const char *config_path = access("/switch/smapi-nx/config.ini", F_OK) == 0 ? "/switch/smapi-nx/config.ini" : CONFIG_INI_PATH;
    if (!application_initialize(config_path))
        return 1;

    MonoDomain *domain = NULL;

    if (smapinx_aot_register && access("/switch/smapi-nx/no-aot", F_OK) != 0)
    {
        int n = smapinx_aot_register();
        extern int smapinx_jit_mode;
        if (access("/switch/smapi-nx/jit", F_OK) == 0) {
            // SMAPI-NX: AOT + ARM64 JIT (libnx JIT memory, patch_jit.py from zxkzxx/mono-nx) instead of the interpreter
            smapinx_jit_mode = 1;
            setenv("SMAPINX_JIT", "1", 1);
            mono_jit_set_aot_mode(MONO_AOT_MODE_NORMAL);
            io_debugf("AOT: JIT mode, %d precompiled modules + ARM64 JIT", n);
        } else {
            mono_jit_set_aot_mode(MONO_AOT_MODE_INTERP);
            io_debugf("AOT: mixed mode, %d precompiled modules + interpreter", n);
        }
    }
    else
        mono_jit_set_aot_mode(MONO_AOT_MODE_INTERP_ONLY);

    application_configure_mono();
    smapinx_register_dl();

    // Extra mono runtime options, one per line (e.g. "--interp=-tiering"), for performance experiments.
    {
        static char lines[8][128];
        static char *options[8];
        int count = 0;
        FILE *f = fopen("/switch/smapi-nx/mono-options.txt", "r");
        if (f)
        {
            while (count < 8 && fgets(lines[count], sizeof(lines[count]), f))
            {
                lines[count][strcspn(lines[count], "\r\n")] = 0;
                if (strncmp(lines[count], "--interp=", 9) == 0)
                {
                    // not accepted by mono_jit_parse_options in embedding mode
                    static char interp_opts[128];
                    strcpy(interp_opts, lines[count] + 9);
                    mono_interp_opts_string = interp_opts;
                    io_debugf("mono interp options: %s", interp_opts);
                }
                else if (strchr(lines[count], '=') && lines[count][0] != '-')
                {
                    // environment variable for the runtime, e.g. MONO_LOG_LEVEL=debug
                    char *eq = strchr(lines[count], '=');
                    *eq = 0;
                    setenv(lines[count], eq + 1, 1);
                    io_debugf("env: %s=%s", lines[count], eq + 1);
                }
                else if (lines[count][0] == '-')
                {
                    options[count] = lines[count];
                    io_debugf("mono option: %s", lines[count]);
                    count++;
                }
            }
            fclose(f);
        }
        if (count > 0)
            mono_jit_parse_options(count, options);
    }

    // Runtime feature switches (AppContext). EventSource/EventPipe is not implemented on libnx: its initialization
    // throws NotImplementedException inside ArrayPoolEventSource's static constructor, which breaks AOT code.
    {
        extern int monovm_initialize(int propertyCount, const char **propertyKeys, const char **propertyValues);
        // Reflection: always use the runtime invoke path. The emitted (DynamicMethod) invoke stubs call AOT function
        // pointers with calli from interpreted code, which crashes in mixed mode.
        static const char *keys[] = { "System.Diagnostics.Tracing.EventSource.IsSupported", "System.Diagnostics.Metrics.Meter.IsSupported",
                                      "Switch.System.Reflection.ForceInterpretedInvoke" };
        static const char *values[] = { "false", "false", "true" };
        monovm_initialize(3, keys, values);
    }

    domain = mono_jit_init("smapi_nx");
    smapinx_register_icalls();
    {
        extern int smapinx_jit_mode;
        extern void smapinx_jit_profiler_install(void);
        if (domain && smapinx_jit_mode)
            smapinx_jit_profiler_install();  // JIT compile counts/time for the HITCH lines + learned warm list
    }
    if (!domain)
    {
        fatal_error("Failed to initialize mono domain\n");
        return 1;
    }

    char *launch_dll = io_strdup(argc > 1 ? argv[1] : g_config.default_assembly);
    if (!launch_dll)
    {
        fatal_error("No .dll was specified");
        return 1;
    }

    io_debugf("Loading assembly %s", launch_dll);
    application_chdir_to_assembly(launch_dll);

    MonoAssembly *assembly = mono_domain_assembly_open(domain, launch_dll);
    if (!assembly)
    {
        fatal_error("Failed to load assembly");
        return 1;
    }

    char *monoargs[] = {launch_dll};

    mono_jit_exec(domain, assembly, 1, monoargs);

    mono_jit_cleanup(domain);

    free(launch_dll);

    application_terminate();

    return 0;
}
