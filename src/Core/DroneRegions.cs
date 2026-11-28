using Il2CppMonomiPark.SlimeRancher.Regions;
using UnityEngine;

namespace DroneCam;

/// Keeps the world around a drone loaded, the way the game does around the player, but with the drone's own
/// reference counts. (A second RegionLoader component shares the game's region lists with the player's loader:
/// putting a drone away released the player's ground -> fall-through; a far drone fought the player's loader -> flicker.)
public class DroneRegions
{
    readonly Vector3 loadSize, wakeSize;
    const float Buffer = 1.1f;                         // let go only a bit past where we picked up (no churn at the edge)
    readonly HashSet<IntPtr> loaded = new(), awake = new();
    readonly Dictionary<IntPtr, Region> byPtr = new();
    float next;
    static Region[] all; static float allAt;

    public DroneRegions(Vector3 load, Vector3 wake) { loadSize = load; wakeSize = wake; }

    public int Loaded => loaded.Count;
    public int Awake => awake.Count;

    static Region[] All()
    {
        if (all == null || Time.unscaledTime - allAt > 5f) { all = UnityEngine.Object.FindObjectsOfType<Region>(); allAt = Time.unscaledTime; }
        return all;
    }

    public void Tick(Vector3 pos)
    {
        if (Time.unscaledTime < next) return;
        next = Time.unscaledTime + 0.5f;
        var lb = new Bounds(pos, loadSize); var lbOut = new Bounds(pos, loadSize * Buffer);
        var wb = new Bounds(pos, wakeSize); var wbOut = new Bounds(pos, wakeSize * Buffer);
        foreach (var r in All())
        {
            if (!r) continue;
            var p = r.Pointer; var b = r.Bounds;
            bool inL = b.Intersects(lb), keepL = b.Intersects(lbOut);
            bool inW = b.Intersects(wb), keepW = b.Intersects(wbOut);
            if (inL && loaded.Add(p)) { byPtr[p] = r; r.AddNonProxiedReference(); }
            else if (!keepL && loaded.Remove(p)) r.RemoveNonProxiedReference();
            if (inW && awake.Add(p)) { byPtr[p] = r; r.AddNonHibernateReference(); }
            else if (!keepW && awake.Remove(p)) r.RemoveNonHibernateReference();
        }
    }

    /// Give back every reference this drone holds (only ours: the player's are untouched).
    public string Release()
    {
        int l = 0, w = 0;
        foreach (var p in loaded) if (byPtr.TryGetValue(p, out var r) && r) { r.RemoveNonProxiedReference(); l++; }
        foreach (var p in awake) if (byPtr.TryGetValue(p, out var r) && r) { r.RemoveNonHibernateReference(); w++; }
        loaded.Clear(); awake.Clear(); byPtr.Clear();
        return $"drone regions released ({l} loaded, {w} awake)";
    }
}
