using Il2CppTMPro;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;

namespace DroneCam;

/// Pings: middle mouse puts an arrow on the spot you're looking at. Everyone sees it for 8 s (then it fades): on screen
/// over the spot, or pinned to the screen edge on the side you'd turn to when it's out of view; on the compass and the
/// in-game map; and on the kids' phones. One ping per player (a new one replaces your old one). A small "bip-bip" plays.
/// Waypoints (the game's map waypoint, shared with everyone) use the same display but stay until their owner clears them.
public static class Pings
{
    public const float Life = 8f, FadeTime = 1f;

    public class Ping
    {
        public string id, owner, name; public Color color; public Vector3 pos; public float born; public bool waypoint;
        public string Key => (waypoint ? "wp_" : "") + owner;
        public GameObject anchor; public DroneCompass compass = new();
        public RectTransform ui, arrow; public Image arrowImg; public TextMeshProUGUI label; public string labelText;
        public float Age => Time.unscaledTime - born;
        public float Alpha => waypoint || Age < Life ? 1f : Mathf.Clamp01(1f - (Age - Life) / FadeTime);
    }

    public static readonly List<Ping> All = new();
    static GameObject canvasGo; static Canvas canvas;
    static Sprite arrowSprite; static TMP_FontAsset font;
    static AudioSource audio; static AudioClip clip;
    public static string LastError = "";

    // ---------- who am I (Ranching Together's name + colour) ----------
    public static (string name, string hex) Me(string fallbackName, string fallbackHex)
    {
        string n = null, c = null;
        try { n = MelonPreferences.GetEntry<string>("SR2MP", "username")?.Value; } catch { }
        try { c = MelonPreferences.GetEntry<string>("SR2MP", "username_color")?.Value; } catch { }
        if (string.IsNullOrWhiteSpace(n)) n = fallbackName;
        c = (c ?? "").Trim().TrimStart('#');
        if (c.Length != 6 || !int.TryParse(c, System.Globalization.NumberStyles.HexNumber, null, out _) || c.ToUpperInvariant() == "FFFFFF") c = fallbackHex;
        return (n.Replace("<", "").Replace(">", "").Replace(" ", " "), c);
    }

    /// What the player's camera centre is pointing at (null = sky / nothing within reach).
    public static Vector3? Aim(Camera cam) => cam ? AimRay(new Ray(cam.transform.position, cam.transform.forward), cam.transform.root) : null;

    /// First solid thing along a ray, skipping the player's own body and `self` (a kid's drone / slime).
    public static Vector3? AimRay(Ray ray, Transform root, GameObject self = null)
    {
        var hits = Physics.RaycastAll(ray, 1500f, ~0, QueryTriggerInteraction.Ignore);
        if (hits == null || hits.Length == 0) return null;
        var list = new List<RaycastHit>(hits);
        list.Sort((a, b) => a.distance.CompareTo(b.distance));
        foreach (var h in list)
        {
            var c = h.collider;
            if (!c || h.distance < 0.8f) continue;
            if (root && c.transform.IsChildOf(root)) continue;
            if (self && c.transform.IsChildOf(self.transform)) continue;
            var ia = c.GetComponentInParent<Il2Cpp.IdentifiableActor>();
            if (ia && ia.identType != null && ia.identType.IsPlayer) continue;   // our own body
            if (c.GetComponentInParent<Il2CppMonomiPark.SlimeRancher.Player.CharacterController.SRCharacterController>()) continue;
            return h.point;
        }
        return null;
    }

    /// Add (or replace this owner's) ping. Returns false if it's one we already have.
    public static bool Add(string id, string owner, string hex, Vector3 pos, bool sound = true, bool waypoint = false)
    {
        foreach (var p in All) if (p.id == id) return false;
        for (int i = All.Count - 1; i >= 0; i--) if (All[i].owner == owner && All[i].waypoint == waypoint) { Remove(All[i]); }
        var col = ColorUtility.TryParseHtmlString("#" + hex, out var cc) ? cc : new Color(1f, 0.76f, 0.1f);
        var np = new Ping { id = id, owner = owner, name = owner.Replace(" ", " "), color = col, pos = pos, born = Time.unscaledTime, waypoint = waypoint };
        All.Add(np);
        if (sound) Beep();
        return true;
    }

    static void Remove(Ping p)
    {
        All.Remove(p);
        try { p.compass.Clear(); } catch { }
        try { if (p.anchor) UnityEngine.Object.Destroy(p.anchor); } catch { }
        try { if (p.ui) UnityEngine.Object.Destroy(p.ui.gameObject); } catch { }
    }

    public static void Clear() { foreach (var p in All.ToList()) Remove(p); }
    /// That player cleared (or reached) their waypoint.
    public static void RemoveWaypoint(string owner) { foreach (var p in All.Where(p => p.waypoint && p.owner == owner).ToList()) Remove(p); }

    public static IEnumerable<MapMarkers.Entry> MapEntries() => All.Select(p => new MapMarkers.Entry
    {
        key = "ping_" + p.Key, name = p.waypoint ? p.name + "'s waypoint" : p.name, color = p.color, pos = p.pos, yaw = 0, icon = p.waypoint ? WaypointSprite() : ArrowSprite(), noArrow = true,
    });

    // ---------- per frame ----------
    public static void Tick(Camera cam, bool show)
    {
        try { TickImpl(cam, show); }
        catch (Exception e) { if (LastError == "") MelonLogger.Warning("pings: " + e); LastError = e.Message; }
    }

    static void TickImpl(Camera cam, bool show)
    {
        for (int i = All.Count - 1; i >= 0; i--) if (!All[i].waypoint && All[i].Age > Life + FadeTime) Remove(All[i]);
        if (All.Count == 0) { if (canvasGo && canvasGo.activeSelf) canvasGo.SetActive(false); return; }
        EnsureCanvas();
        canvasGo.SetActive(show && cam);
        float W = Screen.width, H = Screen.height, k = H / 1080f;
        var ctr = new Vector2(W / 2, H / 2);
        var edgeSpots = new List<Vector2>();
        foreach (var p in All)
        {
            // compass marker (an anchor object in the world for the game's compass to track)
            if (!p.anchor) { p.anchor = new GameObject("lilbuddyPing_" + p.Key); UnityEngine.Object.DontDestroyOnLoad(p.anchor); p.anchor.transform.position = p.pos; }
            p.compass.Set(p.anchor, p.name, p.color, p.waypoint ? WaypointSprite() : ArrowSprite());
            if (cam) p.compass.Tick(p.pos, cam.transform.position);
            if (!show || !cam) continue;

            if (!p.ui) Build(p);
            float a = p.Alpha, age = p.Age;
            float pop = age < 0.25f ? Mathf.Lerp(1.8f, 1f, age / 0.25f) : 1f;
            var top = p.pos + Vector3.up * 0.2f;
            var local = cam.transform.InverseTransformPoint(top);
            var sp = cam.WorldToScreenPoint(top);
            float m = 64 * k;
            bool front = local.z > 0.1f;
            bool on = front && sp.x > m && sp.x < W - m && sp.y > m && sp.y < H - m;
            int dist = Mathf.RoundToInt(Vector3.Distance(cam.transform.position, p.pos));
            Vector2 at; float rot; Vector2 labelOff;
            if (on)
            {
                // over the spot, arrow pointing down at it, bobbing gently
                float bob = p.waypoint ? 0f : Mathf.Sin(age * 5f) * 6f * k;
                at = new Vector2(sp.x, sp.y + (34 * k + bob) * pop);
                rot = 0; labelOff = new Vector2(0, 58 * k);
            }
            else
            {
                // pinned to the edge on the side you'd turn toward
                Vector2 d = front ? new Vector2(sp.x, sp.y) - ctr : new Vector2(local.x >= 0 ? 1 : -1, Mathf.Clamp(local.y / (Mathf.Abs(local.z) + 1f), -0.6f, 0.6f));
                if (d.sqrMagnitude < 1e-6f) d = Vector2.right;
                float sx = (W / 2 - m) / Mathf.Max(1e-4f, Mathf.Abs(d.x)), sy = (H / 2 - m) / Mathf.Max(1e-4f, Mathf.Abs(d.y));
                at = ctr + d * Mathf.Min(sx, sy);
                // two pings on the same bit of edge: slide the newer one along the edge
                var along = new Vector2(-d.y, d.x).normalized; if (along.y > 0 || (along.y == 0 && along.x < 0)) along = -along;
                for (int guard = 0; guard < 6 && edgeSpots.Any(e => (e - at).sqrMagnitude < 150 * k * 150 * k); guard++)
                    at = new Vector2(Mathf.Clamp(at.x + along.x * 160 * k, m, W - m), Mathf.Clamp(at.y + along.y * 160 * k, m, H - m));
                edgeSpots.Add(at);
                rot = Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg + 90f;   // the sprite points down (-y)
                labelOff = -d.normalized * 62 * k;
                // pulse so it catches the eye from the edge
                if (!p.waypoint || age < Life) pop *= 1f + 0.12f * Mathf.Max(0, Mathf.Sin(age * 6f));
            }
            p.ui.anchoredPosition = at;
            p.arrow.localEulerAngles = new Vector3(0, 0, p.waypoint && on ? 0 : rot);
            p.arrow.sizeDelta = new Vector2(56, 56) * k * pop;
            p.arrowImg.color = new Color(p.color.r, p.color.g, p.color.b, a);
            p.label.rectTransform.anchoredPosition = labelOff;
            p.label.fontSize = 26 * k;
            var txt = p.waypoint ? $"<color=#{Drone.Hex(p.color)}>{p.name}</color>\n<size=80%>waypoint · {dist} m</size>" : $"<color=#{Drone.Hex(p.color)}>{p.name}</color>\n<size=80%>{dist} m</size>";
            if (txt != p.labelText) { p.label.text = txt; p.labelText = txt; }
            p.label.alpha = a;
        }
    }

    static void EnsureCanvas()
    {
        if (canvasGo) return;
        canvasGo = new GameObject("lilbuddyPingCanvas");
        UnityEngine.Object.DontDestroyOnLoad(canvasGo);
        canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 400;
    }

    static void Build(Ping p)
    {
        var go = new GameObject("ping_" + p.Key);
        go.transform.SetParent(canvasGo.transform, false);
        p.ui = go.AddComponent<RectTransform>();
        p.ui.anchorMin = p.ui.anchorMax = Vector2.zero; p.ui.pivot = new Vector2(0.5f, 0.5f); p.ui.sizeDelta = new Vector2(10, 10);
        var ag = new GameObject("arrow"); ag.transform.SetParent(go.transform, false);
        p.arrow = ag.AddComponent<RectTransform>(); p.arrow.pivot = new Vector2(0.5f, 0.5f);
        p.arrowImg = ag.AddComponent<Image>(); p.arrowImg.sprite = p.waypoint ? WaypointSprite() : ArrowSprite(); p.arrowImg.raycastTarget = false;
        var lg = new GameObject("label"); lg.transform.SetParent(go.transform, false);
        p.label = lg.AddComponent<TextMeshProUGUI>();
        if (!font) foreach (var f in Resources.FindObjectsOfTypeAll<TMP_FontAsset>()) if (f) { font = f; var fn = f.name.ToLowerInvariant(); if (fn.Contains("hemispheres") || fn.Contains("fredoka") || fn.Contains("rounded")) break; }
        if (font) p.label.font = font;
        p.label.alignment = TextAlignmentOptions.Center;
        p.label.enableWordWrapping = false; p.label.overflowMode = TextOverflowModes.Overflow;
        p.label.rectTransform.sizeDelta = new Vector2(300, 80);
        p.label.raycastTarget = false;
        try { p.label.outlineWidth = 0.22f; p.label.outlineColor = new Color32(30, 36, 60, 255); } catch { }
    }

    /// A chunky downward arrow (white with a dark rim) made in code; tinted per player.
    public static Sprite ArrowSprite()
    {
        if (arrowSprite) return arrowSprite;
        const int N = 64;
        var tex = new Texture2D(N, N, TextureFormat.RGBA32, false) { name = "lilbuddyPingArrow", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        tex.hideFlags = HideFlags.HideAndDontSave;
        // triangle tip at the bottom; y up in texture space
        Vector2 A = new(32, 3), B = new(4, 56), C = new(60, 56);
        static float Edge(Vector2 p, Vector2 a, Vector2 b) { var e = b - a; var n = new Vector2(e.y, -e.x).normalized; return Vector2.Dot(p - a, n); }
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                var pt = new Vector2(x + 0.5f, y + 0.5f);
                // signed distance inside the triangle (positive inside): min of the three edge distances
                float sg = Edge((A + B + C) / 3f, A, B) < 0 ? -1f : 1f;   // winding
                float d = Mathf.Min(sg * Edge(pt, A, B), Mathf.Min(sg * Edge(pt, B, C), sg * Edge(pt, C, A)));
                Color col;
                if (d >= 4.5f) col = Color.white;
                else if (d >= 3.5f) col = Color.Lerp(new Color(0.12f, 0.14f, 0.24f, 1f), Color.white, d - 3.5f);
                else if (d >= 0.5f) col = new Color(0.12f, 0.14f, 0.24f, 1f);
                else if (d >= -0.5f) col = new Color(0.12f, 0.14f, 0.24f, d + 0.5f);
                else col = new Color(0, 0, 0, 0);
                tex.SetPixel(x, y, col);
            }
        tex.Apply();
        arrowSprite = Sprite.Create(tex, new Rect(0, 0, N, N), new Vector2(0.5f, 0.5f), 100f);
        arrowSprite.name = "lilbuddyPingArrow";
        arrowSprite.hideFlags = HideFlags.HideAndDontSave;
        return arrowSprite;
    }

    /// A map pin (round head, pointed foot; white with a dark rim, a dark dot in the head); tinted per player.
    static Sprite pinSprite;
    public static Sprite WaypointSprite()
    {
        if (pinSprite) return pinSprite;
        const int N = 64;
        var tex = new Texture2D(N, N, TextureFormat.RGBA32, false) { name = "lilbuddyWaypoint", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        tex.hideFlags = HideFlags.HideAndDontSave;
        Vector2 c = new(32, 40), tip = new(32, 3); const float R = 19f;
        var dark = new Color(0.12f, 0.14f, 0.24f, 1f);
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                var pt = new Vector2(x + 0.5f, y + 0.5f);
                // inside = in the head circle, or in the cone from the tip up to the head
                float dc = R - Vector2.Distance(pt, c);
                float t = Mathf.InverseLerp(tip.y, c.y, pt.y), halfW = Mathf.Lerp(0, R * 0.92f, t);
                float dcone = pt.y >= tip.y && pt.y <= c.y ? Mathf.Min(halfW - Mathf.Abs(pt.x - c.x), (pt.y - tip.y) * 2f) : -99f;
                float d = Mathf.Max(dc, dcone);
                float hole = Vector2.Distance(pt, c) - 6.5f;   // the dot in the head
                Color col;
                if (d >= 4.5f) col = hole < 0 ? dark : (hole < 1 ? Color.Lerp(dark, Color.white, hole) : Color.white);
                else if (d >= 3.5f) col = Color.Lerp(dark, Color.white, d - 3.5f);
                else if (d >= 0.5f) col = dark;
                else if (d >= -0.5f) col = new Color(dark.r, dark.g, dark.b, d + 0.5f);
                else col = new Color(0, 0, 0, 0);
                tex.SetPixel(x, y, col);
            }
        tex.Apply();
        pinSprite = Sprite.Create(tex, new Rect(0, 0, N, N), new Vector2(0.5f, 0.5f), 100f);
        pinSprite.name = "lilbuddyWaypoint"; pinSprite.hideFlags = HideFlags.HideAndDontSave;
        return pinSprite;
    }

    // ---------- sound ----------
    static void Beep()
    {
        try
        {
            if (!clip)
            {
                const int rate = 44100;
                float[] notes = { 1046.5f, 1568f };   // C6 then G6, short and soft
                float noteLen = 0.085f, gap = 0.03f;
                int n = (int)(rate * (notes.Length * (noteLen + gap) + 0.05f));
                var data = new float[n];
                for (int j = 0; j < notes.Length; j++)
                {
                    int s0 = (int)(rate * j * (noteLen + gap)), len = (int)(rate * noteLen);
                    for (int i = 0; i < len && s0 + i < n; i++)
                    {
                        float t = i / (float)rate;
                        float env = Mathf.Min(1f, t / 0.005f) * Mathf.Exp(-t * 28f);
                        data[s0 + i] += env * 0.35f * (Mathf.Sin(2 * Mathf.PI * notes[j] * t) + 0.25f * Mathf.Sin(4 * Mathf.PI * notes[j] * t));
                    }
                }
                clip = AudioClip.Create("lilbuddyPing", n, 1, rate, false);
                clip.SetData(data, 0);
                clip.hideFlags = HideFlags.HideAndDontSave;
            }
            if (!audio)
            {
                var go = new GameObject("lilbuddyPingAudio");
                UnityEngine.Object.DontDestroyOnLoad(go);
                audio = go.AddComponent<AudioSource>();
                audio.spatialBlend = 0; audio.playOnAwake = false; audio.volume = 0.6f; audio.ignoreListenerPause = true;
            }
            audio.PlayOneShot(clip);
        }
        catch (Exception e) { MelonLogger.Warning("ping sound: " + e.Message); }
    }

    public static string Dump(Camera cam)
    {
        var cr = canvasGo ? canvasGo.GetComponent<RectTransform>() : null;
        var sb = new System.Text.StringBuilder($"screen={Screen.width}x{Screen.height} cam={(cam ? cam.pixelWidth + "x" + cam.pixelHeight : "-")} canvas={(cr ? cr.rect.size.ToString() + " sf=" + canvas.scaleFactor : "-")} pings={All.Count} canvas={(canvasGo ? canvasGo.activeSelf.ToString() : "none")} err={LastError} audio={(audio ? audio.isPlaying.ToString() : "-")} listeners={UnityEngine.Object.FindObjectsOfType<AudioListener>().Length}\n");
        foreach (var p in All) sb.Append($"{p.id} {p.owner} {p.pos} age={p.Age:F1} alpha={p.Alpha:F2} ui={(p.ui ? p.ui.anchoredPosition.ToString() : "-")} rot={(p.arrow ? p.arrow.localEulerAngles.z : 0):F0} size={(p.arrow ? p.arrow.sizeDelta.ToString() : "-")} col={(p.arrowImg ? p.arrowImg.color.ToString() : "-")} act={(p.ui ? p.ui.gameObject.activeInHierarchy : false)} scale={(p.ui ? p.ui.localScale.ToString() : "-")} lab={(p.label ? p.label.rectTransform.anchoredPosition.ToString() + " a=" + p.label.alpha : "-")} local={(cam ? cam.transform.InverseTransformPoint(p.pos).ToString() : "-")}\n");
        return sb.ToString();
    }
}
