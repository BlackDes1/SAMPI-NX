using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using StardewValley.Menus;

namespace StardewModdingAPI.Framework;

/// <summary>SMAPI-NX: start-up loading screen (instead of a black screen) that shows what is being loaded.</summary>
/// <remarks>
/// SMAPI and the game load on the main thread, so the screen is drawn synchronously at progress points (SMAPI phases,
/// each mod, asset loads, mod event handlers) and presented directly, throttled to ~8 redraws/s. Between long steps the
/// game's own Draw is replaced by the loading screen until the title menu runs normally. All graphics are the game's
/// own, loaded at runtime from the player's Content folder with a separate content manager that is unloaded afterwards.
/// Disable with the file 'no-loadscreen' next to the launcher.
/// </remarks>
internal static class NxLoadingScreen
{
    /*********
    ** Fields
    *********/
    public static bool Active { get; private set; }

    private static int MainThread;
    private static long StartTs, LastDraw;
    private static readonly long Interval = Stopwatch.Frequency / 8;
    private static string Phase = "Starting SMAPI";
    private static string DetailText = "";
    private static float Progress, PhaseFrom, PhaseTo;
    private static int Step, Steps;
    private static int QuietTicks;
    private static bool Drawing, AssetsLoaded;

    private static ContentManager? Content;
    private static Texture2D? Logo, Clouds, Junimo, Pixel, Sky;
    private static SpriteFont? Font;
    private static SpriteBatch? Batch;

    private static readonly Color ShadowColor = new(40, 84, 160);

    /// <summary>The logo (TitleButtons 400x187) without the plank ends that stick out beside the ropes.</summary>
    private static readonly Rectangle[] LogoParts =
    {
        new(6, 0, 388, 187), new(0, 0, 6, 23), new(4, 23, 2, 1), new(5, 24, 1, 4),
        new(394, 0, 6, 28), new(5, 163, 1, 4), new(0, 167, 6, 20), new(394, 163, 1, 8),
        new(395, 167, 1, 1), new(395, 168, 2, 3), new(397, 170, 1, 1), new(394, 171, 6, 16)
    };

    /// <summary>Position on a 720p screen and source area in Minigames/Clouds.</summary>
    private static readonly (int X, int Y, Rectangle Source)[] CloudSprites =
    {
        (40, 300, new(0, 468, 150, 69)), (960, 360, new(150, 445, 126, 55)), (1120, 250, new(405, 465, 70, 37)), (130, 560, new(150, 445, 126, 55))
    };


    /*********
    ** Public methods
    *********/
    /// <summary>Start the loading screen (call on the main thread).</summary>
    public static void Begin()
    {
        if (!ModLoading.SmapiNxAot.Enabled || File.Exists(Path.Combine(AppContext.BaseDirectory, "no-loadscreen")) || File.Exists("/switch/smapi-nx/no-loadscreen"))
            return;
        MainThread = Environment.CurrentManagedThreadId;
        StartTs = Stopwatch.GetTimestamp();
        Active = true;
    }

    /// <summary>Start a phase covering the given part of the overall progress bar.</summary>
    public static void SetPhase(string phase, float from, float to, int steps = 0)
    {
        if (!Active) return;
        Phase = phase;
        DetailText = "";
        PhaseFrom = from;
        PhaseTo = to;
        Progress = Math.Max(Progress, from);
        Step = 0;
        Steps = steps;
        Redraw(force: true);
    }

    /// <summary>Advance to a numbered step of the current phase.</summary>
    public static void StepTo(int index, string detail)
    {
        if (!Active) return;
        Step = index + 1;
        DetailText = detail;
        if (Steps > 0)
            Progress = Math.Max(Progress, PhaseFrom + (PhaseTo - PhaseFrom) * index / Steps);
        Redraw(force: false);
    }

    /// <summary>Show detail text for an unnumbered phase (asset loads, event handlers); the bar creeps forward.</summary>
    public static void Detail(string detail, bool creep = true)
    {
        if (!Active || Steps > 0) return;
        DetailText = detail;
        if (creep)
            Progress += (PhaseTo - Progress) * 0.004f;
        Redraw(force: false);
    }

    /// <summary>Called by the game loop after each update; ends the loading screen once the title menu runs smoothly.</summary>
    public static void AfterUpdate(double updateMs)
    {
        if (!Active) return;
        if (Context.IsWorldReady || (Stopwatch.GetTimestamp() - StartTs) / Stopwatch.Frequency > 300)
        {
            Finish();
            return;
        }
        if (Game1.activeClickableMenu is TitleMenu && Context.IsGameLaunched)
        {
            QuietTicks = updateMs < 50 ? QuietTicks + 1 : 0;
            if (QuietTicks >= 6)
                Finish();
        }
    }

    /// <summary>Draw the loading screen in place of the game's frame. Returns false if the game should draw normally.</summary>
    public static bool DrawInsteadOfGame()
    {
        if (!Active) return false;
        GraphicsDevice? device = Game1.graphics?.GraphicsDevice;
        if (device == null) return false;
        try
        {
            Drawing = true;
            DrawFrame(device);
            LastDraw = Stopwatch.GetTimestamp();
            return true;
        }
        catch (Exception ex)
        {
            Fail(ex);
            return false;
        }
        finally { Drawing = false; }
    }


    /*********
    ** Private methods
    *********/
    private static void Redraw(bool force)
    {
        if (Drawing || Environment.CurrentManagedThreadId != MainThread || Context.IsInDrawLoop)
            return;
        long now = Stopwatch.GetTimestamp();
        if (!force && now - LastDraw < Interval)
            return;
        GraphicsDevice? device = Game1.graphics?.GraphicsDevice;
        if (device == null)
            return;
        try
        {
            Drawing = true;
            if (device.GetRenderTargets().Length > 0)
                return;
            DrawFrame(device);
            device.Present();
            LastDraw = Stopwatch.GetTimestamp();
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
        finally { Drawing = false; }
    }

    private static void Fail(Exception ex)
    {
        Console.WriteLine($"[nx-mark] loading screen disabled: {ex.GetType().Name}: {ex.Message}");
        Finish();
    }

    private static void Finish()
    {
        if (!Active) return;
        Active = false;
        double s = (Stopwatch.GetTimestamp() - StartTs) / (double)Stopwatch.Frequency;
        ModLoading.SmapiNxAot.Mark($"loading screen done after {s:0.0} s");
        try
        {
            Batch?.Dispose();
            Pixel?.Dispose();
            Sky?.Dispose();
            Content?.Unload();
            Content?.Dispose();
        }
        catch { /* best effort */ }
        Batch = null; Pixel = null; Sky = null; Content = null; Logo = Clouds = Junimo = null; Font = null;
    }

    private static T? TryLoad<T>(string name) where T : class
    {
        try { return Content!.Load<T>(name); }
        catch (Exception ex)
        {
            Console.WriteLine($"[nx-mark] loading screen: can't load {name}: {ex.Message}");
            return null;
        }
    }

    private static void EnsureAssets(GraphicsDevice device)
    {
        if (AssetsLoaded) return;
        AssetsLoaded = true;
        long t0 = Stopwatch.GetTimestamp();
        Batch = new SpriteBatch(device);
        Pixel = new Texture2D(device, 1, 1);
        Pixel.SetData(new[] { Color.White });
        var sky = new Color[512];
        for (int i = 0; i < sky.Length; i++)
        {
            float t = i / 511f * 2;
            sky[i] = t < 1 ? Color.Lerp(new Color(60, 120, 232), new Color(120, 186, 250), t) : Color.Lerp(new Color(120, 186, 250), new Color(190, 228, 255), t - 1);
        }
        Sky = new Texture2D(device, 1, sky.Length);
        Sky.SetData(sky);
        Content = new ContentManager(GameRunner.instance.Services, "Content");
        Logo = TryLoad<Texture2D>("Minigames/TitleButtons");
        Clouds = TryLoad<Texture2D>("Minigames/Clouds");
        Junimo = TryLoad<Texture2D>("Characters/Junimo");
        Font = TryLoad<SpriteFont>("Fonts/SmallFont");
        if (Font != null)
            Font.DefaultCharacter ??= '?';
        ModLoading.SmapiNxAot.MarkSlow("loading screen assets", t0);
    }

    private static void DrawFrame(GraphicsDevice device)
    {
        EnsureAssets(device);
        SpriteBatch b = Batch!;
        device.SetRenderTarget(null);
        int w = device.PresentationParameters.BackBufferWidth;
        int h = device.PresentationParameters.BackBufferHeight;
        device.Viewport = new Viewport(0, 0, w, h);
        float s = h / 720f;
        double secs = (Stopwatch.GetTimestamp() - StartTs) / (double)Stopwatch.Frequency;

        b.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp, null, null);

        // sky with slowly drifting clouds
        b.Draw(Sky, new Rectangle(0, 0, w, h), Color.White);
        if (Clouds != null)
        {
            float cs = Math.Max(1, (float)Math.Floor(s));
            foreach ((int x, int y, Rectangle src) in CloudSprites)
                b.Draw(Clouds, new Vector2((int)((x + secs * 2) * s), (int)(y * s)), src, Color.White * 0.9f, 0f, Vector2.Zero, cs, SpriteEffects.None, 0f);
        }

        // game logo with a soft shadow
        if (Logo != null)
        {
            float ls = Math.Max(1, (float)Math.Floor(2 * s));
            var pos = new Vector2((int)((w - 400 * ls) / 2), (int)(70 * s));
            foreach (Rectangle part in LogoParts)
                b.Draw(Logo, pos + new Vector2(part.X + 4, part.Y + 4) * ls, part, Color.Black * 0.22f, 0f, Vector2.Zero, ls, SpriteEffects.None, 0f);
            foreach (Rectangle part in LogoParts)
                b.Draw(Logo, pos + new Vector2(part.X, part.Y) * ls, part, Color.White, 0f, Vector2.Zero, ls, SpriteEffects.None, 0f);
        }

        // what's loading
        int bw = (int)(600 * s), bh = Math.Max(6, (int)(14 * s)), bx = (w - bw) / 2, by = (int)(640 * s);
        if (Font != null)
        {
            float fs = Math.Max(1f, s);
            DrawCentered(b, Fit(Steps > 0 ? $"{Phase} ({Math.Min(Step, Steps)}/{Steps})" : Phase, bw / fs), w, 494 * s, fs, s);
            DrawCentered(b, Fit(DetailText, bw / fs), w, 528 * s, fs, s);
        }

        // progress bar with a walking junimo
        int edge = Math.Max(1, (int)(3 * s));
        b.Draw(Pixel, new Rectangle(bx - edge, by - edge, bw + 2 * edge, bh + 2 * edge), new Color(34, 66, 130));
        b.Draw(Pixel, new Rectangle(bx, by, bw, bh), new Color(50, 96, 180));
        int fill = (int)(bw * Math.Clamp(Progress, 0f, 1f));
        b.Draw(Pixel, new Rectangle(bx, by, fill, bh), new Color(255, 206, 74));
        b.Draw(Pixel, new Rectangle(bx, by, fill, Math.Max(1, bh / 4)), new Color(255, 236, 150));
        if (Junimo != null)
        {
            float js = Math.Max(1, (float)Math.Floor(3 * s));
            int frame = 16 + (int)(secs * 10) % 8; // walking right
            var src = new Rectangle(frame % 8 * 16, frame / 8 * 16, 16, 16);
            float jx = Math.Clamp(bx + fill - 8 * js, bx - 4 * js, bx + bw - 12 * js);
            float jy = by - 16 * js + (int)(secs * 10) % 2 * -js;
            b.Draw(Junimo, new Vector2((int)jx, (int)jy), src, new Color(120, 220, 90), 0f, Vector2.Zero, js, SpriteEffects.None, 0f);
        }

        b.End();
    }

    private static void DrawCentered(SpriteBatch b, string text, int width, float y, float scale, float s)
    {
        if (text.Length == 0) return;
        var pos = new Vector2((int)((width - Font!.MeasureString(text).X * scale) / 2), (int)y);
        b.DrawString(Font, text, pos + new Vector2(2 * s, 2 * s), ShadowColor, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
        b.DrawString(Font, text, pos, Color.White, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
    }

    private static string Fit(string text, float maxWidth)
    {
        if (Font == null || string.IsNullOrEmpty(text)) return text ?? "";
        try
        {
            if (Font.MeasureString(text).X <= maxWidth) return text;
            while (text.Length > 4 && Font.MeasureString(text + "...").X > maxWidth)
                text = text.Substring(0, text.Length - 1);
            return text + "...";
        }
        catch { return ""; }
    }
}
