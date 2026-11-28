using UnityEngine;

namespace DroneCam;

public struct DroneInput
{
    public float x, y, lift;   // turn, forward, climb  in [-1,1]
    public uint seq;
    public bool vac;          // suction held
    public double atMs;       // server receive time
}

/// Visible drone in the world. Model built from primitives; simple eased flight with collision sliding.
public class Drone
{
    public GameObject root;
    Transform tilt;
    readonly List<Transform> rotors = new();
    public Vector3 pos, vel;
    public float yaw;
    float turnVis, spin;
    Material fillMat, nozzleMat;
    Transform fill;
    float fillShown, fillTarget; Color fillColor = Color.gray; bool suckVis;

    /// Tank contents: fraction 0..1 and the item's colour; sucking lights the nozzle.
    public void SetFill(float frac, Color c, bool sucking)
    {
        fillTarget = Mathf.Clamp01(frac);
        if (c != fillColor) { fillColor = c; if (fillMat) fillMat.SetColor("_BaseColor", c); }
        if (sucking != suckVis && nozzleMat) { suckVis = sucking; nozzleMat.SetColor("_BaseColor", sucking ? Color.white : light * 0.6f); Glow(nozzleMat, sucking ? Color.Lerp(light, Color.white, 0.5f) : light, sucking ? 800f : 15f); }
    }

    void TickFill(float dt)
    {
        if (!fill) return;
        fillShown = Mathf.MoveTowards(fillShown, fillTarget, dt * 2f);
        bool on = fillShown > 0.001f;
        if (fill.gameObject.activeSelf != on) fill.gameObject.SetActive(on);
        float h = 0.38f * Mathf.Max(0.04f, fillShown);   // world height of fill
        fill.localScale = new Vector3(0.3f, h / 2f, 0.3f);
        fill.localPosition = new Vector3(0, -0.59f + h / 2f, 0);
    }

    public static Material Mat(Color c, float smooth = 0.5f)
    {
        var sh = Shader.Find("HDRP/Lit");
        Material m;
        if (sh != null) m = new Material(sh);
        else
        {
            var r = UnityEngine.Object.FindObjectOfType<MeshRenderer>();
            m = new Material(r.sharedMaterial);
            m.SetTexture("_BaseColorMap", null);
        }
        m.SetColor("_BaseColor", c);
        m.SetFloat("_Smoothness", smooth);
        m.hideFlags = HideFlags.DontUnloadUnusedAsset;
        return m;
    }

    static Transform Part(PrimitiveType t, Transform parent, Vector3 lp, Vector3 ls, Material m, Vector3? euler = null)
    {
        var g = GameObject.CreatePrimitive(t);
        var col = g.GetComponent<Collider>();
        if (col) UnityEngine.Object.Destroy(col);
        g.transform.SetParent(parent, false);
        g.transform.localPosition = lp;
        g.transform.localScale = ls;
        if (euler.HasValue) g.transform.localRotation = Quaternion.Euler(euler.Value);
        var r = g.GetComponent<MeshRenderer>();
        r.sharedMaterial = m;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
        return g.transform;
    }

    Material bodyMat, trimMat, lightMat, glassMat;
    public Color body = new(1f, 0.76f, 0.1f), trim = new(0.29f, 0.33f, 0.47f), light = new(0.35f, 0.95f, 1f);

    public static Color Hex(string h, Color def)
    {
        h = (h ?? "").Trim().TrimStart('#');
        if (h.Length != 6 || !uint.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out var v)) return def;
        return new Color(((v >> 16) & 255) / 255f, ((v >> 8) & 255) / 255f, (v & 255) / 255f);
    }
    public static string Hex(Color c) => $"{(int)(c.r * 255 + .5f):x2}{(int)(c.g * 255 + .5f):x2}{(int)(c.b * 255 + .5f):x2}";
    public string LookString => $"{Hex(body)} {Hex(trim)} {Hex(light)}";

    static void Glow(Material m, Color c, float nits)
    {
        m.SetColor("_EmissiveColor", c.linear * nits);
        try { m.SetFloat("_UseEmissiveIntensity", 0); } catch { }
    }

    /// Repaint: shell, trim (arms, guards, belly, band), lights (eyes, antenna tip, nozzle ring).
    public void SetLook(Color b, Color t, Color l)
    {
        body = b; trim = t; light = l;
        if (!bodyMat) return;
        bodyMat.SetColor("_BaseColor", b);
        trimMat.SetColor("_BaseColor", t);
        lightMat.SetColor("_BaseColor", l); Glow(lightMat, l, 120f);
        glassMat.SetColor("_BaseColor", Color.Lerp(new Color(0.75f, 0.95f, 1f), l, 0.35f));
        if (!suckVis) { nozzleMat.SetColor("_BaseColor", l * 0.6f); Glow(nozzleMat, l, 15f); }
    }

    public static Drone Build(string name, Color b, Color tr, Color l)
    {
        var d = new Drone();
        d.root = new GameObject(name);
        UnityEngine.Object.DontDestroyOnLoad(d.root);   // a scene load must never destroy it behind our back (we put drones away ourselves)
        d.tilt = new GameObject("tilt").transform;
        d.tilt.SetParent(d.root.transform, false);
        var body = d.bodyMat = Mat(b, 0.65f);
        var trim = d.trimMat = Mat(tr, 0.45f);
        var lightM = d.lightMat = Mat(l, 0.9f);
        var glass = d.glassMat = Mat(new Color(0.75f, 0.95f, 1f), 0.95f);
        var visor = Mat(new Color(0.07f, 0.08f, 0.12f), 0.92f);
        var white = Mat(new Color(0.96f, 0.96f, 0.98f), 0.7f);
        var hiM = Mat(Color.white, 1f); Glow(hiM, Color.white, 150f);
        d.nozzleMat = Mat(l, 0.6f);
        var t = d.tilt;
        // round shell with a trim-coloured belly and a band around the middle
        Part(PrimitiveType.Sphere, t, new Vector3(0, 0.01f, 0), new Vector3(0.62f, 0.38f, 0.62f), body);
        Part(PrimitiveType.Sphere, t, new Vector3(0, -0.07f, 0), new Vector3(0.56f, 0.28f, 0.56f), trim);
        Part(PrimitiveType.Cylinder, t, new Vector3(0, -0.015f, 0), new Vector3(0.645f, 0.022f, 0.645f), trim);
        // glass dome on top
        Part(PrimitiveType.Sphere, t, new Vector3(0, 0.15f, -0.05f), new Vector3(0.3f, 0.24f, 0.3f), glass);
        // face: dark visor with two big glowing eyes and little shines
        Part(PrimitiveType.Sphere, t, new Vector3(0, 0.03f, 0.235f), new Vector3(0.38f, 0.22f, 0.16f), visor);
        foreach (var sx in new[] { -1f, 1f })
        {
            Part(PrimitiveType.Sphere, t, new Vector3(sx * 0.075f, 0.035f, 0.305f), new Vector3(0.085f, 0.11f, 0.04f), lightM);
            Part(PrimitiveType.Sphere, t, new Vector3(sx * 0.075f - 0.018f, 0.06f, 0.322f), new Vector3(0.025f, 0.03f, 0.012f), hiM);
        }
        // antenna with a glowing tip
        Part(PrimitiveType.Cylinder, t, new Vector3(0.09f, 0.29f, -0.14f), new Vector3(0.018f, 0.07f, 0.018f), trim, new Vector3(-15, 0, 12));
        Part(PrimitiveType.Sphere, t, new Vector3(0.12f, 0.37f, -0.16f), new Vector3(0.06f, 0.06f, 0.06f), lightM);
        // four arms out to rotor pods with round guards
        foreach (var (sx, sz) in new[] { (1, 1), (-1, 1), (1, -1), (-1, -1) })
        {
            var c = new Vector3(sx * 0.42f, 0.04f, sz * 0.42f);
            float ay = Mathf.Atan2(sx, sz) * Mathf.Rad2Deg;
            Part(PrimitiveType.Cube, t, new Vector3(sx * 0.25f, 0.0f, sz * 0.25f), new Vector3(0.07f, 0.045f, 0.36f), trim, new Vector3(0, ay, 0));
            Part(PrimitiveType.Cylinder, t, c + new Vector3(0, -0.01f, 0), new Vector3(0.11f, 0.045f, 0.11f), body);
            const int seg = 16; const float gr = 0.25f;
            for (int i = 0; i < seg; i++)
            {
                float a = i * 360f / seg;
                var off = Quaternion.Euler(0, a, 0) * new Vector3(0, 0, gr);
                Part(PrimitiveType.Cube, t, c + off + new Vector3(0, 0.02f, 0), new Vector3(2 * Mathf.PI * gr / seg + 0.012f, 0.045f, 0.024f), trim, new Vector3(0, a, 0));
            }
            var hub = new GameObject("rotor").transform;
            hub.SetParent(t, false);
            hub.localPosition = c + new Vector3(0, 0.04f, 0);
            Part(PrimitiveType.Cube, hub, Vector3.zero, new Vector3(0.44f, 0.008f, 0.055f), white, new Vector3(0, 0, 6));
            Part(PrimitiveType.Cube, hub, Vector3.zero, new Vector3(0.055f, 0.008f, 0.44f), white, new Vector3(6, 0, 0));
            Part(PrimitiveType.Sphere, hub, new Vector3(0, 0.01f, 0), new Vector3(0.05f, 0.03f, 0.05f), lightM);
            d.rotors.Add(hub);
        }
        // vac nozzle under the face; its ring glows while sucking
        Part(PrimitiveType.Cylinder, t, new Vector3(0, -0.12f, 0.28f), new Vector3(0.13f, 0.06f, 0.13f), visor, new Vector3(90, 0, 0));
        Part(PrimitiveType.Cylinder, t, new Vector3(0, -0.12f, 0.342f), new Vector3(0.085f, 0.004f, 0.085f), d.nozzleMat, new Vector3(90, 0, 0));
        d.SetLook(b, tr, l);
        d.rends = d.root.GetComponentsInChildren<Renderer>(true);
        return d;
    }

    public Vector3 CamPos => CamPosAt(pos, yaw);
    public Quaternion CamRot => CamRotAt(yaw);
    public Vector3 NozzlePos => pos + Quaternion.Euler(0, yaw, 0) * new Vector3(0, -0.1f, 0.5f);
    public Vector3 CamPosAt(Vector3 p, float y) => p + Quaternion.Euler(0, y, 0) * new Vector3(0, 0.02f, 0.42f);
    public float pitch = 6f;                 // camera tilt (slime mode tilts it; the drone keeps 6)
    public Quaternion CamRotAt(float y) => Quaternion.Euler(pitch, y, 0);
    public float yawRate;
    public string lastHit = "";
    const float Radius = 0.32f, GroundClear = 0.3f;   // deg/s this tick

    Renderer[] rends;
    public DroneRegions loader;
    /// Hide our own model while the drone's camera renders (the rotor guards sit beside the lens).
    public void SetHidden(bool h) { if (rends != null) foreach (var r in rends) if (r) r.forceRenderingOff = h; }

    /// Keep the world around the drone loaded (own reference counts; never a second RegionLoader, see DroneRegions).
    public string AttachLoader()
    {
        var pl = UnityEngine.Object.FindObjectOfType<Il2CppMonomiPark.SlimeRancher.Regions.RegionLoader>();
        if (!pl) return "no player RegionLoader";
        loader = new DroneRegions(pl.LoadSize, pl.WakeSize);
        loader.Tick(pos);
        return $"drone regions on (load {pl.LoadSize} wake {pl.WakeSize})";
    }
    public void TickRegions() { try { loader?.Tick(pos); } catch (Exception e) { MelonLoader.MelonLogger.Warning("drone regions: " + e.Message); } }
    public string LoaderInfo() => loader == null ? "loader none" : $"loader nonProxied={loader.Loaded} nonHibernated={loader.Awake}";
    public string DetachLoader()
    {
        if (loader == null) return "loader none";
        var r = loader.Release(); loader = null; return r;
    }


    public readonly DroneCompass compass = new();

    public void Destroy()
    {
        compass.Clear();
        try { if (loader != null) MelonLoader.MelonLogger.Msg(DetachLoader()); } catch (Exception e) { MelonLoader.MelonLogger.Warning("detach loader: " + e.Message); }
        if (root) UnityEngine.Object.Destroy(root);
    }

    static int mask;
    // skip IgnoreRaycast + UI + things being vacced/held/shot (so captured items don't shove the drone)
    static int Mask
    {
        get
        {
            if (mask == 0)
            {
                int m = (1 << 2) | (1 << 5);
                int pen = LayerMask.NameToLayer("Pen Walls");          // corral force fields: the drone flies through
                if (pen >= 0) m |= 1 << pen;
                try
                {
                    m |= (1 << Il2CppMonomiPark.SlimeRancher.Vacuumable.CAPTIVE_LAYER) | (1 << Il2CppMonomiPark.SlimeRancher.Vacuumable.HELD_LAYER)
                       | (1 << Il2CppMonomiPark.SlimeRancher.Vacuumable.LAUNCHED_LAYER);
                }
                catch { }
                mask = ~m;
            }
            return mask;
        }
    }

    public void Tick(float dt, DroneInput inp, bool stale, Vector3 player, Cfg cfg)
    {
        if (dt <= 0) return;
        float ix = stale ? 0 : inp.x, iy = stale ? 0 : inp.y, il = stale ? 0 : inp.lift;
        yawRate = cfg.turnRate * ix;
        yaw += yawRate * dt;
        var fwd = Quaternion.Euler(0, yaw, 0) * Vector3.forward;
        var target = fwd * (iy * cfg.speed) + Vector3.up * (il * cfg.climb);
        float k = 1f - Mathf.Exp(-cfg.accel * dt);
        vel = Vector3.Lerp(vel, target, k);

        // leash: gently pull back toward the player
        var toP = player - pos;
        float d = toP.magnitude;
        if (cfg.leash > 0 && d > cfg.leash) vel += toP / d * ((d - cfg.leash) * 3f * dt);   // 0 = no leash

        var step = vel * dt;
        float len = step.magnitude;
        if (len > 1e-5f)
        {
            var dir = step / len;
            if (Physics.SphereCast(pos, Radius, dir, out RaycastHit hit, len, Mask, QueryTriggerInteraction.Ignore))
            {
                var hp = hit.collider.name; var tp = hit.collider.transform.parent;
                for (int i = 0; i < 4 && tp; i++) { hp = tp.name + "/" + hp; tp = tp.parent; }
                lastHit = $"{hp} layer={hit.collider.gameObject.layer}({LayerMask.LayerToName(hit.collider.gameObject.layer)})";
                pos += dir * Mathf.Max(0, hit.distance - 0.01f);
                vel = Vector3.ProjectOnPlane(vel, hit.normal);
                var rest = Vector3.ProjectOnPlane(step, hit.normal) * (1 - hit.distance / len);
                if (!Physics.SphereCast(pos, Radius, rest.normalized, out _, rest.magnitude, Mask, QueryTriggerInteraction.Ignore))
                    pos += rest;
            }
            else pos += step;
        }
        // keep off the ground and not absurdly high
        // keep just off the ground (ray starts 0.3 above the body centre)
        if (Physics.Raycast(pos + Vector3.up * 0.3f, Vector3.down, out RaycastHit g, 1.5f, Mask, QueryTriggerInteraction.Ignore) && g.distance < 0.3f + GroundClear)
        {
            pos.y += (0.3f + GroundClear - g.distance) * Mathf.Min(1f, dt * 12f);
            if (vel.y < 0) vel.y = 0;
        }
        if (cfg.maxHeight > 0 && pos.y > player.y + cfg.maxHeight) { pos.y = player.y + cfg.maxHeight; if (vel.y > 0) vel.y = 0; }   // 0 = no limit
        if (cfg.leash > 0 && d > cfg.leash * 3) { pos = player + Vector3.up * 2; vel = Vector3.zero; } // lost: teleport home

        // visuals
        turnVis = Mathf.Lerp(turnVis, ix, k);
        var local = Quaternion.Euler(0, -yaw, 0) * vel;
        root.transform.SetPositionAndRotation(pos, Quaternion.Euler(0, yaw, 0));
        tilt.localRotation = Quaternion.Euler(Mathf.Clamp(local.z * 2.5f, -18, 18), 0, Mathf.Clamp(-turnVis * 12f - local.x * 2f, -20, 20));
        spin += dt * 1440f;
        foreach (var r in rotors) r.localRotation = Quaternion.Euler(0, spin, 0);
        TickFill(dt);
    }

    /// For remote (non-authoritative) copies: place directly.
    public void Place(Vector3 p, float y, float pitch, float roll, float dt)
    {
        pos = p; yaw = y;
        root.transform.SetPositionAndRotation(p, Quaternion.Euler(0, y, 0));
        tilt.localRotation = Quaternion.Euler(pitch, 0, roll);
        spin += dt * 1440f;
        foreach (var r in rotors) r.localRotation = Quaternion.Euler(0, spin, 0);
        TickFill(dt);
    }

    public (float pitch, float roll) TiltAngles()
    {
        var e = tilt.localEulerAngles;
        return (e.x > 180 ? e.x - 360 : e.x, e.z > 180 ? e.z - 360 : e.z);
    }
}
