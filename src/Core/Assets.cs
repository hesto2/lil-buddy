using System.Collections.Concurrent;
using Il2Cpp;
using UnityEngine;

namespace DroneCam;

/// Pulls real game art (item icons, HUD textures) out as PNGs for the phone page.
/// HTTP threads queue a job; the main thread runs it (Unity calls) and hands back the bytes.
public static class GameAssets
{
    class Job { public Func<byte[]> work; public byte[] result; public readonly ManualResetEventSlim done = new(); }
    static readonly ConcurrentQueue<Job> jobs = new();
    static readonly ConcurrentDictionary<string, byte[]> cache = new();

    /// Called from an HTTP thread.
    public static byte[] Run(string key, Func<byte[]> work, int timeoutMs = 4000)
    {
        if (key != null && cache.TryGetValue(key, out var c)) return c;
        var j = new Job { work = work };
        jobs.Enqueue(j);
        if (!j.done.Wait(timeoutMs)) return null;
        if (key != null && j.result != null) cache[key] = j.result;
        return j.result;
    }

    /// Called every frame on the main thread.
    public static void Pump()
    {
        int n = 0;
        while (n++ < 4 && jobs.TryDequeue(out var j))
        {
            try { j.result = j.work(); }
            catch (Exception e) { MelonLoader.MelonLogger.Warning("asset: " + e.Message); }
            j.done.Set();
        }
    }

    static Dictionary<string, IdentifiableType> types;
    public static IdentifiableType Type(string name)
    {
        if (types == null || !types.ContainsKey(name))
        {
            types = new();
            foreach (var t in Resources.FindObjectsOfTypeAll<IdentifiableType>()) if (t) types[t.name] = t;
        }
        return types.TryGetValue(name, out var r) ? r : null;
    }

    public static byte[] IconPng(string typeName, int maxSize = 256)
    {
        var t = Type(typeName);
        var sp = t ? t.icon : null;
        return sp ? SpritePng(sp, maxSize) : null;
    }

    public static byte[] SpritePng(Sprite sp, int maxSize = 512)
    {
        var r = sp.textureRect;
        return TexturePng(sp.texture, new RectInt((int)r.x, (int)r.y, (int)r.width, (int)r.height), maxSize);
    }

    /// Blit (works for compressed / non-readable textures) into an sRGB RT, read back the rect, scale down if needed.
    public static byte[] TexturePng(Texture tex, RectInt rect, int maxSize = 512)
    {
        if (!tex) return null;
        var rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        var prev = RenderTexture.active;
        try
        {
            Graphics.Blit(tex, rt);
            int w = rect.width, h = rect.height;
            float s = Math.Min(1f, maxSize / (float)Math.Max(w, h));
            RenderTexture src = rt;
            RenderTexture scaled = null;
            int ow = Math.Max(1, (int)(w * s)), oh = Math.Max(1, (int)(h * s)), ox = rect.x, oy = rect.y;
            if (s < 1f)
            {
                // crop + downscale in one blit
                scaled = RenderTexture.GetTemporary(ow, oh, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                Graphics.Blit(rt, scaled, new Vector2(w / (float)tex.width, h / (float)tex.height), new Vector2(rect.x / (float)tex.width, rect.y / (float)tex.height));
                src = scaled; ox = 0; oy = 0;
            }
            RenderTexture.active = src;
            var t2 = new Texture2D(ow, oh, TextureFormat.RGBA32, false);
            t2.ReadPixels(new Rect(ox, oy, ow, oh), 0, 0, false);
            var raw = t2.GetRawTextureData();
            var px = new byte[ow * oh * 4];
            System.Runtime.InteropServices.Marshal.Copy(raw.Pointer + 4 * IntPtr.Size, px, 0, px.Length);
            UnityEngine.Object.Destroy(t2);
            if (scaled) RenderTexture.ReleaseTemporary(scaled);
            // ReadPixels from a render target is bottom-up already; Png.Encode flips to top-down
            return Png.Encode(px, ow, oh);
        }
        finally { RenderTexture.active = prev; RenderTexture.ReleaseTemporary(rt); }
    }

    public static string List(string q)
    {
        var sb = new System.Text.StringBuilder();
        q = (q ?? "").ToLowerInvariant();
        foreach (var s in Resources.FindObjectsOfTypeAll<Sprite>())
            if (s && s.name.ToLowerInvariant().Contains(q)) sb.Append($"sprite {s.name} {s.rect.width}x{s.rect.height} tex={(s.texture ? s.texture.name : "")}\n");
        foreach (var t in Resources.FindObjectsOfTypeAll<Texture2D>())
            if (t && t.name.ToLowerInvariant().Contains(q)) sb.Append($"tex {t.name} {t.width}x{t.height}\n");
        if (q == "font")
        {
            foreach (var f in Resources.FindObjectsOfTypeAll<Font>()) if (f) sb.Append($"font {f.name}\n");
            foreach (var f in Resources.FindObjectsOfTypeAll<UnityEngine.TextCore.Text.FontAsset>()) if (f) sb.Append($"fontasset {f.name}\n");
        }
        return sb.ToString();
    }

    public static byte[] NamedPng(string name, int maxSize)
    {
        foreach (var s in Resources.FindObjectsOfTypeAll<Sprite>()) if (s && s.name == name) return SpritePng(s, maxSize);
        foreach (var t in Resources.FindObjectsOfTypeAll<Texture2D>()) if (t && t.name == name) return TexturePng(t, new RectInt(0, 0, t.width, t.height), maxSize);
        return null;
    }
}

public static class UiDump
{
    /// Dump UI Toolkit elements whose name/class matches q, with their resolved look.
    public static string Dump(string q)
    {
        var sb = new System.Text.StringBuilder();
        q = q.ToLowerInvariant();
        foreach (var doc in UnityEngine.Object.FindObjectsOfType<UnityEngine.UIElements.UIDocument>())
        {
            if (!doc) continue;
            var root = doc.rootVisualElement;
            if (root == null) continue;
            Walk(root, 0, q, sb, doc.name, false);
        }
        foreach (var rt in Resources.FindObjectsOfTypeAll<RectTransform>())
        {
            if (!rt || sb.Length > 80000) continue;
            var path = rt.name; var p = rt.parent;
            while (p) { path = p.name + "/" + path; p = p.parent; }
            if (!path.ToLowerInvariant().Contains(q)) continue;
            if (!rt.gameObject.scene.IsValid()) continue;   // skip prefabs
            sb.Append($"ugui {path} act={rt.gameObject.activeInHierarchy} size={rt.rect.width:F0}x{rt.rect.height:F0}");
            var img = rt.GetComponent<UnityEngine.UI.Image>();
            if (img) sb.Append($" img={(img.sprite ? img.sprite.name : "-")} col={img.color} type={img.type} fill={img.fillAmount:F2}");
            var tmp = rt.GetComponent<Il2CppTMPro.TMP_Text>();
            if (tmp) sb.Append($" tmp=\"{tmp.text}\" font={(tmp.font ? tmp.font.name : "-")} size={tmp.fontSize} col={tmp.color} style={tmp.fontStyle}");
            sb.Append('\n');
        }
        return sb.Length > 0 ? sb.ToString() : "nothing matched";
    }

    static void Walk(UnityEngine.UIElements.VisualElement e, int depth, string q, System.Text.StringBuilder sb, string doc, bool inside)
    {
        string cls = "";
        try { var en = e.GetClasses().GetEnumerator(); var it = en.Cast<Il2CppSystem.Collections.IEnumerator>(); while (it.MoveNext()) cls += "." + en.Current; } catch { }
        bool hit = inside || (e.name ?? "").ToLowerInvariant().Contains(q) || cls.ToLowerInvariant().Contains(q);
        if (hit && sb.Length < 60000)
        {
            var r = e.resolvedStyle;
            string img = "";
            try { var bi = e.resolvedStyle.backgroundImage; if (bi.sprite) img = "sprite:" + bi.sprite.name; else if (bi.texture) img = "tex:" + bi.texture.name; } catch { }
            string text = "";
            try { var te = e.TryCast<UnityEngine.UIElements.TextElement>(); if (te != null) text = $" text=\"{te.text}\" font={r.unityFontDefinition.fontAsset?.name}{r.unityFont?.name} size={r.fontSize} color={r.color}"; } catch { }
            sb.Append($"{new string(' ', Math.Min(depth, 12))}{doc}:{e.name}{cls} vis={e.visible && r.display == UnityEngine.UIElements.DisplayStyle.Flex} {e.layout.width:F0}x{e.layout.height:F0} bg={r.backgroundColor} tint={r.unityBackgroundImageTintColor} {img} border={r.borderTopWidth:F1}/{r.borderTopColor} radius={r.borderTopLeftRadius:F0} op={r.opacity:F2}{text}\n");
        }
        for (int i = 0; i < e.childCount; i++) Walk(e[i], depth + 1, q, sb, doc, hit);
    }
}
