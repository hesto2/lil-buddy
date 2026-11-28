using Il2CppTMPro;
using UnityEngine;

namespace DroneCam;

/// A floating name over a kid's drone or slime, like Ranching Together's player tags: the kid's name in their colour
/// over the spot. Drawn as a flat screen overlay (not in the 3D world), so the game's fog, glass and blur never
/// smudge it; it fades when something solid is in the way. Drone cameras don't show it (the phones draw their own).
public class WorldTag
{
    public static readonly List<WorldTag> All = new();
    static TMP_FontAsset font;
    static GameObject canvasGo;
    GameObject go; TextMeshProUGUI tmp; RectTransform rt; string text;
    float nextOcc; bool occluded; float alpha = 1f;

    static void EnsureCanvas()
    {
        if (canvasGo) return;
        canvasGo = new GameObject("lilbuddyTagCanvas");
        UnityEngine.Object.DontDestroyOnLoad(canvasGo);
        var c = canvasGo.AddComponent<Canvas>();
        c.renderMode = RenderMode.ScreenSpaceOverlay;
        c.sortingOrder = 390;   // under the ping arrows
    }

    public void Set(string name, Color col, Vector3 at, Camera cam)
    {
        if (!cam) { Hide(); return; }
        if (!go)
        {
            EnsureCanvas();
            go = new GameObject("lilbuddyTag");
            go.transform.SetParent(canvasGo.transform, false);
            tmp = go.AddComponent<TextMeshProUGUI>();
            rt = tmp.rectTransform;
            rt.anchorMin = rt.anchorMax = Vector2.zero; rt.pivot = new Vector2(0.5f, 0f); rt.sizeDelta = new Vector2(600, 80);
            if (!font) foreach (var f in Resources.FindObjectsOfTypeAll<TMP_FontAsset>()) if (f) { font = f; var fn = f.name.ToLowerInvariant(); if (fn.Contains("hemispheres") || fn.Contains("fredoka") || fn.Contains("rounded")) break; }
            if (font) tmp.font = font;
            tmp.alignment = TextAlignmentOptions.Bottom;
            tmp.enableWordWrapping = false;
            tmp.overflowMode = TextOverflowModes.Overflow;
            tmp.raycastTarget = false;
            try { tmp.outlineWidth = 0.22f; tmp.outlineColor = new Color32(30, 36, 60, 255); } catch { }
            text = null;
            All.Add(this);
        }
        var t = $"<color=#{Drone.Hex(col)}>{(name ?? "").Replace("<", "").Replace(">", "")}</color>";
        if (t != text) { tmp.text = t; text = t; }

        var sp = cam.WorldToScreenPoint(at);
        float dist = Vector3.Distance(cam.transform.position, at);
        if (sp.z < 0.2f || dist > 300f) { if (go.activeSelf) go.SetActive(false); return; }
        if (!go.activeSelf) go.SetActive(true);
        float k = Screen.height / 1080f;
        rt.anchoredPosition = new Vector2(sp.x, sp.y);
        tmp.fontSize = Mathf.Clamp(300f / Mathf.Max(dist, 1f), 18f, 32f) * k;

        // solid things between the camera and the tag (walls, hills): fade it
        if (Time.unscaledTime >= nextOcc)
        {
            nextOcc = Time.unscaledTime + 0.15f;
            occluded = false;
            var dir = at - cam.transform.position;
            var hits = Physics.RaycastAll(cam.transform.position, dir.normalized, Mathf.Max(0, dir.magnitude - 1.5f), ~0, QueryTriggerInteraction.Ignore);
            if (hits != null)
                foreach (var h in hits)
                {
                    var c = h.collider;
                    if (!c || h.distance < 1f) continue;
                    if (c.attachedRigidbody && !c.attachedRigidbody.isKinematic) continue;   // loose things (plorts, slimes, fruit)
                    if (c.transform.IsChildOf(cam.transform.root)) continue;
                    occluded = true; break;
                }
        }
        alpha = Mathf.MoveTowards(alpha, occluded ? 0.35f : 1f, Time.unscaledDeltaTime * 4f);
        tmp.alpha = alpha;
    }

    public void Hide() { if (go && go.activeSelf) go.SetActive(false); }

    public void Destroy()
    {
        All.Remove(this);
        try { if (go) UnityEngine.Object.Destroy(go); } catch { }
        go = null; tmp = null;
    }

    /// Screen overlays never show up in the drone cameras' pictures, so there's nothing to hide any more.
    public static void HideAll(bool hide) { }

    public static string SetQueue(int q, int order) => "tags are a screen overlay now";
}
