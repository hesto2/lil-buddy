using System.Text.RegularExpressions;
using Il2CppMonomiPark.SlimeRancher.UI;
using UnityEngine;

namespace DroneCam;

/// What's under the drone's crosshair, described the way the game's own targeting HUD does it
/// (the name plus the game's info line, e.g. "PINK PLORT" / "Type: Plort").
public static class LookInfo
{
    static readonly Dictionary<string, (string name, string info)> cache = new();
    static readonly Regex Tags = new("<[^>]*>");

    /// Returns null when nothing identifiable is under the crosshair.
    public static (string name, string info, string icon, Color color)? At(Camera cam, GameObject self)
    {
        if (!cam) return null;
        var ray = new Ray(cam.transform.position, cam.transform.forward);
        // the centre ray, then a ring of nearby rays (SphereCastAll is stripped in this build)
        var t = Find(Physics.RaycastAll(ray, 25f, ~0, QueryTriggerInteraction.Collide), self);
        var tr = cam.transform;
        for (int i = 0; t == null && i < 6; i++)
        {
            float a = i * Mathf.PI / 3f;
            var o = ray.origin + (tr.right * Mathf.Cos(a) + tr.up * Mathf.Sin(a)) * 0.3f;
            t = Find(Physics.RaycastAll(new Ray(o, ray.direction), 25f, ~0, QueryTriggerInteraction.Collide), self);
        }
        if (t == null) return null;
        var (name, info) = Describe(t);
        return (name, info, t.icon ? t.icon.name : "", t.color);
    }

    /// Nearest identifiable along the ray; a solid non-identifiable (wall, ground) blocks the view.
    static Il2Cpp.IdentifiableType Find(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<RaycastHit> hits, GameObject self)
    {
        if (hits == null || hits.Length == 0) return null;
        var list = new List<RaycastHit>(hits);
        list.Sort((a, b) => a.distance.CompareTo(b.distance));
        foreach (var h in list)
        {
            var c = h.collider;
            if (!c || c.isTrigger || (self && c.transform.IsChildOf(self.transform))) continue;   // bodies only, not eat/influence bubbles
            var ia = c.GetComponentInParent<Il2Cpp.IdentifiableActor>();
            if (ia && ia.identType != null && !ia.identType.IsPlayer) return ia.identType;
            if (!SeeThrough(c.gameObject.layer)) return null;
        }
        return null;
    }

    /// Invisible blockers the player's targeting looks through: corral energy walls and the gadget-placement boxes over plots.
    static int seeThroughMask = -1;
    static bool SeeThrough(int layer)
    {
        if (seeThroughMask < 0) seeThroughMask = LayerMask.GetMask("Pen Walls", "GadgetPlacement");
        return (seeThroughMask & (1 << layer)) != 0;
    }

    static (string name, string info) Describe(Il2Cpp.IdentifiableType t)
    {
        if (cache.TryGetValue(t.name, out var d)) return d;
        string name = t.name, info = "";
        try { var ln = t.LocalizedName; if (ln != null) name = ln.GetLocalizedString(); } catch { }
        try
        {
            if (TargetingUI.TryGet(out var ui) && ui)
            {
                var ls = ui.GetIdentifiableInfoText(t);
                if (ls != null) info = ls.GetLocalizedString();
            }
        }
        catch { }
        d = (Clean(name), Clean(info));
        cache[t.name] = d;
        return d;
    }

    static string Clean(string s) => Tags.Replace(s ?? "", "").Trim();
}
