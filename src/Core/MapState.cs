using UnityEngine;
using UnityEngine.UI;

namespace DroneCam;

/// The game's own world map (RainbowIslandMap prefab) spawned off-screen, so its components work out
/// what this save has uncovered: fog per area, gordos, plort doors, links to the other islands.
public static class MapState
{
    const string MapGuid = "1a06e161f727dd644a42c22e1ae3ebc8";   // RainbowIslandMap.prefab (Assets/UI/Map) in the addressables catalog
    static GameObject holder, inst;

    public static string Spawn(string key = null)
    {
        if (inst) return "already";
        GameObject prefab = null;
        foreach (var g in Resources.FindObjectsOfTypeAll<GameObject>()) if (g && g.name == "RainbowIslandMap" && !g.transform.parent) { prefab = g; break; }   // already loaded (map opened once)
        if (!prefab)
        {
            var h = UnityEngine.AddressableAssets.Addressables.LoadAssetAsync<GameObject>((Il2CppSystem.String)(key ?? MapGuid));
            prefab = h.WaitForCompletion();
            if (!prefab) return "load failed: " + h.Status + " " + h.OperationException?.Message;
        }
        holder = new GameObject("DroneCamMapState");
        UnityEngine.Object.DontDestroyOnLoad(holder);
        holder.transform.position = new Vector3(0, -5000, 0);
        var cv = holder.AddComponent<Canvas>();
        cv.renderMode = RenderMode.WorldSpace;
        cv.enabled = false;                       // never drawn: only used to read the map's state (its fog showed up around the player)
        holder.layer = 5;
        inst = UnityEngine.Object.Instantiate(prefab, holder.transform, false);
        return "spawned " + inst.name;
    }

    static GameObject prefabCache;
    static GameObject Prefab()
    {
        if (prefabCache) return prefabCache;
        foreach (var g in Resources.FindObjectsOfTypeAll<GameObject>()) if (g && g.name == "RainbowIslandMap" && !g.transform.parent) { prefabCache = g; return g; }
        var h = UnityEngine.AddressableAssets.Addressables.LoadAssetAsync<GameObject>((Il2CppSystem.String)MapKey);
        prefabCache = h.WaitForCompletion();
        return prefabCache;
    }
    const string MapKey = "0de809e178c46f745ae4b89067d160b9";

    static string J(string s) => (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");

    /// Spawn the map hidden, ask its pieces what this save shows, and delete it again before anything is drawn.
    /// JSON: fog areas still covered, gordos, plort doors, island teleporters (map coords == world x,z).
    public static string Read()
    {
        var prefab = Prefab();
        if (!prefab) return "{}";
        var ed = Resources.FindObjectsOfTypeAll<Il2CppMonomiPark.SlimeRancher.Event.EventDirector>().FirstOrDefault();
        var gameModel = Il2Cpp.SceneContext.Instance ? Il2Cpp.SceneContext.Instance.GameModel : null;
        var md = Resources.FindObjectsOfTypeAll<Il2CppMonomiPark.SlimeRancher.Map.MapDirector>().FirstOrDefault();
        var h = new GameObject("DroneCamMapRead");
        h.layer = 31;
        var cv = h.AddComponent<Canvas>(); cv.renderMode = RenderMode.WorldSpace; cv.enabled = false;
        h.transform.position = new Vector3(0, -5000, 0);
        GameObject m = null;
        var sb = new System.Text.StringBuilder("{");
        try
        {
            m = UnityEngine.Object.Instantiate(prefab, h.transform, false);
            foreach (var c in m.GetComponentsInChildren<Canvas>(true)) c.enabled = false;
            var root = m.transform;
            string P(Transform t) { var l = root.InverseTransformPoint(t.position); return $"\"x\":{l.x:F1},\"z\":{l.y:F1}"; }
            string Spr(UnityEngine.UI.Image im) => im && im.sprite ? im.sprite.name : "";

            sb.Append("\"fog\":[");
            bool first = true;
            foreach (var f in m.GetComponentsInChildren<Il2CppMonomiPark.SlimeRancher.UI.Map.FogMapElement>(true))
            {
                bool rev = false; try { rev = ed != null && f.ShouldBeRevealed(ed); } catch { }
                if (rev) continue;
                sb.Append(first ? "" : ",").Append($"\"{J(f.name)}\""); first = false;
            }
            sb.Append("],\"gordos\":[");
            first = true;
            foreach (var g in m.GetComponentsInChildren<Il2CppMonomiPark.SlimeRancher.UI.Map.GordoMarkerUI>(true))
            {
                // the map normally gets this from save data: a gordo shows once it's been seen, until it pops
                bool show = false;
                try { var gm = gameModel?.GetGordoModel(g._gordoIdentifier); show = gm != null && gm.GordoSeen && !gm.HasPopped(); } catch { }
                if (!show) continue;
                var t = g._identifiableType;
                sb.Append(first ? "" : ",").Append($"{{{P(g.transform)},\"t\":\"{J(t ? t.name : "")}\",\"icon\":\"{J(t && t.icon ? t.icon.name : Spr(g._iconImage))}\"}}"); first = false;
            }
            sb.Append("],\"doors\":[");
            first = true;
            foreach (var d in m.GetComponentsInChildren<Il2CppMonomiPark.SlimeRancher.UI.Map.PuzzleSlotMarkerUI>(true))
            {
                bool disc = false, solved = false;
                try { disc = d.CheckIsDiscovered(); } catch { }
                if (!disc) continue;
                try { solved = d.CalculateIsSolved(); } catch { }
                try { d.UpdateDisplay(); } catch { }
                sb.Append(first ? "" : ",").Append($"{{{P(d.transform)},\"solved\":{(solved ? "true" : "false")},\"icon\":\"{J(Spr(d._iconElement))}\"}}"); first = false;
            }
            sb.Append("],\"tele\":[");
            first = true;
            foreach (var a in m.GetComponentsInChildren<Il2CppMonomiPark.SlimeRancher.UI.Map.AncientTeleporterMarkerUI>(true))
            {
                bool disc = false; try { disc = a.CheckHasBeenDiscovered(); } catch { }
                var im = a.GetComponent<UnityEngine.UI.Image>() ?? a.GetComponentInChildren<UnityEngine.UI.Image>(true);
                sb.Append(first ? "" : ",").Append($"{{{P(a.transform)},\"n\":\"{J(a.transform.parent ? a.transform.parent.name + "/" + a.name : a.name)}\",\"disc\":{(disc ? "true" : "false")},\"icon\":\"{J(Spr(im))}\"}}"); first = false;
            }
            sb.Append("]");
            try
            {
                var nav = md?.NavigationMarkerData;
                if (nav != null && nav.IsMapMarkerActive) { var p = nav.MapPosition; sb.Append($",\"pin\":{{\"x\":{p.x:F1},\"y\":{p.y:F1},\"z\":{p.z:F1}}}"); }
            }
            catch { }
        }
        catch (Exception e) { sb.Append((sb.Length > 1 ? "," : "") + $"\"err\":\"{J(e.Message)}\""); }
        finally { try { UnityEngine.Object.DestroyImmediate(h); } catch { } }
        return sb.Append("}").ToString();
    }

    public static void Despawn()
    {
        try { if (holder) UnityEngine.Object.Destroy(holder); } catch { }
        holder = inst = null;
        // also any copy left behind by an earlier build of the mod (a hot reload forgets the reference)
        foreach (var g in Resources.FindObjectsOfTypeAll<GameObject>())
            if (g && !g.transform.parent && (g.name == "DroneCamMapState" || g.name == "DroneCamMapRead") && g.scene.IsValid()) UnityEngine.Object.Destroy(g);
    }

    /// Debug: everything under the spawned map with its visibility (active, CanvasGroup alpha, Image sprite).
    public static string Dump(int depth)
    {
        if (!inst) return "not spawned";
        var sb = new System.Text.StringBuilder();
        void Walk(Transform t, int d)
        {
            var g = t.gameObject;
            var cg = g.GetComponent<CanvasGroup>(); var im = g.GetComponent<Image>();
            var rt = t.TryCast<RectTransform>();
            sb.Append(new string(' ', d * 2)).Append($"{g.name} act={g.activeSelf} pos={(rt ? rt.anchoredPosition.ToString() : "-")}");
            if (cg) sb.Append($" alpha={cg.alpha:F2}");
            if (im) sb.Append($" img={(im.sprite ? im.sprite.name : "-")} en={im.enabled} col={im.color.a:F2}");
            sb.Append('\n');
            if (d < depth) for (int i = 0; i < t.childCount; i++) Walk(t.GetChild(i), d + 1);
        }
        Walk(inst.transform, 0);
        return sb.ToString();
    }
}
