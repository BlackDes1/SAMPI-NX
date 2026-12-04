using System.Collections.Generic;
using System.Collections.ObjectModel;
using Microsoft.Xna.Framework;
using StardewModdingAPI.Framework.Input;
using StardewModdingAPI.Framework.StateTracking;
using StardewModdingAPI.Framework.StateTracking.FieldWatchers;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Menus;

namespace StardewModdingAPI.Framework;

/// <summary>Monitors the entire game state for changes, virally spreading watchers into any new entities that get created.</summary>
internal class WatcherCore
{
    /*********
    ** Fields
    *********/
    /// <summary>The underlying watchers for convenience. These are accessible individually as separate properties.</summary>
    private readonly List<IWatcher> Watchers = [];


    /*********
    ** Accessors
    *********/
    /// <summary>Tracks changes to the window size.</summary>
    public readonly IValueWatcher<Point> WindowSizeWatcher;

    /// <summary>Tracks changes to the current player.</summary>
    public PlayerTracker? CurrentPlayerTracker;

    /// <summary>Tracks changes to the time of day (in 24-hour military format).</summary>
    public readonly IValueWatcher<int> TimeWatcher;

    /// <summary>Tracks changes to the save ID.</summary>
    public readonly IValueWatcher<ulong> SaveIdWatcher;

    /// <summary>Tracks changes to the game's locations.</summary>
    public WorldLocationsTracker LocationsWatcher { get; private set; }

    /// <summary>SMAPI-NX: whether <see cref="LocationsWatcher"/> is active. Tracking every location each tick is
    /// expensive on the Switch's interpreted runtime, so it's paused while no mod listens to world events.</summary>
    public bool LocationsTracked { get; private set; } = true;

    /// <summary>The game's location list, used to recreate <see cref="LocationsWatcher"/>.</summary>
    private readonly ObservableCollection<GameLocation> GameLocations;

    /// <summary>Tracks changes to <see cref="Game1.activeClickableMenu"/>.</summary>
    public readonly IValueWatcher<IClickableMenu> ActiveMenuWatcher;

    /// <summary>Tracks changes to the cursor position.</summary>
    public readonly IValueWatcher<ICursorPosition> CursorWatcher;

    /// <summary>Tracks changes to the mouse wheel scroll.</summary>
    public readonly IValueWatcher<int> MouseWheelScrollWatcher;

    /// <summary>Tracks changes to the content locale.</summary>
    public readonly IValueWatcher<LocalizedContentManager.LanguageCode> LocaleWatcher;


    /*********
    ** Public methods
    *********/
    /// <summary>Construct an instance.</summary>
    /// <param name="inputState">Manages input visible to the game.</param>
    /// <param name="gameLocations">The observable list of game locations.</param>
    public WatcherCore(SInputState inputState, ObservableCollection<GameLocation> gameLocations)
    {
        // init watchers
        this.CursorWatcher = WatcherFactory.ForEquatable(nameof(inputState.CursorPosition), () => inputState.CursorPosition);
        this.MouseWheelScrollWatcher = WatcherFactory.ForEquatable(nameof(inputState.MouseState.ScrollWheelValue), () => inputState.MouseState.ScrollWheelValue);
        this.SaveIdWatcher = WatcherFactory.ForEquatable(nameof(Game1.uniqueIDForThisGame), () => Game1.hasLoadedGame ? Game1.uniqueIDForThisGame : 0);
        this.WindowSizeWatcher = WatcherFactory.ForEquatable(nameof(Game1.viewport), () => new Point(Game1.viewport.Width, Game1.viewport.Height));
        this.TimeWatcher = WatcherFactory.ForEquatable(nameof(Game1.timeOfDay), () => Game1.timeOfDay);
        this.ActiveMenuWatcher = WatcherFactory.ForReference(nameof(Game1.activeClickableMenu), () => Game1.activeClickableMenu);
        this.GameLocations = gameLocations;
        this.LocationsWatcher = new WorldLocationsTracker(gameLocations, MineShaft.activeMines, VolcanoDungeon.activeLevels);
        this.LocaleWatcher = WatcherFactory.ForGenericEquality(nameof(LocalizedContentManager.CurrentLanguageCode), () => LocalizedContentManager.CurrentLanguageCode);
        this.Watchers.AddRange([
            this.CursorWatcher,
            this.MouseWheelScrollWatcher,
            this.SaveIdWatcher,
            this.WindowSizeWatcher,
            this.TimeWatcher,
            this.ActiveMenuWatcher,
            // SMAPI-NX: LocationsWatcher is updated separately below (upstream updated it twice per tick)
            this.LocaleWatcher
        ]);
    }

    /// <summary>Update the watchers and adjust for added or removed entities.</summary>
    public void Update()
    {
        // reset player
        if (Context.IsWorldReady)
        {
            if (this.CurrentPlayerTracker == null || this.CurrentPlayerTracker.Player != Game1.player)
            {
                this.CurrentPlayerTracker?.Dispose();
                this.CurrentPlayerTracker = new PlayerTracker(Game1.player);
            }
        }
        else
        {
            if (this.CurrentPlayerTracker != null)
            {
                this.CurrentPlayerTracker.Dispose();
                this.CurrentPlayerTracker = null;
            }
        }

        // update values
        foreach (IWatcher watcher in this.Watchers)
            watcher.Update();
        this.CurrentPlayerTracker?.Update();
        if (this.LocationsTracked)
            this.LocationsWatcher.Update();
    }

    /// <summary>SMAPI-NX: pause or resume location tracking. When resumed, the tracker is rebuilt from the current
    /// world state so changes made while paused aren't reported.</summary>
    /// <param name="enabled">Whether locations should be tracked.</param>
    /// <param name="trackChests">Whether chest inventories should be tracked.</param>
    public void SetLocationTracking(bool enabled, bool trackChests)
    {
        if (enabled == this.LocationsTracked && (!enabled || trackChests == this.LocationsWatcher.TrackChests))
            return;

        if (this.LocationsTracked)
            this.LocationsWatcher.Dispose();
        if (enabled)
        {
            this.LocationsWatcher = new WorldLocationsTracker(this.GameLocations, MineShaft.activeMines, VolcanoDungeon.activeLevels, trackChests);
            this.LocationsWatcher.Update();
            this.LocationsWatcher.Reset();
        }

        this.LocationsTracked = enabled;
    }

    /// <summary>Reset the current values as the baseline.</summary>
    public void Reset()
    {
        foreach (IWatcher watcher in this.Watchers)
            watcher.Reset();
        this.CurrentPlayerTracker?.Reset();
        if (this.LocationsTracked)
            this.LocationsWatcher.Reset();
    }
}
