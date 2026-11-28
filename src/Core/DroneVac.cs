using Il2Cpp;
using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.Player.PlayerItems;
using MelonLoader;
using UnityEngine;

namespace DroneCam;

/// The drone's vac, built from the game's own vac parts (borrowed from the player's VacuumItem):
/// VacJoint spring joints + Vacuumable.Capture/Release/Launch, the vanilla capture/shoot FX, and the game's
/// destroy/spawn calls. SR2MP hooks Capture/DestroyActor/InstantiateActor, so ownership + sync come for free.
/// Only the container is ours: one slot holding one stack of a single kind.
public class DroneVac
{
    public static int Max => Powers.Capacity;   // the player's tank size (Tank upgrades)
    // three tanks like the vacpack: items go to the tank already holding their kind, else an empty one
    // (the selected one first); shooting uses the selected tank. type/typeName/count/color = the selected tank.
    public const int Tanks = 3;
    public class Tank { public IdentifiableType type; public string typeName = ""; public int count; public Color color = Color.gray; }
    public readonly Tank[] tanks = { new(), new(), new() };
    public int active;
    Tank A => tanks[active];
    public IdentifiableType type { get => A.type; set => A.type = value; }
    public string typeName { get => A.typeName; set => A.typeName = value; }
    public int count { get => A.count; set => A.count = value; }
    public Color color { get => A.color; set => A.color = value; }
    public void Select(int i) { if (i >= 0 && i < Tanks && i != active) { active = i; version++; } }

    /// Which tank this kind goes into: the one holding it (if it has room), else the selected one if empty, else the first empty one. -1 = no room.
    int TankFor(IdentifiableType t)
    {
        for (int i = 0; i < Tanks; i++) if (tanks[i].count > 0 && tanks[i].typeName == t.name) return tanks[i].count < Max ? i : -1;
        if (A.count == 0) return active;
        for (int i = 0; i < Tanks; i++) if (tanks[i].count == 0) return i;
        return -1;
    }
    int RoomFor(IdentifiableType t) { var i = t ? TankFor(t) : -1; return i < 0 ? 0 : Max - tanks[i].count; }
    bool AnyRoom => tanks.Any(k => k.count < Max);
    int FreeTotal => tanks.Sum(k => Math.Max(0, Max - k.count));
    void Add(IdentifiableType t, int n)
    {
        int i = TankFor(t); if (i < 0) return;
        var k = tanks[i];
        if (k.count == 0) SetType(k, t);
        k.count = Math.Min(Max, k.count + n); version++;
    }
    public volatile int shootRequests;
    public bool sucking;
    public int version;              // bumps whenever slot contents change
    public string diag = "";

    // borrowed from the player's vac
    VacuumItem pv;
    float captureDist = 1.5f, springMin = 50, springMax = 200, jointSpdMin = 3, jointSpdMax = 6, eject = 30;

    const float Range = 9f, ConeDeg = 35f, ShootSpeedScale = 0.6f;
    readonly Dictionary<IntPtr, (Vacuumable v, GameObject joint, SpringJoint sj)> pulling = new();
    float nextShot;
    // a largo is too big for the tank: like the player's vac, hold ONE in front of the nozzle and launch it on shoot
    (Vacuumable v, GameObject joint, SpringJoint sj) held;
    public string heldName = "";
    public bool aim;                 // something grabbable is in the cone (crosshair turns green)
    float nextAimCheck;
    const float HoldDist = 1.6f;

    public float Fill => count / (float)Max;

    readonly string slotFile;
    public DroneVac(int idx = 0) { slotFile = idx == 0 ? "slot.txt" : $"slot{idx + 1}.txt"; }
    static bool swept;   // leftover joints from an earlier copy of the code: clean once per load, not per drone

    bool Borrow()
    {
        if (pv) return true;
        pv = UnityEngine.Object.FindObjectOfType<VacuumItem>();
        if (!pv) return false;
        captureDist = pv.CaptureDist; springMin = pv.MinSpringStrength; springMax = pv.MaxSpringStrength;
        jointSpdMin = pv.MinJointSpeed; jointSpdMax = pv.MaxJointSpeed; eject = pv.EjectSpeed;
        LoadSlot();
        if (!swept) { swept = true; SweepJoints(true); }
        MelonLogger.Msg($"vac: borrowed player vac parts (capture {captureDist}, spring {springMin}-{springMax}, joint {jointSpdMin}-{jointSpdMax}, eject {eject})");
        return true;
    }

    public void Tick(Drone d, float dt, bool suck)
    {
        sucking = suck;
        if (!Borrow()) { diag = "no player vac yet"; return; }
        var nozzle = d.NozzlePos;
        var fwd = d.CamRot * Vector3.forward;
        TickHeld(nozzle, fwd);
        while (taps.TryDequeue(out var tap))
        {
            var res = TapTarget(tap.o, tap.d);
            MelonLogger.Msg($"tap from {tap.o} dir {tap.d} -> {res} {lastTapInfo}");
            replies.Enqueue("tap " + res);
        }
        if (clearRequest) { clearRequest = false; foreach (var k in tanks) Empty(k); version++; }
        TickPull(nozzle);
        TickHarvest(nozzle);
        if (held.v != null) ReleaseAll();
        else if (suck || pulling.Count > 0) Suck(nozzle, fwd, dt, suck && AnyRoom);
        if (Time.time >= nextAimCheck) { nextAimCheck = Time.time + 0.15f; aim = held.v == null && AnyTarget(nozzle, fwd); }
        if (shootRequests > 0)
        {
            shootRequests = 0;
            if (Time.time >= nextShot)
            {
                if (held.v != null) LaunchHeld(d, nozzle, fwd);
                else if (count > 0) Shoot(d, nozzle, fwd);
            }
        }
        SaveSlot();
    }

    // the kid's container survives hot reloads and game restarts
    string SlotPath => Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, Core.Folder, slotFile);
    int savedVersion = -1;
    void SaveSlot()
    {
        if (savedVersion == version) return;
        savedVersion = version;
        try { File.WriteAllText(SlotPath, string.Join("\n", tanks.Select(k => $"{k.count} {k.typeName}")) + $"\nactive {active}"); } catch { }
    }
    void LoadSlot()
    {
        try
        {
            if (!File.Exists(SlotPath)) return;
            var lines = File.ReadAllText(SlotPath).Trim().Split('\n');
            var all = Resources.FindObjectsOfTypeAll<IdentifiableType>();
            for (int i = 0; i < lines.Length; i++)
            {
                var a = lines[i].Trim().Split(' ', 2);
                if (a[0] == "active") { if (a.Length > 1 && int.TryParse(a[1], out var ai) && ai >= 0 && ai < Tanks) active = ai; continue; }
                if (i >= Tanks || !int.TryParse(a[0], out var n) || n <= 0 || a.Length < 2) continue;
                foreach (var t in all)
                    if (t && t.name == a[1] && t.prefab) { SetType(tanks[i], t); tanks[i].count = n; break; }   // not clamped: capacity is read from the player a moment later
            }
            version++; savedVersion = version;
            MelonLogger.Msg("vac: restored " + string.Join(", ", tanks.Select(k => $"{k.count} {k.typeName}")) + $" (tank {active + 1})");
        }
        catch (Exception e) { MelonLogger.Warning("vac restore: " + e.Message); }
    }
    static void SetType(Tank k, IdentifiableType t)
    {
        k.type = t; k.typeName = t.name;
        var c = t.color; k.color = c.a > 0.01f && (c.r + c.g + c.b) > 0.05f ? new Color(c.r, c.g, c.b, 1) : new Color(1f, 0.6f, 0.8f);
    }
    static void Empty(Tank k) { k.count = 0; k.type = null; k.typeName = ""; k.color = Color.gray; }

    // ---- tap to suck: the phone sends a world ray through the tapped pixel ----
    public readonly System.Collections.Concurrent.ConcurrentQueue<(Vector3 o, Vector3 d)> taps = new();
    public readonly System.Collections.Concurrent.ConcurrentQueue<string> replies = new();
    readonly Dictionary<IntPtr, float> hookedAt = new();
    const float TapRange = 30f, TapSlop = 0.8f;
    string lastTapInfo = "";

    /// Can the drone take this one at all (ignoring where it is)?
    bool CanGrab(Vacuumable v)
    {
        if (v.Size == VacuumableSize.GIANT || v.IsHeld() || v.IsCaptive() || !v.CanCapture()) return false;
        var ident = v._identifiable;
        if (!ident || ident.identType == null || ident.identType.IsPlayer || !ident.identType.prefab) return false;
        if (IsLargo(v)) return held.v == null && !pulling.Values.Any(p => p.v && IsLargo(p.v));
        return held.v == null && Accepts(ident.identType);
    }

    /// Returns "ok" (hooked), "nope" (tapped something it can't take) or "miss".
    string TapTarget(Vector3 o, Vector3 d)
    {
        d.Normalize();
        // what does the ray hit first? (world geometry blocks)
        float block = TapRange;
        foreach (var h in Physics.RaycastAll(o, d, TapRange, ~0, QueryTriggerInteraction.Ignore))
            if (h.distance > 0.6f && h.distance < block && !h.collider.GetComponentInParent<Vacuumable>()) block = h.distance;
        // forgiving: the vacuumable closest to the ray (within TapSlop) in front of that
        Vacuumable best = null; float bestOff = 1e9f;
        // (SphereCastAll is stripped in SR2's build) — step along the ray and look around each point
        var seen = new HashSet<IntPtr>();
        // items sitting in/behind low edges (garden beds, ledges) still count: look 2.5 m past the first thing the ray touches
        for (float t = 0.6f; t <= Math.Min(TapRange, block + 2.5f); t += 1f)
            foreach (var c in Physics.OverlapSphere(o + d * t, TapSlop + 0.5f, ~0, QueryTriggerInteraction.Ignore))
            {
                var v = c ? c.GetComponentInParent<Vacuumable>() : null;
                if (!v || !seen.Add(v.Pointer)) continue;
                var rel = v.transform.position - o;
                float off = Vector3.Cross(d, rel).magnitude;
                if (Vector3.Dot(rel, d) < 0.6f || off > TapSlop + 0.5f || off >= bestOff) continue;
                best = v; bestOff = off;
            }
        lastTapInfo = best ? $"{best.name} off {bestOff:F2}m block {block:F1}m" : $"nothing (block {block:F1}m)";
        // plort collectors, feeders, silos: their mouths are trigger colliders, so look for those separately
        SiloCatcher silo = null; float siloOff = 1e9f;
        var seenS = new HashSet<IntPtr>();
        for (float t = 0.6f; t <= Math.Min(TapRange, block + 2.5f); t += 1f)
            foreach (var c in Physics.OverlapSphere(o + d * t, TapSlop + 0.5f, ~0, QueryTriggerInteraction.Collide))
            {
                var sc = c ? c.GetComponent<SiloCatcher>() : null;
                if (!sc || !seenS.Add(sc.Pointer) || !sc.isActiveAndEnabled) continue;
                var ty = sc.Type.ToString();
                if (ty != "SILO_DEFAULT" && !ty.Contains("OUTPUT")) continue;   // the vacpack can't pull from these either (refinery etc.)
                var rel = sc.transform.position - o;
                float off = Vector3.Cross(d, rel).magnitude;
                if (Vector3.Dot(rel, d) < 0.6f || off > TapSlop + 0.8f || off >= siloOff) continue;
                silo = sc; siloOff = off;
            }
        if (silo && (!best || siloOff < bestOff)) { lastTapInfo = $"{silo.transform.parent?.parent?.name} off {siloOff:F2}m"; return StartPull(silo); }
        if (!best) return TapWater(o, d, block);
        if (pulling.ContainsKey(best.Pointer)) return "ok";
        var node = best.GetComponent<ResourceNode>();
        if (node) return Harvest(node, best);
        if (!CanGrab(best)) return "nope";
        return Hook(best) ? "ok" : "nope";
    }

    // ---- pulling items out of a collector/feeder/silo, a few per tap, like holding the vac on it ----
    SiloCatcher pullFrom; int pullLeft; float nextPull;
    const int PullPerTap = 5;
    IdentifiableType pullType;                                          // what this burst is pulling (so it never mixes kinds)
    readonly List<(Vacuumable v, float at)> pendingHooks = new();       // just spawned: hook once they're set up

    public volatile bool clearRequest;   // debug: empty the tank (test drones only)
    string StartPull(SiloCatcher c)
    {
        if (held.v != null || !AnyRoom) return "nope";
        pullFrom = null;
        var (st, slot, t) = Pick(c);
        if (st == null) return "miss";                      // empty
        if (t == null) return "nope";                       // only things that don't fit the tank
        pullFrom = c; pullLeft = PullPerTap; nextPull = 0; pullType = t;
        return "ok";
    }

    /// Which slot to pull from: one holding what's already in the tank, else the first non-empty one. t = null when nothing fits.
    (SiloStorage st, int slot, IdentifiableType t) Pick(SiloCatcher c)
    {
        var st = c.GetComponentInParent<SiloStorage>();
        if (!st) return (null, -1, null);
        int only = -1;
        try { if (c.SlotIdx >= 0 && c.SlotIdx < 12 && c.SlotIdx < st.GetRelevantAmmo().Slots.Length) only = c.SlotIdx; } catch { }
        bool any = false; int firstOk = -1; IdentifiableType firstT = null;
        for (int i = 0; i < 12; i++)
        {
            int n; IdentifiableType t;
            try { n = st.GetSlotCount(i); t = n > 0 ? st.GetSlotIdentifiable(i) : null; } catch { break; }
            if (only >= 0 && i != only) continue;               // each opening gives its own slot
            if (n <= 0 || !t) continue;
            any = true;
            if (!t.prefab || !Accepts(t)) continue;
            // a burst sticks to one kind; a new one prefers what the selected tank holds
            var want = pullFrom && pullType ? pullType.name : (count > 0 ? typeName : null);
            if (want != null && t.name == want) return (st, i, t);
            if (pullFrom && pullType) continue;
            if (firstOk < 0) { firstOk = i; firstT = t; }
        }
        return any ? (st, firstOk, firstT) : (null, -1, null);
    }

    void TickPull(Vector3 nozzle)
    {
        for (int i = pendingHooks.Count - 1; i >= 0; i--)
        {
            var (pv0, at) = pendingHooks[i];
            if (!pv0) { pendingHooks.RemoveAt(i); continue; }
            if (Time.time < at) continue;
            if (!pv0.CanCapture() && Time.time < at + 2f) continue;   // fresh items refuse capture for a moment
            pendingHooks.RemoveAt(i);
            var id0 = pv0._identifiable;
            if (id0 && id0.identType && Accepts(id0.identType) && !pv0.IsCaptive() && !pv0.IsHeld()) Hook(pv0);   // else it just lies there, never lost
        }
        if (!pullFrom || pullLeft <= 0) { pullFrom = null; return; }
        if (Time.time < nextPull) return;
        nextPull = Time.time + 0.18f;
        var c = pullFrom;
        if (held.v != null || RoomFor(pullType) - pulling.Count - pendingHooks.Count <= 0 || (c.transform.position - nozzle).magnitude > TapRange) { pullFrom = null; return; }
        var (st, slot, id) = Pick(c);
        if (st == null || id == null) { pullFrom = null; return; }
        pullLeft--;
        try
        {
            st.GetRelevantAmmo().Decrement(slot, 1);      // the game's own way to take one out
            var toDrone = (nozzle - c.transform.position).normalized;
            var sg = SystemContext.Instance.SceneLoader.CurrentSceneGroup;
            var noMeta = new Il2CppSystem.Nullable<Il2CppMonomiPark.SlimeRancher.Player.AmmoSlot.AmmoMetadata>();
            var go = InstantiationHelpers.InstantiateActor(id.prefab, sg, c.transform.position + toDrone * 2.5f, Quaternion.LookRotation(toDrone), false,
                SlimeAppearance.AppearanceSaveSet.NONE, SlimeAppearance.AppearanceSaveSet.NONE, noMeta, false, false);
            if (!go) { pullFrom = null; return; }
            var rb = go.GetComponent<Rigidbody>();
            if (rb) rb.velocity = toDrone * 5f + Vector3.up * 1.5f;
            var v = go.GetComponent<Vacuumable>();
            if (v) pendingHooks.Add((v, Time.time + 0.5f));   // it pops out toward the drone, then gets reeled in
        }
        catch (Exception e) { MelonLogger.Warning("vac pull: " + e.Message); pullFrom = null; }
    }

    // ---- resource nodes (ore rocks, spouts): the vacpack pops their goodies out; the drone does too, then reels them in ----
    Vector3 harvestAt; float harvestUntil;

    string Harvest(ResourceNode n, Vacuumable nv)
    {
        if (!Powers.Harvester) return "nope";                // needs the Resource Harvester upgrade, like the vacpack
        if (held.v != null || !AnyRoom) return "nope";
        bool ready; try { ready = n.IsHarvestable && !n.IsEmpty(); } catch { ready = false; }
        MelonLogger.Msg($"vac harvest {n.name}: harvestable {ready} empty {n.IsEmpty()}");
        if (!ready) return "nope";
        // never put a joint on a node (it knocks it off its spawner); ask it to pop its goodies, like a finished vac harvest
        try { n.SpawnResources(); } catch (Exception e) { MelonLogger.Warning("harvest: " + e.Message); return "nope"; }
        MelonLogger.Msg($"vac harvest after: harvestable {n.IsHarvestable} empty {n.IsEmpty()} kinematic {(n.GetComponent<Rigidbody>()?.isKinematic)}");
        harvestAt = n.transform.position; harvestUntil = Time.time + 4f;
        return "ok";
    }

    void TickHarvest(Vector3 nozzle)
    {
        if (Time.time > harvestUntil) return;
        if (Time.frameCount % 6 != 0) return;
        foreach (var col in Physics.OverlapSphere(harvestAt, 4f, ~0, QueryTriggerInteraction.Ignore))
        {
            var v = col ? col.GetComponentInParent<Vacuumable>() : null;
            if (!v || pulling.ContainsKey(v.Pointer) || pendingHooks.Any(p => p.v && p.v.Pointer == v.Pointer) || v.GetComponent<ResourceNode>()) continue;
            if (FreeTotal - pulling.Count - pendingHooks.Count <= 0) return;
            if (!CanGrab(v)) continue;
            pendingHooks.Add((v, Time.time));
        }
    }

    // ---- water: tap a pond/geyser pool and the tank fills, like the vacpack ----
    const int WaterPerTap = 5;
    string TapWater(Vector3 o, Vector3 d, float block)
    {
        Il2CppMonomiPark.SlimeRancher.World.LiquidSourceSurface src = null; float bestD = 1e9f;
        // forgiving like everything else: water triggers near the ray, up to a bit past the first solid thing
        for (float t = 0.6f; t <= Math.Min(TapRange, block + 2.5f) && !src; t += 1f)
            foreach (var c in Physics.OverlapSphere(o + d * t, TapSlop + 0.8f, ~0, QueryTriggerInteraction.Collide))
            {
                var ls = c ? c.GetComponent<Il2CppMonomiPark.SlimeRancher.World.LiquidSourceSurface>() : null;
                if (ls && ls.gameObject.activeInHierarchy && ls.LiquidIdentifiableType) { src = ls; bestD = t; break; }
            }
        if (!src)   // the vacpack reaches a few metres: water just past/below where the tap lands counts too
            foreach (var c in Physics.OverlapSphere(o + d * block, 5f, ~0, QueryTriggerInteraction.Collide))
            {
                var ls = c ? c.GetComponent<Il2CppMonomiPark.SlimeRancher.World.LiquidSourceSurface>() : null;
                if (ls && ls.gameObject.activeInHierarchy && ls.LiquidIdentifiableType) { src = ls; bestD = block; break; }
            }
        if (!src) return "miss";
        var w = src.LiquidIdentifiableType;
        lastTapInfo = $"water {src.transform.parent?.name} at {bestD:F1}m";
        if (!w || !w.prefab || held.v != null || !Powers.Water) return "nope";   // water needs the Water Tank upgrade
        if (!Accepts(w)) return "nope";                         // tank holds something else, or is full
        Add(w, WaterPerTap);
        Fx(pv.CaptureFX, o + d * bestD, Quaternion.LookRotation(-d));
        return "ok";
    }

    bool Hook(Vacuumable v)
    {
        var body = v._body ? v._body : v.GetComponent<Rigidbody>();
        if (!body) return false;
        var joint = UnityEngine.Object.Instantiate(pv.VacJointPrefab, v.transform.position, Quaternion.identity);
        joint.name = JointName;
        var sj = joint.GetComponent<SpringJoint>();
        sj.connectedBody = body;
        sj.spring = springMax;
        v.Capture(sj);                      // vanilla captive state; SR2MP claims ownership here
        pulling[v.Pointer] = (v, joint, sj);
        hookedAt[v.Pointer] = Time.time;
        return true;
    }

    bool Accepts(IdentifiableType t) => t && TankFor(t) >= 0;
    static bool IsLargo(Vacuumable v) => v.Size == VacuumableSize.LARGE;

    /// Same rules the pull uses: normal items that fit the slot, or a largo when nothing is held.
    bool Candidate(Vacuumable v, Vector3 nozzle, Vector3 fwd)
    {
        if (v.Size == VacuumableSize.GIANT || v.IsHeld() || v.IsCaptive() || !v.CanCapture()) return false;
        var ident = v._identifiable;
        if (!ident || ident.identType == null || ident.identType.IsPlayer || !ident.identType.prefab) return false;
        if (!IsLargo(v) && !Accepts(ident.identType)) return false;
        if (IsLargo(v) && (held.v != null || pulling.Values.Any(p => p.v && IsLargo(p.v)))) return false;
        var to = v.transform.position - nozzle;
        return to.magnitude <= Range && Vector3.Angle(fwd, to) <= ConeDeg;
    }

    bool AnyTarget(Vector3 nozzle, Vector3 fwd)
    {
        foreach (var col in Physics.OverlapSphere(nozzle + fwd * (Range * 0.5f), Range * 0.55f, ~0, QueryTriggerInteraction.Ignore))
        {
            if (!col) continue;
            var v = col.GetComponentInParent<Vacuumable>();
            if (v && Candidate(v, nozzle, fwd)) return true;
        }
        return false;
    }

    void Suck(Vector3 nozzle, Vector3 fwd, float dt, bool hookCone)
    {
        var dg = new System.Text.StringBuilder();
        // 1) look for new things in the cone and hook them with a vanilla VacJoint
        var hits = hookCone ? Physics.OverlapSphere(nozzle + fwd * (Range * 0.5f), Range * 0.55f, ~0, QueryTriggerInteraction.Ignore) : new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Collider>(0);
        var seen = new HashSet<IntPtr>();
        foreach (var col in hits)
        {
            if (!col) continue;
            var v = col.GetComponentInParent<Vacuumable>();
            if (!v || !seen.Add(v.Pointer) || pulling.ContainsKey(v.Pointer)) continue;
            if (!Candidate(v, nozzle, fwd)) continue;
            Hook(v);
        }
        // 2) reel hooked things in; swallow them at the vanilla capture distance
        foreach (var key in pulling.Keys.ToList())
        {
            var (v, joint, sj) = pulling[key];
            if (v && !joint && !v.IsCaptive())
            {
                // the joint broke (fresh items from collectors do that as they arrive): swallow it if it's here, else hook it again
                var vi = v._identifiable; float vd = (v.transform.position - nozzle).magnitude;
                float vage = hookedAt.TryGetValue(key, out var hx) ? Time.time - hx : 0;
                pulling.Remove(key); hookedAt.Remove(key);
                if (vi && vi.identType && !IsLargo(v) && Accepts(vi.identType))
                {
                    if (vd <= 3.5f) { Swallow(v, vi.identType, nozzle, fwd); continue; }
                    if (vage < 6f && Hook(v)) hookedAt[v.Pointer] = Time.time - vage;
                }
                continue;
            }
            if (!v || !joint) { Drop(key); continue; }
            var pos = v.transform.position;
            float dist = (pos - nozzle).magnitude;
            var ident = v._identifiable;
            bool largo = IsLargo(v);
            float age = hookedAt.TryGetValue(key, out var ht) ? Time.time - ht : 0;
            if (dist > TapRange || age > 8f || !ident || (!largo && !Accepts(ident.identType))) { MelonLogger.Msg($"vac drop {v.name} dist {dist:F1} age {age:F1} ident {(bool)ident}"); Drop(key); continue; }
            if (largo && dist <= 3.5f)
            {
                // grab it: keep this joint, now anchored in front of the nozzle
                pulling.Remove(key); hookedAt.Remove(key);
                held = (v, joint, sj); heldName = ident.identType.name; version++;
                sj.spring = springMax * 3f;
                try { v.SetHeld(true); } catch { }
                Fx(pv.CaptureFX, nozzle, Quaternion.LookRotation(fwd));
                continue;
            }
            if (!largo && dist <= captureDist)
            {
                UnityEngine.Object.Destroy(joint);
                pulling.Remove(key); hookedAt.Remove(key);
                Swallow(v, ident.identType, nozzle, fwd);
                continue;
            }
            // move the joint anchor toward the nozzle like the vac's MoveTowards does; the spring drags the item along
            float t = Mathf.Clamp01(dist / TapRange);
            float speed = Mathf.Lerp(jointSpdMax, jointSpdMin, t) * 2f;
            var jrb = joint.GetComponent<Rigidbody>();
            var np = Vector3.MoveTowards(joint.transform.position, nozzle, speed * dt);
            if (jrb) jrb.MovePosition(np); else joint.transform.position = np;
            sj.spring = Mathf.Lerp(springMax, springMin, t);
            dg.Append($"[{ident.identType.name} {dist:F1}m] ");
        }
        diag = $"pulling {pulling.Count} " + dg;
    }

    void Swallow(Vacuumable v, IdentifiableType t, Vector3 nozzle, Vector3 fwd)
    {
        Add(t, 1);
        Fx(pv.CaptureFX, nozzle, Quaternion.LookRotation(fwd));
        Destroyer.DestroyActor(v.gameObject, "DroneCam.vac", false);
    }

    const string JointName = "DroneVacJoint";

    /// Release everything (hot reload / shutdown) so nothing is left dangling on a joint.
    public void Shutdown()
    {
        ReleaseAll();
        if (held.v != null) ClearHeld(true);
    }

    /// Destroy joints left by an earlier copy of the drone code (and free whatever they hold).
    public static void SweepJoints(bool includeLegacy)
    {
        foreach (var sj in UnityEngine.Object.FindObjectsOfType<SpringJoint>())
        {
            if (!sj) continue;
            var n = sj.gameObject.name;
            if (n != JointName && !(includeLegacy && n == "VacJoint(Clone)" && sj.connectedBody && !IsPlayerJoint(sj))) continue;
            try
            {
                var v = sj.connectedBody ? sj.connectedBody.GetComponent<Vacuumable>() : null;
                if (v) { v.SetHeld(false); v.Release(); }
            }
            catch { }
            UnityEngine.Object.Destroy(sj.gameObject);
            MelonLogger.Msg("vac: cleaned up a leftover joint");
        }
    }
    static bool IsPlayerJoint(SpringJoint sj)
    {
        // joints the player's own vac is using right now are in its _joints list
        var pvac = UnityEngine.Object.FindObjectOfType<VacuumItem>();
        if (!pvac || pvac._joints == null) return false;
        foreach (var j in pvac._joints) if (j && j.Pointer == sj.Pointer) return true;
        return false;
    }

    void TickHeld(Vector3 nozzle, Vector3 fwd)
    {
        if (held.v == null) return;
        if (!held.v || !held.joint) { ClearHeld(false); return; }
        var flat = Vector3.ProjectOnPlane(fwd, Vector3.up).normalized;
        var target = nozzle + flat * 2.1f + Vector3.down * 1.1f;   // carried low so the kid can still see ahead
        if ((held.v.transform.position - target).magnitude > 6f) { ClearHeld(true); return; }   // knocked away
        var jrb = held.joint.GetComponent<Rigidbody>();
        if (jrb) jrb.MovePosition(target); else held.joint.transform.position = target;
    }

    void ClearHeld(bool release)
    {
        if (release && held.v) { try { held.v.SetHeld(false); held.v.Release(); } catch { } }
        if (held.joint) UnityEngine.Object.Destroy(held.joint);
        held = default; heldName = ""; version++;
    }

    void LaunchHeld(Drone d, Vector3 nozzle, Vector3 fwd)
    {
        var v = held.v;
        ClearHeld(true);
        if (!v) return;
        try
        {
            v.Launch(Vacuumable.LaunchSource.PLAYER); v.PreventCaptureFor(1.0f);
            var rb = v._body ? v._body : v.GetComponent<Rigidbody>();
            if (rb) rb.velocity = fwd * eject * 0.45f + Vector3.up * 2f + d.vel;
            Fx(pv.ShootFX, nozzle, Quaternion.LookRotation(fwd));
        }
        catch (Exception e) { MelonLogger.Warning("vac launch: " + e.Message); }
        nextShot = Time.time + 0.4f;
    }

    void Drop(IntPtr key)
    {
        var (v, joint, _) = pulling[key];
        pulling.Remove(key); hookedAt.Remove(key);
        try { if (v) v.Release(); } catch { }
        if (joint) UnityEngine.Object.Destroy(joint);
    }

    public void ReleaseAll()
    {
        foreach (var key in pulling.Keys.ToList()) Drop(key);
        if (!sucking) diag = "";
    }

    void Shoot(Drone d, Vector3 nozzle, Vector3 fwd)
    {
        try
        {
            var sg = SystemContext.Instance.SceneLoader.CurrentSceneGroup;
            var rot = Quaternion.LookRotation(fwd);
            var noMeta = new Il2CppSystem.Nullable<Il2CppMonomiPark.SlimeRancher.Player.AmmoSlot.AmmoMetadata>();   // native side can't take a C# null
            var go = InstantiationHelpers.InstantiateActor(type.prefab, sg, nozzle + fwd * 0.6f, rot, false,
                SlimeAppearance.AppearanceSaveSet.NONE, SlimeAppearance.AppearanceSaveSet.NONE, noMeta, false, false);
            if (go)
            {
                var v = go.GetComponent<Vacuumable>();
                if (v) { v.Launch(Vacuumable.LaunchSource.PLAYER); v.PreventCaptureFor(1.0f); }
                var rb = go.GetComponent<Rigidbody>();
                if (rb) rb.velocity = fwd * eject * ShootSpeedScale + d.vel;
            }
            Fx(pv.ShootFX, nozzle, rot);
            count--; version++;
            if (count <= 0) Empty(A);
            nextShot = Time.time + Math.Max(0.2f, pv.ShootCooldown);
        }
        catch (Exception e) { MelonLogger.Warning("vac shoot: " + e); }
    }

    static void Fx(GameObject prefab, Vector3 pos, Quaternion rot)
    {
        if (!prefab) return;
        try { var fx = UnityEngine.Object.Instantiate(prefab, pos, rot); UnityEngine.Object.Destroy(fx, 4f); } catch { }
    }

    // slot <count> <max> <r> <g> <b> <type|-> <held|-> <active> then per tank: <count> <r> <g> <b> <type|->
    public string SlotMsg()
    {
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        var sb = new System.Text.StringBuilder(string.Format(ci, "slot {0} {1} {2:F3} {3:F3} {4:F3} {5} {6} {7}",
            count, Max, color.r, color.g, color.b, typeName == "" ? "-" : typeName, heldName == "" ? "-" : heldName, active));
        foreach (var k in tanks) sb.Append(string.Format(ci, " {0} {1:F3} {2:F3} {3:F3} {4}", k.count, k.color.r, k.color.g, k.color.b, k.typeName == "" ? "-" : k.typeName));
        return sb.ToString();
    }
}
