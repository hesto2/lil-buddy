using Il2CppTMPro;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;

namespace DroneCam;

/// lil-buddy without Ranching Together. Two things used to come from it: the player body the kids see from their drones
/// (Ranching Together builds it from the main-menu Beatrix) and the compass bar marker. When Ranching Together isn't
/// installed, lil-buddy makes its own: the body is copied from the game's main-menu Beatrix the first time the main menu
/// is shown, the marker is a small icon + name + distance UI. Both live for the whole game session (DontDestroyOnLoad).
public static class Standalone
{
    const string ModelName = "lilbuddyPlayerModel", MarkerName = "lilbuddyCompassMarker";
    static GameObject model, marker;
    static float nextLook;
    static bool loggedModel;

    static GameObject RanchingTogether(string property)
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            var t = asm.GetType("SR2MP.GlobalVariables");
            if (t == null) continue;
            return t.GetProperty(property)?.GetValue(null) as GameObject;
        }
        return null;
    }

    static GameObject Kept(string name)
    {
        foreach (var g in Resources.FindObjectsOfTypeAll<GameObject>()) if (g && g.name == name && !g.transform.parent) return g;
        return null;
    }

    /// The player body template: root (scaled like the menu model) with the Beatrix model as its child.
    public static GameObject PlayerModel()
    {
        var rt = RanchingTogether("PlayerPrefab");
        if (rt) return rt;
        if (!model) model = Kept(ModelName);   // made before a core reload
        return model;
    }

    /// Called every frame: at the main menu, copy Beatrix once (only needed without Ranching Together).
    public static void Tick()
    {
        if (model || Time.unscaledTime < nextLook) return;
        nextLook = Time.unscaledTime + 1f;
        try
        {
            if (RanchingTogether("PlayerPrefab")) return;
            model = Kept(ModelName);
            if (model) return;
            var bea = GameObject.Find("BeatrixMainMenu");
            if (!bea) return;
            var root = new GameObject(ModelName);
            root.SetActive(false);
            root.transform.localScale = Vector3.one * 0.85f;   // the menu Beatrix is a little larger than in-game players
            var copy = UnityEngine.Object.Instantiate(bea, root.transform, false);
            copy.name = "Beatrix";
            copy.transform.localPosition = Vector3.zero;
            copy.transform.localRotation = Quaternion.identity;
            copy.transform.localScale = Vector3.one;
            UnityEngine.Object.DontDestroyOnLoad(root);
            model = root;
            if (!loggedModel) { loggedModel = true; MelonLogger.Msg("standalone: made our own player body from the main-menu Beatrix (Ranching Together isn't installed)"); }
        }
        catch (Exception e) { MelonLogger.Warning("standalone body: " + e.Message); nextLook = Time.unscaledTime + 10f; }
    }

    /// Compass marker template: Ranching Together's if it's there, else ours (child 0 = name, child 1 = distance).
    public static GameObject CompassMarker()
    {
        var rt = Kept("PlayerCompassMarker");
        if (rt) return rt;
        if (marker) return marker;
        marker = Kept(MarkerName);
        if (marker) return marker;
        try
        {
            TMP_FontAsset font = null;
            foreach (var f in Resources.FindObjectsOfTypeAll<TMP_FontAsset>()) if (f && f.name.Contains("HemispheresCaps2")) { font = f; break; }
            var go = new GameObject(MarkerName);
            go.SetActive(false);
            var img = go.AddComponent<Image>();
            img.raycastTarget = false;
            var rect = go.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0f);
            rect.sizeDelta = new Vector2(32, 32);
            Label(go.transform, "NameLabel", -40f, 0.585f, font, "");
            Label(go.transform, "DistanceLabel", -55f, 0.45f, font, "(0m)");
            UnityEngine.Object.DontDestroyOnLoad(go);
            marker = go;
            MelonLogger.Msg("standalone: made our own compass marker (Ranching Together isn't installed)");
        }
        catch (Exception e) { MelonLogger.Warning("standalone marker: " + e.Message); }
        return marker;
    }

    static void Label(Transform parent, string name, float y, float scale, TMP_FontAsset font, string text)
    {
        var l = new GameObject(name);
        l.transform.SetParent(parent, false);
        l.transform.localPosition = new Vector3(0, y, 0);
        l.transform.localScale = Vector3.one * scale;
        var t = l.AddComponent<TextMeshProUGUI>();
        t.alignment = TextAlignmentOptions.Center;
        if (font) t.font = font;
        t.overflowMode = TextOverflowModes.Overflow;
        t.enableWordWrapping = false;
        t.raycastTarget = false;
        t.SetText(text);
    }
}
