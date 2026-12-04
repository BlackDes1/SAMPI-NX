using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using StardewModdingAPI.Framework.StateTracking.FieldWatchers;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Objects;
using StardewValley.TerrainFeatures;
using SObject = StardewValley.Object;

namespace StardewModdingAPI.Framework.StateTracking;

/// <summary>Tracks changes to a location's data.</summary>
internal class LocationTracker : IWatcher
{
    /*********
    ** Fields
    *********/
    /// <summary>The underlying watchers.</summary>
    private readonly List<IWatcher> Watchers = [];


    /*********
    ** Accessors
    *********/
    /// <inheritdoc />
    public string Name { get; }

    /// <inheritdoc />
    /// <remarks>This covers added/removed chests in the location, but *not* changes to chest inventories; see <see cref="ChestWatchers"/> for those.</remarks>
    public bool IsChanged { get; private set; }

    /// <summary>SMAPI-NX: whether this tracker was updated in the current tick (i.e. it had changes to report or clear).</summary>
    public bool Syncing { get; private set; } = true;

    /// <summary>SMAPI-NX: whether a watched collection changed since the last update.</summary>
    private bool Dirty = true;

    /// <summary>SMAPI-NX: whether the last update reported changes, so the next one must run to clear the snapshot.</summary>
    private bool PendingClear = true;

    /// <summary>SMAPI-NX: whether a watcher can't report changes, so the location must be checked every tick.</summary>
    private readonly bool AlwaysDirty;

    /// <summary>SMAPI-NX: whether chest inventories are tracked.</summary>
    private readonly bool TrackChests;

    /// <summary>SMAPI-NX: mark the location as changed.</summary>
    private void MarkDirty()
    {
        if (this.Dirty)
            return;
        this.Dirty = true;
        this.OnDirty?.Invoke(this);
    }

    /// <summary>SMAPI-NX: called the first time the location changes after an update, so the world tracker can queue it.</summary>
    public Action<LocationTracker>? OnDirty { get; set; }

    /// <summary>SMAPI-NX: whether the next tick must update this tracker.</summary>
    public bool NeedsUpdate => this.Dirty || this.AlwaysDirty || this.PendingClear || this.ChestWatchers.Count > 0;

    /// <summary>The tracked location.</summary>
    public GameLocation Location { get; }

    /// <summary>Tracks added or removed buildings.</summary>
    public ICollectionWatcher<Building> BuildingsWatcher { get; }

    /// <summary>Tracks added or removed debris.</summary>
    public ICollectionWatcher<Debris> DebrisWatcher { get; }

    /// <summary>Tracks added or removed large terrain features.</summary>
    public ICollectionWatcher<LargeTerrainFeature> LargeTerrainFeaturesWatcher { get; }

    /// <summary>Tracks added or removed NPCs.</summary>
    public ICollectionWatcher<NPC> NpcsWatcher { get; }

    /// <summary>Tracks added or removed objects.</summary>
    public IDictionaryWatcher<Vector2, SObject> ObjectsWatcher { get; }

    /// <summary>Tracks added or removed terrain features.</summary>
    public IDictionaryWatcher<Vector2, TerrainFeature> TerrainFeaturesWatcher { get; }

    /// <summary>Tracks added or removed furniture.</summary>
    public ICollectionWatcher<Furniture> FurnitureWatcher { get; }

    /// <summary>Tracks items added or removed to chests.</summary>
    public IDictionary<Vector2, ChestTracker> ChestWatchers { get; } = new Dictionary<Vector2, ChestTracker>();


    /*********
    ** Public methods
    *********/
    /// <summary>Construct an instance.</summary>
    /// <param name="location">The location to track.</param>
    public LocationTracker(GameLocation location, bool trackChests = true)
    {
        this.TrackChests = trackChests;
        this.Name = $"Locations.{location.NameOrUniqueName}";
        this.Location = location;

        // init watchers
        this.BuildingsWatcher = WatcherFactory.ForNetCollection($"{this.Name}.{nameof(location.buildings)}", location.buildings);
        this.DebrisWatcher = WatcherFactory.ForNetCollection($"{this.Name}.{nameof(location.debris)}", location.debris);
        this.LargeTerrainFeaturesWatcher = WatcherFactory.ForNetCollection($"{this.Name}.{nameof(location.largeTerrainFeatures)}", location.largeTerrainFeatures);
        this.NpcsWatcher = WatcherFactory.ForNetCollection($"{this.Name}.{nameof(location.characters)}", location.characters);
        this.ObjectsWatcher = WatcherFactory.ForNetDictionary($"{this.Name}.{nameof(location.netObjects)}", location.netObjects);
        this.TerrainFeaturesWatcher = WatcherFactory.ForNetDictionary($"{this.Name}.{nameof(location.terrainFeatures)}", location.terrainFeatures);
        this.FurnitureWatcher = WatcherFactory.ForNetCollection($"{this.Name}.{nameof(location.furniture)}", location.furniture);

        this.Watchers.AddRange([
            this.BuildingsWatcher,
            this.DebrisWatcher,
            this.LargeTerrainFeaturesWatcher,
            this.NpcsWatcher,
            this.ObjectsWatcher,
            this.TerrainFeaturesWatcher,
            this.FurnitureWatcher
        ]);

        // SMAPI-NX: get notified about changes, so unchanged locations can be skipped each tick
        foreach (IWatcher watcher in this.Watchers)
        {
            if (watcher is BaseDisposableWatcher eventWatcher)
                eventWatcher.OnChanged = this.MarkDirty;
            else
                this.AlwaysDirty = true;
        }

        if (this.TrackChests)
            this.UpdateChestWatcherList(added: location.Objects.Pairs, removed: []);
    }

    /// <inheritdoc />
    public void Update()
    {
        // SMAPI-NX: skip locations with no changes since the last tick (and nothing left to clear in the snapshot)
        this.Syncing = this.Dirty || this.AlwaysDirty || this.PendingClear || this.ChestWatchers.Count > 0;
        if (!this.Syncing)
            return;
        this.PendingClear = this.Dirty;
        this.Dirty = false;

        // track changes to location content
        bool changed = false;
        foreach (IWatcher watcher in this.Watchers)
        {
            watcher.Update();

            if (!changed && watcher.IsChanged)
                changed = true;
        }
        this.IsChanged = changed;

        // add/remove chests to match
        if (changed && this.TrackChests && this.ObjectsWatcher.IsChanged)
            this.UpdateChestWatcherList(added: this.ObjectsWatcher.Added, removed: this.ObjectsWatcher.Removed);

        // update chest inventory watchers
        foreach (var watcher in this.ChestWatchers)
            watcher.Value.Update();
    }

    /// <inheritdoc />
    public void Reset()
    {
        if (!this.Syncing) // SMAPI-NX: nothing changed since the last reset
            return;

        this.IsChanged = false;

        foreach (IWatcher watcher in this.Watchers)
            watcher.Reset();

        foreach (var watcher in this.ChestWatchers)
            watcher.Value.Reset();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (IWatcher watcher in this.Watchers)
            watcher.Dispose();

        foreach (ChestTracker watcher in this.ChestWatchers.Values)
            watcher.Dispose();
    }


    /*********
    ** Private methods
    *********/
    /// <summary>Update the watcher list for added or removed chests.</summary>
    /// <param name="added">The objects added to the location.</param>
    /// <param name="removed">The objects removed from the location.</param>
    private void UpdateChestWatcherList(IEnumerable<KeyValuePair<Vector2, SObject>> added, IEnumerable<KeyValuePair<Vector2, SObject>> removed)
    {
        // remove unused watchers
        foreach ((Vector2 tile, SObject? obj) in removed)
        {
            if (obj is Chest && this.ChestWatchers.TryGetValue(tile, out ChestTracker? watcher))
            {
                watcher.Dispose();
                this.ChestWatchers.Remove(tile);
            }
        }

        // add new watchers
        foreach ((Vector2 tile, SObject? obj) in added)
        {
            if (obj is Chest chest && !this.ChestWatchers.ContainsKey(tile))
                this.ChestWatchers.Add(tile, new ChestTracker($"{this.Name}.chest({tile})", chest));
        }
    }
}
