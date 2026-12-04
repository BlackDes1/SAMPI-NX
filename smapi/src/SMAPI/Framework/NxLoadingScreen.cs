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
    private static Texture2D? Logo, Cursors, Junimo, Pixel;
    private static SpriteFont? Font;
    private static SpriteBatch? Batch;

    private static readonly Color TextColor = new(34, 17, 34);
    private static readonly Color DetailColor = new(86, 22, 12);
    private static readonly Color ShadowColor = new(206, 156, 95);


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
            Content?.Unload();
            Content?.Dispose();
        }
        catch { /* best effort */ }
        Batch = null; Pixel = null; Content = null; Logo = Cursors = Junimo = null; Font = null;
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
        Content = new ContentManager(GameRunner.instance.Services, "Content");
        Logo = TryLoad<Texture2D>("Minigames/TitleButtons");
        Cursors = TryLoad<Texture2D>("LooseSprites/Cursors");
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

        // sky (title screen colours) and a strip of grass
        const int bands = 24;
        for (int i = 0; i < bands; i++)
        {
            Color c = Color.Lerp(new Color(64, 120, 232), new Color(156, 210, 255), i / (float)(bands - 1));
            int y0 = h * i / bands, y1 = h * (i + 1) / bands;
            b.Draw(Pixel, new Rectangle(0, y0, w, y1 - y0), c);
        }
        int groundH = (int)(40 * s);
        b.Draw(Pixel, new Rectangle(0, h - groundH, w, groundH), new Color(76, 140, 44));
        b.Draw(Pixel, new Rectangle(0, h - groundH, w, Math.Max(1, (int)(6 * s))), new Color(124, 190, 64));

        // game logo
        float ls = Math.Max(1, (float)Math.Floor(2 * s));
        if (Logo != null)
            b.Draw(Logo, new Vector2((int)((w - 398 * ls) / 2), (int)(24 * s)), new Rectangle(0, 0, 398, 187), Color.White, 0f, Vector2.Zero, ls, SpriteEffects.None, 0f);

        // dialogue-style panel
        int pw = (int)(760 * s), ph = (int)(170 * s);
        int px = (w - pw) / 2, py = (int)(h - groundH - ph - 36 * s);
        DrawBox(b, px, py, pw, ph, 4 * s);

        int margin = (int)(36 * s);
        if (Font != null)
        {
            float fs = Math.Max(1f, s);
            string title = Steps > 0 ? $"{Phase} ({Math.Min(Step, Steps)}/{Steps})" : Phase;
            DrawText(b, title, new Vector2(px + margin, py + 28 * s), TextColor, fs, s);
            string time = $"{secs:0} s";
            float tw = Font.MeasureString(time).X * fs;
            DrawText(b, time, new Vector2(px + pw - margin - tw, py + 28 * s), DetailColor, fs, s);
            string detail = Fit(DetailText, (pw - 2 * margin) / fs);
            if (detail.Length > 0)
                b.DrawString(Font, detail, new Vector2(px + margin, py + 28 * s + Font.LineSpacing * fs + 4 * s), DetailColor, 0f, Vector2.Zero, fs, SpriteEffects.None, 0f);
        }

        // progress bar with a walking junimo
        int bx = px + margin, bw = pw - 2 * margin, bh = Math.Max(6, (int)(18 * s));
        int by = (int)(py + ph - 28 * s - bh);
        int edge = Math.Max(1, (int)(3 * s));
        b.Draw(Pixel, new Rectangle(bx - edge, by - edge, bw + 2 * edge, bh + 2 * edge), new Color(92, 46, 16));
        b.Draw(Pixel, new Rectangle(bx, by, bw, bh), new Color(173, 120, 72));
        int fill = (int)(bw * Math.Clamp(Progress, 0f, 1f));
        b.Draw(Pixel, new Rectangle(bx, by, fill, bh), new Color(96, 184, 48));
        b.Draw(Pixel, new Rectangle(bx, by, fill, Math.Max(1, bh / 4)), new Color(150, 222, 88));
        if (Junimo != null)
        {
            float js = Math.Max(1, (float)Math.Floor(3 * s));
            int frame = 16 + (int)(secs * 10) % 8; // walking right
            var src = new Rectangle(frame % 8 * 16, frame / 8 * 16, 16, 16);
            float jx = Math.Clamp(bx + fill - 8 * js, bx - 4 * js, bx + bw - 12 * js);
            float jy = by - 16 * js + 3 * js + (int)(secs * 10) % 2 * -js;
            b.Draw(Junimo, new Vector2((int)jx, (int)jy), src, new Color(120, 220, 90), 0f, Vector2.Zero, js, SpriteEffects.None, 0f);
        }

        b.End();
    }

    private static void DrawText(SpriteBatch b, string text, Vector2 pos, Color color, float scale, float s)
    {
        b.DrawString(Font, text, pos + new Vector2(2 * s, 2 * s), ShadowColor, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
        b.DrawString(Font, text, pos, color, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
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

    /// <summary>Nine-slice of the game's beige menu box (Cursors 384,373 18x18, 6px corners).</summary>
    private static void DrawBox(SpriteBatch b, int x, int y, int width, int height, float scale)
    {
        if (Cursors == null)
        {
            b.Draw(Pixel, new Rectangle(x, y, width, height), new Color(255, 210, 132));
            return;
        }
        const int sx = 384, sy = 373, c = 6;
        int cs = (int)(c * scale);
        int innerW = width - 2 * cs, innerH = height - 2 * cs;
        Texture2D t = Cursors;
        // centre, edges, corners
        b.Draw(t, new Rectangle(x + cs, y + cs, innerW, innerH), new Rectangle(sx + c, sy + c, c, c), Color.White);
        b.Draw(t, new Rectangle(x + cs, y, innerW, cs), new Rectangle(sx + c, sy, c, c), Color.White);
        b.Draw(t, new Rectangle(x + cs, y + height - cs, innerW, cs), new Rectangle(sx + c, sy + 2 * c, c, c), Color.White);
        b.Draw(t, new Rectangle(x, y + cs, cs, innerH), new Rectangle(sx, sy + c, c, c), Color.White);
        b.Draw(t, new Rectangle(x + width - cs, y + cs, cs, innerH), new Rectangle(sx + 2 * c, sy + c, c, c), Color.White);
        b.Draw(t, new Rectangle(x, y, cs, cs), new Rectangle(sx, sy, c, c), Color.White);
        b.Draw(t, new Rectangle(x + width - cs, y, cs, cs), new Rectangle(sx + 2 * c, sy, c, c), Color.White);
        b.Draw(t, new Rectangle(x, y + height - cs, cs, cs), new Rectangle(sx, sy + 2 * c, c, c), Color.White);
        b.Draw(t, new Rectangle(x + width - cs, y + height - cs, cs, cs), new Rectangle(sx + 2 * c, sy + 2 * c, c, c), Color.White);
    }
}
