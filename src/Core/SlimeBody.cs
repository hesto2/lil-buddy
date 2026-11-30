using Il2Cpp;
using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.Slime;
using MelonLoader;
using UnityEngine;

namespace DroneCam;

/// Slime mode: the kid IS a real slime of a type they picked. The game's own slime is spawned, its brain
/// (SubbehaviourPlexer) is switched off and the phone drives it: hops toward the stick, jumps, flies for flying kinds.
/// The game keeps doing the rest: animations, face, eating, plorts, largo transform, being vacuumed or eaten.
/// The pilot's Drone object stays as an invisible camera rig behind the slime (third person).
public class SlimeBody
{
    public GameObject go;
    public SlimeDefinition def;
    Rigidbody rb; SlimeEat eat; SubbehaviourPlexer plexer; SlimeEmotions emo; Vacuumable vac;
    Vector3 baseScale = Vector3.one;
    public float size = 1f;                       // 1..5, grows with food it likes
    public float camYaw, camPitch = 14f, camDist = 4.5f; float camCur = -1;
    public bool flies;
    public string actName;                        // label for the phone's action button, null = none
    Subbehaviour actSub; string actKind; float actUntil; bool actRunning;
    float nextHop, nextJump, nextCalm, followHold, fallFor, nextOwn; Vector3 lastGround;
    public GameObject eatTarget; float eatUntil;
    public string lastLoss = "";
    // stats for the phone: shown while playing and on the "what happened" screen
    public int foods, favs, plorts; public float bornAt = Time.time, biggest = 1f; public string largoName, killer;
    public int statsVersion;
    // tabby-style carrying: grab an item with a joint like the game's GatherIdentifiableItems
    public bool canCarry; FixedJoint carryJoint; GameObject carried; GameObject carryTarget; float carryUntil;
    static readonly List<SlimeBody> all = new();
    static SlimeBody transforming;                 // a largo transform is under way for this body (grab the new actor)
    const float MaxSize = 5f, GrowPerFood = (MaxSize - 1f) / 30f;   // ~30 foods to full size; favourites count triple

    public Vector3 Pos => go ? go.transform.position : Vector3.zero;
    public float Scale => size * Mathf.Max(0.3f, def ? def.PrefabScale : 1f);

    // ---------- slime types for the phone picker ----------
    public static IEnumerable<SlimeDefinition> BaseSlimes()
    {
        var defs = GameContext.Instance ? GameContext.Instance.SlimeDefinitions : null;
        if (!defs) yield break;
        foreach (var d in defs.Slimes)
        {
            if (!d || d.IsLargo || !d.prefab || d.Diet == null) continue;
            var n = d.name.ToLowerInvariant();
            if (n.Contains("tarr") || n.Contains("gold") || n.Contains("lucky")) continue;
            yield return d;
        }
    }
    public static IEnumerable<GameObject> KidSlimes() { foreach (var b in all.ToList()) if (b.go) yield return b.go; }

    public static SlimeDefinition Find(string name)
    {
        var defs = GameContext.Instance ? GameContext.Instance.SlimeDefinitions : null;
        if (!defs) return null;
        foreach (var d in defs.Slimes) if (d && d.name == name) return d;
        return null;
    }
    public static string SafeName(SlimeDefinition d) { try { return d.LocalizedName.GetLocalizedString(); } catch { return d ? d.name : "?"; } }
    public static string NameOfType(IdentifiableType t)
    {
        if (!t) return "something";
        try { var sd = GameContext.Instance.SlimeDefinitions.GetSlimeByIdentifiableId(t); if (sd) return SafeName(sd); } catch { }
        try { return t.LocalizedName.GetLocalizedString(); } catch { return t.name; }
    }

    public static bool Known(SlimeDefinition d)
    {
        try { var pd = SceneContext.Instance.PediaDirector; return pd && pd.IsUnlocked(d); } catch { return false; }
    }

    // ---------- spawn / adopt ----------
    public static SlimeBody Spawn(SlimeDefinition d, Vector3 pos, float yaw)
    {
        var sg = SystemContext.Instance.SceneLoader.CurrentSceneGroup;
        var noMeta = new Il2CppSystem.Nullable<Il2CppMonomiPark.SlimeRancher.Player.AmmoSlot.AmmoMetadata>();
        var g = InstantiationHelpers.InstantiateActor(d.prefab, sg, pos, Quaternion.Euler(0, yaw, 0), false,
            SlimeAppearance.AppearanceSaveSet.NONE, SlimeAppearance.AppearanceSaveSet.NONE, noMeta, false, false);
        if (!g) return null;
        var b = new SlimeBody { camYaw = yaw };
        b.Adopt(g, d);
        all.Add(b);
        return b;
    }

    void Adopt(GameObject g, SlimeDefinition d)
    {
        go = g; def = d;
        rb = g.GetComponent<Rigidbody>(); eat = g.GetComponent<SlimeEat>(); plexer = g.GetComponent<SubbehaviourPlexer>();
        emo = g.GetComponent<SlimeEmotions>(); vac = g.GetComponent<Vacuumable>();
        baseScale = d.prefab ? d.prefab.transform.localScale : g.transform.localScale;
        if (plexer) plexer.enabled = false;                      // brain off: no wandering, fleeing, napping
        try { var fe = g.GetComponent<SlimeFeral>(); if (fe) { fe.DynamicToFeral = false; fe.MakeNotFeral(true); } } catch { }
        try { var ft = g.GetComponent<FeralizeOnLargoTransformed>(); if (ft) ft.enabled = false; } catch { }
        flies = g.GetComponent<SlimeFlightSubbehaviour>() || g.GetComponent<Il2CppMonomiPark.SlimeRancher.Slime.Hyper.SlimeHoverAndDash>();
        StillFlight();
        canCarry = g.GetComponent<GatherIdentifiableItems>();
        FindAction();
        if (canCarry && actKind == null) { actName = carried ? "Drop" : "Grab!"; actKind = "carry"; }
        Calm();
        ApplyScale();
        if (d.IsLargo) { largoName = SafeName(d); }
        statsVersion++;
        MelonLogger.Msg($"slime: now {d.name} (largo={d.IsLargo}, flies={flies}, carries={canCarry}, action={actName ?? "-"}, size {size:F1})");
    }

    void FindAction()
    {
        actName = null; actSub = null; actKind = null;
        if (go.GetComponent<BoomSlimeExplode>()) { actName = "Boom!"; actKind = "boom"; }
        else if (go.GetComponent<SaberSlimeRoar>()) { actName = "Roar!"; actKind = "roar"; }
        else if (go.GetComponent<Il2CppMonomiPark.SlimeRancher.Slime.Slumber.InitiateYawn>()) { actName = "Yawn"; actKind = "yawn"; }
        else if (go.GetComponent<SlimeStealth>()) { actName = "Hide"; actKind = "stealth"; }
        else if (go.GetComponent<Il2CppMonomiPark.SlimeRancher.Slime.Hyper.SlimeHoverAndDash>()) { actName = "Dash!"; actKind = "dash"; }
        // moves without a public trigger: let the game's own behaviour run for a moment
        if (actKind == null && plexer)
            foreach (var s in plexer._subbehaviors)
            {
                if (!s) continue;
                var n = s.GetIl2CppType().Name;
                string label = n switch { "RockSlimeRoll" => "Roll!", "CrystalSlimeLaunch" => "Spikes!", "DervishSlimeSpin" => "Spin!", "TangleSpawnBud" => "Grow!", "ShadowSlimeScatter" => "Scatter!", _ => null };
                if (label != null) { actName = label; actSub = s; actKind = "behaviour"; break; }
            }
    }

    /// Flying kinds hover with their own scripts (SlimeHover has its own FixedUpdate): turn them off, we fly it.
    void StillFlight()
    {
        try
        {
            foreach (var f in go.GetComponentsInChildren<SlimeFlightSubbehaviour>(true)) if (f && f.enabled && (actSub == null || f.Pointer != actSub.Pointer || !actRunning)) f.enabled = false;
            var hd = go.GetComponent<Il2CppMonomiPark.SlimeRancher.Slime.Hyper.SlimeHoverAndDash>(); if (hd && hd.enabled && actKind != "dash") hd.enabled = false;
        }
        catch { }
    }

    void Calm()
    {
        try
        {
            if (emo) { emo.Set(SlimeEmotions.Emotion.AGITATION, 0); emo.Set(SlimeEmotions.Emotion.FEAR, 0); emo.Set(SlimeEmotions.Emotion.SLEEPINESS, 0); emo.SetAsleep(false); }
            var fe = go.GetComponent<SlimeFeral>(); if (fe && fe.IsFeral()) fe.MakeNotFeral(true);
        }
        catch { }
    }

    void ApplyScale() { if (go) go.transform.localScale = baseScale * size; }

    public void Destroy()
    {
        Drop();
        all.Remove(this);
        destroyed = true;
        // switched away mid largo-transform: the largo doesn't exist yet -- remove it when it appears (SpawnPostfix), or it
        // would be left behind untracked (and turn into a tarr on the next plort)
        if (transforming == this) orphanTransform = true;
        // Ranching Together only tells the other players about a destroy when this game owns the actor at that moment; the
        // nearest player's game may have it right now. Claim it first so the slime goes away for everyone.
        try { if (go) Ownership.Keep(go); } catch { }
        try { if (go) Destroyer.DestroyActor(go, "lil-buddy.slime", false); } catch { }
        go = null;
    }
    public bool destroyed; static bool orphanTransform;

    // ---------- every frame ----------
    /// Drives the slime from the phone. Returns false once the slime is gone (vacuumed and stored, eaten, destroyed).
    public bool Tick(DroneInput inp, bool stale, float dyaw, float dpitch, float dt, out Vector3 camPos, out float camYawOut)
    {
        camPos = default; camYawOut = camYaw;
        if (!go) { if (transforming == this) { camYawOut = camYaw; return true; } return false; }
        var t = go.transform;
        if (Time.time >= nextCalm) { nextCalm = Time.time + 1f; Calm(); if (plexer && plexer.enabled && !actRunning) plexer.enabled = false; if (!actRunning) StillFlight(); }
        try { if (vac) vac.PreventCaptureFor(1.5f); } catch { }   // players can't vacuum up a kid's slime
        if (Time.time >= nextOwn) { nextOwn = Time.time + 0.25f; Ownership.Keep(go); }   // this PC drives it, not another player's game
        if (Ownership.TakeResend(go)) Ownership.Resend(go);   // another player's game "destroyed" it: keep it, and show it to them again
        if (Mathf.Abs(t.localScale.x - (baseScale * size).x) > 0.01f && transforming == null) ApplyScale();

        bool held = false;
        try { held = vac && (vac.IsCaptive() || vac.IsHeld()); } catch { }

        // camera: drag swings it around, drag up/down pulls it in/out
        if (Mathf.Abs(dyaw) > 0.01f) followHold = Time.time + 2.5f;
        camYaw = Mathf.Repeat(camYaw + dyaw, 360f);
        camPitch = Mathf.Clamp(camPitch + dpitch, -25f, 70f);   // drag up/down tilts the camera

        float s = Mathf.Sqrt(size);
        var flat = Quaternion.Euler(0, camYaw, 0);
        var move = stale ? Vector3.zero : flat * new Vector3(inp.x, 0, inp.y);
        if (move.sqrMagnitude > 1) move.Normalize();

        // walk over to the food the kid tapped, then eat it
        if (eatTarget)
        {
            var to = eatTarget.transform.position - t.position; var toFlat = new Vector3(to.x, 0, to.z);
            if (Time.time > eatUntil) eatTarget = null;
            else if (toFlat.magnitude < 1.1f * Scale + 0.6f && Mathf.Abs(to.y) < 2f * Scale + 1f) TryEat();
            else if (move.sqrMagnitude < 0.04f) move = toFlat.normalized;
        }

        if (carryTarget)
        {
            var to = carryTarget.transform.position - t.position; var toFlat = new Vector3(to.x, 0, to.z);
            if (Time.time > carryUntil) carryTarget = null;
            else if (toFlat.magnitude < 1.1f * Scale + 0.6f && Mathf.Abs(to.y) < 2f * Scale + 1f) Grab(carryTarget);
            else if (move.sqrMagnitude < 0.04f) move = toFlat.normalized;
        }
        if (carried) { if (!carryJoint) Drop(); else Ownership.Keep(carried); }

        if (!held && rb)
        {
            bool grounded = Grounded(t.position);
            // fell off the world (no floor out there): pop back to the last place it stood
            if (grounded) { lastGround = t.position; fallFor = 0; }
            else if (!flies) fallFor += dt;
            if (lastGround != Vector3.zero && (fallFor > 6f || t.position.y < lastGround.y - 80f))
            {
                t.position = lastGround + Vector3.up * 1f; rb.velocity = Vector3.zero; fallFor = 0;
                MelonLogger.Msg("slime: fell off the world, back to " + lastGround);
            }
            if (flies)
            {
                // fly: hold exactly the speed the kid asks for (anything else pushing it - hover scripts, lift - is overridden)
                rb.useGravity = false;
                var want = move * 6f + Vector3.up * (stale ? 0 : inp.lift) * 4f;
                rb.velocity = Vector3.Lerp(rb.velocity, want, 1f - Mathf.Exp(-dt * 5f));
            }
            else
            {
                if (grounded && move.sqrMagnitude > 0.04f && Time.time >= nextHop)
                {
                    nextHop = Time.time + 0.45f;
                    rb.AddForce(move * 3.0f * s + Vector3.up * 3.3f * s, ForceMode.VelocityChange);   // the slime hop
                }
                else if (!grounded && move.sqrMagnitude > 0.04f)
                    rb.AddForce(move * 2f, ForceMode.Acceleration);                    // a little air control
                if (!stale && inp.lift > 0.5f && grounded && Time.time >= nextJump)
                {
                    nextJump = Time.time + 0.6f;
                    rb.AddForce(Vector3.up * 8f * s + move * 2f, ForceMode.VelocityChange);            // big jump
                }
            }
            // face where it's going, stay upright
            if (move.sqrMagnitude > 0.04f)
            {
                var want = Quaternion.LookRotation(new Vector3(move.x, 0, move.z));
                t.rotation = Quaternion.Slerp(t.rotation, want, 1f - Mathf.Exp(-dt * 8f));
            }
            // camera eases in behind when the kid pushes forward and isn't dragging it
            if (Time.time > followHold && inp.y > 0.3f && move.sqrMagnitude > 0.04f)
                camYaw = Mathf.MoveTowardsAngle(camYaw, Quaternion.LookRotation(new Vector3(move.x, 0, move.z)).eulerAngles.y, 50f * inp.y * dt);
        }
        TickAction();

        // third-person camera orbiting the slime (yaw from drags + follow, tilt from drags), kept out of walls.
        // Only the world blocks it: plorts, food, slimes and other loose things passing by don't make it jump in.
        float k = Mathf.Pow(Mathf.Max(1f, Scale), 0.8f);
        var head = t.position + Vector3.up * 0.6f * k;
        var dir = Quaternion.Euler(camPitch, camYaw, 0) * Vector3.back;
        float wantD = camDist * k, dist = wantD;
        foreach (var h in Physics.RaycastAll(head, dir, wantD, ~0, QueryTriggerInteraction.Ignore))
        {
            var c = h.collider;
            if (!c || c.transform.IsChildOf(t) || h.distance >= dist) continue;
            var arb = c.attachedRigidbody;
            if ((arb && !arb.isKinematic) || c.GetComponentInParent<Identifiable>() || c.GetComponentInParent<Vacuumable>()) continue;
            dist = Mathf.Max(0.6f, h.distance - 0.3f);
        }
        // pull in fast when something is in the way, ease back out slowly
        camCur = camCur < 0 ? dist : dist < camCur ? dist : Mathf.MoveTowards(camCur, dist, dt * 3f * k);
        camPos = head + dir * camCur;
        camYawOut = camYaw;
        return true;
    }

    bool Grounded(Vector3 p)
    {
        float r = 0.6f * Scale + 0.35f;
        foreach (var h in Physics.RaycastAll(p + Vector3.up * 0.3f, Vector3.down, r + 0.3f, ~0, QueryTriggerInteraction.Ignore))
            if (h.collider && !h.collider.transform.IsChildOf(go.transform)) return true;
        return false;
    }

    // ---------- eating ----------
    /// The kid tapped something: walk to it and eat it if this slime likes it. "ok" / "nope".
    public string WantEat(GameObject food)
    {
        if (!go || !eat || !food) return "nope";
        var idc = food.GetComponent<Identifiable>();
        var id = idc ? idc.identType : null;
        if (!id) return "nope";
        bool likes; try { likes = eat.DoesEat(id); } catch { likes = false; }
        if (!likes || (canCarry && carried == null && IsPlort(id) && def.IsLargo))
        {
            // a tabby picks up what it doesn't eat and carries it around
            if (canCarry && carried == null && food.GetComponent<Vacuumable>() && !food.GetComponent<SlimeEat>()) { carryTarget = food; carryUntil = Time.time + 8f; return "ok"; }
            return "nope";
        }
        if (IsPlort(id) && (def.IsLargo || transforming != null)) return "nope";      // no tarrs (yet)
        bool hungry; try { hungry = eat.WillNowEat(id); } catch { hungry = true; }
        if (!hungry) return "full";                                                     // eats again when it's hungry, like any slime
        eatTarget = food; eatUntil = Time.time + 8f;
        return "ok";
    }

    static bool IsPlort(IdentifiableType id) => id && id.name.EndsWith("Plort");

    void TryEat()
    {
        var food = eatTarget; eatTarget = null;
        if (!food || !eat) return;
        lastTapped = food.GetInstanceID();
        var id = food.GetComponent<Identifiable>()?.identType;
        bool plort = IsPlort(id);
        bool ok = false;
        bool hungry; try { hungry = eat.WillNowEat(id); } catch { hungry = true; }
        if (!hungry) { MelonLogger.Msg($"slime: too full for {id?.name}"); return; }
        try { ok = eat.MaybeSpinAndChomp(food, false); } catch (Exception e) { MelonLogger.Warning("slime eat: " + e.Message); }
        if (!ok)
        {
            try
            {
                var em = eat.GetEatMapById(id);
                if (em != null && em.Count > 0 && !plort) { eat.EatAndProduce(food, em[0], false, false, false, SceneContext.Instance.TimeDirector.WorldTime()); ok = true; }
            }
            catch (Exception e) { MelonLogger.Warning("slime eat fallback: " + e.Message); }
        }
        MelonLogger.Msg($"slime: eat {id?.name} -> {(ok ? "chomp" : "refused")}");
        if (ok && !plort)
        {
            bool fav = false;
            try { foreach (var f in def.Diet.FavoriteIdents) if (f && f.name == id.name) { fav = true; break; } } catch { }
            size = Mathf.Min(MaxSize, size + GrowPerFood * (fav ? 3f : 1f));
            foods++; if (fav) favs++; biggest = Mathf.Max(biggest, size); statsVersion++;
            MelonLogger.Msg($"slime: {(fav ? "favourite! " : "")}size now {size:F2}");
        }
    }

    // ---------- carrying (tabbies) ----------
    void Grab(GameObject item)
    {
        carryTarget = null;
        if (!item || carried || !rb) return;
        try
        {
            var irb = item.GetComponent<Rigidbody>(); if (!irb) return;
            var t = go.transform;
            irb.position = t.position + t.forward * (0.55f * Scale + 0.25f) + Vector3.up * 0.35f * Scale;
            irb.velocity = Vector3.zero;
            carryJoint = item.AddComponent<FixedJoint>();
            carryJoint.connectedBody = rb;
            carryJoint.breakForce = float.PositiveInfinity;
            carried = item;
            Ownership.Keep(item);
            if (actKind == "carry") actName = "Drop"; statsVersion++;
            MelonLogger.Msg($"slime: carrying {item.name}");
        }
        catch (Exception e) { MelonLogger.Warning("slime grab: " + e.Message); }
    }
    public void Drop()
    {
        try { if (carryJoint) UnityEngine.Object.Destroy(carryJoint); } catch { }
        if (carried) MelonLogger.Msg($"slime: dropped {carried.name}");
        carryJoint = null; carried = null;
        if (actKind == "carry") actName = "Grab!";
        statsVersion++;
    }
    public string CarryingName => carried ? NameOfType(carried.GetComponent<Identifiable>()?.identType) : null;

    // ---------- action button ----------
    public void Act()
    {
        if (!go) return;
        try
        {
            switch (actKind)
            {
                case "carry":
                    if (carried) Drop();
                    else
                    {
                        // grab the nearest loose thing in front of it
                        var t = go.transform; GameObject best = null; float bd = 1.6f * Scale + 1f;
                        foreach (var c in Physics.OverlapSphere(t.position + t.forward * 0.8f * Scale, 1.6f * Scale + 1f, ~0, QueryTriggerInteraction.Ignore))
                        {
                            var v = c ? c.GetComponentInParent<Vacuumable>() : null;
                            if (!v || v.gameObject.Pointer == go.Pointer || v.GetComponent<SlimeEat>() || v.Size != VacuumableSize.NORMAL) continue;
                            var dd = (v.transform.position - t.position).magnitude; if (dd < bd) { bd = dd; best = v.gameObject; }
                        }
                        if (best) Grab(best);
                    }
                    break;
                case "boom": go.GetComponent<BoomSlimeExplode>().Explode(); break;
                case "roar": go.GetComponent<SaberSlimeRoar>().Explode(); break;
                case "yawn": go.GetComponent<Il2CppMonomiPark.SlimeRancher.Slime.Slumber.InitiateYawn>().DoYawn(); break;
                case "stealth": { var st = go.GetComponent<SlimeStealth>(); st.SetStealth(!st.IsStealthed); break; }
                case "dash": { var hd = go.GetComponent<Il2CppMonomiPark.SlimeRancher.Slime.Hyper.SlimeHoverAndDash>(); hd.BeginCharge(); hd.BeginDash(); break; }
                case "behaviour":
                    if (plexer && actSub && !actRunning) { actSub.enabled = true; plexer.enabled = true; plexer.ForceBehavior(actSub); actRunning = true; actUntil = Time.time + 5f; }
                    break;
            }
            MelonLogger.Msg($"slime: action {actKind}");
        }
        catch (Exception e) { MelonLogger.Warning($"slime action {actKind}: {e.Message}"); }
    }

    void TickAction()
    {
        if (!actRunning) return;
        bool done = Time.time > actUntil;
        try { if (!done && Time.time > actUntil - 4.5f && actSub && actSub.CanRethink()) done = true; } catch { done = true; }
        if (done) { actRunning = false; try { plexer.UnsetBehavior(); } catch { } if (plexer) plexer.enabled = false; }
    }

    // ---------- Harmony: only eat what the kid tapped; follow the largo transform ----------
    static HarmonyLib.Harmony h;
    public static void Patch()
    {
        if (h != null) return;
        try
        {
            h = new HarmonyLib.Harmony("lilbuddy.slime"); h.UnpatchSelf();
            var bf = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            HarmonyLib.HarmonyMethod M(string n) => new(typeof(SlimeBody).GetMethod(n, bf));
            var se = typeof(SlimeEat);
            h.Patch(se.GetMethod(nameof(SlimeEat.MaybeChomp), new[] { typeof(GameObject) }), prefix: M(nameof(ChompPrefix)));
            h.Patch(se.GetMethod(nameof(SlimeEat.EatAndTransform)), prefix: M(nameof(TransformPrefix)), postfix: M(nameof(TransformPostfix)));
            h.Patch(se.GetMethod(nameof(SlimeEat.EatAndProduce)), prefix: M(nameof(EatPrefix)));
            h.Patch(se.GetMethod(nameof(SlimeEat.Produce)), prefix: M(nameof(ProducePrefix)));
            foreach (var m in typeof(InstantiationHelpers).GetMethods().Where(m => m.Name == nameof(InstantiationHelpers.InstantiateActor) && m.ReturnType == typeof(GameObject)))
                h.Patch(m, postfix: M(nameof(SpawnPostfix)));
            foreach (var m in typeof(Destroyer).GetMethods().Where(m => m.Name == nameof(Destroyer.DestroyActor)))
                h.Patch(m, prefix: M(nameof(DestroyPrefix)));
            MelonLogger.Msg("slime: patched eating/transform");
        }
        catch (Exception e) { MelonLogger.Warning("slime patch: " + e.Message); try { h?.UnpatchSelf(); } catch { } h = null; }
    }
    public static void Unpatch() { try { h?.UnpatchSelf(); } catch { } h = null; try { new HarmonyLib.Harmony("lilbuddy.slime.rt").UnpatchSelf(); } catch { } }

    static SlimeBody Of(SlimeEat e) { if (!e) return null; var g = e.gameObject; foreach (var b in all) if (b.go && b.go.Pointer == g.Pointer) return b; return null; }

    // bumping into food doesn't eat it: only the food the kid tapped (and never a second plort)
    static bool ChompPrefix(SlimeEat __instance, GameObject __0, ref bool __result)
    {
        try
        {
            var b = Of(__instance); if (b == null) return true;
            if (__0 && b.eatTarget == null && b.lastTapped == __0.GetInstanceID()) return true;
            __result = false; return false;
        }
        catch { return true; }
    }
    public int lastTapped;

    // why did a kid's slime go away? (logged, so we can tell vacuumed / eaten / sunlight / water ...)
    static void DestroyPrefix(GameObject __0, string __1)
    {
        try { if (!__0) return; foreach (var b in all) if (b.go && b.go.Pointer == __0.Pointer) { b.lastLoss = __1; MelonLogger.Msg($"slime: {b.def.name} destroyed by '{__1}'"); } } catch { }
    }

    // who ate a kid's slime (for the "what happened" screen)
    static void EatPrefix(SlimeEat __instance, GameObject __0)
    {
        try { if (!__0 || !__instance) return; foreach (var b in all) if (b.go && b.go.Pointer == __0.Pointer) b.killer = NameOfType(__instance.GetComponent<Identifiable>()?.identType); } catch { }
    }
    // plorts this kid's slime made
    static void ProducePrefix(SlimeEat __instance, int __0)
    {
        try { var b = Of(__instance); if (b != null) { b.plorts += Math.Max(0, __0); b.statsVersion++; } } catch { }
    }

    static bool TransformPrefix(SlimeEat __instance)
    {
        try
        {
            var b = Of(__instance); if (b == null) return true;
            if (b.def.IsLargo) { MelonLogger.Msg("slime: blocked a tarr transform"); return false; }
            transforming = b; MelonLogger.Msg("slime: becoming a largo...");
        }
        catch { }
        return true;
    }
    static void TransformPostfix() { }
    static void SpawnPostfix(GameObject __result)
    {
        try
        {
            var b = transforming; if (b == null || !__result) return;
            var idc = __result.GetComponent<Identifiable>(); var id = idc ? idc.identType : null;
            var nd = id ? GameContext.Instance.SlimeDefinitions.GetSlimeByIdentifiableId(id) : null;
            if (nd == null || !nd.IsLargo) return;
            transforming = null;
            if (b.destroyed || orphanTransform)   // the kid switched to something else while this largo was forming
            {
                orphanTransform = false;
                try { Ownership.Keep(__result); } catch { }
                try { Destroyer.DestroyActor(__result, "lil-buddy.slime", false); } catch { }
                MelonLogger.Msg("slime: removed a largo that formed after the kid switched away");
                return;
            }
            b.Adopt(__result, nd);
        }
        catch (Exception e) { MelonLogger.Warning("slime adopt: " + e.Message); transforming = null; }
    }

    /// The "what happened" line for the phone.
    public string DeathReason()
    {
        var src = lastLoss ?? "";
        if (killer != null || src.Contains("SlimeEat")) return $"Eaten by {(killer != null ? (killer.StartsWith("A") || killer.StartsWith("E") || killer.StartsWith("I") || killer.StartsWith("O") || killer.StartsWith("U") ? "an " : "a ") + killer : "another slime")}!";
        if (src.Contains("Vac", StringComparison.OrdinalIgnoreCase)) return "Got vacuumed up!";
        if (src.Contains("Water", StringComparison.OrdinalIgnoreCase) || src.Contains("Kill", StringComparison.OrdinalIgnoreCase) || src.Contains("Ocean", StringComparison.OrdinalIgnoreCase)) return "Fell into the sea!";
        if (src.Contains("Explo", StringComparison.OrdinalIgnoreCase) || src.Contains("Damage", StringComparison.OrdinalIgnoreCase)) return "Got knocked out!";
        if (src.Contains("SR2MP")) return "Popped in another player's game!";
        return src == "" ? "Your slime disappeared!" : "Your slime popped!";
    }

    public string StatsJson() => string.Format(System.Globalization.CultureInfo.InvariantCulture,
        "{{\"slime\":\"{0}\",\"name\":\"{1}\",\"foods\":{2},\"favs\":{3},\"plorts\":{4},\"size\":{5:F2},\"biggest\":{6:F2},\"max\":{7:F0},\"secs\":{8:F0},\"largo\":{9},\"carry\":{10},\"plort\":\"{11}\"}}",
        def ? def.name : "", Esc(def ? SafeName(def) : ""), foods, favs, plorts, size, biggest, MaxSize, Time.time - bornAt,
        largoName == null ? "null" : "\"" + Esc(largoName) + "\"", CarryingName == null ? "null" : "\"" + Esc(CarryingName) + "\"",
        def && def.Diet != null && def.Diet.ProduceIdents != null && def.Diet.ProduceIdents.Length > 0 && def.Diet.ProduceIdents[0] ? def.Diet.ProduceIdents[0].name : "");
    static string Esc(string x) => (x ?? "").Replace("\\", "").Replace("\"", "'");

    public string Info() => go ? $"#{(go.GetComponent<IdentifiableActor>()?._model?.actorId.Value ?? 0)} {def?.name} size {size:F1} at {go.transform.position} flies={flies} act={actName ?? "-"} plexer={(plexer ? plexer.enabled.ToString() : "none")} rb kin={(rb ? rb.isKinematic : false)} sleep={(rb ? rb.IsSleeping() : false)} grav={(rb ? rb.useGravity : false)} v={(rb ? rb.velocity : Vector3.zero)} active={go.activeInHierarchy}" : "gone (" + lastLoss + ")";
}

/// Ranching Together gives each creature to whichever player's game "wakes" it (the nearest player). For a kid's slime that
/// means another player's game would run it with its normal brain (drifting off, getting eaten) and override the phone.
/// So the host keeps taking it back, with Ranching Together's own ownership-transfer message (found by reflection: its types
/// are internal).
static class Ownership
{
    static bool tried, ok; static Type naT, pktT, gvT; static System.Reflection.MethodInfo getComp, send;
    static System.Reflection.PropertyInfo pOwned, pActorId, pLocal; static System.Reflection.FieldInfo fOwner, fPktId, fPktOwner;
    public static int Claims;
    static readonly HashSet<long> resend = new();
    static System.Reflection.FieldInfo fPktDestroyId; static System.Reflection.MethodInfo register; static object actorManager;

    static long IdOf(GameObject go) { try { var ia = go.GetComponent<IdentifiableActor>(); return ia && ia._model != null ? ia._model.actorId.Value : 0; } catch { return 0; } }
    public static bool TakeResend(GameObject go) { var id = IdOf(go); lock (resend) return id != 0 && resend.Remove(id); }

    /// A remote "destroy" for a kid's slime: ignore it (the host owns the kid's slime) and send the slime to the others again.
    static bool DestroyHandlerPrefix(object __0, ref bool __result)
    {
        try
        {
            fPktDestroyId ??= __0.GetType().GetField("ActorId");
            var aid = fPktDestroyId.GetValue(__0);
            long id = aid is Il2CppMonomiPark.SlimeRancher.DataModel.ActorId actorId ? actorId.Value
                : Convert.ToInt64(aid?.GetType().GetProperty("Value")?.GetValue(aid) ?? aid?.GetType().GetField("Value")?.GetValue(aid) ?? 0L);
            foreach (var go in SlimeBody.KidSlimes())
                if (IdOf(go) == id) { lock (resend) resend.Add(id); __result = false; MelonLogger.Msg("slime: another player's game tried to remove a kid's slime - kept it"); return false; }
        }
        catch (Exception e) { MelonLogger.Warning("slime destroy guard: " + e.Message); }
        return true;
    }

    public static void Resend(GameObject go)
    {
        if (!Init() || register == null) return;
        try
        {
            var na = getComp.Invoke(go, null) as UnityEngine.Object;
            if (na != null && na) { pOwned.SetValue(na, false); UnityEngine.Object.DestroyImmediate(na); }   // not owned -> its OnDestroy sends no destroy
            register.Invoke(actorManager, new object[] { go });
            MelonLogger.Msg("slime: re-sent the kid's slime to the other players");
        }
        catch (Exception e) { MelonLogger.Warning("slime resend: " + e.Message); }
    }

    static bool Init()
    {
        if (tried) return ok; tried = true;
        try
        {
            var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "SR2MP");
            if (asm == null) return false;
            naT = asm.GetType("SR2MP.Components.Actor.NetworkActor"); pktT = asm.GetType("SR2MP.Packets.Actor.ActorTransferPacket"); gvT = asm.GetType("SR2MP.GlobalVariables");
            var mainT = asm.GetType("SR2MP.Main");
            var bf = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            getComp = typeof(GameObject).GetMethods().First(m => m.Name == "GetComponent" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0).MakeGenericMethod(naT);
            send = mainT.GetMethod("SendToAllOrServer", bf | System.Reflection.BindingFlags.Static).MakeGenericMethod(pktT);
            pOwned = naT.GetProperty("LocallyOwned", bf | System.Reflection.BindingFlags.Instance); pActorId = naT.GetProperty("ActorId", bf | System.Reflection.BindingFlags.Instance);
            fOwner = naT.GetField("CurrentOwnerId", bf | System.Reflection.BindingFlags.Instance);
            fPktId = pktT.GetField("ActorId"); fPktOwner = pktT.GetField("OwnerId");
            pLocal = gvT.GetProperty("LocalID", bf | System.Reflection.BindingFlags.Static);
            ok = pOwned != null && pActorId != null && fOwner != null && fPktId != null && fPktOwner != null && pLocal != null;
            try
            {
                var amF = gvT.GetField("ActorManager", bf | System.Reflection.BindingFlags.Static);
                actorManager = amF?.GetValue(null);
                register = actorManager?.GetType().GetMethod("RegisterSpawnOverNetwork", bf | System.Reflection.BindingFlags.Instance);
                var dh = asm.GetType("SR2MP.Handlers.Actor.ActorDestroyHandler");
                var hm = dh?.GetMethods(bf | System.Reflection.BindingFlags.Instance).FirstOrDefault(m => m.Name == "Handle" && m.ReturnType == typeof(bool) && m.GetParameters().Length == 2);
                if (hm != null) new HarmonyLib.Harmony("lilbuddy.slime.rt").Patch(hm, prefix: new HarmonyLib.HarmonyMethod(typeof(Ownership).GetMethod(nameof(DestroyHandlerPrefix), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)));
                MelonLogger.Msg($"slime: destroy guard {(hm != null ? "on" : "missing")}, resend {(register != null ? "ok" : "missing")}");
            }
            catch (Exception e) { MelonLogger.Warning("slime destroy guard: " + e.Message); }
            MelonLogger.Msg("slime: Ranching Together ownership hooks " + (ok ? "ready" : "missing"));
        }
        catch (Exception e) { MelonLogger.Warning("slime ownership init: " + e.Message); ok = false; }
        return ok;
    }

    public static void Keep(GameObject go)
    {
        if (!go || !Init()) return;
        try
        {
            var na = getComp.Invoke(go, null) as UnityEngine.Object;
            if (na == null || !na) return;
            if ((bool)pOwned.GetValue(na)) return;
            var local = pLocal.GetValue(null) as string;
            if (string.IsNullOrEmpty(local)) return;
            pOwned.SetValue(na, true); fOwner.SetValue(na, local);
            var pkt = Activator.CreateInstance(pktT, true);
            fPktId.SetValue(pkt, pActorId.GetValue(na)); fPktOwner.SetValue(pkt, local);
            send.Invoke(null, new[] { pkt });
            if (Claims++ < 20) MelonLogger.Msg("slime: took the kid's slime back from another player's game");
        }
        catch (Exception e) { MelonLogger.Warning("slime ownership: " + e.Message); }
    }
}
