using Il2CppMonomiPark.SlimeRancher.UI;
using Il2CppTMPro;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;

namespace DroneCam;

/// A drone on the players' compass bar, the same way SR2MP shows other players: the game's own
/// RadarTrackedPointOfInterest with a marker prefab (drone icon, name in the drone's colour, distance).
public class DroneCompass
{
    static GameObject template;          // our own copy of SR2MP's player compass marker (icon + NameLabel + DistanceLabel)
    GameObject holder, prefab;
    RadarTrackedPointOfInterest radar;
    string name; Color color; Sprite icon;
    float nextDist, retryAt;

    static GameObject Template()
    {
        if (template) return template;
        var src = Standalone.CompassMarker();        // Ranching Together's marker, or our own without it
        if (!src) return null;
        template = UnityEngine.Object.Instantiate(src);
        template.name = "DroneCompassTemplate";
        template.SetActive(false);
        UnityEngine.Object.DontDestroyOnLoad(template);
        Sprite icon = null;
        foreach (var s in Resources.FindObjectsOfTypeAll<Sprite>()) if (s && s.name == "iconMapRancherDrone") { icon = s; break; }
        var img = template.GetComponent<Image>();
        if (img && icon) img.sprite = icon;
        return template;
    }

    /// Show (or refresh) this drone on the compass. Safe to call every frame; only rebuilds when name/colour change.
    public void Set(GameObject root, string n, Color c, Sprite ic = null)
    {
        if (!root) return;
        n = string.IsNullOrWhiteSpace(n) ? "Drone" : n;
        if (radar && holder && n == name && c == color && ic == icon) { return; }
        if (ic != icon) retryAt = 0;
        if (Time.unscaledTime < retryAt) return;
        retryAt = Time.unscaledTime + 5f;
        Clear();
        var t = Template();
        if (!t) return;
        name = n; color = c; icon = ic;
        try
        {
            prefab = UnityEngine.Object.Instantiate(t);
            prefab.name = "DroneCompass_" + root.name;
            prefab.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(prefab);
            var label = prefab.transform.GetChild(0).GetComponent<TextMeshProUGUI>();
            if (label) label.text = $"<color=#{Drone.Hex(c)}>{Escape(n)}</color>";
            if (ic) { var im = prefab.GetComponent<Image>(); if (im) { im.sprite = ic; im.preserveAspect = true; if (ic == Pings.ArrowSprite()) im.color = c; } }   // a ping arrow takes the player's colour   // a slime kid shows their slime
            // register with the compass only once everything is set (it instantiates the prefab when enabled)
            holder = new GameObject("DroneCompassPoint");
            holder.SetActive(false);
            holder.transform.SetParent(root.transform, false);
            radar = holder.AddComponent<RadarTrackedPointOfInterest>();
            radar._worldRadarPrefab = null;
            radar._compassRadarPrefab = prefab;
            radar._isOptional = false;
            radar._overflowMode = RadarCompassOverflowMode.CLAMP;
            radar._ranchBehaviour = RadarEntryRanchHandling.SHOW_IN_RANCH_AS_WELL;
            holder.SetActive(true);
        }
        catch (Exception e) { MelonLogger.Warning("compass: " + e); Clear(); }
    }

    /// Keep the "(12m)" under the name up to date on the live compass marker.
    public void Tick(Vector3 dronePos, Vector3 playerPos)
    {
        // the anchor can come loose from the drone (it was seen stuck where the drone spawned): put it on the drone every frame
        if (holder && (holder.transform.position - dronePos).sqrMagnitude > 0.0001f) holder.transform.position = dronePos;
        if (!radar || Time.unscaledTime < nextDist) return;
        nextDist = Time.unscaledTime + 0.25f;
        try
        {
            var inst = GameObject.Find(prefab.name + "(Clone)");
            if (!inst || inst.transform.childCount < 2) return;
            var dl = inst.transform.GetChild(1).GetComponent<TextMeshProUGUI>();
            if (dl) dl.text = $"<color=#{Drone.Hex(color)}>({Mathf.RoundToInt(Vector3.Distance(dronePos, playerPos))}m)</color>";
        }
        catch { }
    }

    public string Where => holder ? $"anchor={holder.transform.position} parent={(holder.transform.parent ? holder.transform.parent.name : "none")}" : "no anchor";

    public void Clear()
    {
        try { if (holder) UnityEngine.Object.Destroy(holder); } catch { }
        try { if (prefab) UnityEngine.Object.Destroy(prefab); } catch { }
        holder = prefab = null; radar = null; name = null;
    }

    static string Escape(string s) => s.Replace("<", "").Replace(">", "");
}
