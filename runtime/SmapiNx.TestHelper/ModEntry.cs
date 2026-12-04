using System;
using System.IO;
using System.Linq;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Menus;

namespace SmapiNx.TestHelper
{
    /// <summary>SMAPI-NX test automation. Creates the test save once (only if the Saves folder has no save) and
    /// writes the observed state to testhelper-status.txt in the mod folder. Loading is done by the test through
    /// the game's own LOAD menu.</summary>
    public class ModEntry : Mod
    {
        private string statusPath;
        private int titleTicks;
        private bool creating;

        public override void Entry(IModHelper helper)
        {
            this.statusPath = Path.Combine(helper.DirectoryPath, "testhelper-status.txt");
            File.WriteAllText(this.statusPath, $"started {DateTime.Now:s}{Environment.NewLine}");
            helper.Events.GameLoop.UpdateTicked += this.OnUpdateTicked;
            helper.Events.GameLoop.UpdateTicked += this.WatchLoadMenu;
            helper.Events.GameLoop.SaveLoaded += (s, e) => this.Status($"SaveLoaded: {Constants.SaveFolderName} player={Game1.player.Name} farm={Game1.player.farmName.Value} date={SDate()}");
            helper.Events.GameLoop.DayStarted += (s, e) => this.Status($"DayStarted: {SDate()} location={Game1.currentLocation?.Name} mods={helper.ModRegistry.GetAll().Count()}");
            helper.Events.GameLoop.Saved += (s, e) => this.Status($"Saved: {Constants.SaveFolderName} {SDate()}");
            this.Status($"saves folder: {Constants.SavesPath} existing: {string.Join(", ", ExistingSaves())}");
        }

        private static string SDate() => $"{Game1.currentSeason} {Game1.dayOfMonth} Y{Game1.year}";

        private static string[] ExistingSaves()
            => Directory.Exists(Constants.SavesPath)
                ? Directory.GetDirectories(Constants.SavesPath)
                    .Where(dir => File.Exists(Path.Combine(dir, Path.GetFileName(dir))) && File.Exists(Path.Combine(dir, "SaveGameInfo")))
                    .Select(Path.GetFileName).ToArray()
                : Array.Empty<string>();

        private void Status(string line)
        {
            this.Monitor.Log(line, LogLevel.Info);
            File.AppendAllText(this.statusPath, $"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}");
        }

        private bool loadMenuReported;

        /// <summary>Report when the LOAD menu has finished listing saves (the test then selects the first slot).</summary>
        private bool titleReported;
        private int titleReadyChecks;

        private void WatchLoadMenu(object sender, UpdateTickedEventArgs e)
        {
            if (!e.IsMultipleOf(30))
                return;

            // report once the title screen accepts input (logo animation finished)
            if (!this.titleReported && Game1.activeClickableMenu is TitleMenu title && TitleMenu.subMenu == null
                && this.Helper.Reflection.GetField<bool>(title, "titleInPosition").GetValue()
                && this.Helper.Reflection.GetMethod(title, "ShouldAllowInteraction").Invoke<bool>()
                && ++this.titleReadyChecks >= 4) // stable for ~2 s
            {
                this.titleReported = true;
                this.Status("title ready");
            }

            if (this.loadMenuReported)
                return;
            if (TitleMenu.subMenu is LoadGameMenu menu && !menu.IsDoingTask())
            {
                this.loadMenuReported = true;
                this.Status("load menu ready");
                this.Helper.Events.GameLoop.UpdateTicked -= this.WatchLoadMenu;
            }
        }

        private void OnUpdateTicked(object sender, UpdateTickedEventArgs e)
        {
            if (this.creating || Context.IsWorldReady || Game1.activeClickableMenu is not TitleMenu title)
                return;

            // wait until the title screen has settled (3 s)
            if (++this.titleTicks < 180)
                return;

            if (ExistingSaves().Length > 0)
            {
                this.Helper.Events.GameLoop.UpdateTicked -= this.OnUpdateTicked;
                this.Status("test save exists: not creating another (load it through the LOAD menu)");
                return;
            }

            this.creating = true;
            this.Status("no save found: creating test save 'SmapiNxTest'");
            Game1.player.Name = "SmapiNxTest";
            Game1.player.displayName = "SmapiNxTest";
            Game1.player.farmName.Value = "SMAPINX";
            Game1.player.favoriteThing.Value = "Mods";
            Game1.player.isCustomized.Value = true;
            Game1.whichFarm = 0;
            title.createdNewCharacter(skipIntro: true);
            this.Helper.Events.GameLoop.UpdateTicked -= this.OnUpdateTicked;
        }
    }
}
