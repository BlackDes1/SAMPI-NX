using System;
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

/// <summary>
/// Prevents redundant Game1.SetWindowSize calls from destroying and recreating screen/uiScreen RenderTarget2D
/// textures when nothing changed. Opening GameMenu constructs OptionsPage -> StartupPreferences -> new Options(),
/// whose setToDefaults() unconditionally calls GameRunner.OnWindowSizeChange even though it is not Game1.options.
/// Recreating 1920x1080 render targets repeatedly leaks native memory on Switch until it crashes docked.
/// </summary>
static class WindowFix
{
    readonly record struct SizeState(
        int Width,
        int Height,
        float BaseZoomLevel,
        float BaseUIScale,
        int LightingQuality,
        bool VsyncEnabled,
        int InstanceCount,
        int InstanceIndex,
        bool IsFullScreen,
        bool TakingMapScreenshot);

    sealed class Box { public SizeState State; }

    static readonly ConditionalWeakTable<object, Box> LastApplied = new();
    static FieldInfo runnerField, instancesField, graphicsField, instanceIndexField, vsyncField, baseZoomField, baseUiScaleField, takingScreenshotField;
    static PropertyInfo optionsProp, screenProp, uiScreenProp, lightingQualityProp, isFullScreenProp, isDisposedProp;
    static int skipped;

    public static void Install(Assembly game)
    {
        Type g1 = game.GetType("StardewValley.Game1", true);
        Type runner = game.GetType("StardewValley.GameRunner", true);
        Type opts = game.GetType("StardewValley.Options", true);

        runnerField = AccessTools.Field(runner, "instance");
        instancesField = AccessTools.Field(runner, "gameInstances");
        graphicsField = AccessTools.Field(g1, "graphics");
        instanceIndexField = AccessTools.Field(g1, "instanceIndex");
        takingScreenshotField = AccessTools.Field(g1, "takingMapScreenshot");
        optionsProp = AccessTools.Property(g1, "options");
        screenProp = AccessTools.Property(g1, "screen");
        uiScreenProp = AccessTools.Property(g1, "uiScreen");

        vsyncField = AccessTools.Field(opts, "vsyncEnabled");
        baseZoomField = AccessTools.Field(opts, "baseZoomLevel");
        baseUiScaleField = AccessTools.Field(opts, "baseUIScale");
        lightingQualityProp = AccessTools.Property(opts, "lightingQuality");

        isFullScreenProp = AccessTools.Property(graphicsField.FieldType, "IsFullScreen");
        isDisposedProp = AccessTools.Property(screenProp.PropertyType, "IsDisposed");

        MethodInfo target = AccessTools.Method(g1, "SetWindowSize", new[] { typeof(int), typeof(int) });
        if (target == null) { Boot.Log("window fix: Game1.SetWindowSize not found"); return; }

        new Harmony("smapi-nx.windowfix").Patch(
            target,
            prefix: new HarmonyMethod(typeof(WindowFix), nameof(Prefix)),
            postfix: new HarmonyMethod(typeof(WindowFix), nameof(Postfix)));
        Boot.Log("window fix: skipping redundant Game1.SetWindowSize calls");
    }

    static bool TryCaptureState(object game1, int w, int h, out SizeState state)
    {
        state = default;
        object opts = optionsProp?.GetValue(null);
        object graphics = graphicsField?.GetValue(null);
        object runner = runnerField?.GetValue(null);
        var instances = instancesField?.GetValue(runner) as ICollection;
        if (opts == null || graphics == null || runner == null || instances == null)
            return false;

        state = new SizeState(
            Width: w,
            Height: h,
            BaseZoomLevel: (float)baseZoomField.GetValue(opts),
            BaseUIScale: (float)baseUiScaleField.GetValue(opts),
            LightingQuality: (int)lightingQualityProp.GetValue(opts),
            VsyncEnabled: (bool)vsyncField.GetValue(opts),
            InstanceCount: instances.Count,
            InstanceIndex: (int)instanceIndexField.GetValue(game1),
            IsFullScreen: (bool)isFullScreenProp.GetValue(graphics),
            TakingMapScreenshot: takingScreenshotField != null && (bool)takingScreenshotField.GetValue(game1));
        return true;
    }

    static bool IsLive(object target) => target != null && !(bool)isDisposedProp.GetValue(target);

    static bool Prefix(object __instance, int __0, int __1, out SizeState? __state)
    {
        __state = null;
        try
        {
            if (!TryCaptureState(__instance, __0, __1, out SizeState current))
                return true;

            if (LastApplied.TryGetValue(__instance, out Box prev)
                && prev.State == current
                && IsLive(screenProp.GetValue(__instance))
                && IsLive(uiScreenProp.GetValue(__instance)))
            {
                if (++skipped <= 5 || skipped % 20 == 0)
                    Boot.Log($"window fix: skipped redundant SetWindowSize({__0}x{__1}) ({skipped}x so far)");
                return false;
            }

            __state = current;
        }
        catch (Exception e)
        {
            Boot.Log("window fix prefix error: " + e.GetBaseException().Message);
        }
        return true;
    }

    static void Postfix(object __instance, SizeState? __state)
    {
        if (__state == null) return;
        try
        {
            if (IsLive(screenProp.GetValue(__instance)) && IsLive(uiScreenProp.GetValue(__instance)))
            {
                if (LastApplied.TryGetValue(__instance, out Box box))
                    box.State = __state.Value;
                else
                    LastApplied.Add(__instance, new Box { State = __state.Value });
            }
        }
        catch (Exception e)
        {
            Boot.Log("window fix postfix error: " + e.GetBaseException().Message);
        }
    }
}
