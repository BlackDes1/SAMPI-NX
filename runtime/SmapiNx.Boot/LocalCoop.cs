using System;
using System.IO;
using System.Net;
using System.Reflection;
using HarmonyLib;

/// <summary>Local split screen: the other players connect to the host over localhost (Lidgren). The Switch runtime has no
/// System.Net.NetworkInformation, which stopped the local server from starting, and name lookups can fail without a network.
/// Neither is needed for a connection inside the console.</summary>
static class LocalCoop
{
    public static void Install(string dir, Assembly game)
    {
        var util = Assembly.LoadFrom(Path.Combine(dir, "Lidgren.Network.dll")).GetType("Lidgren.Network.NetUtility", true);
        var h = new Harmony("smapi-nx.localcoop");
        h.Patch(AccessTools.Method(util, "GetNetworkInterface"), prefix: new HarmonyMethod(typeof(LocalCoop), nameof(NoInterface)));
        h.Patch(AccessTools.Method(util, "Resolve", new[] { typeof(string) }), prefix: new HarmonyMethod(typeof(LocalCoop), nameof(LocalhostIsLoopback)));
        h.Patch(AccessTools.Method(game.GetType("StardewValley.Network.LidgrenServer", true), "IsLocal"), prefix: new HarmonyMethod(typeof(LocalCoop), nameof(LoopbackIsLocal)));
        Boot.Log("local split screen fix installed");
    }

    /// <summary>Lidgren handles null here.</summary>
    static bool NoInterface(ref object __result)
    {
        __result = null;
        return false;
    }

    static bool LocalhostIsLoopback(string __0, ref IPAddress __result)
    {
        if (!string.Equals(__0?.Trim(), "localhost", StringComparison.OrdinalIgnoreCase))
            return true;
        __result = IPAddress.Loopback;
        return false;
    }

    /// <summary>The original also looks up the console's own host name, and returns false when that fails.</summary>
    static bool LoopbackIsLocal(string __0, ref bool __result)
    {
        if (!IPAddress.TryParse(__0, out IPAddress ip) || !IPAddress.IsLoopback(ip))
            return true;
        __result = true;
        return false;
    }
}
