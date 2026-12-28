// SMAPI-NX boot: starts the user's PC Stardew Valley (StardewValley.Program.Main) on the Switch runtime.
// Lives in the game folder so AppContext.BaseDirectory/Content resolve like on PC.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;

static class Boot
{
    static TextWriter log;
    static readonly object logLock = new();

    internal static void Log(string s) => W(s);
    static bool sectionTimerOn, unpatchDone;
    // while playing the writer's own thread saves the lines (within 1 s): writing to the SD card takes ~7 ms per line
    static void W(string s)
    {
        string line = $"[{DateTime.Now:HH:mm:ss.fff}] {s}";
        try { lock (logLock) { log?.WriteLine(line); if (lastGameMode != 3) log?.Flush(); } } catch { }
        try { Console.WriteLine(line); } catch { }
    }

    // ---- MonoGame on Switch ----
    [DllImport("SDL2")] static extern int SDL_GL_SetAttribute(int attr, int value);
    const int SDL_GL_CONTEXT_MAJOR_VERSION = 17, SDL_GL_CONTEXT_MINOR_VERSION = 18, SDL_GL_CONTEXT_PROFILE_MASK = 21;
    const int SDL_GL_CONTEXT_PROFILE_COMPATIBILITY = 2;

    static Assembly monoGame;

    static readonly System.Collections.Generic.HashSet<string> SeenAsserts = new();

    /// <summary>Harmony prefix for DebugProvider.Fail: log each distinct assert once, without the stack trace the
    /// Debug BCL would build and print (XmlSerializer hits ~1000 asserts while loading a save).</summary>
    static void DropDebugWrite(string message) { }

    static bool QuietFail(string message, string detailMessage)
    {
        lock (SeenAsserts)
        {
            if (SeenAsserts.Add(message + "|" + detailMessage))
                W($"debug assert ignored (first time): {message} {detailMessage}");
        }
        return false;
    }

    static void PatchMonoGame(Assembly mg)
    {
        monoGame = mg;
        var h = new Harmony("smapi-nx.boot");
        var create = AccessTools.Method(mg.GetType("Microsoft.Xna.Framework.SdlGameWindow"), "CreateWindow");
        if (create != null)
            h.Patch(create, prefix: new HarmonyMethod(typeof(Boot), nameof(BeforeCreateWindow)), postfix: new HarmonyMethod(typeof(Boot), nameof(AfterCreateWindow)));
        else
            W("SdlGameWindow.CreateWindow not found");
        // FPS measurement: frames presented and game ticks per second, logged every 10 s
        h.Patch(AccessTools.Method(mg.GetType("Microsoft.Xna.Framework.Graphics.GraphicsDevice"), "Present", Type.EmptyTypes), prefix: new HarmonyMethod(typeof(Boot), nameof(BeforePresent)), postfix: new HarmonyMethod(typeof(Boot), nameof(CountPresent)));
        // per-frame time split: game update, draw (incl. present), present/swap alone
        var gameType = mg.GetType("Microsoft.Xna.Framework.Game");
        if (AccessTools.Method(gameType, "DoUpdate") is MethodInfo doUpdate)
            h.Patch(doUpdate, prefix: new HarmonyMethod(typeof(Boot), nameof(BeforeUpdate)), postfix: new HarmonyMethod(typeof(Boot), nameof(AfterUpdate)));
        if (AccessTools.Method(gameType, "DoDraw") is MethodInfo doDraw)
            h.Patch(doDraw, prefix: new HarmonyMethod(typeof(Boot), nameof(BeforeDraw)), postfix: new HarmonyMethod(typeof(Boot), nameof(AfterDraw)));
        h.Patch(AccessTools.Method(mg.GetType("Microsoft.Xna.Framework.Game"), "Tick"), postfix: new HarmonyMethod(typeof(Boot), nameof(CountTick)));
        var init = AccessTools.Method(mg.GetType("Microsoft.Xna.Framework.Game"), "DoInitialize");
        if (init != null)
            h.Patch(init, postfix: new HarmonyMethod(typeof(Boot), nameof(AfterGameInitialize)));
        if (Environment.GetEnvironmentVariable("SMAPINX_INPUTDIAG") == "1" || File.Exists(Path.Combine(AppContext.BaseDirectory, "inputdiag")))
            h.Patch(AccessTools.Method(mg.GetType("Microsoft.Xna.Framework.Game"), "Tick"), postfix: new HarmonyMethod(typeof(Boot), nameof(AfterTick)));
        var mouse = mg.GetType("Microsoft.Xna.Framework.Input.Mouse");
        h.Patch(AccessTools.Method(mouse, "PlatformGetState"), prefix: new HarmonyMethod(typeof(Boot), nameof(MouseGetStatePrefix)));
        h.Patch(AccessTools.Method(mouse, "PlatformSetPosition"), postfix: new HarmonyMethod(typeof(Boot), nameof(MouseSetPositionPostfix)));
        var apply = AccessTools.Method(mg.GetType("Microsoft.Xna.Framework.GraphicsDeviceManager"), "ApplyChanges");
        if (apply != null)
            h.Patch(apply, prefix: new HarmonyMethod(typeof(Boot), nameof(BeforeApplyChanges)));
        var setup = AccessTools.Method(mg.GetType("Microsoft.Xna.Framework.Graphics.GraphicsDevice"), "PlatformSetup");
        if (setup != null)
            h.Patch(setup, postfix: new HarmonyMethod(typeof(Boot), nameof(BeforePlatformSetup)));
        W($"MonoGame patched (CreateWindow {create != null}, PlatformSetup {setup != null})");
    }

    static void BeforeCreateWindow()
    {
        // devkitPro's SDL2 defaults to an OpenGL ES context; MonoGame DesktopGL needs desktop GL.
        int a = SDL_GL_SetAttribute(SDL_GL_CONTEXT_PROFILE_MASK, SDL_GL_CONTEXT_PROFILE_COMPATIBILITY);
        int b = SDL_GL_SetAttribute(SDL_GL_CONTEXT_MAJOR_VERSION, 3);
        int c = SDL_GL_SetAttribute(SDL_GL_CONTEXT_MINOR_VERSION, 0);
        W($"SDL GL attributes: compat 3.0 ({a},{b},{c})");
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SDL_DisplayMode { public uint format; public int w, h, refresh_rate; public IntPtr driverdata; }
    [DllImport("SDL2")] static extern int SDL_GetCurrentDisplayMode(int display, out SDL_DisplayMode mode);
    [DllImport("SDL2")] static extern int SDL_GetNumDisplayModes(int display);
    [DllImport("SDL2")] static extern int SDL_GetDisplayMode(int display, int index, out SDL_DisplayMode mode);
    [DllImport("SDL2")] static extern int SDL_SetWindowDisplayMode(IntPtr window, ref SDL_DisplayMode mode);
    [DllImport("SDL2")] static extern int SDL_SetWindowFullscreen(IntPtr window, uint flags);

    [DllImport("SDL2")] static extern void SDL_SetWindowSize(IntPtr window, int w, int h);
    [DllImport("SDL2")] static extern void SDL_SetWindowPosition(IntPtr window, int x, int y);
    [DllImport("SDL2")] static extern void SDL_GetWindowPosition(IntPtr window, out int x, out int y);
    [DllImport("SDL2")] static extern uint SDL_GetMouseState(out int x, out int y);

    // ---- virtual mouse cursor ----
    // Stardew moves the cursor for gamepad play via Mouse.SetPosition (SDL warp), which the Switch SDL
    // port doesn't apply; MonoGame also reads the global position. Keep a virtual cursor instead,
    // still following real (touch/USB mouse) movement.
    static int cursorX = 640, cursorY = 360, lastSdlX = int.MinValue, lastSdlY = int.MinValue;

    static bool MouseGetStatePrefix(Microsoft.Xna.Framework.GameWindow window, ref Microsoft.Xna.Framework.Input.MouseState __result)
    {
        uint b = SDL_GetMouseState(out int x, out int y);
        if (x != lastSdlX || y != lastSdlY)
        {
            if (lastSdlX != int.MinValue) { cursorX = x; cursorY = y; }
            lastSdlX = x; lastSdlY = y;
        }
        var old = (Microsoft.Xna.Framework.Input.MouseState)MouseStateField.GetValue(window);
        Microsoft.Xna.Framework.Input.ButtonState S(uint mask) => (b & mask) != 0 ? Microsoft.Xna.Framework.Input.ButtonState.Pressed : Microsoft.Xna.Framework.Input.ButtonState.Released;
        __result = new Microsoft.Xna.Framework.Input.MouseState(cursorX, cursorY, old.ScrollWheelValue, S(1), S(2), S(4), S(8), S(16), old.HorizontalScrollWheelValue);
        MouseStateField.SetValue(window, __result);
        return false;
    }

    static readonly FieldInfo MouseStateField = AccessTools.Field(typeof(Microsoft.Xna.Framework.GameWindow), "MouseState");

    static void MouseSetPositionPostfix(int x, int y) { cursorX = x; cursorY = y; }

    /// <summary>Render size, like the native Switch version: 1920x1080 docked, 1280x720 handheld. The game runs in an SDL
    /// window of exactly that size (SDL resizes the EGL surface with it); fullscreen mode isn't used because the Switch
    /// SDL port doesn't resize the surface for it. The file /switch/smapi-nx/force-720p keeps 1280x720 everywhere.</summary>
    public static int ScreenWidth = 1280, ScreenHeight = 720;
    static IntPtr windowHandle;
    static int dockedMode = -1, dockCheckTicks;
    static readonly bool Force720 = File.Exists("/switch/smapi-nx/force-720p");

    static void UpdateTargetSize()
    {
        int mode = 0;
        try { mode = SmapiNx.Runtime.InterpDetour.OperationMode(); } catch { }
        dockedMode = mode;
        bool hd = mode == 1 && !Force720;
        ScreenWidth = hd ? 1920 : 1280;
        ScreenHeight = hd ? 1080 : 720;
    }

    static void AfterCreateWindow(object __instance)
    {
        try
        {
            var handle = (IntPtr)AccessTools.Property(__instance.GetType(), "Handle").GetValue(__instance);
            UpdateTargetSize();
            SDL_SetWindowFullscreen(handle, 0);
            SDL_SetWindowSize(handle, ScreenWidth, ScreenHeight);
            SDL_SetWindowPosition(handle, 0, 0);
            windowHandle = handle;
            cursorX = ScreenWidth / 2;
            cursorY = ScreenHeight / 2;
            W($"window {ScreenWidth}x{ScreenHeight} ({(dockedMode == 1 ? "docked" : "handheld")}{(Force720 ? ", force-720p" : "")})");
        }
        catch (Exception ex) { W("window resize failed: " + ex.GetBaseException().Message); }
    }

    /// <summary>Dock/undock while running: resize the window; SDL rebuilds the surface and MonoGame/Stardew get the
    /// usual window-size-changed event.</summary>
    static void CheckDockChange()
    {
        if (windowHandle == IntPtr.Zero || ++dockCheckTicks < 30) return;
        dockCheckTicks = 0;
        // MonoGame centers the window on the 1920x1080 desktop mode when the game applies its window settings; on
        // Switch that offsets the picture (black bar, cut-off edge). Keep the window at 0,0.
        SDL_GetWindowPosition(windowHandle, out int wx, out int wy);
        if (wx != 0 || wy != 0)
            SDL_SetWindowPosition(windowHandle, 0, 0);
        int mode;
        try { mode = SmapiNx.Runtime.InterpDetour.OperationMode(); } catch { return; }
        if (mode == dockedMode) return;
        UpdateTargetSize();
        SDL_SetWindowSize(windowHandle, ScreenWidth, ScreenHeight);
        cursorX = Math.Min(cursorX, ScreenWidth - 1);
        cursorY = Math.Min(cursorY, ScreenHeight - 1);
        W($"{(mode == 1 ? "docked" : "handheld")}: window {ScreenWidth}x{ScreenHeight}");
    }

    /// <summary>Keep MonoGame at the surface size and out of SDL fullscreen (Stardew applies its own window mode).</summary>
    static void BeforeApplyChanges(object __instance)
    {
        var t = __instance.GetType();
        AccessTools.Property(t, "IsFullScreen").SetValue(__instance, false);
        AccessTools.Property(t, "PreferredBackBufferWidth").SetValue(__instance, ScreenWidth);
        AccessTools.Property(t, "PreferredBackBufferHeight").SetValue(__instance, ScreenHeight);
    }

    /// <summary>The Switch SDL port doesn't send SDL_CONTROLLERDEVICEADDED for pads present at start-up,
    /// so MonoGame never registers them. Register players 1 to 4 ourselves (on the game thread).</summary>
    static void AfterGameInitialize(object __instance)
    {
        try
        {
            var gp = monoGame.GetType("Microsoft.Xna.Framework.Input.GamePad");
            var pads = (System.Collections.IDictionary)AccessTools.Field(gp, "Gamepads").GetValue(null);
            // Match retail Switch Stardew Valley: A/B by label (Nintendo A = confirm, B = cancel),
            // while X/Y stay positional (Nintendo Y/left = use tool = Xbox X, Nintendo X/top = menu = Xbox Y).
            // SDL's built-in "Switch Controller" mapping is fully positional (a:b1, b:b0, x:b3, y:b2).
            int mapped = SDL_GameControllerAddMapping(SwitchPadMapping);
            W($"controller mapping (retail Switch layout): {mapped}");
            if (pads.Count == 0)
            {
                int joyCount = SDL_NumJoysticks();
                var addDevice = AccessTools.Method(gp, "AddDevice");
                for (int i = 0; i < joyCount && pads.Count < 4; i++)
                    if (SDL_IsGameController(i) != 0)
                        addDevice.Invoke(null, new object[] { i });
            }
            W($"gamepads registered: {pads.Count}");
        }
        catch (Exception e) { W("gamepad registration failed: " + e.GetBaseException().Message); }
    }

    [DllImport("SDL2")] static extern IntPtr SDL_JoystickOpen(int index);
    [DllImport("SDL2")] static extern int SDL_GameControllerAddMapping(string mapping);
    const string SwitchPadMapping = "000038f853776974636820436f6e7400,Switch Controller,a:b0,b:b1,x:b3,y:b2,back:b11,start:b10,"
        + "leftshoulder:b6,rightshoulder:b7,lefttrigger:b8,righttrigger:b9,leftstick:b4,rightstick:b5,"
        + "dpup:b13,dpdown:b15,dpleft:b12,dpright:b14,leftx:a0,lefty:a1,rightx:a2,righty:a3,";
    [DllImport("SDL2")] static extern IntPtr SDL_GameControllerMapping(IntPtr controller);
    [DllImport("SDL2")] static extern int SDL_JoystickNumButtons(IntPtr joy);
    [DllImport("SDL2")] static extern byte SDL_JoystickGetButton(IntPtr joy, int button);
    [DllImport("SDL2")] static extern short SDL_JoystickGetAxis(IntPtr joy, int axis);
    static IntPtr[] joys;
    static int ticks;
    static string lastInput = "";

    /// <summary>Input diagnostics on the game thread: which SDL joystick index sees buttons.</summary>
    static void AfterTick()
    {
        if (++ticks % 10 != 0)
            return;
        if (joys == null)
        {
            joys = new IntPtr[Math.Min(SDL_NumJoysticks(), 8)];
            for (int i = 0; i < joys.Length; i++)
                joys[i] = SDL_JoystickOpen(i);
        }
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < joys.Length; i++)
        {
            if (joys[i] == IntPtr.Zero) continue;
            for (int b = 0; b < SDL_JoystickNumButtons(joys[i]); b++)
                if (SDL_JoystickGetButton(joys[i], b) != 0) sb.Append($" j{i}b{b}");
            for (int a = 0; a < 4; a++)
            {
                short v = SDL_JoystickGetAxis(joys[i], a);
                if (Math.Abs((int)v) > 8000) sb.Append($" j{i}a{a}={v}");
            }
        }
        try
        {
            var gp = monoGame.GetType("Microsoft.Xna.Framework.Input.GamePad");
            object st = gp.GetMethod("GetState", new[] { typeof(int) }).Invoke(null, new object[] { 0 });
            var buttons = st.GetType().GetProperty("Buttons").GetValue(st).ToString();
            var dpad = st.GetType().GetProperty("DPad").GetValue(st).ToString();
            if (sb.Length > 0)
            {
                var g1 = AppDomain.CurrentDomain.GetAssemblies().First(a => a.GetName().Name == "Stardew Valley").GetType("StardewValley.Game1");
                object Member(Type t, object o, string n)
                {
                    const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
                    return t.GetField(n, all)?.GetValue(o) ?? t.GetProperty(n, all)?.GetValue(o);
                }
                var runnerType = g1.Assembly.GetType("StardewValley.GameRunner");
                object game1 = Member(runnerType, null, "instance");
                object opts = Member(g1, null, "options");
                sb.Append($" | active={(game1 as Microsoft.Xna.Framework.Game)?.IsActive} menu={Member(g1, null, "activeClickableMenu")?.GetType().Name} "
                    + $"gamepadControls={(opts == null ? "?" : Member(opts.GetType(), opts, "gamepadControls"))} mouse={cursorX},{cursorY}");
            }
            if (sb.Length > 0) sb.Append($" | mg connected={st.GetType().GetProperty("IsConnected").GetValue(st)} {buttons} {dpad} pkt={st.GetType().GetProperty("PacketNumber")?.GetValue(st)}");
        }
        catch (Exception e) { sb.Append(" | mg error " + e.GetBaseException().Message); }
        if (ticks == 300)
        {
            var pads = (System.Collections.IDictionary)AccessTools.Field(monoGame.GetType("Microsoft.Xna.Framework.Input.GamePad"), "Gamepads").GetValue(null);
            foreach (System.Collections.DictionaryEntry e in pads)
            {
                var dev = (IntPtr)AccessTools.Field(e.Value.GetType(), "Device").GetValue(e.Value);
                W($"pad {e.Key}: device {dev}, mapping {Marshal.PtrToStringAnsi(SDL_GameControllerMapping(dev))}");
            }
        }
        string now = sb.ToString();
        if (now != lastInput) { W($"input @tick {ticks}:{(now.Length == 0 ? " none" : now)}"); lastInput = now; }
    }

    static void LogLeftClick(object __instance, int x, int y)
    {
        var t = __instance.GetType();
        string F(string n) { try { return (AccessTools.Field(t, n)?.GetValue(__instance) ?? AccessTools.Property(t, n)?.GetValue(__instance))?.ToString() ?? "null"; } catch (Exception e) { return "err:" + e.GetBaseException().Message; } }
        string allow; try { allow = AccessTools.Method(t, "ShouldAllowInteraction")?.Invoke(__instance, null)?.ToString(); } catch (Exception e) { allow = "err:" + e.GetBaseException().Message; }
        W($"TitleMenu.receiveLeftClick({x},{y}) allow={allow} transitioning={F("isTransitioningButtons")} subMenu={F("subMenu")} titleInPosition={F("titleInPosition")} buttonsToShow={F("buttonsToShow")} showButtonsTimer={F("showButtonsTimer")} readyForClick? fadeFromWhite={F("fadeFromWhiteTimer")} logoSwipe={F("logoSwipeTimer")} quitTimer={F("quitTimer")}");
    }
    static Exception LogFinalizer(Exception __exception) { if (__exception != null) W("TitleMenu.receiveLeftClick threw: " + __exception); return __exception; }
    static void LogPadButton(object[] __args) => W($"TitleMenu.receiveGamePadButton({__args[0]})");
    static int menuUpdates;
    static void LogUpdateMenu() { if (++menuUpdates % 600 == 1) W($"Game1.updateActiveMenu called {menuUpdates}x"); }

    static void BeforePlatformSetup(object __instance)
    {
        try
        {
            var gl = __instance.GetType().Assembly.GetType("MonoGame.OpenGL.GL");
            var getString = AccessTools.Method(gl, "GetString");
            var names = getString.GetParameters()[0].ParameterType;
            foreach (var n in new[] { "Version", "Vendor", "Renderer" })
                W($"GL {n}: {getString.Invoke(null, new[] { Enum.Parse(names, n) })}");
        }
        catch (Exception e) { W("GL info failed: " + e.GetBaseException().Message); }
    }

    [DllImport("SDL2")] static extern int SDL_NumJoysticks();
    [DllImport("SDL2")] static extern IntPtr SDL_JoystickNameForIndex(int index);
    [DllImport("SDL2")] static extern int SDL_IsGameController(int index);
    [DllImport("SDL2")] static extern void SDL_GL_GetDrawableSize(IntPtr window, out int w, out int h);
    [DllImport("SDL2")] static extern void SDL_GetWindowSize(IntPtr window, out int w, out int h);

    /// <summary>Logs display/scaling state a few times while the game runs (SMAPINX_DIAG).</summary>
    /// <summary>Log the audio state (engine type, music, OpenAL controller) for sound debugging.</summary>
    [DllImport("openal")]
    static extern void alGetSourcei(uint source, int param, out int value);

    static void AudioDiag()
    {
        try
        {
            var game = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Stardew Valley");
            var mg = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "MonoGame.Framework");
            if (game == null || mg == null)
                return;
            var g1 = game.GetType("StardewValley.Game1");
            object engine = g1.GetField("audioEngine", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            object song = g1.GetField("currentSong", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            string songInfo = song == null ? "none" : $"{song.GetType().GetProperty("Name")?.GetValue(song)} playing={song.GetType().GetProperty("IsPlaying")?.GetValue(song)}";
            var ctl = mg.GetType("Microsoft.Xna.Framework.Audio.OpenALSoundController");
            // read the static field only: the Instance property would create the controller on this thread
            object inst = ctl?.GetField("_instance", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
            string ctlInfo = "no controller";
            if (inst != null)
            {
                var parts = new System.Collections.Generic.List<string>();
                foreach (var f in ctl.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    object v = f.GetValue(inst);
                    if (v is System.Collections.ICollection c) parts.Add($"{f.Name}={c.Count}");
                    else if (v is IntPtr ip) parts.Add($"{f.Name}=0x{ip.ToInt64():x}");
                    else if (v is bool || v is int || v is float || v is string) parts.Add($"{f.Name}={v}");
                }
                ctlInfo = string.Join(" ", parts);
                // playing state / offset of the sources in use (do they advance? = is the mixer running)
                if (ctl.GetField("inUseSourcesCollection", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(inst) is System.Collections.IEnumerable used)
                {
                    var states = new System.Collections.Generic.List<string>();
                    foreach (object src in used)
                    {
                        uint id = Convert.ToUInt32(src);
                        alGetSourcei(id, 0x1010, out int state);   // AL_SOURCE_STATE
                        alGetSourcei(id, 0x1025, out int offset);  // AL_SAMPLE_OFFSET
                        states.Add($"{id}:{(state == 0x1012 ? "play" : state == 0x1013 ? "pause" : state == 0x1014 ? "stop" : "init")}@{offset}");
                    }
                    ctlInfo += " sources[" + string.Join(" ", states) + "]";
                }
            }
            var se = mg.GetType("Microsoft.Xna.Framework.Audio.SoundEffect");
            object master = se?.GetProperty("MasterVolume")?.GetValue(null);
            W($"audio: engine={engine?.GetType().Name ?? "null"} song={songInfo} masterVolume={master} openal: {ctlInfo}");
        }
        catch (Exception e) { W("audio diag failed: " + e.GetBaseException().Message); }
    }

    static void StartMemoryLog()
    {
        new System.Threading.Thread(() =>
        {
            while (true)
            {
                try
                {
                    var (used, size, managed) = SmapiNx.Runtime.InterpDetour.GetHeapInfo();
                    var gc = GC.GetGCMemoryInfo();
                    SmapiNx.Runtime.InterpDetour.ThreadStats(out int spread, out int failed);
                    int gcs = GC.CollectionCount(0);
                    W($"memory: native {used >> 20}/{size >> 20} MB, managed heap {gc.HeapSizeBytes >> 20} MB (committed {gc.TotalCommittedBytes >> 20}, region {managed >> 20} MB), threads on background cores: {spread} ({failed} failed, {CoresText()}), GCs: {gcs}");
                }
                catch (Exception e) { W("memory log failed: " + e.GetBaseException().Message); return; }
                AudioDiag();
                System.Threading.Thread.Sleep(30000);
            }
        }) { IsBackground = true, Name = "smapi-nx memory log" }.Start();
    }

    static void StartDiagnostics(Assembly game)
    {
        var t = new System.Threading.Thread(() =>
        {
            foreach (int wait in new[] { 50, 30, 120, 180 })
            {
                System.Threading.Thread.Sleep(wait * 1000);
                try
                {
                    var g1 = game.GetType("StardewValley.Game1");
                    object Get(string name) => (object)g1.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null)
                        ?? g1.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
                    var gfx = Get("graphics");
                    var dev = gfx?.GetType().GetProperty("GraphicsDevice")?.GetValue(gfx);
                    var pp = dev?.GetType().GetProperty("PresentationParameters")?.GetValue(dev);
                    var window = Get("game1")?.GetType().GetProperty("Window")?.GetValue(Get("game1"));
                    IntPtr handle = window == null ? IntPtr.Zero : (IntPtr)window.GetType().GetProperty("Handle").GetValue(window);
                    int ww = 0, wh = 0, dw = 0, dh = 0;
                    if (handle != IntPtr.Zero) { SDL_GetWindowSize(handle, out ww, out wh); SDL_GL_GetDrawableSize(handle, out dw, out dh); }
                    W($"diag: window {ww}x{wh}, drawable {dw}x{dh}, clientBounds {window?.GetType().GetProperty("ClientBounds")?.GetValue(window)}, "
                      + $"backbuffer {pp?.GetType().GetProperty("BackBufferWidth")?.GetValue(pp)}x{pp?.GetType().GetProperty("BackBufferHeight")?.GetValue(pp)}, "
                      + $"preferred {gfx?.GetType().GetProperty("PreferredBackBufferWidth")?.GetValue(gfx)}x{gfx?.GetType().GetProperty("PreferredBackBufferHeight")?.GetValue(gfx)}, "
                      + $"fullscreen {gfx?.GetType().GetProperty("IsFullScreen")?.GetValue(gfx)}, viewport {Get("viewport")}, "
                      + $"zoom {Get("options")?.GetType().GetProperty("zoomLevel")?.GetValue(Get("options"))}, ui {Get("options")?.GetType().GetProperty("uiScale")?.GetValue(Get("options"))}");
                }
                catch (Exception e) { W("diag failed: " + e.GetBaseException().Message); }
                try
                {
                    int n = SDL_NumJoysticks();
                    string js = "";
                    for (int i = 0; i < n; i++)
                        js += $" [{i}: {Marshal.PtrToStringAnsi(SDL_JoystickNameForIndex(i))}, gc {SDL_IsGameController(i)}]";
                    // Don't call MonoGame's SDL delegates here: off the game thread they crash in mono-nx trampolines.
                    W($"input: sdl joysticks {n}{js}");
                }
                catch (Exception e) { W("input diag failed: " + e.GetBaseException().Message); }
            }
        }) { IsBackground = true, Name = "smapi-nx diag" };
        t.Start();
    }

    /// <summary>Test support: exit the process when the file 'smapi-nx-quit' appears in the game folder.</summary>
    static void StartQuitWatcher(string dir)
    {
        string path = Path.Combine(dir, "smapi-nx-quit");
        try { File.Delete(path); } catch { }
        new System.Threading.Thread(() =>
        {
            string dumpPath = Path.Combine(dir, "smapi-nx-dump");
            try { File.Delete(dumpPath); } catch { }
            // profiling: 'stacksample' file in the SD folder = dump all managed stacks every 3 s for the first 3 minutes
            bool sample = File.Exists("/switch/smapi-nx/stacksample");
            int samples = 0;
            while (!File.Exists(path))
            {
                System.Threading.Thread.Sleep(sample && samples < 60 ? 3000 : 2000);
                if (sample && samples < 60)
                {
                    samples++;
                    W($"stack sample {samples}");
                    try { SmapiNx.Runtime.InterpDetour.DumpThreads(); } catch (Exception e) { W("thread dump failed: " + e.Message); }
                    continue;
                }
                if (File.Exists(dumpPath))
                {
                    try { File.Delete(dumpPath); } catch { }
                    W("dump file found: dumping managed thread stacks to the debug output");
                    try { SmapiNx.Runtime.InterpDetour.DumpThreads(); } catch (Exception e) { W("thread dump failed: " + e.Message); }
                }
            }
            W("quit file found: exiting");
            try { File.Delete(path); } catch { }
            Environment.Exit(0);
        }) { IsBackground = true, Name = "smapi-nx quit watcher" }.Start();
    }

    /// <summary>Diagnostics: log the steps of the save loading path.</summary>
    static void TraceLoad(Assembly game)
    {
        var h = new Harmony("smapi-nx.loadtrace");
        var saveGame = game.GetType("StardewValley.SaveGame");
        void Trace(MethodBase m)
        {
            if (m == null) return;
            try
            {
                h.Patch(m, prefix: new HarmonyMethod(typeof(Boot), nameof(TraceEnter)), postfix: new HarmonyMethod(typeof(Boot), nameof(TraceExit)), finalizer: new HarmonyMethod(typeof(Boot), nameof(TraceError)));
                W($"loadtrace: {m.DeclaringType?.Name}.{m.Name}");
            }
            catch (Exception e) { W($"loadtrace: can't patch {m.DeclaringType?.Name}.{m.Name}: {e.GetBaseException().Message}"); }
        }
        Trace(AccessTools.Method(saveGame, "Load", new[] { typeof(string) }));
        foreach (var nested in saveGame.GetNestedTypes(BindingFlags.NonPublic).Where(t => t.Name.Contains("getLoadEnumerator")))
            Trace(AccessTools.Method(nested, "MoveNext"));
        var serializer = game.GetType("StardewValley.SaveSerialization.SaveSerializer");
        if (serializer != null)
            foreach (var m in serializer.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Where(m => m.Name.StartsWith("Deserialize") && !m.IsGenericMethodDefinition))
                Trace(m);
        Trace(AccessTools.Method(game.GetType("StardewValley.Game1"), "loadForNewGame"));
    }

    static void TraceEnter(MethodBase __originalMethod, object __instance)
    {
        string state = "";
        var f = __instance?.GetType().GetField("<>1__state", BindingFlags.Instance | BindingFlags.NonPublic);
        if (f != null) state = $" state={f.GetValue(__instance)}";
        W($"> {__originalMethod.DeclaringType?.Name}.{__originalMethod.Name}{state} [thread {Environment.CurrentManagedThreadId}]");
    }

    static void TraceExit(MethodBase __originalMethod, object __instance)
    {
        string state = "";
        var f = __instance?.GetType().GetField("<>1__state", BindingFlags.Instance | BindingFlags.NonPublic);
        if (f != null) state = $" state={f.GetValue(__instance)}";
        W($"< {__originalMethod.DeclaringType?.Name}.{__originalMethod.Name}{state}");
    }

    static Exception TraceError(MethodBase __originalMethod, Exception __exception)
    {
        if (__exception != null) W($"! {__originalMethod.DeclaringType?.Name}.{__originalMethod.Name}: {__exception}");
        return __exception;
    }

    static int presents, tickCount;
    static System.Diagnostics.Stopwatch fpsWatch;
    static string fpsContext = "";

    static long updStart, drawStart, presentStart, updTicks, drawTicks, presentTicks, lastTransforms, lastTransformMicros;
    static int lastGcs;
    static void BeforeUpdate() { HitchSnapshot(); updStart = System.Diagnostics.Stopwatch.GetTimestamp(); }
    static void AfterUpdate() { long d = System.Diagnostics.Stopwatch.GetTimestamp() - updStart; updTicks += d; HitchCheck("update", d); }
    static void BeforeDraw() { HitchSnapshot(); drawStart = System.Diagnostics.Stopwatch.GetTimestamp(); }
    static void AfterDraw() { long d = System.Diagnostics.Stopwatch.GetTimestamp() - drawStart; drawTicks += d; HitchCheck("draw", d); }

    // ---- frame hitches: an update or draw over 30 ms is logged with what happened during it ----
    static int hGc0, hGc1;
    static long hInterpCount, hInterpMicros, hAssets, hAssetTicks;
    static Func<long> assetLoads, assetLoadTicks;
    static Func<string> takeSlowAssets;
    static bool hitchInit;

    static void HitchSnapshot()
    {
        hGc0 = GC.CollectionCount(0);
        hGc1 = GC.CollectionCount(1);
        try { SmapiNx.Runtime.InterpDetour.InterpStats(out hInterpCount, out hInterpMicros); } catch { }
        if (!hitchInit)
        {
            hitchInit = true;
            try
            {
                Type t = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "StardewModdingAPI")?.GetType("StardewModdingAPI.Framework.ModLoading.SmapiNxAot");
                if (t != null)
                {
                    assetLoads = (Func<long>)Delegate.CreateDelegate(typeof(Func<long>), t.GetMethod("GetAssetLoads"));
                    assetLoadTicks = (Func<long>)Delegate.CreateDelegate(typeof(Func<long>), t.GetMethod("GetAssetLoadTicks"));
                    takeSlowAssets = (Func<string>)Delegate.CreateDelegate(typeof(Func<string>), t.GetMethod("TakeSlowAssets"));
                }
            }
            catch { }
        }
        if (assetLoads != null) { hAssets = assetLoads(); hAssetTicks = assetLoadTicks(); }
    }

    static void HitchCheck(string what, long ticks)
    {
        double ms = ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        if (ms < 30 || gameModeField == null)
            return;
        try
        {
            int gc0 = GC.CollectionCount(0) - hGc0, gc1 = GC.CollectionCount(1) - hGc1;
            SmapiNx.Runtime.InterpDetour.InterpStats(out long ic, out long im);
            string assets = "";
            if (assetLoads != null)
            {
                long n = assetLoads() - hAssets, at = assetLoadTicks() - hAssetTicks;
                if (n > 0)
                    assets = $", {n} asset loads {at * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0} ms [{takeSlowAssets()}]";
            }
            Type g1 = ((MemberInfo)gameModeField).DeclaringType;
            object menu = g1.GetField("activeClickableMenu", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
                ?? g1.GetProperty("activeClickableMenu", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            object loc = g1.GetProperty("currentLocation", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
                ?? g1.GetField("currentLocation", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            string locName = loc?.GetType().GetProperty("Name")?.GetValue(loc) as string;
            W($"HITCH {what} {ms:0} ms: GC {gc0}/{gc1} (minor/major), {CompileLabel} {ic - hInterpCount} methods {(im - hInterpMicros) / 1000} ms{assets}; location {locName}, menu {menu?.GetType().Name ?? "-"}");  // no GC.GetTotalMemory: it walks the heap, ~95 ms
        }
        catch (Exception e) { W("HITCH log failed: " + e.Message); }
    }
    static void BeforePresent() => presentStart = System.Diagnostics.Stopwatch.GetTimestamp();
    static void CountPresent()
    {
        presents++;
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        presentTicks += now - presentStart;
        // frames that missed their display slot (16.7 ms): how many, and how many of those had a garbage collection
        double ms = (now - lastPresent) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        int gcs = GC.CollectionCount(0);
        bool gc = gcs != presentGcs;
        if (lastPresent != 0 && ms > 25) { lateFrames++; if (gc) lateGcFrames++; lateMs += ms - 16.7; if (ms > worstFrame) worstFrame = ms; }
        if (gc && ms < 200) { gcFrames++; gcFrameMs += ms; }
        lastPresent = now; presentGcs = gcs;
    }
    static long lastPresent;
    static int presentGcs, lateFrames, lateGcFrames, gcFrames;
    static double lateMs, worstFrame, gcFrameMs;

    /// <summary>Where the frame time goes (logged with the fps line): game update, draw, present (GPU/swap), interpreter
    /// compile work (methods seen for the first time / tier-up) and garbage collections.</summary>
    static int perfLines;

    static string CoresText()
    {
        int info = SmapiNx.Runtime.InterpDetour.CoreInfo();
        return $"process core mask 0x{info & 0xFF:x}, background cores 1-{info >> 8}";
    }

    static string PerfLine()
    {
        double ms(long t, int n) => n == 0 ? 0 : t * 1000.0 / System.Diagnostics.Stopwatch.Frequency / n;
        string s = $"perf: update {ms(updTicks, Math.Max(tickCount, 1)):0.0} ms/tick, draw {ms(drawTicks, Math.Max(presents, 1)):0.0} ms/frame (present {ms(presentTicks, Math.Max(presents, 1)):0.0})";
        try
        {
            SmapiNx.Runtime.InterpDetour.InterpStats(out long count, out long micros);
            s += $", {(jitMode ? "jit" : "interpreter")} compiled {count - lastTransforms} methods ({(micros - lastTransformMicros) / 1000} ms)";
            if (SmapiNx.Runtime.InterpDetour.PretransformedCount > 0)
                s += $", precompiled {SmapiNx.Runtime.InterpDetour.PretransformedCount} ({SmapiNx.Runtime.InterpDetour.PretransformedMicros / 1000} ms total)";
            lastTransforms = count;
            lastTransformMicros = micros;
        }
        catch { }
        int gcs = GC.CollectionCount(0);
        s += $", GCs {gcs - lastGcs}";
        lastGcs = gcs;
        s += $", late frames {lateFrames} ({lateGcFrames} with GC, {lateMs:0} ms lost, worst {worstFrame:0} ms), frames with GC {gcFrames} (avg {(gcFrames == 0 ? 0 : gcFrameMs / gcFrames):0.0} ms)";
        lateFrames = lateGcFrames = gcFrames = 0; lateMs = worstFrame = gcFrameMs = 0;
        updTicks = drawTicks = presentTicks = 0;
        return s;
    }

    static System.Reflection.MemberInfo gameModeField;
    static bool gameModeErr;
    static int lastGameMode = -1;
    static readonly DateTime bootTime = DateTime.Now;

    /// <summary>Log game mode changes (title, loading, playing) with a time stamp: load-time measurement.</summary>
    static int boostState = 1; // the launcher starts with boost on
    static FieldInfo loaderField; static PropertyInfo menuProp;
    static readonly bool boostAlways = File.Exists("/switch/smapi-nx/game/boost-always"), boostOff = File.Exists("/switch/smapi-nx/game/no-boost");

    /// <summary>CPU boost (FastLoad, 1785 MHz) while the game is busy loading or saving: until the title screen,
    /// while a save loads (game mode 6 / currentLoader) and while the save menu runs. Idea from SVPC-NX (zxkzxx).</summary>
    static void UpdateCpuBoost()
    {
        if (boostState == -2) return; // icall missing (old launcher)
        try
        {
            if (boostOff) { if (boostState != 0) { SmapiNx.Runtime.InterpDetour.SetCpuBoost(0); boostState = 0; } return; }
            bool busy = boostAlways || lastGameMode == -1 || lastGameMode == 6 || (lastGameMode == 0 && lastSubMenu.Contains("LoadGameMenu"));
            if (!busy && gameModeField != null)
            {
                Type g1 = ((MemberInfo)gameModeField).DeclaringType;
                loaderField ??= g1.GetField("currentLoader", BindingFlags.Public | BindingFlags.Static);
                menuProp ??= g1.GetProperty("activeClickableMenu", BindingFlags.Public | BindingFlags.Static);
                busy = loaderField?.GetValue(null) != null || menuProp?.GetValue(null)?.GetType().Name == "SaveGameMenu";
            }
            int want = busy ? 1 : 0;
            if (want != boostState) { SmapiNx.Runtime.InterpDetour.SetCpuBoost(want); boostState = want; W($"cpu boost {(busy ? "on" : "off")}"); }
        }
        catch (Exception e) { boostState = -2; W("cpu boost failed: " + e.Message); }
    }

    /// <summary>The save loads inside one long update, so the tick check never sees it: switch the boost on when it starts.</summary>
    static void BoostOnLoad()
    {
        if (boostOff || boostState == -2 || boostState == 1) return;
        try { SmapiNx.Runtime.InterpDetour.SetCpuBoost(1); boostState = 1; W("cpu boost on (save load)"); } catch { boostState = -2; }
    }

    static void CheckGameMode()
    {
        try
        {
            if (gameModeField == null)
            {
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                    if (asm.GetName().Name == "Stardew Valley")
                    {
                        var g1 = asm.GetType("StardewValley.Game1");
                        gameModeField = (MemberInfo)g1?.GetField("gameMode", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                            ?? g1?.GetProperty("gameMode", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                    }
                if (gameModeField == null) return;
            }
            object v = gameModeField is FieldInfo fi ? fi.GetValue(null) : ((PropertyInfo)gameModeField).GetValue(null);
            int mode = Convert.ToInt32(v);
            if (mode == 0) CheckTitleSubMenu();
            if (mode == lastGameMode) return;
            lastGameMode = mode;
            if (mode == 6 && !dialoguePrewarmed)
            {
                // while the save loads: NPC dialogue into SMAPI's raw cache (avoids load hitches in the first in-game hours)
                dialoguePrewarmed = true;
                try
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    Type gcm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "StardewModdingAPI")?.GetType("StardewModdingAPI.Framework.ContentManagers.GameContentManager");
                    object n = gcm?.GetMethod("NxPrewarmDialogue", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null);
                    W($"prewarmed {n} NPC dialogue files in {sw.ElapsedMilliseconds} ms");
                }
                catch (Exception e) { W("dialogue prewarm failed: " + e.Message); }
            }
            if (mode == 0 || mode == 3)
            {
                // compile Harmony replacements now (title screen / after loading) instead of on their first call in game
                var sw = System.Diagnostics.Stopwatch.StartNew();
                int n = SmapiNx.Runtime.InterpDetour.RunPretransforms();
                if (n > 0)
                    W($"precompiled {n} patched methods for the interpreter in {sw.ElapsedMilliseconds} ms");
                // warm list: off by default for now; with runtime patches 15/17 compiling the list at the title screen
                // occasionally hung on hardware (lock order with other threads), file 'warm-on' enables it
                if (mode == 0 && !warmLoaded && jitMode && !File.Exists("/switch/smapi-nx/no-jitwarm"))
                {
                    warmLoaded = true;
                    try
                    {
                        // first session: start with the list that ships with the builder
                        string starter = Path.Combine(AppContext.BaseDirectory, "jit-warm-start.txt");
                        if (!File.Exists(WarmPath) && File.Exists(starter)) File.WriteAllBytes(WarmPath, File.ReadAllBytes(starter)); // File.Copy: not implemented here
                        SmapiNx.Runtime.InterpDetour.WarmJitInBackground(WarmPath, W);
                        // Harmony replacements are compiled on their first call otherwise (25-130 ms each in game)
                        SmapiNx.Runtime.InterpDetour.JitCompileInBackground(SmapiNx.Runtime.InterpDetour.Replacements(), "Harmony replacements", W);
                    }
                    catch (Exception e) { W("jit warm-up not started: " + e.Message); }
                }
                if (mode == 0 && !warmLoaded && File.Exists("/switch/smapi-nx/warm-on"))
                {
                    warmLoaded = true;
                    try
                    {
                        var wsw = System.Diagnostics.Stopwatch.StartNew();
                        int compiled = SmapiNx.Runtime.InterpDetour.WarmLoad(WarmPath, out int failed);
                        W($"precompiled {compiled} methods from the warm list in {wsw.ElapsedMilliseconds} ms ({failed} not found)");
                        W($"native originals for patched methods: {SmapiNx.Runtime.InterpDetour.NativeStubCount}");
                    }
                    catch (Exception e) { W("warm list not loaded: " + e.Message); }
                }
            }
            string name = mode switch { 0 => "title", 3 => "playing", 6 => "loading", _ => mode.ToString() };
            W($"game mode: {name} ({(DateTime.Now - bootTime).TotalSeconds:0} s since boot)");
            if (mode == 3) StressTest.MaybeInstall(W);
            if (mode == 3 && !sectionTimerOn && File.Exists("/switch/smapi-nx/game/sectiontimer"))
            {
                sectionTimerOn = true;
                try { SectionTimer.Install(); } catch (Exception e) { W("sectiontimer failed: " + e); }
            }
            if (mode == 3 && !unpatchDone && File.Exists("/switch/smapi-nx/game/unpatch"))
            {
                unpatchDone = true;
                // lines: "<harmony owner id> <Full.Type.Name>.<Method>" ('#' comment); removes that owner's patches from every overload
                int removed = 0;
                foreach (string raw in File.ReadAllLines("/switch/smapi-nx/game/unpatch"))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    string[] parts = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length != 2) continue;
                    foreach (MethodBase m in Harmony.GetAllPatchedMethods().ToArray())
                    {
                        if ($"{m.DeclaringType?.FullName}.{m.Name}" != parts[1]) continue;
                        if (!Harmony.GetPatchInfo(m).Owners.Contains(parts[0])) continue;
                        try { new Harmony(parts[0]).Unpatch(m, HarmonyPatchType.All, parts[0]); removed++; }
                        catch (Exception e) { W($"unpatch {line} failed: {e.Message}"); }
                    }
                }
                W($"unpatch: removed {removed} patches listed in game/unpatch");
            }
            if (mode == 3 && File.Exists("/switch/smapi-nx/game/patchlist"))
            {
                var lines = new System.Collections.Generic.List<string>();
                foreach (MethodBase m in Harmony.GetAllPatchedMethods())
                {
                    var info = Harmony.GetPatchInfo(m);
                    var owners = info.Owners.Where(o => !o.StartsWith("smapi-nx")).ToArray();
                    if (owners.Length > 0)
                        lines.Add($"{m.DeclaringType?.FullName}.{m.Name}: {string.Join(", ", owners)} (pre {info.Prefixes.Count}, post {info.Postfixes.Count}, trans {info.Transpilers.Count})");
                }
                lines.Sort();
                W($"patched methods ({lines.Count}):\n  " + string.Join("\n  ", lines));
            }
            if (mode == 3 && File.Exists("/switch/smapi-nx/game/xmltest"))
                XmlRoundTrip(((MemberInfo)gameModeField).DeclaringType);
        }
        catch (Exception e) { if (!gameModeErr) { gameModeErr = true; W("game mode check failed: " + e.Message); } }
    }

    /// <summary>Diagnostics: time the static initialization the game does on first use (XmlSerializer code generation etc.).</summary>
    static void TimeStaticInit(Assembly game)
    {
        void Time(string what, Action a)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try { a(); W($"cctor-timing: {what}: {sw.ElapsedMilliseconds} ms"); }
            catch (Exception e) { W($"cctor-timing: {what} failed after {sw.ElapsedMilliseconds} ms: {e.GetType().Name} {e.Message}"); }
        }
        Time("XmlSerializer(string)", () => new System.Xml.Serialization.XmlSerializer(typeof(string)));
        Time("XmlSerializer(long)", () => new System.Xml.Serialization.XmlSerializer(typeof(long)));
        Type options = game.GetType("StardewValley.Options");
        Time("XmlSerializer(Options)", () => new System.Xml.Serialization.XmlSerializer(options));
        Time("SerializableDictionary<long,Options> cctor", () => System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(game.GetType("StardewValley.SerializableDictionary`2").MakeGenericType(typeof(long), options).TypeHandle));
        Time("Game1 cctor", () => System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(game.GetType("StardewValley.Game1").TypeHandle));
        Time("SaveGame cctor", () => System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(game.GetType("StardewValley.SaveGame").TypeHandle));
    }

    /// <summary>
    /// SaveGame's static constructor builds the save XmlSerializers (Ref.Emit code generation for the whole save
    /// graph: ~20 s in Ryujinx, more on hardware). The game triggers it early on the main thread (first Game1 use),
    /// so run it on a background thread instead, overlapped with SMAPI and mod loading. A thread that needs the
    /// class before it's done simply waits for the static constructor to finish.
    /// </summary>
    static void StartSerializerPrewarm(Assembly game)
    {
        // SaveSerializer.GetSerializer (first called from Game1's static constructor via SerializableDictionary) reads
        // SaveGame's static fields for 5 types, so AOT code initializes SaveGame on entry. Route the other types
        // through our own cache so they don't wait for SaveGame.
        Type saveGame = game.GetType("StardewValley.SaveGame");
        prewarmSpecial = new[] { saveGame, game.GetType("StardewValley.Farmer"), game.GetType("StardewValley.GameLocation"),
            (game.GetType("StardewValley.DescriptionElement") ?? game.GetType("StardewValley.Quests.DescriptionElement")), game.GetType("StardewValley.SaveMigrations.SaveMigrator_1_6+LegacyDescriptionElement") };
        if (Array.IndexOf(prewarmSpecial, null) >= 0)
        {
            W("serializer prewarm: SaveGame serializer types not found, not used");
            return;
        }
        new Harmony("smapi-nx.prewarm").Patch(AccessTools.Method(game.GetType("StardewValley.SaveSerialization.SaveSerializer"), "GetSerializer"),
            prefix: new HarmonyMethod(typeof(Boot), nameof(GetSerializerPrefix)));
        Type options = game.GetType("StardewValley.Options");
        var t = new System.Threading.Thread(() =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                foreach (Type type in new[] { typeof(long), typeof(string), options })
                    _ = PrewarmSerializer(type).Value;
                W($"serializer prewarm: Options etc. in {sw.ElapsedMilliseconds} ms");
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(saveGame.TypeHandle);
                W($"serializer prewarm: SaveGame done in {sw.ElapsedMilliseconds} ms");
            }
            catch (Exception e) { W($"serializer prewarm failed after {sw.ElapsedMilliseconds} ms: {e.GetType().Name} {e.Message}"); }
        }, 4 * 1024 * 1024) { IsBackground = true, Name = "smapi-nx prewarm" };
        t.Start();
    }

    static Type[] prewarmSpecial = Array.Empty<Type>();
    static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, Lazy<System.Xml.Serialization.XmlSerializer>> prewarmed = new();

    static Lazy<System.Xml.Serialization.XmlSerializer> PrewarmSerializer(Type type) =>
        prewarmed.GetOrAdd(type, t => new Lazy<System.Xml.Serialization.XmlSerializer>(() => new System.Xml.Serialization.XmlSerializer(t), System.Threading.LazyThreadSafetyMode.ExecutionAndPublication));

    static bool GetSerializerPrefix(Type type, ref System.Xml.Serialization.XmlSerializer __result)
    {
        if (Array.IndexOf(prewarmSpecial, type) >= 0)
            return true;  // SaveGame's serializers: original method (waits for SaveGame's static constructor)
        __result = PrewarmSerializer(type).Value;
        return false;
    }

    /// <summary>Diagnostics: write the player with the save serializer (in memory) and read it back.</summary>
    static void XmlRoundTrip(Type game1)
    {
        try
        {
            object player = game1.GetProperty("player", BindingFlags.Public | BindingFlags.Static).GetValue(null);
            var ser = (System.Xml.Serialization.XmlSerializer)game1.Assembly.GetType("StardewValley.SaveGame").GetField("farmerSerializer").GetValue(null);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var ms = new MemoryStream();
            using (var xw = System.Xml.XmlWriter.Create(ms, new System.Xml.XmlWriterSettings { CloseOutput = false }))
                ser.Serialize(xw, player);
            long write = sw.ElapsedMilliseconds;
            ms.Position = 0;
            sw.Restart();
            object back = ser.Deserialize(ms);
            W($"xmltest: farmer written {ms.Length} bytes in {write} ms, read back in {sw.ElapsedMilliseconds} ms: {back.GetType().GetProperty("Name")?.GetValue(back)}");
            var saveGameType = game1.Assembly.GetType("StardewValley.SaveGame");
            string saves = "/switch/smapi-nx/home/.config/StardewValley/Saves";
            foreach (string dir in Directory.GetDirectories(saves))
            {
                string name = Path.GetFileName(dir);
                XmlHybrid.CompareReaders((System.Xml.Serialization.XmlSerializer)saveGameType.GetField("farmerSerializer").GetValue(null), Path.Combine(dir, "SaveGameInfo"));
                XmlHybrid.CompareReaders((System.Xml.Serialization.XmlSerializer)saveGameType.GetField("serializer").GetValue(null), Path.Combine(dir, name));
            }
        }
        catch (Exception e) { W("xmltest failed: " + e); }
    }

    static readonly bool jitMode = Environment.GetEnvironmentVariable("SMAPINX_JIT") == "1";
    // compile timings differ between the interpreter and the JIT, so each mode learns its own list
    static readonly string WarmPath = jitMode ? "/switch/smapi-nx/home/jit-warm.txt" : "/switch/smapi-nx/home/interp-warm.txt";
    static readonly string CompileLabel = jitMode ? "jit" : "interp";
    static bool warmLoaded, dialoguePrewarmed;

    // ---- native-original bodies for Harmony patches (see InterpDetour.GetNativeStub / runtime patch 17)
    const string NativeOwner = "smapi-nx.native-original";

    /// <summary>Prefix on Harmony's PatchFunctions.UpdateWrapper: for a method patched only with prefixes, postfixes or
    /// finalizers, add a transpiler that replaces the copied original body with a call to the native original, so the
    /// body keeps running as AOT code. Removed again as soon as a mod adds its own transpiler.</summary>
    static void UpdateWrapperPrefix(object[] __args)
    {
        try
        {
            var original = __args[0] as MethodBase;
            object patchInfo = __args[1];
            if (original == null || patchInfo == null)
                return;
            var transpilers = (Array)Member(patchInfo, "transpilers");
            bool ours = false, others = false;
            foreach (object p in transpilers)
            {
                if ((string)Member(p, "owner") == NativeOwner) ours = true; else others = true;
            }
            if (others && ours)
                (patchInfo.GetType().GetMethod("RemoveTranspiler", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(string) }, null) ?? throw new MissingMethodException("RemoveTranspiler")).Invoke(patchInfo, new object[] { NativeOwner });
            else if (!others && !ours && SmapiNx.Runtime.InterpDetour.GetNativeStub(original) != null)
                (patchInfo.GetType().GetMethod("AddTranspilers", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(string), typeof(HarmonyMethod[]) }, null) ?? throw new MissingMethodException("AddTranspilers"))
                    .Invoke(patchInfo, new object[] { NativeOwner, new[] { new HarmonyMethod(typeof(Boot), nameof(NativeOriginalTranspiler)) } });
        }
        catch (Exception e) { W("native-original: " + e); }
    }

    static object Member(object o, string name)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        FieldInfo f = o.GetType().GetField(name, all);
        if (f != null) return f.GetValue(o);
        PropertyInfo p = o.GetType().GetProperty(name, all);
        if (p != null) return p.GetValue(o);
        throw new MissingMemberException(o.GetType().FullName, name);
    }

    static System.Collections.Generic.IEnumerable<CodeInstruction> NativeOriginalTranspiler(System.Collections.Generic.IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        MethodInfo stub = SmapiNx.Runtime.InterpDetour.GetNativeStub(original);
        if (stub == null)
            return instructions;
        int n = original.GetParameters().Length + (original.IsStatic ? 0 : 1);
        var code = new System.Collections.Generic.List<CodeInstruction>();
        for (int i = 0; i < n; i++)
            code.Add(new CodeInstruction(System.Reflection.Emit.OpCodes.Ldarg, (short)i));
        code.Add(new CodeInstruction(System.Reflection.Emit.OpCodes.Call, stub));
        code.Add(new CodeInstruction(System.Reflection.Emit.OpCodes.Ret));
        return code;
    }

    static void InstallNativeOriginals()
    {
        if (Environment.GetEnvironmentVariable("SMAPINX_JIT") == "1") { W("native originals: off (JIT mode compiles patched methods natively)"); return; }
        if (File.Exists("/switch/smapi-nx/game/no-native-original"))
            return;
        try
        {
            MethodInfo update = AccessTools.Method(typeof(Harmony).Assembly.GetType("HarmonyLib.PatchFunctions"), "UpdateWrapper");
            new Harmony("smapi-nx.native-original-hook").Patch(update, prefix: new HarmonyMethod(typeof(Boot), nameof(UpdateWrapperPrefix)));
            W("native originals: on");
        }
        catch (Exception e) { W("native originals not installed: " + e.Message); }
    }

    /// <summary>Horizon's rename() fails with EEXIST instead of replacing the target, so File.Move(overwrite: true) threw on
    /// every save after a farm's first one ('_old' already there) and the save menu hung on "Saving...".</summary>
    static void InstallMoveOverwrite(string dir)
    {
        new Harmony("smapi-nx.filemove").Patch(AccessTools.Method(typeof(File), nameof(File.Move), new[] { typeof(string), typeof(string), typeof(bool) }),
            prefix: new HarmonyMethod(typeof(Boot), nameof(MoveOverwritePrefix)));
        string a = Path.Combine(dir, "move-test.a"), b = Path.Combine(dir, "move-test.b");
        File.WriteAllText(a, "new"); File.WriteAllText(b, "old");
        File.Move(a, b, true);
        bool ok = File.ReadAllText(b) == "new" && !File.Exists(a);
        File.Delete(b);
        W("file move overwrite fix: self-test " + (ok ? "ok" : "FAILED"));
    }

    static void MoveOverwritePrefix(string sourceFileName, string destFileName, bool overwrite)
    {
        // never delete the target unless there is a different source file to replace it
        if (overwrite && File.Exists(sourceFileName) && File.Exists(destFileName)
            && !string.Equals(Path.GetFullPath(sourceFileName), Path.GetFullPath(destFileName), StringComparison.OrdinalIgnoreCase))
            File.Delete(destFileName);
    }

    static string lastSubMenu = "";
    const BindingFlags AnyInst = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    /// <summary>Title screen: log the sub menu and, for the load menu, how many save slots it has listed (0 while it still reads the saves).</summary>
    static void CheckTitleSubMenu()
    {
        var g1 = ((MemberInfo)gameModeField).DeclaringType;
        object menu = g1.GetField("activeClickableMenu", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
            ?? g1.GetProperty("activeClickableMenu", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        object sub = menu == null ? null : (menu.GetType().GetField("_subMenu", AnyInst)?.GetValue(menu)
            ?? menu.GetType().GetProperty("subMenu", AnyInst)?.GetValue(menu));
        string desc = sub == null ? "none" : sub.GetType().Name;
        if (sub != null)
        {
            var slots = sub.GetType().GetField("menuSlots", AnyInst | BindingFlags.IgnoreCase)?.GetValue(sub) as System.Collections.ICollection;
            if (slots != null) desc += $" slots {slots.Count}";
        }
        if (desc == lastSubMenu) return;
        lastSubMenu = desc;
        W($"title sub menu: {desc} ({(DateTime.Now - bootTime).TotalSeconds:0} s since boot)");
    }

    static void CountTick()
    {
        tickCount++;
        if (tickCount % 15 == 0) { CheckGameMode(); UpdateCpuBoost(); }
        CheckDockChange();
        StressTest.Tick(W);
        fpsWatch ??= System.Diagnostics.Stopwatch.StartNew();
        if (fpsWatch.ElapsedMilliseconds >= 10000)
        {
            double sec = fpsWatch.Elapsed.TotalSeconds;
            W($"fps: {presents / sec:0.0} frames/s, {tickCount / sec:0.0} ticks/s{fpsContext}");
            W(PerfLine());
            if (lastGameMode == 3)
            {
                System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { lock (WarmPath) { int saved = SmapiNx.Runtime.InterpDetour.WarmSave(WarmPath); if (saved > 0) W($"warm list: +{saved} methods"); } } catch { }
                });
            }
            try
            {
                string ip = SmapiNx.Runtime.InterpDetour.InterpProf();
                if (!string.IsNullOrEmpty(ip))
                    W($"interp entries ({sec:0} s): {ip}");
                string gl = SmapiNx.Runtime.InterpDetour.GlStats();
                if (!string.IsNullOrEmpty(gl))
                    W($"gl ({sec:0} s): {gl}");
            }
            catch { }
            if (++perfLines % 3 == 0)
            {
                try
                {
                    string byAsm = SmapiNx.Runtime.InterpDetour.InterpByAssembly();
                    if (!string.IsNullOrEmpty(byAsm))
                        W($"interpreter compiles by assembly (30 s): {byAsm}");
                }
                catch { }
            }
            presents = 0; tickCount = 0; fpsWatch.Restart();
        }
    }

    // ---- vanilla auto-load (baseline measurement without SMAPI) ----
    static int titleReadyTicks;
    static bool autoLoaded;

    /// <summary>Without SMAPI there's no test helper: load the first save through SaveGame.Load (what the LOAD menu calls).</summary>
    static void AutoLoadPostfix()
    {
        var g1 = stardew.GetType("StardewValley.Game1");
        var menu = g1.GetProperty("activeClickableMenu", BindingFlags.Public | BindingFlags.Static).GetValue(null);
        fpsContext = menu == null ? " [in game]" : $" [{menu.GetType().Name}]";
        if (autoLoaded) return;
        if (menu == null || menu.GetType().Name != "TitleMenu") return;
        bool ready = (bool)AccessTools.Field(menu.GetType(), "titleInPosition").GetValue(menu)
            && (bool)AccessTools.Method(menu.GetType(), "ShouldAllowInteraction").Invoke(menu, null);
        if (!ready || ++titleReadyTicks < 120) return;
        string saves = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StardewValley", "Saves");
        string slot = Directory.Exists(saves) ? Directory.GetDirectories(saves).Select(Path.GetFileName).FirstOrDefault() : null;
        autoLoaded = true;
        if (slot == null) { W("autoload: no save found"); return; }
        W($"autoload: SaveGame.Load({slot})");
        stardew.GetType("StardewValley.SaveGame").GetMethod("Load", new[] { typeof(string) }).Invoke(null, new object[] { slot });
        g1.GetMethod("exitActiveMenu", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
    }

    static Assembly stardew;

    static int assertCount;
    static void FailCore(string stackTrace, string message, string detailMessage, string errorSource)
    {
        if (++assertCount <= 20)
            W($"debug assert ignored: {message} {detailMessage}");
    }

    static int Main(string[] args)
    {
        string dir = AppContext.BaseDirectory;
        try { log = new ReopenWriter(Path.Combine(dir, "smapi-nx-boot.txt")); } catch { }
        try
        {
            // keep everything written to the console (SMAPI's log output) in a file as well
            var file = new ReopenWriter(Path.Combine(dir, "smapi-nx-console.txt")) { Stamp = true };
            Console.SetOut(new TeeWriter(Console.Out, file));
            Console.SetError(Console.Out);
        }
        catch { }
        W($"SMAPI-NX boot; base {dir}; HOME {Environment.GetEnvironmentVariable("HOME")}; appdata {Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)}");
        // mono-nx ships a Debug build of the BCL: Debug.Assert would throw (e.g. XmlSerializer codegen).
        try
        {
            var core = typeof(System.Diagnostics.Debug).Assembly.GetType("System.Diagnostics.DebugProvider")
                .GetField("s_FailCore", BindingFlags.NonPublic | BindingFlags.Static);
            core.SetValue(null, Delegate.CreateDelegate(core.FieldType, typeof(Boot).GetMethod(nameof(FailCore), BindingFlags.NonPublic | BindingFlags.Static)));
            // Quiet provider: mono-nx ships Debug BCL builds, whose asserts would print a full stack trace each time
            // (XmlSerializer alone hits ~1000 asserts while loading a save). Log each distinct message once instead.
            // (DebugProvider isn't in the reference assemblies, so patch its Fail method with Harmony.)
            var fail = AccessTools.Method(typeof(System.Diagnostics.Debug).Assembly.GetType("System.Diagnostics.DebugProvider"), "Fail", new[] { typeof(string), typeof(string) });
            new Harmony("smapi-nx.debug").Patch(fail, prefix: new HarmonyMethod(typeof(Boot), nameof(QuietFail)));
            // Drop Debug.Write output too (covers asserts reaching the original Fail, e.g. after interpreter tier-up).
            var writeCore = fail.DeclaringType.GetField("s_WriteCore", BindingFlags.NonPublic | BindingFlags.Static);
            if (writeCore != null)
                writeCore.SetValue(null, Delegate.CreateDelegate(writeCore.FieldType, typeof(Boot).GetMethod(nameof(DropDebugWrite), BindingFlags.NonPublic | BindingFlags.Static)));
            W($"debug output: {(writeCore != null ? "dropped" : "s_WriteCore not found")}");
            System.Diagnostics.Debug.Assert(false, "SMAPI-NX self-test");
            W("debug asserts: logged once per message, not thrown");
        }
        catch (Exception e) { W("debug assert hook not set: " + e.Message); }
        // XmlSerializer: build serializers without Ref.Emit code generation (the game builds its save serializers at
        // startup: 20-40 s of code generation, then the generated readers run in the interpreter). Reading uses the
        // reflection-based reader (AOT code); writing uses a code-generated twin, built on the first save, because
        // the reflection writer fails on Stardew's saves. 'xmlcodegen' file = old behaviour.
        if (!File.Exists(Path.Combine(dir, "xmlcodegen")))
        {
            try { XmlHybrid.Install(); W("XmlSerializer: hybrid (reflection read, code-generated write)"); }
            catch (Exception e) { W("XmlSerializer hybrid not installed: " + e); }
            if (!File.Exists(Path.Combine(dir, "no-xmlcache")))
            {
                try { XmlCache.Install(new Harmony("smapi-nx.xmlcache"), Path.Combine(Environment.GetEnvironmentVariable("HOME") ?? ".", "smapi-nx-aot")); W("XmlSerializer: code cache on"); }
                catch (Exception e) { W("XmlSerializer: code cache not installed: " + e); }
            }
        }
        try { InstallMoveOverwrite(dir); } catch (Exception e) { W("file move overwrite fix FAILED: " + e); }
        if (!File.Exists(Path.Combine(dir, "no-modfixes")))
        {
            try { ModFixes.Install(); } catch (Exception e) { W("mod fixes not installed: " + e); }
            if (!File.Exists(Path.Combine(dir, "no-preload")))
                try { Preload.Install(); } catch (Exception e) { W("preload not installed: " + e); }
            try { SpaceCoreLocals.Install(); } catch (Exception e) { W("SpaceCore locals cache not installed: " + e); }
        }
        if (File.Exists(Path.Combine(dir, "slowcalls")))
            try { SlowCalls.Install(File.ReadAllLines(Path.Combine(dir, "slowcalls"))); } catch (Exception e) { W("slowcalls failed: " + e); }
        if (File.Exists(Path.Combine(dir, "profile")))
            Environment.SetEnvironmentVariable("SMAPI_NX_PROFILE", "1");
        AppDomain.CurrentDomain.UnhandledException += (s, e) => { W("UNHANDLED " + e.ExceptionObject); log?.Flush(); };
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            // game folder, then smapi-internal (mono's interpreter resolves SMAPI's Program.Main references
            // before SMAPI registers its own resolver)
            string name = new AssemblyName(e.Name).Name + ".dll";
            foreach (string folder in new[] { dir, Path.Combine(dir, "smapi-internal") })
            {
                string p = Path.Combine(folder, name);
                if (File.Exists(p))
                    return Assembly.LoadFrom(p);
            }
            return null;
        };
        try
        {
            var game = Assembly.LoadFrom(Path.Combine(dir, "Stardew Valley.dll"));
            PatchMonoGame(Assembly.LoadFrom(Path.Combine(dir, "MonoGame.Framework.dll")));
            if (File.Exists(Path.Combine(dir, "loadtrace")))
                TraceLoad(game);
            if (File.Exists(Path.Combine(dir, "inputdiag")))
            {
                var tm = game.GetType("StardewValley.Menus.TitleMenu");
                var hh = new Harmony("smapi-nx.diag");
                hh.Patch(AccessTools.Method(tm, "receiveLeftClick"), prefix: new HarmonyMethod(typeof(Boot), nameof(LogLeftClick)), finalizer: new HarmonyMethod(typeof(Boot), nameof(LogFinalizer)));
                hh.Patch(AccessTools.Method(tm, "receiveGamePadButton"), prefix: new HarmonyMethod(typeof(Boot), nameof(LogPadButton)));
                hh.Patch(AccessTools.Method(game.GetType("StardewValley.Game1"), "updateActiveMenu"), prefix: new HarmonyMethod(typeof(Boot), nameof(LogUpdateMenu)));
            }
            StartDiagnostics(game);
            stardew = game;
            if (File.Exists(Path.Combine(dir, "autoload")))
                new Harmony("smapi-nx.autoload").Patch(AccessTools.Method(game.GetType("StardewValley.Game1"), "_update"), postfix: new HarmonyMethod(typeof(Boot), nameof(AutoLoadPostfix)));
            InstallNativeOriginals();  // after Boot's own MonoGame patches (with native bodies those hung at startup)
            StartQuitWatcher(dir);
            StartMemoryLog();
            try { LocalCoop.Install(dir, game); } catch (Exception e) { W("local split screen fix not installed: " + e); }
            try { WindowFix.Install(game); } catch (Exception e) { W("window fix not installed: " + e); }
            try
            {
                var sg = game.GetType("StardewValley.SaveGame");
                foreach (var m in sg.GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.Name == "getLoadEnumerator"))
                    new Harmony("smapi-nx.boost").Patch(m, prefix: new HarmonyMethod(typeof(Boot), nameof(BoostOnLoad)));
            }
            catch (Exception e) { W("cpu boost load hook failed: " + e.Message); }
            if (File.Exists(Path.Combine(dir, "cctor-timing")))
                TimeStaticInit(game);
            else if (File.Exists(Path.Combine(dir, "prewarm")))
                StartSerializerPrewarm(game);
            string[] gameArgs = args.Length > 1 ? args[1..] : Array.Empty<string>();
            string smapiPath = Path.Combine(dir, "StardewModdingAPI.dll");
            if (File.Exists(smapiPath) && !File.Exists(Path.Combine(dir, "vanilla")))
            {
                var smapi = Assembly.LoadFrom(smapiPath);
                var main = smapi.GetType("StardewModdingAPI.Program").GetMethod("Main", BindingFlags.Public | BindingFlags.Static);
                W($"starting SMAPI {smapi.GetName().Version} on game {game.GetName().Version}");
                main.Invoke(null, new object[] { gameArgs });
            }
            else
            {
                var main = game.GetType("StardewValley.Program").GetMethod("Main", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                W($"starting game {game.GetName().Version} without SMAPI");
                main.Invoke(null, new object[] { gameArgs });
            }
            W("game returned");
        }
        catch (Exception e)
        {
            try { File.WriteAllText(Path.Combine(dir, "smapi-nx-error.txt"), e.ToString()); } catch { }
            W("FAILED " + e);
        }
        return 0;
    }
}

/// <summary>Writes to two writers (console + file).</summary>
/// <summary>Log file that is closed between writes (buffered, appended every second): on Switch a file that is open
/// for writing can't be read by other processes, e.g. sys-botbase/FTP while the game runs.</summary>
sealed class ReopenWriter : TextWriter
{
    private readonly string path;
    private readonly System.Text.StringBuilder pending = new();
    public ReopenWriter(string path)
    {
        this.path = path;
        File.WriteAllText(path, "");
        new System.Threading.Thread(() => { while (true) { System.Threading.Thread.Sleep(1000); this.Flush(); } })
            { IsBackground = true, Name = "smapi-nx log flush" }.Start();
    }
    public bool Stamp { get; init; }  // prefix lines that have no time stamp (SMAPI's console output)
    private bool lineStart = true;
    public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;
    private void Add(string value)
    {
        if (string.IsNullOrEmpty(value)) return;
        if (Stamp && lineStart && !(value.Length > 1 && value[0] == '[' && char.IsDigit(value[1])))
            pending.Append('[').Append(DateTime.Now.ToString("HH:mm:ss.f")).Append("] ");
        pending.Append(value);
        lineStart = value[^1] == '\n';
    }
    public override void Write(char value) { lock (pending) Add(value.ToString()); }
    public override void Write(string value) { lock (pending) Add(value); }
    public override void WriteLine(string value) { lock (pending) Add((value ?? "") + "\n"); }
    public override void Flush()
    {
        string text;
        lock (pending) { if (pending.Length == 0) return; text = pending.ToString(); pending.Clear(); }
        try { File.AppendAllText(path, text); } catch { }
    }
}

sealed class TeeWriter : TextWriter
{
    private readonly TextWriter a, b;
    public TeeWriter(TextWriter a, TextWriter b) { this.a = a; this.b = b; }
    public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;
    public override void Write(char value) { lock (this) { try { a.Write(value); } catch { } try { b.Write(value); } catch { } } }
    public override void Write(string value) { lock (this) { try { a.Write(value); } catch { } try { b.Write(value); } catch { } } }
    public override void WriteLine(string value) { lock (this) { try { a.WriteLine(value); } catch { } try { b.WriteLine(value); } catch { } } }
    public override void Flush() { try { a.Flush(); } catch { } try { b.Flush(); } catch { } }
}
