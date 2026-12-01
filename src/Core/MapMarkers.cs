using Il2CppMonomiPark.SlimeRancher.UI.Map;
using Il2CppTMPro;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;

namespace DroneCam;

/// Drones on the players' in-game map, the way SR2MP shows buddy players: while the map is open, a copy of the
/// game's own player marker per drone (drone icon, facing arrow + cone in the drone's colour, the kid's name).
public static class MapMarkers
{
    public struct Entry { public string key, name; public Color color; public Vector3 pos; public float yaw; public Sprite icon; public bool noArrow; }
    public static bool IsOpen => ui && ui.isActiveAndEnabled;

    static MapUI ui; static IntPtr uiPtr; static float nextFind;
    static readonly Dictionary<string, (GameObject go, Transform arrow, string name, Color color, Sprite icon)> marks = new();
    static Sprite droneIcon; static bool iconLooked;

    public static void Tick(List<Entry> drones)
    {
        try { TickImpl(drones); }
        catch (Exception e) { if (!hadError) { hadError = true; MelonLogger.Warning("map markers: " + e.Message); } }
    }
    static bool hadError;
    public static string Status = "-";

    static void TickImpl(List<Entry> drones)
    {
        if (!ui)
        {
            if (Time.unscaledTime < nextFind) return;
            nextFind = Time.unscaledTime + 0.3f;
            ui = null;
            foreach (var u in Resources.FindObjectsOfTypeAll<MapUI>()) if (u && u.isActiveAndEnabled && u.gameObject.scene.IsValid()) { ui = u; break; }
            if (!ui) { marks.Clear(); Status = $"no MapUI open ({drones.Count} drones) t={Time.unscaledTime:F0}"; return; }
        }
        if (ui.Pointer != uiPtr)
        {
            // a newly opened map (or a reloaded mod): start clean, dropping markers an older build left on it
            uiPtr = ui.Pointer; marks.Clear();
            if (ui._playerMarker)
            {
                var cont = ui._playerMarker.transform.parent;
                for (int i = cont.childCount - 1; i >= 0; i--)
                    if (cont.GetChild(i).name.StartsWith("DroneMapMarker_")) UnityEngine.Object.Destroy(cont.GetChild(i).gameObject);
            }
        }
        if (!ui._map || !ui._playerMarker) { Status = $"ui {ui.name} map={(bool)ui._map} playerMarker={(bool)ui._playerMarker}"; return; }
        Status = $"ui ok, {drones.Count} drones, {marks.Count} marks";

        var seen = new HashSet<string>();
        foreach (var d in drones)
        {
            seen.Add(d.key);
            if (!marks.TryGetValue(d.key, out var m) || !m.go || m.name != d.name || m.color != d.color || m.icon != d.icon)
            {
                if (m.go) UnityEngine.Object.Destroy(m.go);
                m = Create(d);
                if (!m.go) continue;
                marks[d.key] = m;
            }
            var mp = ui._map.GetMapPosition(d.pos);
            m.go.GetComponent<RectTransform>().anchoredPosition = new Vector2(mp.x, mp.y);
            if (m.arrow) m.arrow.eulerAngles = new Vector3(0, 0, -d.yaw);
        }
        foreach (var k in marks.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            if (marks[k].go) UnityEngine.Object.Destroy(marks[k].go);
            marks.Remove(k);
        }
    }

    static (GameObject, Transform, string, Color, Sprite) Create(Entry d)
    {
        var prefab = ui._markerPrefabMapping ? ui._markerPrefabMapping._playerMarkerPrefab : null;
        if (!prefab) { Status = "no player marker prefab (mapping " + (bool)ui._markerPrefabMapping + ")"; return default; }
        var container = ui._playerMarker.transform.parent;
        var go = UnityEngine.Object.Instantiate(prefab.gameObject, container, true);
        go.name = "DroneMapMarker_" + d.key;
        go.transform.localScale = Vector3.one;
        // we place and turn it ourselves: the game's marker script would follow the local player instead
        var pm = go.GetComponent<PlayerMapMarker>(); if (pm) UnityEngine.Object.DestroyImmediate(pm);
        var fader = go.GetComponent<MapFader>(); if (fader) fader._targetOpacity = 100;

        Transform arrow = go.transform.Find("FacingFrame");
        if (arrow && d.noArrow) arrow.gameObject.SetActive(false);   // a ping: no facing cone
        else if (arrow)
            foreach (var im in arrow.GetComponentsInChildren<Image>(true)) im.color = new Color(d.color.r, d.color.g, d.color.b, im.color.a);
        if (!iconLooked) { iconLooked = true; foreach (var s in Resources.FindObjectsOfTypeAll<Sprite>()) if (s && s.name == "iconMapRancherDrone") { droneIcon = s; break; } }
        // the little smiley drone face instead of the player's face
        var face = d.icon ? d.icon : droneIcon;   // a slime kid shows their slime
        if (face)
            foreach (var im in go.GetComponentsInChildren<Image>(true))
                if (im.name == "BeaIcon" || (im.sprite && (im.sprite.name == "player_face" || im.sprite == droneIcon))) { im.sprite = face; im.preserveAspect = true; if (d.noArrow) im.color = d.color; }

        // the kid's name above it, like SR2MP's buddy labels
        var label = new GameObject("DroneName");
        label.transform.SetParent(go.transform, false);
        label.transform.localPosition = new Vector3(0, 42, 0);
        label.transform.localScale = Vector3.one * 0.6f;
        var tmp = label.AddComponent<TextMeshProUGUI>();
        var anyFont = container.GetComponentInChildren<TextMeshProUGUI>(true) ?? ui.GetComponentInChildren<TextMeshProUGUI>(true);
        if (anyFont) tmp.font = anyFont.font;
        tmp.text = $"<color=#{Drone.Hex(d.color)}>{d.name.Replace("<", "").Replace(">", "")}</color>";
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.enableWordWrapping = false;
        tmp.overflowMode = TextOverflowModes.Overflow;
        return (go, arrow, d.name, d.color, d.icon);
    }

    /// The world spot under a screen point on the open in-game map (null if the map isn't open). Height: the ground there
    /// if that part of the world is loaded, else the player's height.
    public static Vector3? ScreenToWorld(Vector2 screen)
    {
        try
        {
            if (!IsOpen || !ui._map || !ui._playerMarker) return null;
            var cont = ui._playerMarker.transform.parent as RectTransform; if (!cont) return null;
            var canvas = cont.GetComponentInParent<Canvas>();
            Camera cam = canvas && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(cont, screen, cam, out var local)) return null;
            // markers are placed by anchoredPosition = GetMapPosition(world); local point = anchoredPosition + a fixed offset
            var pm = ui._playerMarker.GetComponent<RectTransform>();
            Vector2 pmLocal = cont.InverseTransformPoint(pm.position);
            Vector2 mapPos = local - (pmLocal - pm.anchoredPosition);
            // world x/z -> map is affine: solve it from three sample points and invert
            Vector2 M(Vector3 w) { var v = ui._map.GetMapPosition(w); return new Vector2(v.x, v.y); }
            Vector2 m0 = M(Vector3.zero), mx = M(new Vector3(100, 0, 0)) - m0, mz = M(new Vector3(0, 0, 100)) - m0;
            float det = mx.x * mz.y - mx.y * mz.x; if (Mathf.Abs(det) < 1e-6f) return null;
            var d = mapPos - m0; float a = (d.x * mz.y - d.y * mz.x) / det, b = (mx.x * d.y - mx.y * d.x) / det;
            float wx = a * 100f, wz = b * 100f, y = Camera.main ? Camera.main.transform.position.y : 20f;
            if (Physics.Raycast(new Vector3(wx, 1200f, wz), Vector3.down, out var hit, 2400f, ~0, QueryTriggerInteraction.Ignore)) y = hit.point.y;
            return new Vector3(wx, y, wz);
        }
        catch (Exception e) { MelonLogger.Warning("map ping: " + e.Message); return null; }
    }

    /// Debug: the drone marker's pieces and their sprites.
    public static string Dump()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var kv in marks)
        {
            if (!kv.Value.go) continue;
            foreach (var im in kv.Value.go.GetComponentsInChildren<Image>(true))
                sb.Append($"{kv.Key}: {im.name} sprite={(im.sprite ? im.sprite.name : "-")} active={im.gameObject.activeInHierarchy} color={im.color}\n");
        }
        return sb.Length > 0 ? sb.ToString() : "no markers";
    }
}
