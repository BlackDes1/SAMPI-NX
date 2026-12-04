using System.Collections.Generic;
using StardewModdingAPI.Framework.StateTracking.Comparers;
using StardewValley;

namespace StardewModdingAPI.Framework.StateTracking.Snapshots;

/// <summary>A frozen snapshot of the tracked game locations.</summary>
internal class WorldLocationsSnapshot
{
    /*********
    ** Fields
    *********/
    /// <summary>A map of tracked locations.</summary>
    private readonly Dictionary<GameLocation, LocationSnapshot> LocationsDict = new(new ObjectReferenceComparer<GameLocation>());

    /// <summary>The pooled list instance for <see cref="GetMissingLocations"/>.</summary>
    private static readonly List<GameLocation> PooledMissingLocations = [];


    /*********
    ** Accessors
    *********/
    /// <summary>Tracks changes to the location list.</summary>
    public SnapshotListDiff<GameLocation> LocationList { get; } = new();

    /// <summary>The tracked locations.</summary>
    public IReadOnlyCollection<LocationSnapshot> Locations => this.LocationsDict.Values;

    /// <summary>SMAPI-NX: the location snapshots updated in the current tick. Other snapshots have no changes.</summary>
    public IReadOnlyList<LocationSnapshot> UpdatedLocations => this.UpdatedImpl;

    /// <summary>SMAPI-NX: backing field for <see cref="UpdatedLocations"/>.</summary>
    private readonly List<LocationSnapshot> UpdatedImpl = [];

    /// <summary>SMAPI-NX: the tracker's <see cref="WorldLocationsTracker.LocationSetVersion"/> at the last missing-location check.</summary>
    private int LastLocationSetVersion = -1;


    /*********
    ** Public methods
    *********/
    /// <summary>Update the tracked values.</summary>
    /// <param name="watcher">The watcher to snapshot.</param>
    public void Update(WorldLocationsTracker watcher)
    {
        // update location list
        this.LocationList.Update(watcher.IsLocationListChanged, watcher.Added, watcher.Removed);

        // remove missing locations (SMAPI-NX: only when the tracked set changed)
        if (watcher.LocationSetVersion != this.LastLocationSetVersion)
        {
            foreach (var key in this.GetMissingLocations(watcher))
                this.LocationsDict.Remove(key);
            this.LastLocationSetVersion = watcher.LocationSetVersion;
        }

        // update locations (SMAPI-NX: only those the tracker updated this tick)
        this.UpdatedImpl.Clear();
        foreach (LocationTracker locationWatcher in watcher.UpdatedLocations)
        {
            if (!this.LocationsDict.TryGetValue(locationWatcher.Location, out LocationSnapshot? snapshot))
                this.LocationsDict[locationWatcher.Location] = snapshot = new LocationSnapshot(locationWatcher.Location);
            else if (!locationWatcher.Syncing)
                continue; // SMAPI-NX: unchanged and already cleared

            snapshot.Update(locationWatcher);
            this.UpdatedImpl.Add(snapshot);
        }
    }


    /*********
    ** Private methods
    *********/
    /// <summary>Get the watched locations which no longer exist in the world, if any.</summary>
    /// <param name="watcher">The location list tracker.</param>
    private List<GameLocation> GetMissingLocations(WorldLocationsTracker watcher)
    {
        List<GameLocation> list = WorldLocationsSnapshot.PooledMissingLocations;
        if (list.Count > 0)
            list.Clear();

        foreach (GameLocation location in this.LocationsDict.Keys)
        {
            if (!watcher.HasLocationTracker(location))
                list.Add(location);
        }

        return list;
    }
}
