using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace DroneCam;

/// Test bench for Ranching Together's held-largo bug: spawn a largo in front of the player, run the vac (the vac's own
/// "pressed" flag, as if the button were held), walk the player, shoot, and log who owns nearby largos and what the vac holds.
/// Commands (cmd.txt on the Ally, /rtlab?c=... on the host): largo [Name] | vac on|off | walk dx dz secs [speed] | shoot |
/// watch on|off | state | tp x y z
public static class RtLab
{
    static bool vacOn, watch; static int shootFrames;
    static Vector3 walkDir; static float walkUntil, walkSpeed = 6f;
    static float nextWatch, trackUntil, nextTrack; static long trackId;
    static readonly Dictionary<long, string> lastState = new();
    public static readonly System.Text.StringBuilder Log = new();
    static GameObject lastLargo;
    static readonly List<(float at, string cmd)> later = new();
    static IdentifiableType spawnType; static int spawnLeft; static readonly List<long> spawned = new();

    static void Say(string s) { var line = $"[{DateTime.Now:HH:mm:ss.fff}] rtlab: {s}"; MelonLogger.Msg(line); lock (Log) { Log.AppendLine(line); if (Log.Length > 60000) Log.Remove(0, 20000); } }

    static Il2CppMonomiPark.SlimeRancher.Player.PlayerItems.VacuumItem Vac()
    {
        try { var p = SceneContext.Instance.Player; return p ? p.GetComponent<Il2CppMonomiPark.SlimeRancher.Player.PlayerItems.PlayerItemController>()._vacuumItem : null; } catch { return null; }
    }
    static Il2CppMonomiPark.SlimeRancher.Player.CharacterController.SRCharacterController Body()
    {
        try { var p = SceneContext.Instance.Player; return p ? p.GetComponent<Il2CppMonomiPark.SlimeRancher.Player.CharacterController.SRCharacterController>() : null; } catch { return null; }
    }

    public static string Command(string c, Camera cam)
    {
        if (c.Contains(';')) return string.Join(" | ", c.Split(';').Select(x => Command(x, cam)));
        var a = c.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (a.Length == 0) return "?";
        float F(int i, float d) => a.Length > i ? float.Parse(a[i], System.Globalization.CultureInfo.InvariantCulture) : d;
        switch (a[0])
        {
            case "largo":
            {
                var defs = GameContext.Instance.SlimeDefinitions;
                SlimeDefinition def = null;
                foreach (var d in defs.Slimes) if (d && d.IsLargo && (a.Length < 2 || d.name == a[1])) { def = d; break; }
                if (!def) return "no largo definition" + (a.Length > 1 ? " named " + a[1] : "");
                if (!cam && a.Length < 5) return "no camera";
                var pos = a.Length >= 5 ? new Vector3(F(2, 0), F(3, 0), F(4, 0)) : cam.transform.position + cam.transform.forward * 3f - Vector3.up * 0.5f;
                var sg = SystemContext.Instance.SceneLoader.CurrentSceneGroup;
                var noMeta = new Il2CppSystem.Nullable<Il2CppMonomiPark.SlimeRancher.Player.AmmoSlot.AmmoMetadata>();
                lastLargo = InstantiationHelpers.InstantiateActor(def.prefab, sg, pos, Quaternion.identity, false,
                    SlimeAppearance.AppearanceSaveSet.NONE, SlimeAppearance.AppearanceSaveSet.NONE, noMeta, false, false);
                var r = lastLargo ? $"spawned {def.name} id={Id(lastLargo)} at {pos}" : "spawn failed";
                Say(r); return r;
            }
            case "vac": vacOn = a.Length < 2 || a[1] == "on"; Say("vac " + (vacOn ? "on" : "off")); if (!vacOn) { var v = Vac(); if (v) { v._vacPressed = false; v.SetVacMode(Il2CppMonomiPark.SlimeRancher.Player.PlayerItems.VacuumItem.VacMode.NONE); } } return "vac " + vacOn;
            case "shoot": shootFrames = 3; vacOn = false; { var v = Vac(); if (v) v._vacPressed = false; } Say("shoot"); return "shoot";
            case "walk":
                walkDir = new Vector3(F(1, 0), 0, F(2, 0)).normalized; walkUntil = Time.time + F(3, 5); walkSpeed = F(4, 6);
                Say($"walk {walkDir} for {F(3, 5)}s at {walkSpeed} m/s"); return "walking";
            case "tp": { var b = Body(); if (!b) return "no body"; b.Position = new Vector3(F(1, 0), F(2, 0), F(3, 0)); Say("tp " + b.Position); return "tp"; }
            case "watch": watch = a.Length < 2 || a[1] == "on"; lastState.Clear(); Say("watch " + watch); return "watch " + watch;
            case "state": { var s = State(cam); Say(s); return s; }
            case "track": trackId = long.Parse(a[1]); trackUntil = Time.time + F(2, 6); Say($"tracking #{trackId}"); return "tracking";
            case "claim":
            {
                // send n "this is mine" ownership packets for actor id, 0.2 s apart (as a second holder would)
                long id = long.Parse(a[1]); int n = a.Length > 2 ? int.Parse(a[2]) : 1;
                for (int i = 0; i < n; i++) lock (later) later.Add((Time.realtimeSinceStartup + i * 0.2f, "claimnow " + id));
                return $"claiming #{id} x{n}";
            }
            case "claimnow":
            {
                var asm = AppDomain.CurrentDomain.GetAssemblies().First(x => x.GetName().Name == "SR2MP");
                var bf = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
                var pktT = asm.GetType("SR2MP.Packets.Actor.ActorTransferPacket");
                var pkt = Activator.CreateInstance(pktT);
                pktT.GetField("ActorId").SetValue(pkt, new Il2CppMonomiPark.SlimeRancher.DataModel.ActorId(long.Parse(a[1])));
                var me = (string)asm.GetType("SR2MP.GlobalVariables").GetProperty("LocalID", bf).GetValue(null);
                pktT.GetField("OwnerId").SetValue(pkt, me);
                asm.GetType("SR2MP.Main").GetMethod("SendToAllOrServer", bf).MakeGenericMethod(pktT).Invoke(null, new[] { pkt });
                return "claimed as " + me;
            }
            case "aim": { if (!cam) return "no cam"; var p3 = cam.transform.position + cam.transform.forward * 3f - Vector3.up * 0.5f; var r = string.Format(System.Globalization.CultureInfo.InvariantCulture, "aim {0:F2} {1:F2} {2:F2}", p3.x, p3.y, p3.z); Say(r); return r; }
            case "who":
            {
                long id = long.Parse(a[1]);
                if (!SceneContext.Instance.GameModel.TryGetIdentifiableModel(new Il2CppMonomiPark.SlimeRancher.DataModel.ActorId(id), out var m) || m == null) return "no model " + id;
                var go = m.GetGameObject();
                if (!go) return $"model {id} {m.ident?.name} has no game object (hibernated?) lastPos={m.lastPosition}";
                var (o, w) = Own(go); var rb = go.GetComponent<Rigidbody>(); var vv = go.GetComponent<Il2CppMonomiPark.SlimeRancher.Vacuumable>();
                var r = $"#{id} {go.name} active={go.activeInHierarchy} owned={o} owner={w} frozen={(rb && rb.constraints == RigidbodyConstraints.FreezeAll)} pos={go.transform.position} vel={(rb ? rb.velocity.magnitude.ToString("F1") : "-")} inRegistry={(vv && Il2CppMonomiPark.SlimeRancher.Vacuumable.VACUUMABLE_REGISTRY.ContainsKey(go))}";
                Say(r); return r;
            }
            case "spawn":   // spawn <IdentifiableType name> [count]: one per frame in front of the player (ids logged)
            {
                spawnType = null;
                foreach (var t in Resources.FindObjectsOfTypeAll<IdentifiableType>()) if (t && t.prefab && t.name == a[1]) { spawnType = t; break; }
                if (!spawnType) return "no type " + a[1];
                spawnLeft = a.Length > 2 ? int.Parse(a[2]) : 1; spawned.Clear();
                Say($"spawning {spawnLeft} {a[1]}"); return "spawning";
            }
            case "destroy":   // destroy <id>: the game's own destroy (what eating/collecting does)
            {
                long id = long.Parse(a[1]);
                if (!SceneContext.Instance.GameModel.TryGetIdentifiableModel(new Il2CppMonomiPark.SlimeRancher.DataModel.ActorId(id), out var m) || m == null || !m.GetGameObject()) return "no live actor " + id;
                Destroyer.DestroyActor(m.GetGameObject(), "rtlab", false); Say("destroyed " + id); return "destroyed " + id;
            }
            case "live":   // live [radius]: loaded actors near the player (id type), oldest first
            {
                var b = Body(); if (!b) return "no body"; float r = F(1, 40f); var list = new List<(long, string)>();
                foreach (var kv in SceneContext.Instance.GameModel.identifiables)
                {
                    var m = kv.Value; var go = m?.GetGameObject(); if (!go || m.ident == null || m.ident.IsPlayer) continue;
                    if (m.TryCast<Il2CppMonomiPark.SlimeRancher.DataModel.ActorModel>() == null) continue;
                    if ((go.transform.position - b.Position).magnitude <= r) list.Add((m.actorId.Value, m.ident.name));
                }
                var res = $"live within {r}: {list.Count}: " + string.Join(" ", list.OrderBy(x => x.Item1).Take(40).Select(x => x.Item1 + ":" + x.Item2));
                Say(res); return res;
            }
            case "zombies":   // Ranching Together's actor list vs the game's: entries whose object no longer exists
            {
                var gv = Type.GetType("SR2MP.GlobalVariables, SR2MP");
                var am = gv?.GetField("ActorManager", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)?.GetValue(null);
                var dict = am?.GetType().GetField("Actors")?.GetValue(am) as System.Collections.IDictionary;
                if (dict == null) return "no SR2MP actor list";
                var gm = SceneContext.Instance.GameModel; int n = 0, z = 0; var sb = new System.Text.StringBuilder();
                foreach (System.Collections.DictionaryEntry e in dict)
                {
                    n++; var id = (long)e.Key;
                    if (!gm.TryGetIdentifiableModel(new Il2CppMonomiPark.SlimeRancher.DataModel.ActorId(id), out var m) || m == null)
                    { z++; if (z <= 30) { string t = "?"; try { t = (e.Value as Il2CppMonomiPark.SlimeRancher.DataModel.IdentifiableModel)?.ident?.name; } catch { } sb.Append(id).Append(':').Append(t).Append(' '); } }
                }
                var r = $"SR2MP list {n}, not in game {z}: {sb}"; Say(r); return r;
            }
            case "expire":   // expire <id> [id...]: the game's own "produce expired on the tree" removal (ResourceCycle.DestroyWithFX)
            {
                var res = new List<string>();
                foreach (var x in a.Skip(1))
                {
                    bool modelFirst = x.StartsWith("!"); long id = long.Parse(x.TrimStart('!'));
                    if (!SceneContext.Instance.GameModel.TryGetIdentifiableModel(new Il2CppMonomiPark.SlimeRancher.DataModel.ActorId(id), out var m) || m == null || !m.GetGameObject()) { res.Add(id + ":not live"); continue; }
                    var go = m.GetGameObject(); var rc = go.GetComponent<ResourceCycle>();
                    if (!rc) { res.Add(id + ":no cycle"); continue; }
                    var (o, _) = Own(go);
                    if (modelFirst) SceneContext.Instance.GameModel.DestroyIdentifiableModel(m);   // what ResourceCycle.ProgressResource does first
                    rc.DestroyWithFX(true); res.Add($"{id}:expired(owned={o})");
                }
                var r = "expire " + string.Join(" ", res); Say(r); return r;
            }
            case "produce":   // produce [radius]: loaded produce near the player with ownership
            {
                var b = Body(); if (!b) return "no body"; float r = F(1, 60f); var list = new List<string>();
                foreach (var kv in SceneContext.Instance.GameModel.identifiables)
                {
                    var m = kv.Value; var go = m?.GetGameObject(); if (!go || !go.GetComponent<ResourceCycle>()) continue;
                    if ((go.transform.position - b.Position).magnitude > r) continue;
                    var (o, _) = Own(go); list.Add($"{m.actorId.Value}:{m.ident?.name}:{(o == true ? "mine" : "theirs")}");
                }
                var res = $"produce within {r}: {list.Count}: " + string.Join(" ", list.Take(60)); Say(res); return res;
            }
            case "slotof":   // slotof <IdentifiableType>: select the tank slot holding that type
            {
                var ammo = SceneContext.Instance.PlayerState.Ammo; var slots = ammo.Slots;
                for (int i = 0; i < slots.Length; i++)
                    if (slots[i] != null && slots[i].Id && slots[i].Id.name == a[1] && slots[i].Count > 0) { ammo.SetSelectedSlot(i); Say($"selected slot {i} ({a[1]} x{slots[i].Count})"); return "slot " + i; }
                var have = string.Join(",", Enumerable.Range(0, slots.Length).Select(i => slots[i]?.Id ? slots[i].Id.name + "x" + slots[i].Count : "-"));
                Say("no slot with " + a[1] + ": " + have); return "none";
            }
            case "shootammo":   // shoot from the selected tank slot (the vac's own ExpelAmmo); reports the new object's id
            {
                var v = Vac(); if (!v) return "no vac";
                var gm = SceneContext.Instance.GameModel; long before = gm._actorIdProvider._nextActorId;
                v.ExpelAmmo(1f);
                long after = gm._actorIdProvider._nextActorId;
                var r = after > before ? $"shot ammo id={before}" + (after - before > 1 ? $"..{after - 1}" : "") : "shot ammo: nothing came out";
                if (after > before) { trackId = before; trackUntil = Time.time + F(1, 5f); nextTrack = 0; }
                Say(r); return r;
            }
            case "place":   // place <id> x y z: move an object (test)
            {
                long id = long.Parse(a[1]);
                if (!SceneContext.Instance.GameModel.TryGetIdentifiableModel(new Il2CppMonomiPark.SlimeRancher.DataModel.ActorId(id), out var m) || m == null || !m.GetGameObject()) return "no live actor " + id;
                var go = m.GetGameObject(); var p3 = new Vector3(F(2, 0), F(3, 0), F(4, 0));
                var rb = go.GetComponent<Rigidbody>(); if (rb) { rb.position = p3; rb.velocity = Vector3.zero; }
                go.transform.position = p3; Say($"placed {id} at {p3}"); return "placed";
            }
            case "gameshot":   // the game's own frame (with screen overlays), even when the window isn't in front
            {
                var path = System.IO.Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, Core.Folder, "gameshot.png");
                try { System.IO.File.Delete(path); } catch { }
                ScreenCapture.CaptureScreenshot(path); Say("gameshot -> " + path); return "gameshot";
            }
            case "dtrace": { var r = DTrace.Set(a.Length < 2 || a[1] == "on"); Say(r); return r; }
            case "ids": { var r = Ids(); Say(r); return r; }
            case "dumpids":   // every actor id + type, to diff the two games
            {
                var sb = new System.Text.StringBuilder(); int n = 0;
                foreach (var kv in SceneContext.Instance.GameModel.identifiables)
                {
                    var m = kv.Value; if (m == null || m.TryCast<Il2CppMonomiPark.SlimeRancher.DataModel.ActorModel>() == null && m.TryCast<Il2CppMonomiPark.SlimeRancher.DataModel.GadgetModel>() == null) continue;
                    sb.Append(m.actorId.Value).Append(' ').Append(m.ident ? m.ident.name : "?").Append('\n'); n++;
                }
                var path = System.IO.Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, Core.Folder, "ids.txt");
                System.IO.File.WriteAllText(path, sb.ToString());
                Say($"dumped {n} ids to {path}"); return "dumped " + n;
            }
            case "log": lock (Log) return Log.ToString();
            case "after": { var at = Time.realtimeSinceStartup + F(1, 1); var rest = string.Join(" ", a.Skip(2)); lock (later) later.Add((at, rest)); Say($"in {F(1, 1)}s: {rest}"); return "scheduled"; }
            case "sig":
            {
                var t = typeof(Il2CppMonomiPark.SlimeRancher.Player.PlayerItems.VacuumItem);
                var sb = new System.Text.StringBuilder();
                foreach (var m in t.GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
                    if (a.Length < 2 || m.Name.Contains(a[1])) sb.Append(m.ReturnType.Name + " " + m.Name + "(" + string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name)) + ")\n");
                return sb.ToString();
            }
        }
        return "unknown: " + a[0];
    }

    public static void Tick(Camera cam)
    {
        try
        {
            if (!vacOn && shootFrames == 0 && Time.time >= walkUntil && !watch && Time.time >= trackUntil && later.Count == 0 && spawnLeft == 0) return;   // idle: nothing to do
            var v = vacOn || shootFrames > 0 ? Vac() : null;
            if (v)
            {
                if (vacOn) { v._vacPressed = true; if (v._vacMode != Il2CppMonomiPark.SlimeRancher.Player.PlayerItems.VacuumItem.VacMode.VAC) v.SetVacMode(Il2CppMonomiPark.SlimeRancher.Player.PlayerItems.VacuumItem.VacMode.VAC); }
                if (shootFrames > 0)
                {
                    shootFrames = 0; v._vacPressed = false;
                    var h = v._held;
                    if (h) { v.ExpelHeld(1f); Say("shot the held " + h.name + " #" + Id(h)); } else Say("nothing held to shoot");
                    v.SetVacMode(Il2CppMonomiPark.SlimeRancher.Player.PlayerItems.VacuumItem.VacMode.NONE);
                }
            }
            if (spawnLeft > 0 && spawnType && cam)
            {
                spawnLeft--;
                var sg = SystemContext.Instance.SceneLoader.CurrentSceneGroup;
                var noMeta = new Il2CppSystem.Nullable<Il2CppMonomiPark.SlimeRancher.Player.AmmoSlot.AmmoMetadata>();
                var pos = cam.transform.position + cam.transform.forward * 4f + new Vector3(UnityEngine.Random.Range(-1.5f, 1.5f), 0.5f, UnityEngine.Random.Range(-1.5f, 1.5f));
                var go = InstantiationHelpers.InstantiateActor(spawnType.prefab, sg, pos, Quaternion.identity, false,
                    SlimeAppearance.AppearanceSaveSet.NONE, SlimeAppearance.AppearanceSaveSet.NONE, noMeta, false, false);
                spawned.Add(go ? Id(go) : -1);
                if (spawnLeft == 0) Say($"spawned {spawned.Count} {spawnType.name}: {string.Join(",", spawned)} | {Ids()}");
            }
            lock (later) for (int i = later.Count - 1; i >= 0; i--) if (Time.realtimeSinceStartup >= later[i].at) { var c = later[i].cmd; later.RemoveAt(i); Say("now: " + c + " -> " + Command(c, cam)); }
            if (Time.time < walkUntil) { var b = Body(); if (b) b.Position = b.Position + walkDir * walkSpeed * Time.deltaTime; }
            if (Time.time < trackUntil && Time.time >= nextTrack)
            {
                nextTrack = Time.time + 0.15f;
                if (SceneContext.Instance.GameModel.TryGetIdentifiableModel(new Il2CppMonomiPark.SlimeRancher.DataModel.ActorId(trackId), out var tm) && tm != null && tm.GetGameObject())
                {
                    var go = tm.GetGameObject(); var rb = go.GetComponent<Rigidbody>(); var (o, w) = Own(go);
                    Say($"track #{trackId} pos={go.transform.position} vel={(rb ? rb.velocity.ToString() : "-")} owned={o} frozen={(rb && rb.constraints == RigidbodyConstraints.FreezeAll)}");
                }
            }
            if (watch && Time.time >= nextWatch) { nextWatch = Time.time + 0.1f; Watch(cam); }
        }
        catch (Exception e) { Say("tick error " + e.Message); }
    }

    // ---- Ranching Together's NetworkActor (internal type: reflection) ----
    static bool tried; static Type naT; static System.Reflection.MethodInfo getComp; static System.Reflection.PropertyInfo pOwned; static System.Reflection.FieldInfo fOwner;
    static bool Init()
    {
        if (tried) return naT != null; tried = true;
        var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(x => x.GetName().Name == "SR2MP");
        naT = asm?.GetType("SR2MP.Components.Actor.NetworkActor");
        if (naT == null) return false;
        var bf = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        getComp = typeof(GameObject).GetMethods().First(m => m.Name == "GetComponent" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0).MakeGenericMethod(naT);
        pOwned = naT.GetProperty("LocallyOwned", bf); fOwner = naT.GetField("CurrentOwnerId", bf);
        return true;
    }
    static (bool? owned, string owner) Own(GameObject go)
    {
        if (!Init() || !go) return (null, "?");
        try { var na = getComp.Invoke(go, null) as UnityEngine.Object; if (na == null || !na) return (null, "no-netactor"); return ((bool)pOwned.GetValue(na), (string)fOwner.GetValue(na)); }
        catch (Exception e) { return (null, "err " + e.Message); }
    }
    static long Id(GameObject go) { try { var ia = go.GetComponent<IdentifiableActor>(); return ia && ia._model != null ? ia._model.actorId.Value : 0; } catch { return 0; } }

    static string Ids()
    {
        var gm = SceneContext.Instance.GameModel; long next = gm._actorIdProvider._nextActorId;
        var blocks = new SortedDictionary<long, (int n, long max)>();
        foreach (var kv in gm.identifiables)
        {
            var id = kv.Value.actorId.Value; var b = id / 1000000;
            blocks.TryGetValue(b, out var e); blocks[b] = (e.n + 1, Math.Max(e.max, id));
        }
        string guard = "?";
        try { var t = Type.GetType("SR2MP.Patches.Actor.ActorIdGuard, SR2MP"); guard = t?.GetMethod("Describe", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)?.Invoke(null, null) as string ?? "no guard"; } catch (Exception e) { guard = "err " + e.Message; }
        return $"next={next} (block {next / 1000000}) total={gm.identifiables.Count} blocks: " + string.Join(" ", blocks.Select(kv => $"[{kv.Key}: n={kv.Value.n} max={kv.Value.max}]")) + " guard: " + guard;
    }

    static string State(Camera cam)
    {
        var v = Vac();
        var held = v ? v._held : null;
        var sb = new System.Text.StringBuilder($"held={(held ? held.name + "#" + Id(held) : "none")}");
        if (held) { var (o, w) = Own(held); var rb = held.GetComponent<Rigidbody>(); sb.Append($" owned={o} owner={w} constraints={(rb ? rb.constraints.ToString() : "-")} vel={(rb ? rb.velocity.magnitude.ToString("F1") : "-")}"); }
        var b = Body(); if (b) sb.Append($" player={b.Position}");
        return sb.ToString();
    }

    /// Log every change of who owns a largo near the player (and whether our vac holds it / it's launched).
    static void Watch(Camera cam)
    {
        var me = cam ? cam.transform.position : Vector3.zero;
        var v = Vac(); var held = v ? v._held : null;
        foreach (var kvp in Il2CppMonomiPark.SlimeRancher.Vacuumable.VACUUMABLE_REGISTRY)
        {
            try
            {
                var vac = kvp.Value; if (vac == null || !vac) continue;
                var go = vac.gameObject;
                var se = go.GetComponent<SlimeEat>(); if (!se) continue;
                var ia = go.GetComponent<IdentifiableActor>(); if (!ia || ia.identType == null) continue;
                var sd = GameContext.Instance.SlimeDefinitions.GetSlimeByIdentifiableId(ia.identType); if (!sd || !sd.IsLargo) continue;
                if ((go.transform.position - me).sqrMagnitude > 300f * 300f) continue;
                long id = Id(go); if (id == 0) continue;
                var (o, w) = Own(go);
                var rb = go.GetComponent<Rigidbody>();
                bool isHeld = held == go;
                string st = $"owned={o} owner={w} heldByMe={isHeld} vacHeld={vac._held} launched={vac._launched} frozen={(rb && rb.constraints == RigidbodyConstraints.FreezeAll)}";
                if (!lastState.TryGetValue(id, out var prev) || prev != st)
                {
                    lastState[id] = st;
                    Say($"largo #{id} {go.name} {st} pos={go.transform.position} vel={(rb ? rb.velocity.magnitude.ToString("F1") : "-")}");
                }
            }
            catch { }
        }
    }
}
