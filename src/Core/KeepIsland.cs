using Il2CppMonomiPark.SlimeRancher.SceneManagement;
using MelonLoader;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DroneCam;

/// EXPERIMENT (cfg.keepIsland): when the player travels to another island while a drone is out on the island being left,
/// keep that island's scenes loaded so the drone can stay behind.
/// - The loader unloads a scene group one scene at a time (SceneLoader.EnqueueUnloadScene, logged as "Scene N"); for the
///   old island's scenes we queue a no-op step instead (a real queue handle, so the loader's bookkeeping stays happy).
/// - The new island's group loads low-detail stand-ins of the other islands (ProxyZone_*); the stand-in of a kept island
///   would overlap it, so that load becomes a no-op too (and its later unload).
/// - Coming back, loads of scenes that are still loaded become no-ops.
/// Scene names come from the loader's handle table (by asset GUID); names of scenes not loaded yet come from a cache
/// learned on earlier visits (saved to disk).
public static class KeepIsland
{
    static HarmonyLib.Harmony h;
    public static bool On => h != null;
    public static Func<IEnumerable<Vector3>> Drones = () => Array.Empty<Vector3>();
    public static readonly HashSet<string> Kept = new();         // island scenes we kept loaded (real names)
    static readonly HashSet<string> skippedLoads = new();         // stand-ins we never loaded (skip their unload too)
    static readonly Dictionary<string, string> names = new();     // asset GUID -> scene name
    static bool keepGroup;
    static string CachePath => Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, Core.Folder, "scenenames.txt");

    static bool IslandScene(string n) =>
        (n.StartsWith("zone") || n.StartsWith("environment")) && n != "zoneCore" && !n.Contains("Weather");

    public static void Setup()
    {
        if (h != null) return;
        try
        {
            LoadNames();
            h = new HarmonyLib.Harmony("dronecam.keepisland");
            h.UnpatchSelf();   // a previous copy of the core (hot reload) may still have its patches in
            var t = typeof(SceneLoader);
            var bf = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            HarmonyLib.HarmonyMethod P(string n) => new(typeof(KeepIsland).GetMethod(n, bf));
            h.Patch(t.GetMethod(nameof(SceneLoader.EnqueueUnloadSceneGroup)), prefix: P(nameof(GroupPrefix)));
            h.Patch(t.GetMethod(nameof(SceneLoader.EnqueueUnloadScene)), prefix: P(nameof(UnloadPrefix)));
            h.Patch(t.GetMethod(nameof(SceneLoader.EnqueueLoadScene)), prefix: P(nameof(LoadPrefix)));
            MelonLogger.Msg($"keepIsland: patched scene unload/load (experiment), {names.Count} scene names known");
        }
        catch (Exception e) { MelonLogger.Warning("keepIsland: " + e.Message); try { h?.UnpatchSelf(); } catch { } h = null; }
    }

    public static void Remove() { try { h?.UnpatchSelf(); } catch { } h = null; }

    // ---- scene names ----
    static void LoadNames()
    {
        try { foreach (var l in File.ReadAllLines(CachePath)) { var a = l.Split(' ', 2); if (a.Length == 2) names[a[0]] = a[1]; } } catch { }
    }
    /// Remember the names of every scene the loader holds right now.
    public static void Learn(SceneLoader l)
    {
        try
        {
            int n0 = names.Count;
            foreach (var kv in l._sceneHandles)
            {
                var pr = kv.Value; if (pr == null || pr.AssetReference == null) continue;
                string nm; try { nm = pr.Handle.Result.Scene.name; } catch { continue; }
                if (!string.IsNullOrEmpty(nm)) names[pr.AssetReference.AssetGUID] = nm;
            }
            if (names.Count != n0) File.WriteAllLines(CachePath, names.Select(kv => kv.Key + " " + kv.Value));
        }
        catch (Exception e) { MelonLogger.Warning("keepIsland learn: " + e.Message); }
    }
    static string NameOf(UnityEngine.AddressableAssets.AssetReference r)
    {
        try { return r != null && names.TryGetValue(r.AssetGUID, out var n) ? n : ""; } catch { return ""; }
    }

    public static string Dump(SceneLoader l)
    {
        Learn(l);
        var sb = new System.Text.StringBuilder($"kept: {string.Join(", ", Kept)}\nskipped stand-ins: {string.Join(", ", skippedLoads)}\n");
        foreach (var kv in l._sceneHandles)
        {
            string nm; try { nm = kv.Value.Handle.Result.Scene.name; } catch (Exception e) { nm = "err " + e.Message; }
            sb.Append($"{kv.Key} scene={nm}\n");
        }
        return sb.ToString();
    }

    /// Scenes the drones are in (the scene of the region around each drone).
    static HashSet<string> DroneScenes()
    {
        var set = new HashSet<string>();
        var regs = UnityEngine.Object.FindObjectsOfType<Il2CppMonomiPark.SlimeRancher.Regions.Region>();
        foreach (var p in Drones())
            foreach (var r in regs)
                if (r && r.Bounds.Contains(p)) { set.Add(r.gameObject.scene.name); }
        return set;
    }

    /// Recovery: have the loader itself unload loaded island scenes whose name matches (its own path, so its handle table stays right).
    public static string LoaderUnload(SceneLoader l, Func<string, bool> match)
    {
        var sb = new System.Text.StringBuilder();
        var todo = new List<(string key, UnityEngine.AddressableAssets.AssetReference r, string nm)>();
        foreach (var kv in l._sceneHandles)
        {
            string nm; try { nm = kv.Value.Handle.Result.Scene.name; } catch { continue; }
            if (IslandScene(nm) && match(nm)) todo.Add((kv.Key, kv.Value.AssetReference, nm));
        }
        foreach (var (key, r, nm) in todo) { l.EnqueueUnloadScene(nm, r); sb.Append("unloading " + nm + "\n"); }
        Kept.Clear(); skippedLoads.Clear();
        return sb.Length > 0 ? sb.ToString() : "nothing to unload";
    }

    /// Unload every scene we kept (going to the menu, experiment switched off).
    public static void DropKept(string why)
    {
        foreach (var n in Kept.ToList())
            try { var sc = SceneManager.GetSceneByName(n); if (sc.isLoaded) SceneManager.UnloadSceneAsync(sc); } catch (Exception e) { MelonLogger.Warning($"keepIsland drop {n}: {e.Message}"); }
        MelonLogger.Msg($"keepIsland: dropped {Kept.Count} kept scenes ({why})");
        Kept.Clear(); skippedLoads.Clear();
    }

    static SceneLoaderQueueHandle Noop(SceneLoader l, string what) =>
        l.Enqueue("DroneCam " + what, (Il2CppSystem.Action)new System.Action(() => { }));

    // ---- patches ----
    static void GroupPrefix(SceneLoader __instance, SceneGroup __0, SceneGroup __1)
    {
        try
        {
            Learn(__instance);
            bool toGameplay = __0 && __1 && __0.IsGameplay && __1.IsGameplay && __0.Pointer != __1.Pointer;
            var ds = toGameplay ? DroneScenes() : new HashSet<string>();
            // a drone is on the island being left (not on one we're already holding)
            keepGroup = toGameplay && ds.Any(n => IslandScene(n) && !Kept.Contains(n));
            MelonLogger.Msg($"keepIsland: group {(__0 ? __0.name : "-")} -> {(__1 ? __1.name : "-")} drones in [{string.Join(",", ds)}] keep={keepGroup}");
            if (!toGameplay && Kept.Count > 0) DropKept("leaving to " + (__1 ? __1.name : "-"));
        }
        catch (Exception e) { keepGroup = false; MelonLogger.Warning("keepIsland group: " + e.Message); }
    }

    static bool UnloadPrefix(SceneLoader __instance, string __0, UnityEngine.AddressableAssets.AssetReference __1, ref SceneLoaderQueueHandle __result)
    {
        try
        {
            var nm = NameOf(__1);
            if (skippedLoads.Remove(nm)) { MelonLogger.Msg($"keepIsland: unload {nm} -> never loaded, skipped"); __result = Noop(__instance, "skip " + nm); return false; }
            if (Kept.Contains(nm)) { MelonLogger.Msg($"keepIsland: unload {nm} -> still kept"); __result = Noop(__instance, "kept " + nm); return false; }
            bool keep = keepGroup && IslandScene(nm);
            MelonLogger.Msg($"keepIsland: unload {__0} = {nm} -> {(keep ? "KEPT" : "unload")}");
            if (!keep) return true;
            Kept.Add(nm);
            __result = Noop(__instance, "keep " + nm);
            return false;
        }
        catch (Exception e) { MelonLogger.Warning("keepIsland unload: " + e.Message); return true; }
    }

    static bool LoadPrefix(SceneLoader __instance, string __0, UnityEngine.AddressableAssets.AssetReference __1, ref SceneLoaderQueueHandle __result)
    {
        try
        {
            var nm = NameOf(__1);
            if (nm == "") { MelonLogger.Msg($"keepIsland: load {__0} = (unknown name) -> load"); return true; }
            if (Kept.Contains(nm))
            {
                Kept.Remove(nm);
                if (SceneManager.GetSceneByName(nm).isLoaded) { MelonLogger.Msg($"keepIsland: load {nm} -> still loaded, skipped"); __result = Noop(__instance, "still loaded " + nm); return false; }
                MelonLogger.Msg($"keepIsland: load {nm} -> kept one is gone, loading");
                return true;
            }
            // the stand-in of an island we hold for real would overlap it
            if (nm.StartsWith("ProxyZone_"))
            {
                var what = nm.Substring("ProxyZone_".Length);
                if (Kept.Any(k => k.Contains(what)))
                {
                    MelonLogger.Msg($"keepIsland: load {nm} -> stand-in of a kept island, skipped");
                    skippedLoads.Add(nm); __result = Noop(__instance, "no stand-in " + nm); return false;
                }
            }
            MelonLogger.Msg($"keepIsland: load {nm} -> load");
            return true;
        }
        catch (Exception e) { MelonLogger.Warning("keepIsland load: " + e.Message); return true; }
    }
}
