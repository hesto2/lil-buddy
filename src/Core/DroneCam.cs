using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;


namespace DroneCam;

public class Cfg
{
    public bool enabled { get; set; } = true;
    public string role { get; set; } = "host";      // host = runs drone+server; remote = only shows the host's drones
    public string hostAddr { get; set; } = "";      // remote role: the host PC's name or IP
    public int width { get; set; } = 720;
    public int height { get; set; } = 324;
    public int fps { get; set; } = 30;
    public int fpsShared { get; set; } = 22;         // per-drone stream fps while two drones are streaming (each stream costs game fps)
    public int quality { get; set; } = 55;
    public int maxInFlight { get; set; } = 3;
    public bool complete { get; set; } = true;       // force-finish GPU readback one frame later
    public string mode { get; set; } = "asyncrender";
    public bool drone { get; set; } = true;
    public int maxDrones { get; set; } = 2;          // one per phone (max 2)
    public bool botSlot { get; set; } = true;        // a third drone only test bots fly, so tests never touch the kids' drones
    public float turnRate { get; set; } = 90f;
    public float speed { get; set; } = 7f;
    public float climb { get; set; } = 3.5f;
    public float accel { get; set; } = 4f;
    public float leash { get; set; } = 0f;          // metres from the player before the drone is pulled back (0 = free)
    public float maxHeight { get; set; } = 0f;      // metres above the player (0 = no limit)
    public bool selfAvatar { get; set; } = true;
    public bool abr { get; set; } = true;            // adapt quality/resolution to the Wi-Fi
    public bool loadAround { get; set; } = true;     // keep the world loaded around each drone, not just the player
    public bool copyMask { get; set; } = true;       // drone cameras draw the same layers as the player's camera
    public float[] farmXYZ { get; set; } = { 541.6f, 18.6f, 349.3f };   // fallback farm spot (the game's wake-up point is used when known)
    [System.Text.Json.Serialization.JsonIgnore] public Vector3 farm => farmXYZ != null && farmXYZ.Length >= 3 ? new Vector3(farmXYZ[0], farmXYZ[1], farmXYZ[2]) : new Vector3(541.6f, 18.6f, 349.3f);
    public int despawnSec { get; set; } = 20;
    public bool shareVolume { get; set; } = true;     // drone cameras use the player's lighting volume (no ambient flicker)          // a drone is put away this long after its phone leaves (rejoin within 10 min = same spot)
    public bool inputIgnoreFocus { get; set; } = true;
    public bool forceGamepad { get; set; } = false;
    public bool keepIsland { get; set; } = false;      // EXPERIMENT: keep the old island loaded on travel so drones stay behind
    public bool padGuard { get; set; } = false;        // (Ally) don't let a keyboard/mouse "event" with no real key/click/move pull the game off the gamepad    // (Ally) always use the gamepad: switch the game back to it whenever it flips to keyboard/mouse // controllers keep working when the game window loses focus (no drop + re-add)
    public float fov { get; set; } = 75f;
    public string tag { get; set; } = "default";
}

class Pend
{
    public Pilot pilot;
    public AsyncGPUReadbackRequest req;
    public uint id, seq;
    public double t0;
    public int w, h, frame;
    public bool main;
    public float yaw, x, y, z, fov, pitch;
    public uint ct; // game time at capture, 0.1 ms units
}

/// Entry points called by the DroneCamLoader mod (which hot-reloads this assembly when the file changes).
public static class Core
{
    public const string Version = "0.1.1";
    /// Our folder under UserData (config, phone page override, map, logs).
    public const string Folder = "LilBuddy";
    static DroneCamMod mod;
    public static void Start() { mod = new DroneCamMod(); mod.OnInitializeMelon(); }
    public static void LateUpdate() => mod?.OnLateUpdate();
    public static void Stop() { var m = mod; mod = null; m?.Shutdown(); }
}

public class DroneCamMod
{
    internal static readonly MelonLogger.Instance LoggerInstance = new("lil-buddy");
    volatile bool stopping;
    object eofCoroutine;
    readonly CancellationTokenSource cts = new();
    const int Port = 8787;
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    internal static double NowMs => Clock.Elapsed.TotalMilliseconds;
    internal static DroneCamMod I;

    string dir, cfgPath, logPath, clientLogPath;
    DateTime cfgStamp;
    double nextCfgCheck;
    internal Cfg cfg = new();

    Camera srcCam;
    readonly SelfAvatar self = new();
    static uint frameId;
    bool hadError;

    // drones, one per phone
    const int MaxPilots = 4;   // two kids' drones + two slots only test bots use (cfg.botSlot)
    Pilot[] pilots;
    bool IsActiveSlot(Pilot p) => p.idx < Math.Clamp(cfg.maxDrones, 1, 2) || (p.idx >= 2 && cfg.botSlot);
    IEnumerable<Pilot> Active => pilots.Where(IsActiveSlot);

    // networking
    TcpListener listener;
    internal readonly object clientLock = new();
    readonly List<WsClient> poseSubs = new();
    double nextPose;

    double nextStat;
    public static byte[] LastMainJpeg;
    volatile bool snapMain;
    volatile bool path_full;
    volatile string debugInfo; double nextDebug, debugAsked;
    double nextCamLog;
    internal volatile int mainVersion;

    // remote role (Ally): copies of the host's drones
    readonly Dictionary<int, RemoteDrone> remotes = new();
    readonly ConcurrentQueue<string> remoteMsgs = new();
    readonly ConcurrentQueue<string> pingIn = new(), remoteOut = new();   // pings from the Ally (host side) / to the host (Ally side)
    int pingSeq; double lastPingAt;
    readonly ConcurrentQueue<(Pilot p, string ray)> kidPings = new();
    readonly ConcurrentQueue<(Pilot p, string xz)> kidMapPings = new();   // "dmapping x z": a kid tapped a spot on their map
    readonly HashSet<string> seenWaypoints = new();
    string myWaypointId; Vector3 myWaypointAt; double myWaypointSentAt, nextWaypointCheck;   // "dping" from phones: ping where the drone/slime looks
    double nextRemoteCamFind;
    class RemoteDrone
    {
        public Drone d; public double lastMs;
        public float fill; public Color fillColor = Color.gray; public bool suck;
        public Vector3 prev, next; public float yawPrev, yawNext, pitch, roll; public double prevT, nextT;
        // snapshot buffer (host-timestamped poses): drawn a little in the past, always between two real poses
        public readonly List<(double t, Vector3 p, float yaw, float pitch, float roll)> snaps = new();
        // the kid is a slime right now (the slime itself comes through Ranching Together): just the tag/compass/map marker
        public string slimeType; public Vector3 slimePos; public float slimeScale = 1; public GameObject slimeAnchor;
        public readonly WorldTag tag = new(); public readonly DroneCompass scompass = new();
        public string look, lookApplied, name = "";
    }

    public void OnInitializeMelon()
    {
        I = this;
        dir = Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, Core.Folder);
        Directory.CreateDirectory(dir);
        cfgPath = Path.Combine(dir, "config.json");
        logPath = Path.Combine(dir, "stats.log");
        clientLogPath = Path.Combine(dir, "client.log");
        pilots = Enumerable.Range(0, MaxPilots).Select(i => new Pilot(i, dir)).ToArray();
        if (!File.Exists(cfgPath))
            File.WriteAllText(cfgPath, JsonSerializer.Serialize(cfg, new JsonSerializerOptions { WriteIndented = true }));
        LoadCfg(true);
        if (cfg.role == "remote")
        {
            new Thread(RemoteLoop) { IsBackground = true, Name = "DroneCamRemote" }.Start();
            LoggerInstance.Msg("DroneCam remote mode, host " + cfg.hostAddr);
            return;
        }
        new Thread(EncodeLoop) { IsBackground = true, Name = "DroneCamEncode" }.Start();
        listener = new TcpListener(IPAddress.Any, Port);
        listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        for (int i = 0; ; i++)
        {
            try { listener.Start(); break; }
            catch (SocketException) when (i < 20) { Thread.Sleep(100); }   // old instance still releasing the port
        }
        new Thread(AcceptLoop) { IsBackground = true, Name = "DroneCamAccept" }.Start();
        LoggerInstance.Msg($"DroneCam {Core.Version} listening on :{Port} (up to {cfg.maxDrones} drones)");
        eofCoroutine = MelonCoroutines.Start(EndOfFrameLoop());
    }

    void LoadCfg(bool force)
    {
        try
        {
            if (!File.Exists(cfgPath))   // first run: write the defaults so there's a file to edit
            {
                Directory.CreateDirectory(Path.GetDirectoryName(cfgPath));
                File.WriteAllText(cfgPath, JsonSerializer.Serialize(new Cfg(), new JsonSerializerOptions { WriteIndented = true }));
            }
            var stamp = File.GetLastWriteTimeUtc(cfgPath);
            if (!force && stamp == cfgStamp) return;
            cfgStamp = stamp;
            cfg = JsonSerializer.Deserialize<Cfg>(File.ReadAllText(cfgPath)) ?? new Cfg();
            LoggerInstance.Msg("config: " + JsonSerializer.Serialize(cfg));
            File.AppendAllText(logPath, $"# config {JsonSerializer.Serialize(cfg)}\n");
        }
        catch (Exception e) { LoggerInstance.Warning("config read failed: " + e.Message); }
    }

    /// Tear everything down so a new copy of this assembly can take over (hot reload).
    public void Shutdown()
    {
        stopping = true;
        try { cts.Cancel(); } catch { }
        if (eofCoroutine != null) try { MelonCoroutines.Stop(eofCoroutine); } catch { }
        try { listener?.Stop(); } catch { }
        try { encodeQ.CompleteAdding(); } catch { }
        var socks = new List<WsClient>();
        lock (clientLock)
        {
            foreach (var p in pilots) { if (p.client != null) socks.Add(p.client); p.client = null; }
            socks.AddRange(poseSubs); poseSubs.Clear();
        }
        foreach (var c in socks) try { c.Close(); } catch { }
        foreach (var p in pilots)
        {
            p.DestroyDrone();
            try { p.vac.Shutdown(); } catch { }
            p.ReleaseCamera();
        }
        try { DroneVac.SweepJoints(false); } catch { }
        foreach (var r in remotes.Values) try { r.d?.Destroy(); } catch { }
        try { self.Destroy(); } catch { }
        RemovePadGuard(); KeepIsland.Remove(); SlimeBody.Unpatch();
        LoggerInstance.Msg("DroneCam " + Core.Version + " shut down");
    }

    // in a world = the player's own camera exists and no scene group is loading (a teleport to another island, the menu)
    bool InWorld => srcCam && srcCam.name == "PlayerCameraKCC" && srcCam.gameObject.scene.isLoaded && !SceneLoading;
    static bool SceneLoading
    {
        get { try { var sc = Il2Cpp.SystemContext.Instance; return sc && sc.SceneLoader && sc.SceneLoader.IsSceneLoadInProgress; } catch { return false; } }
    }
    double worldSince = -1, nextPurge, nextRegionWatch, nextWorldMsg, nextMoney, nextMoneyMsg;
    string worldState = "";
    string regionWatchLast = "";
    /// Watchdog: the ground under/around the player must stay at full detail (not proxied) with positive refs.
    /// Logs any region within 40 m of the player that is proxied or has a bad reference count.
    void WatchRegions()
    {
        try
        {
            var pp = srcCam.transform.position;
            var bad = new List<string>();
            int near = 0;
            foreach (var r in UnityEngine.Object.FindObjectsOfType<Il2CppMonomiPark.SlimeRancher.Regions.Region>())
            {
                if (!r) continue;
                var b = r.Bounds;
                if (b.SqrDistance(pp) > 40f * 40f) continue;
                near++;
                int np = r._nonProxyRefCount, nh = r._nonHibernateRefCount;
                if (r.Proxied || np <= 0 || nh < 0) bad.Add($"{r.name} proxied={r.Proxied} np={np} nh={nh} hib={r.Hibernated}");
            }
            var loaders = new List<string>();
            foreach (var l in Resources.FindObjectsOfTypeAll<Il2CppMonomiPark.SlimeRancher.Regions.RegionLoader>())
            {
                if (!l || !l.gameObject.scene.IsValid() && l.gameObject.scene.name != "DontDestroyOnLoad") continue;
                int npc = -1, nhc = -1; try { npc = l._nonProxiedRegions?.Count ?? -1; nhc = l._nonHibernatedRegions?.Count ?? -1; } catch { }
                loaders.Add($"{l.gameObject.name}[en={l.enabled} act={l.gameObject.activeInHierarchy} np={npc} nh={nhc} pos={l.transform.position}]");
            }
            int parts = -1; try { var sc = Il2Cpp.SceneContext.Instance; parts = sc.PlayerState._model.participants.Count; } catch { }
            var line = bad.Count == 0 ? "" : $"REGION WATCH: {bad.Count}/{near} regions near player wrong: " + string.Join("; ", bad) + $" | loaders: {string.Join(" ", loaders)} | player model participants={parts}";
            if (line != regionWatchLast) { regionWatchLast = line; LoggerInstance.Msg(line == "" ? $"REGION WATCH: ok ({near} regions near player)" : line); }
        }
        catch (Exception e) { if (!regionWatchErr) { regionWatchErr = true; LoggerInstance.Warning("region watch: " + e.Message); } }
    }
    bool regionWatchErr;   // drones only appear once the world has been steady for a moment (player placed, ground loaded)
    bool WorldReady(double now) { if (!InWorld) { worldSince = -1; return false; } if (worldSince < 0) worldSince = now; return now - worldSince > 2500; }

    // game frame times (ms) for the last ~5 s
    readonly Queue<(double t, float ms)> frameTimes = new();
    string Perf(double now)
    {
        while (frameTimes.Count > 0 && now - frameTimes.Peek().t > 5000) frameTimes.Dequeue();
        if (frameTimes.Count == 0) return "fps ?";
        var a = frameTimes.Select(x => x.ms).OrderBy(x => x).ToArray();
        return $"fps avg {1000.0 / a.Average():F1} (frame avg {a.Average():F1}ms p95 {a[(int)(a.Length * .95)]:F1}ms max {a[^1]:F1}ms, n={a.Length})";
    }
    string Wildlife(Pilot pl)
    {
        if (!pl.HasDrone) return "";
        int near = 0, slimes = 0;
        foreach (var v in UnityEngine.Object.FindObjectsOfType<Il2CppMonomiPark.SlimeRancher.Vacuumable>())
        {
            if ((v.transform.position - pl.drone.pos).magnitude > 50) continue;
            near++;
            var id = v.GetComponent<Il2Cpp.Identifiable>();
            if (id && id.identType != null && id.identType.TryCast<Il2Cpp.SlimeDefinition>() != null) slimes++;
        }
        return $"  within 50m: {near} actors, {slimes} slimes";
    }

    public void OnLateUpdate()
    {
        frameTimes.Enqueue((NowMs, Time.unscaledDeltaTime * 1000f));
        try { Tick(); }
        catch (Exception e)
        {
            if (!hadError) { hadError = true; LoggerInstance.Error("tick: " + e); }
        }
    }

    /// SR2 disables every input device when its window loses focus and re-adds gamepads as new devices on refocus,
    /// which leaves the controller dead on the menu. Tell Unity's input system to ignore focus instead.
    void KeepControllers()
    {
        try
        {
            var st = UnityEngine.InputSystem.InputSystem.settings;
            var want = cfg.inputIgnoreFocus ? UnityEngine.InputSystem.InputSettings.BackgroundBehavior.IgnoreFocus
                                            : UnityEngine.InputSystem.InputSettings.BackgroundBehavior.ResetAndDisableAllDevices;
            if (st && st.backgroundBehavior != want)
            {
                st.backgroundBehavior = want;
                foreach (var d in UnityEngine.InputSystem.InputSystem.devices) if (!d.enabled) UnityEngine.InputSystem.InputSystem.EnableDevice(d);
                LoggerInstance.Msg("input: background behaviour -> " + want);
            }
        }
        catch (Exception e) { if (!hadInputError) { hadInputError = true; LoggerInstance.Warning("input: " + e.Message); } }
    }
    bool hadInputError;
    double nextForce; string forceLog = ""; bool engageFixed, engageHidden, assetErr; float lastSelectFix;

    /// On the Ally the built-in controls are a gamepad, but the game keeps flipping to keyboard (touch screen,
    /// Armoury Crate keys) and then ignores the sticks. Keep the game's gamepad switch on and its device on the gamepad.
    void ForceGamepad()
    {
        try
        {
            Il2CppMonomiPark.SlimeRancher.Input.InputDeviceTracker tr = null;
            foreach (var t in Resources.FindObjectsOfTypeAll<Il2CppMonomiPark.SlimeRancher.Input.InputDeviceTracker>())
                if (t && t.isActiveAndEnabled) { tr = t; break; }
            if (!tr) return;
            var ge = tr._gamepadEnabled;
            string note = "";
            if (ge && !ge.Value) { ge.Value = true; note += " gamepad setting was off -> on;"; }
            UnityEngine.InputSystem.Gamepad gp = UnityEngine.InputSystem.Gamepad.current;
            if (gp == null) foreach (var d in UnityEngine.InputSystem.Gamepad.all) { gp = d; break; }
            foreach (var d in UnityEngine.InputSystem.InputSystem.devices) if (!d.enabled) { UnityEngine.InputSystem.InputSystem.EnableDevice(d); note += $" enabled {d.name};"; }
            var cur = tr.CurrentDevice;
            bool curIsPad = cur != null && cur.TryCast<UnityEngine.InputSystem.Gamepad>() != null;
            if (gp != null && !curIsPad) { tr.SetInputDevice(gp, true); note += $" device {(cur != null ? cur.name : "none")} -> {gp.name};"; }
            // the game's "press any button" prompt hands a controller to the player; if it was switched off before the
            // gamepad engaged, every A press fails ("EngagementPrompt is inactive") and menus ignore the pad. Switch it back on.
            foreach (var ep in Resources.FindObjectsOfTypeAll<Il2CppMonomiPark.SlimeRancher.UI.MainMenu.StandaloneEngagementPrompt>())
            {
                if (!ep || !ep.gameObject.scene.IsValid()) continue;
                var go = ep.gameObject;
                var par = go.transform.parent;
                note += $" prompt '{go.name}' active={go.activeSelf} inHierarchy={go.activeInHierarchy} enabled={ep.enabled} parent={(par ? par.name + ":" + par.gameObject.activeInHierarchy : "-")};";
                // a finished/hidden prompt that still listens to A eats every press (and fails): unhook it once
                if (!engageFixed && (!go.activeInHierarchy || !GameObject.Find("EngagementPrompt")))
                {
                    engageFixed = true;
                    try { ep.UnregisterInput(); note += " -> unhooked its input;"; } catch (Exception e) { note += " unhook err " + e.Message + ";"; }
                }
                if (go.activeSelf && engageFixed && !engageHidden) { engageHidden = true; go.SetActive(false); note += " -> hid it again;"; }
            }
            // the game's controls can be limited to the devices paired with the player; let them listen to every device
            foreach (var asset in Resources.FindObjectsOfTypeAll<UnityEngine.InputSystem.InputActionAsset>())
            {
                try
                {
                    if (!asset) continue;
                    var devs = asset.devices;
                    if (devs != null && devs.HasValue)
                    {
                        var names = new List<string>(); foreach (var dv in devs.Value) if (dv != null) names.Add(dv.name);
                        note += $" actions '{asset.name}' limited to [{string.Join(",", names)}] -> all devices;";
                        asset.devices = null;
                    }
                }
                catch (Exception e) { if (!assetErr) { assetErr = true; note += " actions err " + e.GetType().Name + ":" + e.Message; } }
            }
            try
            {
                foreach (var u in UnityEngine.InputSystem.Users.InputUser.all)
                {
                    var names = new List<string>(); foreach (var dv in u.pairedDevices) names.Add(dv.name);
                    note += $" user{u.index} paired [{string.Join(",", names)}];";
                    if (gp != null && !names.Contains(gp.name)) { UnityEngine.InputSystem.Users.InputUser.PerformPairingWithDevice(gp, u); note += $" +paired {gp.name};"; }
                }
            }
            catch (Exception e) { note += " users: " + e.Message; }
            // the menu's event system must be on and sending navigation (stick/d-pad) and submit (A)
            var es = UnityEngine.EventSystems.EventSystem.current;
            if (es == null) foreach (var e2 in Resources.FindObjectsOfTypeAll<UnityEngine.EventSystems.EventSystem>()) if (e2 && e2.gameObject.scene.IsValid()) { es = e2; break; }
            string esInfo = "none";
            if (es != null)
            {
                if (!es.enabled) { es.enabled = true; note += " event system was off -> on;"; }
                if (!es.sendNavigationEvents) { es.sendNavigationEvents = true; note += " navigation was off -> on;"; }
                // a gamepad needs something selected to move from and to press A on; the game never selected anything
                if (!es.currentSelectedGameObject && Time.unscaledTime - lastSelectFix > 1f)
                {
                    lastSelectFix = Time.unscaledTime;
                    UnityEngine.UI.Selectable pick = null;
                    foreach (var sel in UnityEngine.UI.Selectable.allSelectablesArray)
                    {
                        if (!sel || !sel.isActiveAndEnabled || !sel.interactable) continue;
                        if (pick == null) pick = sel;
                        var pn = sel.transform.parent ? sel.transform.parent.name : "";
                        if (pn.Contains("MainMenuButtons") || sel.name.Contains("MainMenuRightListButton")) { pick = sel; break; }
                    }
                    if (pick) { es.SetSelectedGameObject(pick.gameObject); note += $" selected '{pick.name}';"; }
                }
                var mod = es.currentInputModule;
                esInfo = $"{es.name} on={es.isActiveAndEnabled} nav={es.sendNavigationEvents} module={(mod ? mod.GetIl2CppType().Name + ":" + mod.isActiveAndEnabled : "none")} selected={(es.currentSelectedGameObject ? es.currentSelectedGameObject.name : "none")}";
            }
            var state = $"pad={(gp != null ? gp.name : "none")} cur={(cur != null ? cur.name : "none")} focused={Application.isFocused} pads={UnityEngine.InputSystem.Gamepad.all.Count} es=[{esInfo}]";
            if (state + note != forceLog) { forceLog = state + note; LoggerInstance.Msg("force gamepad: " + state + note); }
        }
        catch (Exception e) { if (!hadForceError) { hadForceError = true; LoggerInstance.Warning("force gamepad: " + e); } }
    }
    bool hadForceError;

    // ---- diagnostics by file (the Ally has no HTTP): UserData/DroneCam/cmd.txt, one command, deleted after reading ----
    double nextCmdCheck, countUntil;

    // ---- pad guard: Harmony prefix on InputDeviceTracker.SetInputDevice ----
    static HarmonyLib.Harmony padHarmony;
    internal static bool PadGuardOn;
    internal static int blockedSwitches;
    void SetupPadGuard()
    {
        PadGuardOn = cfg.padGuard;
        if (cfg.padGuard) PadAlert.Setup(); else PadAlert.Remove();
        if (!cfg.padGuard) { RemovePadGuard(); return; }
        if (padHarmony != null) return;
        try
        {
            padHarmony = new HarmonyLib.Harmony("dronecam.padguard");
            var m = typeof(Il2CppMonomiPark.SlimeRancher.Input.InputDeviceTracker).GetMethod("SetInputDevice");
            padHarmony.Patch(m, prefix: new HarmonyLib.HarmonyMethod(typeof(DroneCamMod).GetMethod(nameof(PadGuardPrefix), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)));
            LoggerInstance.Msg("pad guard on");
        }
        catch (Exception e) { LoggerInstance.Warning("pad guard: " + e.Message); padHarmony = null; }
    }
    internal static void RemovePadGuard() { try { padHarmony?.UnpatchSelf(); } catch { } padHarmony = null; }
    static double lastRealKbm;
    /// Note real keyboard/mouse use (a key or button actually pressed, or the mouse really moved).
    void TrackRealKbm()
    {
        try
        {
            var kb = UnityEngine.InputSystem.Keyboard.current;
            var ms = UnityEngine.InputSystem.Mouse.current;
            bool real = (kb != null && kb.anyKey.isPressed)
                     || (ms != null && (ms.leftButton.isPressed || ms.rightButton.isPressed || ms.middleButton.isPressed || ms.delta.ReadValue().sqrMagnitude > 9f || ms.scroll.ReadValue().sqrMagnitude > 0.01f));
            if (real) lastRealKbm = Time.realtimeSinceStartupAsDouble;
        }
        catch { }
    }
    static bool PadGuardPrefix(Il2CppMonomiPark.SlimeRancher.Input.InputDeviceTracker __instance, UnityEngine.InputSystem.InputDevice __0, ref bool __result)
    {
        try
        {
            if (!PadGuardOn || __0 == null) return true;
            // only guard a gamepad the game is already using: blocking the first pick left it with no device at all
            // (current=null -> endless "controller may have been disconnected" popups)
            var cur = __instance ? __instance.CurrentDevice : null;
            if (cur == null || cur.TryCast<UnityEngine.InputSystem.Gamepad>() == null || !cur.added) return true;
            bool kbm = __0.TryCast<UnityEngine.InputSystem.Keyboard>() != null || __0.TryCast<UnityEngine.InputSystem.Mouse>() != null;
            if (!kbm) return true;
            bool padThere = false; foreach (var g in UnityEngine.InputSystem.Gamepad.all) { padThere = true; break; }
            if (!padThere) return true;
            if (Time.realtimeSinceStartupAsDouble - lastRealKbm < 1.0) return true;   // real keyboard/mouse use: switch as normal
            blockedSwitches++;
            if (blockedSwitches <= 20 || blockedSwitches % 50 == 0) MelonLoader.MelonLogger.Msg($"pad guard: kept the gamepad (blocked a switch to {__0.name} with no key/click/move) x{blockedSwitches}");
            __result = false;
            return false;
        }
        catch { return true; }
    }
    readonly Dictionary<IntPtr, (string name, double last, int n)> devCount = new();
    /// A stuck "controller may have been disconnected" popup: press its own Resume button (or remove it).
    string CloseAlert()
    {
        var sb = new StringBuilder();
        foreach (var t in Resources.FindObjectsOfTypeAll<Il2CppTMPro.TextMeshProUGUI>())
        {
            if (!t || !t.gameObject.activeInHierarchy || t.text == null || !t.text.ToLowerInvariant().Contains("disconnected")) continue;
            sb.Append($"text '{t.text}' at {t.transform.name}; ");
            { var path = ""; var q = t.transform; while (q) { var comps = string.Join(",", q.GetComponents<Component>().Select(c => c ? c.GetIl2CppType().Name : "?")); path = q.name + "[" + comps + "] / " + path; q = q.parent; } sb.Append("\n  path: " + path + "\n  "); }
            // walk up until a parent holds a button
            var tr = t.transform;
            for (int up = 0; up < 8 && tr; up++, tr = tr.parent)
            {
                var btns = tr.GetComponentsInChildren<UnityEngine.UI.Button>(false);
                if (btns.Length == 0) continue;
                foreach (var b in btns) { sb.Append($"press '{b.name}' under {tr.name}; "); try { b.onClick.Invoke(); } catch (Exception e) { sb.Append("err " + e.Message + "; "); } }
                break;
            }
        }
        return sb.Length > 0 ? sb.ToString() : "no popup found";
    }

    void CheckCmdFile()
    {
        var f = Path.Combine(dir, "cmd.txt");
        if (!File.Exists(f)) return;
        string c; try { c = File.ReadAllText(f).Trim(); File.Delete(f); } catch { return; }
        LoggerInstance.Msg("cmd: " + c);
        var a = c.Split(' ');
        try
        {
            if (a[0] == "count") { devCount.Clear(); countUntil = NowMs + 1000 * (a.Length > 1 ? double.Parse(a[1], CultureInfo.InvariantCulture) : 15); LoggerInstance.Msg("counting input device updates..."); }
            else if (a[0] == "inputstate") LoggerInstance.Msg("input state: " + InputState());
            else if (a[0] == "rt") LoggerInstance.Msg("rt: " + RtLab.Command(c.Substring(2), PingCam));
            else if (a[0] == "pings") LoggerInstance.Msg("pings: " + Pings.Dump(PingCam));
            else if (a[0] == "padstate")
            {
                var sb = new StringBuilder();
                foreach (var ih in Resources.FindObjectsOfTypeAll<Il2CppMonomiPark.SlimeRancher.Input.InputInterruptedHandler>())
                {
                    if (!ih) continue;
                    UnityEngine.InputSystem.InputDevice pd = null; try { pd = ih._pendingDisconnectedDevice; } catch { }
                    sb.Append($"\n handler {ih.name} active={ih.isActiveAndEnabled} pending={(pd != null ? pd.name + " id=" + pd.deviceId + " added=" + pd.added + " enabled=" + pd.enabled : "null")} popup={(ih._deviceDisconnectedPopupInstance != null)} hadOnUnload={ih._hadDeviceDisconnectedPopupOnUnload}");
                }
                foreach (var t in Resources.FindObjectsOfTypeAll<Il2CppMonomiPark.SlimeRancher.Input.InputDeviceTracker>())
                    if (t) sb.Append($"\n tracker {t.name} active={t.isActiveAndEnabled} current={(t.CurrentDevice != null ? t.CurrentDevice.name + " id=" + t.CurrentDevice.deviceId + " added=" + t.CurrentDevice.added : "null")}");
                foreach (var d in UnityEngine.InputSystem.InputSystem.devices) sb.Append($"\n device {d.name} id={d.deviceId} enabled={d.enabled} added={d.added} layout={d.layout}");
                LoggerInstance.Msg("padstate:" + sb);
            }
            else if (a[0] == "focus") LoggerInstance.Msg("focus: " + PadAlert.FocusGame() + " focused=" + PadAlert.GameFocused);
            else if (a[0] == "closealert") LoggerInstance.Msg("closealert: " + (PadAlert.Watch(true) ?? CloseAlert()));
            else if (a[0] == "ping" && PingCam)
            {
                // "ping" = like a middle click; "ping r u f" = metres right/up/forward of the camera
                if (a.Length >= 4) { var ct = PingCam.transform; MakePing(PingCam, ct.position + ct.right * float.Parse(a[1], CultureInfo.InvariantCulture) + ct.up * float.Parse(a[2], CultureInfo.InvariantCulture) + ct.forward * float.Parse(a[3], CultureInfo.InvariantCulture)); }
                else LoggerInstance.Msg("ping: " + (MakePing(PingCam) ?? "pointing at nothing"));
            }
            else if (a[0] == "kb")
            {
                Il2CppMonomiPark.SlimeRancher.Input.InputDeviceTracker tr = null;
                foreach (var t in Resources.FindObjectsOfTypeAll<Il2CppMonomiPark.SlimeRancher.Input.InputDeviceTracker>()) if (t && t.isActiveAndEnabled) { tr = t; break; }
                var kbd = UnityEngine.InputSystem.Keyboard.current;
                LoggerInstance.Msg($"kb: SetInputDevice(keyboard) -> {(tr && kbd != null ? tr.SetInputDevice(kbd, true).ToString() : "no tracker/kb")}, now {(tr && tr.CurrentDevice != null ? tr.CurrentDevice.name : "?")}");
            }
            else if (a[0] == "pad")
            {
                Il2CppMonomiPark.SlimeRancher.Input.InputDeviceTracker tr = null;
                foreach (var t in Resources.FindObjectsOfTypeAll<Il2CppMonomiPark.SlimeRancher.Input.InputDeviceTracker>()) if (t && t.isActiveAndEnabled) { tr = t; break; }
                UnityEngine.InputSystem.Gamepad gp = null; foreach (var g in UnityEngine.InputSystem.Gamepad.all) { gp = g; break; }
                LoggerInstance.Msg($"pad: SetInputDevice -> {(tr && gp != null ? tr.SetInputDevice(gp, true).ToString() : "no tracker/pad")}");
            }
        }
        catch (Exception e) { LoggerInstance.Warning("cmd failed: " + e.Message); }
    }
    void TickInputCount(double now)
    {
        if (countUntil <= 0) return;
        foreach (var d in UnityEngine.InputSystem.InputSystem.devices)
        {
            if (d == null) continue;
            var t = d.lastUpdateTime;
            devCount.TryGetValue(d.Pointer, out var e);
            if (e.name == null) { devCount[d.Pointer] = ($"{d.name} ({d.layout}) '{d.description.product}' id={d.deviceId}", t, 0); continue; }
            if (t != e.last) devCount[d.Pointer] = (e.name, t, e.n + 1);
        }
        if (now >= countUntil)
        {
            countUntil = 0;
            LoggerInstance.Msg("input device updates: " + string.Join(" | ", devCount.Values.Select(v => $"{v.name}: {v.n}")));
        }
    }
    string InputState()
    {
        var sb = new StringBuilder();
        foreach (var d in UnityEngine.InputSystem.InputSystem.devices)
            sb.Append($"\n  dev {d.name} layout={d.layout} product='{d.description.product}' iface={d.description.interfaceName} enabled={d.enabled} id={d.deviceId}");
        try
        {
            Il2CppMonomiPark.SlimeRancher.Input.InputDeviceTracker tr = null;
            foreach (var t in Resources.FindObjectsOfTypeAll<Il2CppMonomiPark.SlimeRancher.Input.InputDeviceTracker>()) if (t && t.isActiveAndEnabled) { tr = t; break; }
            sb.Append($"\n  tracker device={(tr && tr.CurrentDevice != null ? tr.CurrentDevice.name : "none")} gamepadEnabled={(tr && tr._gamepadEnabled ? tr._gamepadEnabled.Value.ToString() : "?")}");
        }
        catch (Exception e) { sb.Append("\n  tracker err " + e.Message); }
        foreach (var asset in Resources.FindObjectsOfTypeAll<UnityEngine.InputSystem.InputActionAsset>())
        {
            if (!asset) continue;
            foreach (var m in asset.actionMaps)
            {
                if (m == null || !m.enabled) continue;
                sb.Append($"\n  map {asset.name}/{m.name} ENABLED");
                foreach (var act in m.actions)
                {
                    if (act == null) continue;
                    var n = act.name;
                    if (n != "Submit" && n != "Menu Down" && n != "Cancel" && n != "Unmenu" && n != "Jump" && n != "Move" && n != "Interact") continue;
                    string ctl = ""; try { foreach (var cc in act.controls) ctl += cc.path + ","; } catch (Exception e) { ctl = "err " + e.GetType().Name; }
                    sb.Append($"\n    {n}: enabled={act.enabled} phase={act.phase} controls=[{ctl}]");
                }
            }
        }
        return sb.ToString();
    }

    /// (Ally diagnosis) what the game actually receives: gamepad buttons and keyboard keys pressed this frame.
    void LogPresses()
    {
        try
        {
            var sb = new StringBuilder();
            foreach (var g in UnityEngine.InputSystem.Gamepad.all)
                foreach (var c in g.allControls)
                {
                    var b = c.TryCast<UnityEngine.InputSystem.Controls.ButtonControl>();
                    if (b != null && b.wasPressedThisFrame) sb.Append($" pad:{b.name}");
                }
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb != null) foreach (var k in kb.allKeys) if (k != null && k.wasPressedThisFrame) sb.Append($" key:{k.name}");
            var ms = UnityEngine.InputSystem.Mouse.current;
            if (ms != null && (ms.leftButton.wasPressedThisFrame || ms.rightButton.wasPressedThisFrame)) sb.Append(" mouse:click");
            if (sb.Length > 0) LoggerInstance.Msg("pressed:" + sb);
        }
        catch (Exception e) { if (!hadPressError) { hadPressError = true; LoggerInstance.Warning("presses: " + e.Message); } }
    }
    bool hadPressError;
    double nextMaps;

    /// (Ally diagnosis) each input action map: enabled, binding mask (control scheme), device limit.
    void LogActionMaps()
    {
        var sb = new StringBuilder();
        foreach (var asset in Resources.FindObjectsOfTypeAll<UnityEngine.InputSystem.InputActionAsset>())
        {
            if (!asset) continue;
            string am = "?"; try { var bm = asset.bindingMask; am = bm.HasValue ? (bm.Value.groups ?? bm.Value.path ?? "set") : "none"; } catch (Exception e) { am = "err " + e.GetType().Name; }
            sb.Append($"\n  asset '{asset.name}' mask={am}");
            try
            {
                foreach (var m in asset.actionMaps)
                {
                    if (m == null) continue;
                    string mm = "?"; try { var bm = m.bindingMask; mm = bm.HasValue ? (bm.Value.groups ?? bm.Value.path ?? "set") : "none"; } catch (Exception e) { mm = "err " + e.GetType().Name; }
                    string dv = "?"; try { var d = m.devices; dv = d.HasValue ? d.Value.Count + " devs" : "all"; } catch (Exception e) { dv = "err " + e.GetType().Name; }
                    sb.Append($"\n    map '{m.name}' {(m.enabled ? "ENABLED" : "off")} actions={m.actions.Count}");
                }
            }
            catch (Exception e) { sb.Append(" maps err " + e.Message); }
        }
        LoggerInstance.Msg("action maps:" + sb);
    }

    bool cleanedMap;
    void Tick()
    {
        double now = NowMs;
        if (!cleanedMap) { cleanedMap = true; try { MapState.Despawn(); } catch { } }   // a hidden map copy left by an older build
        if (now >= nextCfgCheck) { nextCfgCheck = now + 1000; LoadCfg(false); KeepControllers(); if (cfg.padGuard) PadAlert.Watch(); }
        if (cfg.forceGamepad && now >= nextForce) { nextForce = now + 250; ForceGamepad(); }
        if (cfg.forceGamepad) LogPresses();
        if (cfg.forceGamepad && now >= nextMaps) { nextMaps = now + 30000; try { LogActionMaps(); } catch (Exception e) { LoggerInstance.Warning("maps: " + e.Message); } }
        GameAssets.Pump();
        if (now >= nextCmdCheck) { nextCmdCheck = now + 1000; CheckCmdFile(); if (cfg.padGuard != PadGuardOn || (cfg.padGuard && padHarmony == null)) SetupPadGuard();
            if (cfg.role != "remote" && cfg.keepIsland != KeepIsland.On) { if (cfg.keepIsland) { KeepIsland.Drones = () => pilots.Where(q => q.HasDrone).Select(q => q.drone.pos).ToList(); KeepIsland.Setup(); } else KeepIsland.Remove(); } }
        if (PadGuardOn) TrackRealKbm();
        TickInputCount(now);
        TickPings(now);
        RtLab.Tick(PingCam);
        Standalone.Tick();
        if (cfg.role == "remote") { TickRemote(now); return; }

        foreach (var p in pilots) lock (p.statLock) { p.sFrameMs += Time.unscaledDeltaTime * 1000.0; p.sFrames++; }
        if (now >= nextStat) { nextStat = now + 1000; foreach (var p in pilots) FlushStats(p); }

        // the player camera switches off while the map (or other full-screen UI) is open: keep it, it's still "in the world".
        // Only look again when it's gone (scene change) or another camera has become the main one.
        // keep the player's camera even while it's switched off (map open); look again when it's gone or we're on a
        // stand-in (menu / loading-screen camera) and the player's camera may be back
        if (!srcCam || (srcCam.name != "PlayerCameraKCC" && now >= nextFind)) { nextFind = now + 500; FindSource(); }

        if (InWorld)
        {
            int cap0 = Powers.Capacity;
            Powers.Refresh();
            if (Powers.Capacity != cap0) foreach (var p in pilots) p.vac.version++;   // phones redraw the tank with the new size
        }
        bool anyDrone = false;
        bool worldReady = WorldReady(now);
        if (InWorld && now >= nextRegionWatch) { nextRegionWatch = now + 1000; WatchRegions(); }
        foreach (var p in pilots)
        {
            bool active = IsActiveSlot(p);
            bool connected;
            lock (clientLock) connected = p.client != null && p.client.Alive;
            if (connected) p.lastSeen = now;
            // a drone exists while in world and its kid is connected (or only just dropped: page reload, Wi-Fi blip)
            if (p.drone != null && !p.drone.root) { p.drone.Destroy(); p.drone = null; LoggerInstance.Msg(p.Name + " was destroyed by a scene change: cleaned up"); }
            bool want = active && cfg.enabled && cfg.drone && (worldReady || cfg.keepIsland && p.HasDrone && (SceneLoading || KeepIsland.Kept.Count > 0)) && p.lastSeen > 0 && now - p.lastSeen < Math.Max(3, cfg.despawnSec) * 1000.0;
            if (want && !p.HasDrone) SpawnDrone(p);
            if (p.goHome && p.HasDrone) { p.goHome = false; p.DestroyDrone(); SpawnDrone(p); }
            var tp = p.teleport;
            if (tp != null && p.HasDrone)
            {
                p.teleport = null; p.drone.pos = new Vector3(tp[0], tp[1], tp[2]); p.drone.yaw = tp[3]; p.drone.vel = Vector3.zero;
                if (p.slime != null && p.slime.go) { var srb = p.slime.go.GetComponent<Rigidbody>(); if (srb) { srb.position = p.drone.pos; srb.velocity = Vector3.zero; } p.slime.go.transform.position = p.drone.pos; p.slime.camYaw = tp[3]; }
            }
            if (p.HasDrone && p.bodyWant != p.bodyHave) SwitchBody(p);
            if (!want && p.drone != null)
            {
                p.DestroyDrone(); LoggerInstance.Msg(p.Name + (worldReady ? " put away (phone gone)" : " put away (leaving the world / loading)"));
            }
            if (!want && p.cam) p.ReleaseCamera();
            if (!p.HasDrone) continue;
            anyDrone = true;
            TickPilot(p, now, connected);
            var picon = p.slime != null && p.slime.def ? p.slime.def.Icon : null;
            p.drone.compass.Set(p.drone.root, p.DisplayName, Pilot.ParseLook(p.look).b, picon);
            if (srcCam) p.drone.compass.Tick(p.slime != null ? p.slime.Pos : p.drone.pos, srcCam.transform.position);
            // the kid's name floating over their drone / slime, for the players
            try
            {
                var over = p.slime != null && p.slime.go ? p.slime.Pos + Vector3.up * (0.9f * p.slime.Scale + 0.5f) : p.drone.pos + Vector3.up * 0.8f;
                p.tag.Set(p.DisplayName, Pilot.ParseLook(p.look).b, over, srcCam);
            }
            catch (Exception e) { if (!hadTagError) { hadTagError = true; LoggerInstance.Warning("tag: " + e.Message); } }
        }
        if (anyDrone && cfg.selfAvatar && srcCam) self.Tick(srcCam); else self.Destroy();
        if (InWorld)
            MapMarkers.Tick(pilots.Where(p => p.HasDrone).Select(p => new MapMarkers.Entry
            {
                key = "d" + (p.idx + 1), name = p.DisplayName, color = Pilot.ParseLook(p.look).b, pos = p.slime != null ? p.slime.Pos : p.drone.pos, yaw = p.drone.yaw,
                icon = p.slime != null && p.slime.def ? p.slime.def.Icon : null,
            }).Concat(Pings.MapEntries()).ToList());
        if (now >= nextMapFeed) { nextMapFeed = now + 400; SendMapFeed(); }
        // the player's money, so the drone screen can show it going up
        if (worldReady && now >= nextMoney)
        {
            nextMoney = now + 300; int m0 = Money.Amount; Money.Refresh();
            if (Money.Amount >= 0 && (Money.Amount != m0 || now >= nextMoneyMsg))
            {
                nextMoneyMsg = now + 3000;
                lock (clientLock) foreach (var p in pilots) if (p.client != null && p.client.Alive) p.client.EnqueueText("money " + Money.Amount);
            }
        }
        // tell phones what the game is doing, so they can show a travel/loading screen instead of a frozen picture
        {
            string w = worldReady ? "ok" : (SceneLoading || InWorld) ? "loading" : "menu";
            if (w != worldState || now >= nextWorldMsg)
            {
                worldState = w; nextWorldMsg = now + 1000;
                lock (clientLock) foreach (var p in pilots) if (p.client != null && p.client.Alive) p.client.EnqueueText("world " + w);
            }
        }
        if (now >= nextPose) { nextPose = now + 33; BroadcastPose(); }
        if (now >= nextDebug && now - debugAsked < 5000) { nextDebug = now + 500; BuildDebug(now); }

        if (cfg.mode.StartsWith("async")) PollAsync(false);
        int streaming = 0;
        lock (clientLock) foreach (var p in Active) if (p.HasDrone && p.client != null && p.client.Alive) streaming++;
        streamFps = streaming > 1 ? Math.Min(cfg.fps, cfg.fpsShared) : cfg.fps;
        foreach (var p in Active) ScheduleCapture(p, now);
    }

    bool hadSeenError, hadPortalError, hadVolErr, hadTagError;
    static string JsonEsc(string s) => (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "");

    // ---------- slime mode ----------
    void SwitchBody(Pilot p)
    {
        var want = p.bodyWant; var d = p.drone;
        try { p.slime?.Destroy(); } catch { }
        p.slime = null;
        if (want != "drone")
        {
            var def = SlimeBody.Find(want);
            if (def && SlimeBody.Known(def))
            {
                SlimeBody.Patch();
                // no ground under the drone (over the sea, off an edge): the slime would just fall forever, start it at
                // the farm / the host's island teleporter instead
                if (!GroundBelow(d.pos + Quaternion.Euler(0, d.yaw, 0) * Vector3.forward * 2f)) PlaceAtStart(p, "moved to land for the slime");
                var at = d.pos + Quaternion.Euler(0, d.yaw, 0) * Vector3.forward * 2f;
                p.slime = SlimeBody.Spawn(def, at, d.yaw);
            }
            if (p.slime == null) { LoggerInstance.Msg($"{p.Name}: can't be {want}"); want = "drone"; p.bodyWant = "drone"; }
        }
        p.bodyHave = want; p.statsSent = -1;
        d.SetHidden(p.slime != null); if (p.slime == null) d.pitch = 6f;
        if (p.slime == null) d.vel = Vector3.zero;
        LoggerInstance.Msg($"{p.Name} is now {(p.slime != null ? p.slime.def.name + " slime" : "the drone")}");
    }

    bool TickSlime(Pilot p, DroneInput inp, bool stale)
    {
        var d = p.drone; var sl = p.slime;
        float dyaw, dp; lock (p.camLock) { dyaw = p.camDyaw; dp = p.camDpitch; p.camDyaw = p.camDpitch = 0; }
        while (p.actRequests > 0) { p.actRequests--; sl.Act(); }
        // taps pick food to eat (the drone's vac is off in slime mode)
        while (p.vac.taps.TryDequeue(out var tap)) p.vac.replies.Enqueue("tap " + SlimeTap(sl, tap.o, tap.d));
        bool alive;
        Vector3 camPos; float camYaw;
        try { alive = sl.Tick(inp, stale, dyaw, dp, Math.Min(Time.deltaTime, 0.1f), out camPos, out camYaw); }
        catch (Exception e) { LoggerInstance.Warning("slime tick: " + e.Message); alive = sl.go; camPos = d.pos; camYaw = d.yaw; }
        // fell off the world (into the sea where nothing catches it): it would keep falling forever, never counted as lost
        string forcedWhy = null;
        if (alive && sl.go && sl.go.transform.position.y < FellOutY)
        {
            forcedWhy = "Fell into the sea!";
            try { sl.Destroy(); } catch { }
            alive = false;
        }
        if (!alive)
        {
            var why = forcedWhy ?? sl.DeathReason();
            LoggerInstance.Msg($"{p.Name}'s slime is gone: {why} ({sl.lastLoss}) - back to the picker");
            p.slime = null; p.bodyHave = p.bodyWant = "drone"; d.SetHidden(false); d.pitch = 6f;
            PlaceAtStart(p, "back as the drone");
            WsClient c; lock (clientLock) c = p.client; c?.EnqueueText("bodylost {\"why\":\"" + JsonEsc(why) + "\",\"stats\":" + sl.StatsJson() + "}");
            return false;
        }
        if (sl.statsVersion != p.statsSent) { p.statsSent = sl.statsVersion; WsClient sc; lock (clientLock) sc = p.client; sc?.EnqueueText("stats " + sl.StatsJson()); }
        if (sl.go) { d.pos = camPos; d.yaw = camYaw; d.vel = Vector3.zero; d.yawRate = 0; d.pitch = sl.camPitch; d.root.transform.SetPositionAndRotation(camPos, Quaternion.Euler(0, camYaw, 0)); }
        return true;
    }

    /// What did the kid tap? The nearest thing near the ray that is an Identifiable (food, plorts).
    static string SlimeTap(SlimeBody sl, Vector3 o, Vector3 dir)
    {
        dir.Normalize();
        float block = 30f;
        foreach (var h in Physics.RaycastAll(o, dir, 30f, ~0, QueryTriggerInteraction.Ignore))
            if (h.distance > 0.6f && h.distance < block && !h.collider.GetComponentInParent<Il2Cpp.Identifiable>()) block = h.distance;
        GameObject best = null; float bestOff = 1e9f; var seen = new HashSet<IntPtr>();
        for (float t = 0.6f; t <= Math.Min(30f, block + 2.5f); t += 1f)
            foreach (var c in Physics.OverlapSphere(o + dir * t, 1.3f, ~0, QueryTriggerInteraction.Ignore))
            {
                var idc = c ? c.GetComponentInParent<Il2Cpp.Identifiable>() : null;
                if (!idc || !seen.Add(idc.Pointer) || (sl.go && idc.gameObject.Pointer == sl.go.Pointer)) continue;
                var rel = idc.transform.position - o; float off = Vector3.Cross(dir, rel).magnitude;
                if (Vector3.Dot(rel, dir) < 0.6f || off > 1.3f || off >= bestOff) continue;
                best = idc.gameObject; bestOff = off;
            }
        return best ? sl.WantEat(best) : "miss";
    }

    void TickPilot(Pilot p, double now, bool connected)
    {
        var d = p.drone;
        DroneInput inp; lock (p.inputLock) inp = p.input;
        bool stale = !connected || now - inp.atMs > 600;
        if (p.slime != null) { if (!TickSlime(p, inp, stale)) return; }
        else d.Tick(Math.Min(Time.unscaledDeltaTime, 0.1f), inp, stale, srcCam ? srcCam.transform.position : d.pos, cfg);   // keeps flying if the game pauses time (map open)
        d.TickRegions();
        if (cfg.loadAround != (d.loader != null) && now >= p.nextLoaderTry)
        {
            p.nextLoaderTry = now + 2000;   // the player's RegionLoader can be missing for a moment; don't retry every frame
            LoggerInstance.Msg(p.Name + ": " + (cfg.loadAround ? d.AttachLoader() : d.DetachLoader()));
        }
        if (p.slime == null) try { p.vac.Tick(d, Time.deltaTime, inp.vac && !stale); }
        catch (Exception e) { if (!p.hadVacError) { p.hadVacError = true; LoggerInstance.Error(p.Name + " vac: " + e); } }
        d.SetFill(p.vac.Fill, p.vac.color, p.vac.sucking);
        if (now >= p.nextPortal)
        {
            // fly into a portal / teleporter pad and come out the other end, like the player
            p.nextPortal = now + 100;
            Portals.Result pr = Portals.Result.None; Vector3 pto = default; float pyaw = 0; string pname = null;
            try { pr = Portals.Check(p.slime != null ? p.slime.Pos : d.pos, p.slime != null ? p.slime.go : d.root, out pto, out pyaw, out pname); } catch (Exception e) { if (!hadPortalError) { hadPortalError = true; LoggerInstance.Warning("portal: " + e.Message); } }
            if (pr == Portals.Result.None) { p.portalLock = false; p.outsidePos = p.slime != null ? p.slime.Pos : d.pos; }
            else if (!p.portalLock)
            {
                p.portalLock = true;
                WsClient pcl; lock (clientLock) pcl = p.client;
                if (pr == Portals.Result.Warped)
                {
                    p.teleport = new[] { pto.x, pto.y, pto.z, pyaw };
                    LoggerInstance.Msg($"{p.Name} warped: {pname}");
                    pcl?.EnqueueText("portal ok");
                }
                else
                {
                    // the other island isn't loaded: bump back out of the portal
                    var away = p.outsidePos - d.pos; away.y = 0;
                    var back = p.outsidePos + (away.sqrMagnitude > 1e-4f ? away.normalized : -(Quaternion.Euler(0, d.yaw, 0) * Vector3.forward)) * 2f;
                    p.teleport = new[] { back.x, back.y, back.z, d.yaw };
                    if (now - p.lastFarMsg > 3000) { p.lastFarMsg = now; pcl?.EnqueueText("portal far"); }
                }
            }
        }
        if (p.lookApplied != p.lookVersion) { p.lookApplied = p.lookVersion; var (lb, lt, ll) = Pilot.ParseLook(p.look); d.SetLook(lb, lt, ll); }
        WsClient cl; lock (clientLock) cl = p.client;
        if (cl != null && (p.lookVersion != p.lookSentVersion || cl != p.lookSentTo)) { p.lookSentVersion = p.lookVersion; p.lookSentTo = cl; cl.EnqueueText("look " + p.look); }
        {
            var bi = p.slime != null && p.slime.go
                ? "{\"id\":\"" + JsonEsc(p.slime.def.name) + "\",\"name\":\"" + JsonEsc(SafeName(p.slime.def)) + "\",\"fly\":" + (p.slime.flies ? "true" : "false") + ",\"act\":" + (p.slime.actName == null ? "null" : "\"" + JsonEsc(p.slime.actName) + "\"") + "}"
                : "{\"id\":\"drone\"}";
            if (cl != null && (bi != p.bodySent || cl != p.bodySentTo)) { p.bodySent = bi; p.bodySentTo = cl; cl.EnqueueText("pagever " + PageVer()); cl.EnqueueText("bodyinfo " + bi); }
        }
        if (cl != null && (p.vac.version != p.slotSentVersion || cl != p.slotSentTo))
        {
            p.slotSentVersion = p.vac.version; p.slotSentTo = cl;
            cl.EnqueueText(p.vac.SlotMsg());
            p.aimSent = !p.vac.aim;
        }
        while (p.vac.replies.TryDequeue(out var rep)) cl?.EnqueueText(rep);
        if (cl != null && p.vac.aim != p.aimSent) { p.aimSent = p.vac.aim; cl.EnqueueText(p.vac.aim ? "aim 1" : "aim 0"); }
        if (cl != null && p.cam && now >= p.nextSeen)
        {
            p.nextSeen = now + 200;
            string msg = "seen";
            try
            {
                var li = LookInfo.At(p.cam, p.slime != null && p.slime.go ? p.slime.go : d.root);
                if (li is { } x)
                    msg = "seen {\"n\":\"" + JsonEsc(x.name) + "\",\"i\":\"" + JsonEsc(x.info) + "\",\"icon\":\"" + JsonEsc(x.icon) + "\",\"c\":\"" + Drone.Hex(x.color) + "\"}";
            }
            catch (Exception e) { if (!hadSeenError) { hadSeenError = true; LoggerInstance.Warning("seen: " + e.Message); } }
            if (msg != p.seenSent || cl != p.seenSentTo) { p.seenSent = msg; p.seenSentTo = cl; cl.EnqueueText(msg); }
        }
    }

    void BuildDebug(double now)
    {
        var sb = new StringBuilder();
        sb.Append($"cam={(srcCam ? srcCam.transform.position.ToString() + " " + srcCam.name : "none")}\n{Perf(now)}\n");
        try { var td = Il2Cpp.SceneContext.Instance ? Il2Cpp.SceneContext.Instance.TimeDirector : null; if (td) sb.Append($"game time: day {td.CurrDay()} hour {td.CurrHour():F2} (secs/day {td.SecsPerGameDay})\n"); } catch { }
        sb.Append("powers: " + Powers.Info + "\n");
        sb.Append("map feed: " + (lastMapMsg.Length > 600 ? lastMapMsg[..600] : lastMapMsg) + "\n");
        sb.Append("map markers: " + MapMarkers.Status + "\n");
        if (srcCam) { var hid = new List<string>(); for (int i = 0; i < 32; i++) if ((srcCam.cullingMask & (1 << i)) == 0 && LayerMask.LayerToName(i) != "") hid.Add(i + ":" + LayerMask.LayerToName(i)); sb.Append("player cam hides layers " + string.Join(", ", hid) + "\n"); }
        foreach (var p in pilots)
        {
            bool conn; string who;
            lock (clientLock) { conn = p.client != null && p.client.Alive; who = conn ? (p.client.IsBot ? "bot" : "phone") + " " + p.client.Remote : "nobody"; }
            sb.Append($"{p.Name}: flown by {who} (id {p.phoneId ?? "-"}), look {p.look}\n");
            if (!p.HasDrone) { sb.Append("  no drone\n"); continue; }
            var v = p.vac;
            sb.Append($"  drone={p.drone.pos} yaw {p.drone.yaw:F0} hit {p.drone.lastHit} {p.drone.LoaderInfo()}\n");
            sb.Append($"  vac: {v.count}/{DroneVac.Max} {v.typeName} held={v.heldName} sucking={v.sucking} {v.diag}\n"); sb.Append($"  body want={p.bodyWant} have={p.bodyHave} slime={(p.slime != null ? p.slime.Info() : "-")}\n");            sb.Append($"  compass {p.drone.compass.Where}\n");
            sb.Append($"  stream {p.curW}x{p.curH} q{p.effQ} abr {p.abrLevel} at {streamFps} fps\n");
            sb.Append($"  {p.seenSent}\n");
            sb.Append(Wildlife(p)).Append('\n');
        }
        if (srcCam)
        {
            var vs = UnityEngine.Object.FindObjectsOfType<Il2CppMonomiPark.SlimeRancher.Vacuumable>()
                .Select(v => (v, d: (v.transform.position - srcCam.transform.position).magnitude)).OrderBy(x => x.d).Take(8);
            foreach (var (v, d) in vs)
            {
                var id = v.GetComponent<Il2Cpp.Identifiable>();
                sb.Append($"  item {(id && id.identType != null ? id.identType.name : v.name)} size={v.Size} d={d:F1} at {v.transform.position}\n");
            }
        }
        if (path_full) sb.Append(self.Debug());
        debugInfo = sb.ToString();
    }

    int streamFps = 30;
    void ScheduleCapture(Pilot p, double now)
    {
        bool connected;
        lock (clientLock) connected = p.client != null && p.client.Alive;
        if (!cfg.enabled || !connected || !p.HasDrone) { if (p.cam) p.cam.enabled = false; return; }
        if (!EnsureCamera(p)) return;
        var cam = p.cam;
        cam.enabled = cfg.mode != "asyncrender";
        cam.fieldOfView = cfg.fov;
        cam.nearClipPlane = 0.05f;
        cam.farClipPlane = srcCam ? srcCam.farClipPlane : 1000f;
        if (srcCam) cam.cullingMask = cfg.copyMask ? srcCam.cullingMask : -1;   // skip the layers the player's camera skips (slime effect shells etc.)
        cam.transform.SetPositionAndRotation(p.drone.CamPos, p.drone.CamRot);
        // light the drone's view with the player's lighting volume: HDRP keeps one shared sky/ambient state, and a drone
        // camera in another volume (e.g. the Conservatory dome) left its ambient light on the player's next frame (flicker)
        if (cfg.shareVolume && srcCam)
            try
            {
                var hd = cam.GetComponent<UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData>() ?? cam.gameObject.AddComponent<UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData>();
                var shd = srcCam.GetComponent<UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData>();
                if (hd.volumeAnchorOverride != srcCam.transform) hd.volumeAnchorOverride = srcCam.transform;
                if (shd && hd.volumeLayerMask != shd.volumeLayerMask) hd.volumeLayerMask = shd.volumeLayerMask;
            }
            catch (Exception e) { if (!hadVolErr) { hadVolErr = true; LoggerInstance.Warning("drone volume: " + e.Message); } }
        else
            try { var hd = cam.GetComponent<UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData>(); if (hd && hd.volumeAnchorOverride) hd.volumeAnchorOverride = null; } catch { }
        if (cfg.mode == "cam") return;
        double period = 1000.0 / Math.Max(1, streamFps);
        // schedule on the frame clock; when a capture lands late (game frames don't divide 1/fps), pose the camera
        // where the drone was at the ideal instant so every streamed frame is an evenly spaced step of motion
        double gnow = Time.unscaledTimeAsDouble * 1000.0;
        if (gnow < p.lastCapture) return;                    // lastCapture = next deadline (frame clock, ms)
        double lag = gnow - p.lastCapture;
        if (lag > period) lag = 0;                          // fell far behind (hitch / first frame): just resync
        p.captureCt = gnow - lag;
        if (lag > 0)
        {
            var d = p.drone;
            float back = (float)(lag / 1000.0) * Time.timeScale;
            var yb = d.yaw - d.yawRate * back;
            cam.transform.SetPositionAndRotation(d.CamPosAt(d.pos - d.vel * back, yb), d.CamRotAt(yb));
        }
        if (p.inflight.Count >= cfg.maxInFlight) { lock (p.statLock) p.sSkipped++; return; }
        p.lastCapture = Math.Max(p.lastCapture + period, gnow - period * 0.5);
        p.wantAsync = true;
    }

    double nextFind;
    void FindSource()
    {
        var was = srcCam;
        srcCam = null;
        // the player's own camera first (even switched off, e.g. while the map is open), else whatever is on screen
        foreach (var c in Resources.FindObjectsOfTypeAll<Camera>())
            if (c && c.name == "PlayerCameraKCC" && c.gameObject.scene.isLoaded) { srcCam = c; break; }
        if (!srcCam) srcCam = Camera.main;
        if (!srcCam)
            foreach (var c in Camera.allCameras)
                if (c.targetTexture == null && !pilots.Any(p => p.cam == c)) { srcCam = c; break; }
        if (srcCam && srcCam != was) LoggerInstance.Msg("source camera: " + srcCam.name);
    }

    void SpawnDrone(Pilot p)
    {
        var st = srcCam.transform;
        var fwd = Vector3.ProjectOnPlane(st.forward, Vector3.up).normalized;
        if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
        var right = Vector3.Cross(Vector3.up, fwd);
        var (lb, lt, ll) = Pilot.ParseLook(p.look);
        p.drone = Drone.Build("KidDrone" + (p.idx + 1), lb, lt, ll);
        p.lookApplied = p.lookVersion;
        p.portalLock = true;   // never warp through a teleporter the drone appeared inside; it has to fly out first
        if (cfg.loadAround) try { LoggerInstance.Msg(p.Name + ": " + p.drone.AttachLoader()); } catch (Exception e) { LoggerInstance.Warning("region loader: " + e.Message); }
        PlaceAtStart(p, "spawned");
        p.drone.Tick(0.016f, default, true, st.position, cfg);
    }

    /// Where a kid starts (new drone, "fly home", and after their slime is lost): the farm when the host is on the ranch
    /// side of the world; otherwise the teleporter nearest the host on the island they're on; failing both, beside the
    /// host. Never where they were lost (a slime that fell in the sea used to come back in the sea, again and again).
    void PlaceAtStart(Pilot p, string why)
    {
        var d = p.drone; var st = srcCam.transform;
        var fwd = Vector3.ProjectOnPlane(st.forward, Vector3.up).normalized;
        if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
        var right = Vector3.Cross(Vector3.up, fwd);
        string where;
        if (FarmPoint(out var farm))
        {
            d.pos = farm + Vector3.up * 2f + Vector3.right * ((p.idx - 1) * 1.2f);
            d.yaw = 0; where = "the farm";
        }
        else if (IslandTeleporter(st.position, out var tp, out var tpName))
        {
            d.pos = tp + Vector3.up * 2f + Vector3.right * ((p.idx - 1) * 1.2f);
            d.yaw = Quaternion.LookRotation(st.position - tp).eulerAngles.y; where = "teleporter " + tpName;
        }
        else
        {
            d.pos = st.position + fwd * 3f + right * (p.idx == 0 ? -0.9f : 0.9f) + Vector3.up * 0.5f;
            d.yaw = Quaternion.LookRotation(-fwd).eulerAngles.y; // face the player
            where = "next to the host";
        }
        d.vel = Vector3.zero;
        try { d.root.transform.SetPositionAndRotation(d.pos, Quaternion.Euler(0, d.yaw, 0)); } catch { }
        p.outsidePos = d.pos;
        p.portalLock = true;   // never warp through a teleporter the drone appeared inside; it has to fly out first
        LoggerInstance.Msg($"{p.Name} {why} at {where} {d.pos}");
    }

    const float FellOutY = -40f;   // below every island; only the open sea goes this deep

    /// Solid ground within 120 m straight down (not the bottomless sea).
    static bool GroundBelow(Vector3 from)
    {
        foreach (var h in Physics.RaycastAll(from + Vector3.up, Vector3.down, 120f, ~0, QueryTriggerInteraction.Ignore))
            if (h.collider && !h.collider.attachedRigidbody && h.point.y > FellOutY && !h.collider.gameObject.scene.name.StartsWith("ProxyZone")) return true;
        return false;
    }

    /// The teleporter on the host's island: the loaded teleporter pad nearest the host (within 600 m), settled on the
    /// floor a few metres off the pad so the drone doesn't start inside it.
    bool IslandTeleporter(Vector3 host, out Vector3 at, out string name)
    {
        at = default; name = null;
        try
        {
            float best = 600f;
            foreach (var n in UnityEngine.Object.FindObjectsOfType<Il2CppMonomiPark.SlimeRancher.World.Teleportation.TeleporterNode>())
            {
                if (!n || !n.gameObject.activeInHierarchy) continue;
                var dist = Vector3.Distance(n.transform.position, host);
                if (dist < best) { best = dist; at = n.transform.position; name = n.gameObject.name; }
            }
            if (name == null) return false;
            var off = Vector3.ProjectOnPlane(host - at, Vector3.up);
            at += (off.sqrMagnitude > 0.01f ? off.normalized : Vector3.forward) * 4f;
            var hits = new List<RaycastHit>(Physics.RaycastAll(at + Vector3.up * 6f, Vector3.down, 20f, ~0, QueryTriggerInteraction.Ignore));
            hits.Sort((a, b) => a.distance.CompareTo(b.distance));
            foreach (var h in hits) if (h.collider && !h.collider.gameObject.scene.name.StartsWith("ProxyZone")) { at = h.point; break; }
            return true;
        }
        catch (Exception e) { LoggerInstance.Warning("island teleporter: " + e.Message); }
        return false;
    }

    /// The farm: the ranch wake-up spot from the game's teleport network, if that part of the world is loaded.
    bool loggedFarm;
    bool FarmPoint(out Vector3 at)
    {
        at = default;
        try
        {
            var net = UnityEngine.Object.FindObjectOfType<Il2CppMonomiPark.SlimeRancher.World.Teleportation.TeleportNetwork>();
            Vector3 w = net ? net.GetDefaultWakeUpPosition() : cfg.farm;
            if (w == Vector3.zero) w = cfg.farm;
            if (!loggedFarm) { loggedFarm = true; LoggerInstance.Msg($"farm: wake-up point {w} (config {cfg.farm})"); }
            // the ranch has to be part of the world the player is in (Conservatory + Fields); the drone's own region
            // loader brings it up to full detail, so far away is fine. On another island it isn't there at all.
            if (!UnityEngine.SceneManagement.SceneManager.GetSceneByName("zoneConservatory").isLoaded) return false;
            at = w;
            var hits = new List<RaycastHit>(Physics.RaycastAll(w + Vector3.up * 2.5f, Vector3.down, 12f, ~0, QueryTriggerInteraction.Ignore));   // settle on the floor when it's loaded
            hits.Sort((a, b) => a.distance.CompareTo(b.distance));
            foreach (var h in hits) if (h.collider && !h.collider.gameObject.scene.name.StartsWith("ProxyZone")) { at = h.point; break; }
            return true;
        }
        catch (Exception e) { LoggerInstance.Warning("farm point: " + e.Message); }
        return false;
    }

    Pend MakePend(Pilot p, bool main)
    {
        uint seq; lock (p.inputLock) seq = p.input.seq;
        var t = p.cam.transform;
        return new Pend
        {
            pilot = p,
            id = ++frameId, seq = seq, t0 = NowMs, w = p.curW, h = p.curH, frame = Time.frameCount, main = main,
            yaw = t.eulerAngles.y,
            x = t.position.x, y = t.position.y, z = t.position.z, fov = p.cam.fieldOfView,
            pitch = t.eulerAngles.x > 180 ? t.eulerAngles.x - 360 : t.eulerAngles.x,
            ct = (uint)((long)((main ? Time.unscaledTimeAsDouble * 1000.0 : p.captureCt) * 10.0) & 0xFFFFFFFF),
        };
    }

    // ---------------- capture ----------------
    readonly List<Pend> pending = new();

    System.Collections.IEnumerator EndOfFrameLoop()
    {
        while (!stopping)
        {
            yield return new WaitForEndOfFrame();
            try { EndOfFrame(); }
            catch (Exception e) { if (!hadError) { hadError = true; LoggerInstance.Error("eof: " + e); } }
        }
    }

    void EndOfFrame()
    {
        if (cfg.complete) PollAsync(true);
        if (snapMain && srcCam)
        {
            // the player's own view, rendered with any drone camera that exists
            var p = pilots.FirstOrDefault(x => x.cam && x.rt);
            if (p != null)
            {
                snapMain = false;
                var cam = p.cam;
                var (pp, pr, pf) = (cam.transform.position, cam.transform.rotation, cam.fieldOfView);
                cam.transform.SetPositionAndRotation(srcCam.transform.position, srcCam.transform.rotation);
                cam.fieldOfView = srcCam.fieldOfView;
                cam.Render();
                var q = MakePend(p, true);
                q.req = AsyncGPUReadback.Request(p.rt, 0, TextureFormat.RGBA32, null);
                pending.Add(q);
                cam.transform.SetPositionAndRotation(pp, pr);
                cam.fieldOfView = pf;
            }
        }
        foreach (var p in pilots)
        {
            if (!p.wantAsync || !p.cam || !p.rt) continue;
            p.wantAsync = false;
            double t0 = NowMs;
            if (cfg.mode == "asyncrender") { self.BeginRender(srcCam); HideTags(true); WorldTag.HideAll(true); try { p.cam.Render(); } finally { WorldTag.HideAll(false); HideTags(false); self.EndRender(); } }
            var q = MakePend(p, false);
            q.t0 = t0;
            q.req = AsyncGPUReadback.Request(p.rt, 0, TextureFormat.RGBA32, null);
            p.inflight[q.id] = (t0, 0);
            pending.Add(q);
            lock (p.statLock) { p.sSent++; p.sCapture += NowMs - t0; }
        }
    }

    void PollAsync(bool force)
    {
        for (int i = 0; i < pending.Count; i++)
        {
            var p = pending[i];
            var pl = p.pilot;
            if (!p.req.done)
            {
                if (!force || p.frame >= Time.frameCount) continue;
                double ws = NowMs;
                p.req.WaitForCompletion();
                lock (pl.statLock) pl.sStall += NowMs - ws;
            }
            pending.RemoveAt(i--);
            if (p.req.hasError) { pl.inflight.TryRemove(p.id, out _); lock (pl.statLock) pl.sErr++; continue; }
            double t0 = NowMs;
            var ptr = p.req.GetDataRaw(0);
            var rgba = new byte[p.w * p.h * 4];
            System.Runtime.InteropServices.Marshal.Copy(ptr, rgba, 0, rgba.Length);
            double t1 = NowMs;
            encodeQ.Add((p, rgba, 4, t1));
            if (!p.main) lock (pl.statLock) { pl.sCapture += t1 - t0; pl.sGpuWait += t0 - p.t0; }
        }
    }

    readonly BlockingCollection<(Pend p, byte[] px, int bpp, double t1)> encodeQ = new(8);
    void EncodeLoop()
    {
        var encs = new Dictionary<int, JpegEncoder>();
        var encMain = new JpegEncoder();
        foreach (var f in encodeQ.GetConsumingEnumerable())
        {
            try
            {
                var p = f.p;
                if (p.main)
                {
                    LastMainJpeg = encMain.Encode(f.px, p.w, p.h, 85, true, f.bpp);
                    mainVersion++;
                    continue;
                }
                var pl = p.pilot;
                if (!encs.TryGetValue(pl.idx, out var enc)) encs[pl.idx] = enc = new JpegEncoder();
                double a = NowMs;
                var jpg = enc.Encode(f.px, p.w, p.h, pl.effQ, true, f.bpp);
                double b = NowMs;
                pl.LastJpeg = jpg;
                var payload = new byte[36 + jpg.Length];
                BitConverter.GetBytes(p.id).CopyTo(payload, 0);
                BitConverter.GetBytes(p.seq).CopyTo(payload, 4);
                BitConverter.GetBytes(p.yaw).CopyTo(payload, 8);
                BitConverter.GetBytes(p.x).CopyTo(payload, 12);
                BitConverter.GetBytes(p.y).CopyTo(payload, 16);
                BitConverter.GetBytes(p.z).CopyTo(payload, 20);
                BitConverter.GetBytes(p.fov).CopyTo(payload, 24);
                BitConverter.GetBytes(p.ct).CopyTo(payload, 28);
                BitConverter.GetBytes(p.pitch).CopyTo(payload, 32);
                Buffer.BlockCopy(jpg, 0, payload, 36, jpg.Length);
                WsClient c;
                lock (clientLock) c = pl.client;
                if (c == null || !c.Alive) { pl.inflight.TryRemove(p.id, out _); continue; }
                c.EnqueueBinary(p.id, payload);
                lock (pl.statLock) { pl.sEncode += b - a; pl.sBytes += jpg.Length; pl.sQueue += a - f.t1; }
            }
            catch (Exception e) { MelonLogger.Warning("encode: " + e.Message); }
        }
    }

    bool EnsureCamera(Pilot p)
    {
        if (!srcCam) return false;
        if (!p.cam)
        {
            var go = new GameObject("DroneCamCamera" + (p.idx + 1));
            UnityEngine.Object.DontDestroyOnLoad(go);
            p.cam = go.AddComponent<Camera>();
            p.curW = 0;
        }
        var (wantW, wantH, _) = Level(p);
        if (p.curW != wantW || p.curH != wantH || !p.rt)
        {
            p.curW = wantW; p.curH = wantH;
            if (p.rt) { p.cam.targetTexture = null; p.rt.Release(); UnityEngine.Object.Destroy(p.rt); }
            p.rt = new RenderTexture(p.curW, p.curH, 24, RenderTextureFormat.ARGB32);
            p.rt.hideFlags = HideFlags.HideAndDontSave;
            p.rt.Create();
            p.cam.targetTexture = p.rt;
            LoggerInstance.Msg($"{p.Name} render target {p.curW}x{p.curH}");
        }
        return true;
    }

    // ---------------- client messages ----------------
    internal void OnText(WsClient from, string msg)
    {
        if (msg.StartsWith("ping ")) { if (cfg.role != "remote") pingIn.Enqueue(msg); return; }
        var p = from.pilot;
        if (p == null) return;
        var parts = msg.Split(' ', 2);
        switch (parts[0])
        {
            case "ack":
            {
                var a = parts[1].Split(' ');
                if (!uint.TryParse(a[0], out var id) || !p.inflight.TryRemove(id, out var v)) return;
                double dec = a.Length > 1 ? double.Parse(a[1], CultureInfo.InvariantCulture) : 0;
                double now = NowMs;
                lock (p.statLock)
                {
                    p.sAcked++;
                    if (v.sent > 0) p.sRtt.Add(now - v.sent);
                    p.sAge.Add(now - v.capture);
                    p.sDecode.Add(dec);
                }
                break;
            }
            case "in":
            {
                var a = parts[1].Split(' ');
                var ni = new DroneInput
                {
                    seq = uint.Parse(a[0]),
                    x = Math.Clamp(float.Parse(a[1], CultureInfo.InvariantCulture), -1, 1),
                    y = Math.Clamp(float.Parse(a[2], CultureInfo.InvariantCulture), -1, 1),
                    lift = Math.Clamp(float.Parse(a[3], CultureInfo.InvariantCulture), -1, 1),
                    vac = a.Length > 4 && a[4] == "1",
                    atMs = NowMs,
                };
                lock (p.inputLock) if (ni.seq >= p.input.seq || ni.seq < 5) p.input = ni;
                break;
            }
            case "tap":
            {
                var a = parts[1].Split(' ');
                float F(int i) => float.Parse(a[i], CultureInfo.InvariantCulture);
                p.vac.taps.Enqueue((new Vector3(F(0), F(1), F(2)), new Vector3(F(3), F(4), F(5))));
                break;
            }
            case "shoot":
                p.vac.shootRequests++;
                break;
            case "body":
                if (parts.Length > 1) { var bw = new string(parts[1].Trim().Where(ch => char.IsLetterOrDigit(ch) || ch == '_').ToArray()); p.bodyWant = bw == "" ? "drone" : bw; }
                break;
            case "cam":
            {
                var a = (parts.Length > 1 ? parts[1] : "").Split(' ');
                if (a.Length >= 2 && float.TryParse(a[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var cx) && float.TryParse(a[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var cy))
                    lock (p.camLock) { p.camDyaw += cx; p.camDpitch += cy; }
                break;
            }
            case "act":
                p.actRequests++;
                break;
            case "dping":
                if (parts.Length > 1) kidPings.Enqueue((p, parts[1]));
                break;
            case "dmapping":
                if (parts.Length > 1) kidMapPings.Enqueue((p, parts[1]));
                break;
            case "tank":
                if (parts.Length > 1 && int.TryParse(parts[1].Trim(), out var ti)) p.vac.Select(ti);
                break;
            case "hello":
                p.SetIdentity(parts.Length > 1 ? parts[1] : "");
                break;
            case "goto":
                if (parts.Length > 1) gotoReq = Tuple.Create(p, parts[1].Trim());
                break;
            case "farm":
                farmReq = p;
                break;
            case "portal":
                {
                    var a = (parts.Length > 1 ? parts[1] : "").Split(' ');
                    if (a.Length >= 2 && float.TryParse(a[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var px) && float.TryParse(a[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var pz))
                        portalReq = Tuple.Create(p, px, pz);
                }
                break;
            case "look":
                p.SetLook(parts.Length > 1 ? parts[1] : "");
                break;
            case "cstats":
                p.LastClientStats = parts[1];
                try { File.AppendAllText(clientLogPath, $"{{\"t\":\"{DateTime.Now:HH:mm:ss}\",\"tag\":\"{cfg.tag}\",\"d\":{p.idx + 1},\"c\":{parts[1]}}}\n"); } catch { }
                break;
        }
    }

    internal void OnDisconnect(WsClient c)
    {
        lock (clientLock)
        {
            poseSubs.Remove(c);
            var p = c.pilot;
            if (p != null && p.client == c) { p.client = null; p.inflight.Clear(); }
        }
    }

    /// Which drone does this phone fly? Its own one from before if it has one, else a free one.
    /// A phone never kicks another phone off; a test bot never kicks a phone off. Null = all drones busy.
    Pilot Claim(WsClient ws, string phoneId)
    {
        lock (clientLock)
        {
            var act = Active.ToList();
            // test bots never take a drone a real phone owns (it would get repainted and its owner lost)
            bool Free(Pilot p) => (p.client == null || !p.client.Alive) && (!ws.IsBot || p.phoneId == null || p.ownerIsBot);
            if (!ws.IsBot) act = act.Where(x => x.idx < 2).ToList();                    // the bot slots are never a kid's
            else { var bs = act.Where(x => x.idx >= 2).ToList(); if (bs.Any(Free) || bs.Any(x => phoneId != null && x.phoneId == phoneId)) act = bs; }   // bots use their own slots first
            var p = act.FirstOrDefault(x => phoneId != null && x.phoneId == phoneId)   // same phone reconnecting
                 ?? act.FirstOrDefault(x => Free(x) && x.phoneId == null)              // never-used drone
                 ?? act.Where(Free).OrderBy(x => x.lastSeen).FirstOrDefault()           // the one idle longest
                 ?? (ws.IsBot ? null : act.FirstOrDefault(x => x.client.IsBot));        // a phone may bump a bot
            if (p == null) return null;
            var old = p.client;
            p.client = ws; p.SetOwner(phoneId); p.ownerIsBot = ws.IsBot; p.inflight.Clear(); p.lastSeen = NowMs;
            ws.pilot = p;
            if (old != null && old != ws) { old.pilot = null; if (!ws.IsBot) old.EnqueueText("replaced"); new Thread(() => { Thread.Sleep(300); old.Close(); }) { IsBackground = true }.Start(); }   // the other copy of the page stops retrying
            return p;
        }
    }

    static double Pct(List<double> l, double p)
    {
        if (l.Count == 0) return 0;
        var a = l.OrderBy(x => x).ToList();
        return a[Math.Min(a.Count - 1, (int)(p * a.Count))];
    }

    void FlushStats(Pilot p)
    {
        bool conn;
        lock (clientLock) conn = p.client != null && p.client.Alive;
        if (!conn && p.sSent == 0) { lock (p.statLock) { p.sFrames = 0; p.sFrameMs = 0; } return; }
        string line;
        lock (p.statLock)
        {
            var o = new
            {
                t = DateTime.Now.ToString("HH:mm:ss"),
                tag = cfg.tag,
                d = p.idx + 1,
                res = $"{p.curW}x{p.curH}",
                q = p.effQ,
                abr = p.abrLevel,
                mode = cfg.mode,
                cmpl = cfg.complete,
                conn,
                drone = p.HasDrone,
                sent = p.sSent,
                acked = p.sAcked,
                skipped = p.sSkipped,
                inflight = p.inflight.Count,
                kB = p.sSent > 0 ? Math.Round(p.sBytes / p.sSent / 1024, 1) : 0,
                mbps = Math.Round(p.sBytes * 8 / 1e6, 2),
                captureMs = p.sSent > 0 ? Math.Round(p.sCapture / p.sSent, 2) : 0,
                gpuWaitMs = p.sSent > 0 ? Math.Round(p.sGpuWait / p.sSent, 2) : 0,
                stallMs = Math.Round(p.sStall, 1),
                encodeMs = p.sSent > 0 ? Math.Round(p.sEncode / p.sSent, 2) : 0,
                errs = p.sErr,
                rttP50 = Math.Round(Pct(p.sRtt, .5), 1),
                rttP95 = Math.Round(Pct(p.sRtt, .95), 1),
                ageP50 = Math.Round(Pct(p.sAge, .5), 1),
                ageP95 = Math.Round(Pct(p.sAge, .95), 1),
                decodeP50 = Math.Round(Pct(p.sDecode, .5), 1),
                gameFps = p.sFrames > 0 ? Math.Round(1000.0 * p.sFrames / p.sFrameMs, 1) : 0,
            };
            line = JsonSerializer.Serialize(o);
            Adapt(p, conn, p.sSkipped, Pct(p.sRtt, .95), p.sSent);
            p.sSent = p.sAcked = p.sSkipped = p.sErr = 0; p.sCapture = p.sEncode = p.sBytes = p.sFrameMs = p.sQueue = p.sGpuWait = p.sStall = 0; p.sFrames = 0;
            p.sRtt.Clear(); p.sAge.Clear(); p.sDecode.Clear();
        }
        p.LastStats = line;
        try { File.AppendAllText(logPath, line + "\n"); } catch { }
        WsClient c;
        lock (clientLock) c = p.client;
        c?.EnqueueText("srv " + line);
    }

    // ---------------- adaptive quality ----------------
    // Wi-Fi dips show up as rising round trips and frames held back (too many unacked). Trade sharpness for
    // smoothness: step quality, then resolution, down fast; step back up slowly once the link is clean again.
    static readonly (float scale, int q)[] Levels = { (1f, 0), (1f, -13), (0.89f, -17), (0.78f, -21), (0.67f, -25) };
    (int w, int h, int q) Level(Pilot p)
    {
        int lv = cfg.abr ? p.abrLevel : 0;
        var (sc, dq) = Levels[lv];
        int w = (int)(cfg.width * sc) / 8 * 8, h = (int)(cfg.height * sc) / 8 * 8;
        p.effQ = Math.Clamp(cfg.quality + dq, 20, 95);
        return (w, h, p.effQ);
    }
    void Adapt(Pilot p, bool conn, int skipped, double rtt95, int sent)
    {
        if (!cfg.abr || !conn || sent + skipped == 0) { p.abrGood = 0; return; }
        double now = NowMs;
        bool bad = skipped >= 6 || rtt95 > 140;
        bool good = skipped == 0 && rtt95 < 70;
        if (bad && now >= p.abrHoldUntil && p.abrLevel < Levels.Length - 1)
        {
            p.abrLevel++; p.abrGood = 0; p.abrHoldUntil = now + 2000;
            LoggerInstance.Msg($"{p.Name} abr down -> {p.abrLevel} (skipped {skipped}, rtt95 {rtt95:F0})");
        }
        else if (good && ++p.abrGood >= 4 && p.abrLevel > 0)
        {
            p.abrLevel--; p.abrGood = 0; p.abrHoldUntil = now + 2000;
            LoggerInstance.Msg($"{p.Name} abr up -> {p.abrLevel}");
        }
        else if (!good) p.abrGood = 0;
        Level(p);
    }

    // ---------------- map: who is where (players + drones), and flying a drone to a player ----------------
    double nextMapFeed;
    volatile Tuple<Pilot, string> gotoReq;
    volatile Tuple<Pilot, float, float> portalReq;
    volatile Pilot farmReq; string lastMapMsg = "";                                   // fly back to the farm (the map's house)
    Vector3 farmCached; bool farmKnown; double nextFarmCheck;             // fly to an island portal on the map
    readonly object mapStateLock = new(); byte[] mapStateJson; double mapStateAt;
    string localName, localColor;

    /// Players on the map: this PC's player, plus everyone SR2MP shows (their NetworkPlayer objects).
    List<(string id, string name, string color, Vector3 pos, float yaw)> Players()
    {
        var list = new List<(string, string, string, Vector3, float)>();
        if (localName == null)
        {
            localName = "Player"; localColor = "e554dd";
            try
            {
                var cfgf = Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, "MelonPreferences.cfg");
                bool inSr = false;
                string[] lines; using (var fs = new FileStream(cfgf, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) lines = new StreamReader(fs).ReadToEnd().Split('\n');
                foreach (var line in lines)
                {
                    var t = line.Trim();
                    if (t.StartsWith("[")) { inSr = t == "[SR2MP]"; continue; }
                    if (!inSr) continue;
                    if (t.StartsWith("username =")) localName = t.Split('=', 2)[1].Trim().Trim('"');
                    if (t.StartsWith("username_color =")) localColor = t.Split('=', 2)[1].Trim().Trim('"').ToLowerInvariant();
                }
            }
            catch (Exception e) { LoggerInstance.Warning("map: player name: " + e.Message); }
            LoggerInstance.Msg($"map: this player is {localName} #{localColor}");
        }
        if (srcCam && InWorld) list.Add(("me", localName, localColor, srcCam.transform.position, srcCam.transform.eulerAngles.y));
        foreach (var c in UnityEngine.Object.FindObjectsOfType<MonoBehaviour>())
        {
            if (!c || c.GetIl2CppType().Name != "NetworkPlayer" || !c.gameObject.activeInHierarchy) continue;
            string n = "Player", col = "ffffff";
            var tmp = c.GetComponentInChildren<Il2CppTMPro.TMP_Text>(true);
            if (tmp)
            {
                var raw = tmp.text ?? "";
                var m = System.Text.RegularExpressions.Regex.Match(raw, "<color=#([0-9a-fA-F]{6})");
                if (m.Success) col = m.Groups[1].Value.ToLowerInvariant();
                n = System.Text.RegularExpressions.Regex.Replace(raw, "<[^>]*>", "").Trim();
            }
            else n = "";
            if (n == "") continue;              // SR2MP's own object for this PC's player has no name tag
            var head = c.transform.position; head.y = tmp ? tmp.transform.position.y - 0.4f : head.y + 1.7f;   // head height (for name tags on the phones)
            list.Add(("p" + c.gameObject.GetInstanceID(), n, col, head, c.transform.eulerAngles.y));
        }
        return list;
    }

    // Ranching Together's name tags over other players turn to face the player's camera, so a drone sees them backwards:
    // switch them off just while a drone camera renders.
    readonly List<Renderer> tagRenderers = new(); readonly List<Canvas> tagCanvases = new(); readonly List<object> tagWas = new(); float nextTagScan;
    void HideTags(bool hide)
    {
        try
        {
            if (hide && Time.unscaledTime >= nextTagScan)
            {
                nextTagScan = Time.unscaledTime + 2f; tagRenderers.Clear(); tagCanvases.Clear();
                foreach (var c in UnityEngine.Object.FindObjectsOfType<MonoBehaviour>())
                {
                    if (!c || c.GetIl2CppType().Name != "NetworkPlayer") continue;
                    foreach (var t in c.GetComponentsInChildren<Il2CppTMPro.TMP_Text>(true))
                    {
                        var r = t.GetComponent<Renderer>();
                        if (r) tagRenderers.Add(r);
                        else { var cv = t.GetComponentInParent<Canvas>(); if (cv && !tagCanvases.Contains(cv)) tagCanvases.Add(cv); }
                    }
                }
            }
            if (hide)
            {
                tagWas.Clear();
                foreach (var r in tagRenderers) if (r && r.enabled) { r.enabled = false; tagWas.Add(r); }
                foreach (var cv in tagCanvases) if (cv && cv.enabled) { cv.enabled = false; tagWas.Add(cv); }
            }
            else
            {
                foreach (var o in tagWas) { if (o is Renderer r && r) r.enabled = true; else if (o is Canvas cv && cv) cv.enabled = true; }
                tagWas.Clear();
            }
        }
        catch (Exception e) { if (hide) LoggerInstance.Warning("tags: " + e.Message); }
    }

    // phones reload themselves when page.html changes (an old page can't read new messages / frame headers)
    static string pageVer = ""; static DateTime pageVerAt;
    internal static string PageVer()
    {
        try
        {
            var f = Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, Core.Folder, "page.html");
            var t = File.Exists(f) ? File.GetLastWriteTimeUtc(f) : DateTime.MinValue;
            if (t != pageVerAt || pageVer == "")
            {
                pageVerAt = t;
                var bytes = File.Exists(f) ? File.ReadAllBytes(f) : Encoding.UTF8.GetBytes(Core.Version);
                pageVer = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(bytes))[..10];
            }
        }
        catch { }
        return pageVer;
    }

    static string SafeName(Il2Cpp.SlimeDefinition d) { try { return d.LocalizedName.GetLocalizedString(); } catch { return d.name; } }

    static string J(string s) => (s ?? "").Replace("\\", "").Replace("\"", "'");

    void SendMapFeed()
    {
        var req = gotoReq; gotoReq = null;
        var preq = portalReq; portalReq = null;
        var freq = farmReq; farmReq = null;
        if (NowMs >= nextFarmCheck) { nextFarmCheck = NowMs + 5000; farmKnown = FarmPoint(out farmCached); }
        if (freq != null && freq.HasDrone)
        {
            WsClient fc; lock (clientLock) fc = freq.client;
            if (FarmPoint(out var fp))
            {
                var at = fp + Vector3.up * 2f + Vector3.right * ((freq.idx - 1) * 1.2f);
                freq.teleport = new[] { at.x, at.y, at.z, 0f };
                LoggerInstance.Msg($"{freq.Name} flew home to the farm");
                fc?.EnqueueText("portal ok");
            }
            else fc?.EnqueueText("portal far");
        }
        if (preq != null && preq.Item1.HasDrone)
        {
            // only where the island is really loaded (someone's there): otherwise it's just far-away scenery
            var pp = preq.Item1; string reply = "portal far";
            var hits = new List<RaycastHit>(Physics.RaycastAll(new Vector3(preq.Item2, 900f, preq.Item3), Vector3.down, 1800f, ~0, QueryTriggerInteraction.Ignore));
            hits.Sort((a, b) => a.distance.CompareTo(b.distance));
            foreach (var h in hits)
            {
                if (!h.collider || h.collider.transform.IsChildOf(pp.drone.root.transform)) continue;
                if (h.collider.gameObject.scene.name.StartsWith("ProxyZone")) break;
                var at = h.point + Vector3.up * 2.5f;
                pp.teleport = new[] { at.x, at.y, at.z, pp.drone.yaw };
                reply = "portal ok";
                LoggerInstance.Msg($"{pp.Name} flew to portal at {at} ({h.collider.gameObject.scene.name})");
                break;
            }
            WsClient pc; lock (clientLock) pc = pp.client;
            pc?.EnqueueText(reply);
        }
        List<(string id, string name, string color, Vector3 pos, float yaw)> players;
        try { players = Players(); } catch (Exception e) { LoggerInstance.Warning("map players: " + e.Message); return; }
        if (req != null && req.Item1 is Pilot gp && req.Item2 is string target && gp.HasDrone)
        {
            foreach (var pl in players)
                if (pl.id == target)
                {
                    // pop up just behind-and-above them, facing the same way they are
                    var back = Quaternion.Euler(0, pl.yaw, 0) * Vector3.back;
                    var at = pl.pos + back * 2.5f + Vector3.up * 1.2f + Quaternion.Euler(0, pl.yaw, 0) * Vector3.right * (gp.idx == 0 ? -0.8f : 0.8f);
                    gp.teleport = new[] { at.x, at.y, at.z, pl.yaw };
                    LoggerInstance.Msg($"{gp.Name} flew to {pl.name}");
                }
        }
        var ents = new List<string>();
        foreach (var pl in players)
            ents.Add(string.Format(CultureInfo.InvariantCulture, "{{\"k\":\"p\",\"id\":\"{0}\",\"n\":\"{1}\",\"c\":\"{2}\",\"x\":{3:F1},\"z\":{4:F1},\"r\":{5:F0},\"y\":{6:F1}}}", pl.id, J(pl.name), pl.color, pl.pos.x, pl.pos.z, pl.yaw, pl.pos.y));
        foreach (var p in Active)
            if (p.HasDrone)
                ents.Add(string.Format(CultureInfo.InvariantCulture, "{{\"k\":\"d\",\"id\":\"d{0}\",\"n\":\"{1}\",\"c\":\"{2}\",\"x\":{3:F1},\"z\":{4:F1},\"r\":{5:F0},\"y\":{6:F1}}}", p.idx + 1, J(p.DisplayName), p.look.Split(' ')[0], p.Where.x, p.Where.z, p.drone.yaw, p.Where.y).TrimEnd('}') + (p.slime != null && p.slime.go ? ",\"s\":\"" + J(p.slime.def.name) + "\"" : "") + "}");
        // the farm: always on the map, tap to fly home (only offered while the ranch is loaded)
        ents.Add(string.Format(CultureInfo.InvariantCulture, "{{\"k\":\"f\",\"id\":\"farm\",\"n\":\"Home\",\"c\":\"ffc21a\",\"x\":{0:F1},\"z\":{1:F1},\"ok\":{2}}}",
            (farmKnown ? farmCached : cfg.farm).x, (farmKnown ? farmCached : cfg.farm).z, farmKnown ? "true" : "false"));
        var msg = "map [" + string.Join(",", ents) + "]";
        lastMapMsg = msg;
        lock (clientLock) foreach (var p in Active) if (p.client != null && p.client.Alive) p.client.EnqueueText(msg);
    }

    // ---------- pings (middle mouse) ----------
    // wire format: "ping <id> <x> <y> <z> <hex colour> <escaped name>"
    Camera PingCam => srcCam && srcCam.name == "PlayerCameraKCC" ? srcCam : null;

    void TickPings(double now)
    {
        while (pingIn.TryDequeue(out var m)) ApplyPing(m);   // host: from the Ally
        while (kidPings.TryDequeue(out var kp)) KidPing(kp.p, kp.ray, now);
        while (kidMapPings.TryDequeue(out var mp)) KidMapPing(mp.p, mp.xz, now);
        TickWaypoint(now);
        var cam = PingCam;
        bool inWorld = cam && cam.gameObject.scene.isLoaded && !SceneLoading;
        try
        {
            var ms = UnityEngine.InputSystem.Mouse.current;
            if (inWorld && ms != null && ms.middleButton.wasPressedThisFrame && Cursor.lockState == CursorLockMode.Locked && !MapMarkers.IsOpen && now - lastPingAt > 250)
            { lastPingAt = now; MakePing(cam); }
            // on the in-game map: middle click pings the spot under the cursor
            if (ms != null && ms.middleButton.wasPressedThisFrame && MapMarkers.IsOpen && now - lastPingAt > 250)
            {
                var w = MapMarkers.ScreenToWorld(ms.position.ReadValue());
                if (w != null) { lastPingAt = now; MakePing(cam, w); }
            }
        }
        catch (Exception e) { if (!hadPingErr) { hadPingErr = true; LoggerInstance.Warning("ping input: " + e.Message); } }
        Pings.Tick(cam, inWorld && !MapMarkers.IsOpen);
    }
    bool hadPingErr;

    /// The game's map waypoint (one per game): share it with everyone (Ally, host, phones), labelled with our name.
    void TickWaypoint(double now)
    {
        if (now < nextWaypointCheck) return; nextWaypointCheck = now + 500;
        try
        {
            var md = Resources.FindObjectsOfTypeAll<Il2CppMonomiPark.SlimeRancher.Map.MapDirector>().FirstOrDefault();
            var nav = md ? md.NavigationMarkerData : null;
            bool active = nav != null && nav.IsMapMarkerActive;
            var (name, hex) = Pings.Me(cfg.role == "remote" ? "Ally" : "Host", cfg.role == "remote" ? "5af2ff" : "ffc21a");
            string pre = cfg.role == "remote" ? "a" : "h";
            if (active)
            {
                var at = nav.MapPosition;
                if (Physics.Raycast(new Vector3(at.x, at.y + 300f, at.z), Vector3.down, out var hit, 800f, ~0, QueryTriggerInteraction.Ignore)) at = hit.point;
                bool moved = myWaypointId == null || (at - myWaypointAt).sqrMagnitude > 1f;
                if (moved) { myWaypointId = pre + "w" + (++pingSeq) + "_" + ((int)(NowMs % 100000)); myWaypointAt = at; myWaypointSentAt = 0; LoggerInstance.Msg($"waypoint set at {at}"); }
                if (now - myWaypointSentAt > 5000) { myWaypointSentAt = now; SendWaypoint(string.Format(CultureInfo.InvariantCulture, "ping {0} {1:F2} {2:F2} {3:F2} {4} {5} wp", myWaypointId, at.x, at.y, at.z, hex, Uri.EscapeDataString(name))); }
            }
            else if (myWaypointId != null)
            {
                SendWaypoint(string.Format(CultureInfo.InvariantCulture, "ping {0}c 0 0 0 {1} {2} wpclear", myWaypointId, hex, Uri.EscapeDataString(name)));
                LoggerInstance.Msg("waypoint cleared"); myWaypointId = null;
            }
        }
        catch (Exception e) { if (!hadWaypointErr) { hadWaypointErr = true; LoggerInstance.Warning("waypoint: " + e.Message); } }
    }
    bool hadWaypointErr;
    void SendWaypoint(string msg) { ApplyPing(msg); if (cfg.role == "remote") remoteOut.Enqueue(msg); }

    /// A kid tapped a spot on their phone's map: ping there (on the ground if that part of the world is loaded).
    void KidMapPing(Pilot p, string xz, double now)
    {
        try
        {
            if (now - p.lastPingAt < 300) return;
            var v = xz.Split(' ').Select(t => float.Parse(t, CultureInfo.InvariantCulture)).ToArray(); if (v.Length < 2) return;
            float y = p.HasDrone ? p.drone.pos.y : 20f;
            if (Physics.Raycast(new Vector3(v[0], 1200f, v[1]), Vector3.down, out var hit, 2400f, ~0, QueryTriggerInteraction.Ignore)) y = hit.point.y;
            p.lastPingAt = now;
            var name = (p.DisplayName ?? "Drone").Replace(" ", "\u00a0");
            var hex = Drone.Hex(Pilot.ParseLook(p.look).b);
            var id = "d" + (p.idx + 1) + "_" + (++pingSeq) + "_" + ((int)(NowMs % 100000));
            LoggerInstance.Msg($"map ping by {p.DisplayName} (phone) at {v[0]:F0},{y:F0},{v[1]:F0}");
            ApplyPing(string.Format(CultureInfo.InvariantCulture, "ping {0} {1:F2} {2:F2} {3:F2} {4} {5}", id, v[0], y, v[1], hex, Uri.EscapeDataString(name)));
        }
        catch (Exception e) { LoggerInstance.Warning("kid map ping: " + e.Message); }
    }

    /// A kid pinged from their phone: the ray through the spot they pointed at (from their drone camera).
    void KidPing(Pilot p, string ray, double now)
    {
        try
        {
            if (!p.HasDrone || now - p.lastPingAt < 300) return;
            var v = ray.Split(' ').Select(t => float.Parse(t, CultureInfo.InvariantCulture)).ToArray();
            if (v.Length < 6) return;
            var r = new Ray(new Vector3(v[0], v[1], v[2]), new Vector3(v[3], v[4], v[5]).normalized);
            var self = p.slime != null && p.slime.go ? p.slime.go : p.drone.root;
            var pos = Pings.AimRay(r, null, self);
            p.lastPingAt = now;
            if (pos == null) { p.client?.EnqueueText("pingmiss"); return; }
            var name = (p.DisplayName ?? "Drone").Replace(" ", "\u00a0");
            var hex = Drone.Hex(Pilot.ParseLook(p.look).b);
            var id = "d" + (p.idx + 1) + "_" + (++pingSeq) + "_" + ((int)(NowMs % 100000));
            LoggerInstance.Msg($"ping by {p.DisplayName} (phone) at {pos.Value}");
            ApplyPing(string.Format(CultureInfo.InvariantCulture, "ping {0} {1:F2} {2:F2} {3:F2} {4} {5}", id, pos.Value.x, pos.Value.y, pos.Value.z, hex, Uri.EscapeDataString(name)));
        }
        catch (Exception e) { LoggerInstance.Warning("kid ping: " + e.Message); }
    }

    /// Ping what the camera centre points at. Returns the message (or null if pointing at nothing).
    string MakePing(Camera cam, Vector3? at = null)
    {
        var pos = at ?? Pings.Aim(cam);
        if (pos == null) return null;
        var (name, hex) = Pings.Me(cfg.role == "remote" ? "Ally" : "Host", cfg.role == "remote" ? "5af2ff" : "ffc21a");
        var id = (cfg.role == "remote" ? "a" : "h") + (++pingSeq) + "_" + ((int)(NowMs % 100000));
        var msg = string.Format(CultureInfo.InvariantCulture, "ping {0} {1:F2} {2:F2} {3:F2} {4} {5}", id, pos.Value.x, pos.Value.y, pos.Value.z, hex, Uri.EscapeDataString(name));
        LoggerInstance.Msg("ping by " + name + " at " + pos.Value);
        ApplyPing(msg);
        if (cfg.role == "remote") remoteOut.Enqueue(msg);
        return msg;
    }

    /// Show a ping (ours or someone else's); the host also passes it on to the Ally and the phones.
    void ApplyPing(string msg)
    {
        var a = msg.Split(' ');
        if (a.Length < 7) return;
        float F(int i) => float.Parse(a[i], CultureInfo.InvariantCulture);
        Vector3 pos; try { pos = new Vector3(F(2), F(3), F(4)); } catch { return; }
        var name = Uri.UnescapeDataString(a[6]);
        // waypoints: "... wp" (set; re-sent every few seconds so late joiners get it) / "... wpclear"
        string kind = a.Length > 7 ? a[7] : "";
        bool mine = a[1].StartsWith((cfg.role == "remote" ? "a" : "h") + "w");   // our own waypoint: the game already shows it here
        bool quiet = false;
        if (kind == "wpclear") { if (!seenWaypoints.Add(a[1])) return; Pings.RemoveWaypoint(name); }
        else if (kind == "wp") { quiet = !seenWaypoints.Add(a[1]); if (!mine) Pings.Add(a[1], name, a[5], pos, true, true); }   // (re-sends still get passed on: phones/Ally that joined late)
        else if (!Pings.Add(a[1], name, a[5], pos)) return;
        if (!quiet && !a[1].StartsWith(cfg.role == "remote" ? "a" : "h")) LoggerInstance.Msg($"{(kind == "" ? "ping" : kind)} from {name} at {pos}");
        if (cfg.role == "remote") return;
        List<WsClient> subs; lock (clientLock) subs = poseSubs.ToList();
        foreach (var s in subs) s.EnqueueText(msg);
        var j = string.Format(CultureInfo.InvariantCulture, "ping {{\"id\":\"{0}\",\"x\":{1:F2},\"y\":{2:F2},\"z\":{3:F2},\"c\":\"{4}\",\"n\":\"{5}\"{6}}}", JsonEsc(a[1]), pos.x, pos.y, pos.z, JsonEsc(a[5]), JsonEsc(name.Replace("\u00a0", " ")),
            kind == "wp" ? ",\"w\":1" : kind == "wpclear" ? ",\"wclear\":1" : "");
        lock (clientLock) foreach (var p in pilots) if (p.client != null && p.client.Alive) p.client.EnqueueText(j);
    }

    // pose feed for the Ally: "dpose <n> x y z yaw pitch roll fill r g b suck look look look" / "dnopose <n>"
    void BroadcastPose()
    {
        List<WsClient> subs;
        lock (clientLock) { if (poseSubs.Count == 0) return; subs = poseSubs.ToList(); }
        foreach (var p in pilots)
        {
            string msg;
            if (p.HasDrone && p.slime == null)
            {
                var d = p.drone; var v = p.vac;
                var (pi, ro) = d.TiltAngles();
                msg = string.Format(CultureInfo.InvariantCulture, "dpose {0} {1:F3} {2:F3} {3:F3} {4:F2} {5:F2} {6:F2} {7:F3} {8:F3} {9:F3} {10:F3} {11} {12}", p.idx, d.pos.x, d.pos.y, d.pos.z, d.yaw, pi, ro,
                    v.Fill, v.color.r, v.color.g, v.color.b, v.sucking ? 1 : 0, p.look) + " " + Uri.EscapeDataString(p.DisplayName)
                    + " " + NowMs.ToString("F1", CultureInfo.InvariantCulture);
            }
            else if (p.HasDrone && p.slime != null && p.slime.go)
                msg = string.Format(CultureInfo.InvariantCulture, "dslime {0} {1:F3} {2:F3} {3:F3} {4:F2} {5} {6} ", p.idx, p.slime.Pos.x, p.slime.Pos.y, p.slime.Pos.z, p.slime.Scale, p.slime.def.name, p.look.Split(' ')[0]) + Uri.EscapeDataString(p.DisplayName);
            else msg = "dnopose " + p.idx;
            foreach (var s in subs) s.EnqueueText(msg);
        }
    }

    // ---------------- remote role (Ally): show the host's drones ----------------
    void RemoteLoop()
    {
        while (!stopping)
        {
            try
            {
                using var ws = new ClientWebSocket();
                ws.ConnectAsync(new Uri($"ws://{cfg.hostAddr}:{Port}/pose"), cts.Token).Wait(5000);
                if (ws.State != WebSocketState.Open) throw new Exception("connect failed");
                MelonLogger.Msg("remote: connected to host pose feed");
                var sock = ws;
                new Thread(() =>
                {
                    try
                    {
                        while (sock.State == WebSocketState.Open && !stopping)
                        {
                            if (remoteOut.TryDequeue(out var o)) sock.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(o)), WebSocketMessageType.Text, true, cts.Token).Wait(3000);
                            else Thread.Sleep(15);
                        }
                    }
                    catch (Exception e) { MelonLogger.Msg("remote send: " + e.GetBaseException().Message); }
                }) { IsBackground = true, Name = "DroneCamRemoteSend" }.Start();
                var buf = new byte[4096];
                while (ws.State == WebSocketState.Open)
                {
                    var r = ws.ReceiveAsync(new ArraySegment<byte>(buf), cts.Token).Result;
                    if (r.MessageType == WebSocketMessageType.Close) break;
                    remoteMsgs.Enqueue("@" + NowMs.ToString("F1", CultureInfo.InvariantCulture) + " " + Encoding.ASCII.GetString(buf, 0, r.Count));
                    while (remoteMsgs.Count > 64) remoteMsgs.TryDequeue(out _);
                }
            }
            catch (Exception e) { MelonLogger.Msg("remote: " + e.GetBaseException().Message); }
            if (stopping) return;
            remoteMsgs.Enqueue("dnopose all");
            Thread.Sleep(3000);
        }
    }

    bool focusTried;
    double clockOff = double.NaN;
    const double InterpDelayMs = 110;   // ~3 poses behind the host: Wi-Fi hiccups land inside the buffer instead of on screen

    /// Pose at host time t: between the two snapshots around it; past the newest, carry on at its speed for a moment, then hold.
    static (Vector3 p, float yaw, float pitch, float roll) SampleSnaps(List<(double t, Vector3 p, float yaw, float pitch, float roll)> s, double t)
    {
        while (s.Count > 2 && s[1].t <= t) s.RemoveAt(0);
        var a = s[0]; var b = s[1];
        if (t <= a.t) return (a.p, a.yaw, a.pitch, a.roll);
        if (t <= b.t || s.Count == 2 && t <= b.t)
        {
            float k = (float)((t - a.t) / Math.Max(1e-3, b.t - a.t));
            return (Vector3.Lerp(a.p, b.p, k), Mathf.LerpAngle(a.yaw, b.yaw, k), Mathf.Lerp(a.pitch, b.pitch, k), Mathf.Lerp(a.roll, b.roll, k));
        }
        // starved: extrapolate up to 150 ms
        var last = s[^1]; var prev = s[^2];
        double dt = Math.Max(1, last.t - prev.t), ex = Math.Min(t - last.t, 150);
        float e = (float)(ex / dt);
        return (last.p + (last.p - prev.p) * e, last.yaw + Mathf.DeltaAngle(prev.yaw, last.yaw) * e, last.pitch, last.roll);
    }

    void TickRemote(double now)
    {
        while (remoteMsgs.TryDequeue(out var raw))
        {
            double recv = now; var msg = raw;
            if (raw.StartsWith("@")) { int sp = raw.IndexOf(' '); double.TryParse(raw[1..sp], NumberStyles.Float, CultureInfo.InvariantCulture, out recv); msg = raw[(sp + 1)..]; }
            var a = msg.Split(' ');
            if (a[0] == "ping") { ApplyPing(msg); continue; }
            if (a[0] == "dnopose")
            {
                if (a.Length > 1 && a[1] == "all") foreach (var r in remotes.Values) r.lastMs = 0;
                else if (a.Length > 1 && int.TryParse(a[1], out var ni) && remotes.TryGetValue(ni, out var rr)) rr.lastMs = 0;
                continue;
            }
            if (a[0] == "dslime" && a.Length >= 8)
            {
                float G(int i) => float.Parse(a[i], CultureInfo.InvariantCulture);
                int si = int.Parse(a[1]);
                if (!remotes.TryGetValue(si, out var rs)) remotes[si] = rs = new RemoteDrone();
                rs.slimePos = new Vector3(G(2), G(3), G(4)); rs.slimeScale = G(5); rs.slimeType = a[6];
                rs.look = $"{a[7]} 4a5478 5af2ff"; if (a.Length > 8) rs.name = Uri.UnescapeDataString(a[8]);
                rs.lastMs = now;
                continue;
            }
            if (a[0] != "dpose" || a.Length < 13) continue;
            float F(int i) => float.Parse(a[i], CultureInfo.InvariantCulture);
            int idx = int.Parse(a[1]);
            if (!remotes.TryGetValue(idx, out var rd)) remotes[idx] = rd = new RemoteDrone();
            var pos = new Vector3(F(2), F(3), F(4));
            rd.prev = rd.d != null ? rd.d.pos : pos;
            rd.yawPrev = rd.d != null ? rd.d.yaw : F(5);
            rd.next = pos; rd.yawNext = F(5); rd.pitch = F(6); rd.roll = F(7);
            rd.fill = F(8); rd.fillColor = new Color(F(9), F(10), F(11)); rd.suck = a[12] == "1";
            if (a.Length > 15) rd.look = $"{a[13]} {a[14]} {a[15]}";
            if (a.Length > 16) rd.name = Uri.UnescapeDataString(a[16]);
            rd.prevT = now; rd.nextT = now + 40;
            rd.lastMs = now; rd.slimeType = null;
            if (a.Length > 17 && double.TryParse(a[17], NumberStyles.Float, CultureInfo.InvariantCulture, out var ht))
            {
                // host clock -> ours: the smallest (arrival - sent) seen is the fastest delivery; creep up slowly so a clock drift or route change heals
                double off = recv - ht;
                if (double.IsNaN(clockOff) || off < clockOff || off - clockOff > 2000) clockOff = off; else clockOff += (off - clockOff) * 0.002;
                if (rd.snaps.Count > 0 && ht <= rd.snaps[^1].t) rd.snaps.Clear();   // host restarted / reloaded
                rd.snaps.Add((ht, pos, F(5), F(6), F(7)));
                if (rd.snaps.Count > 40) rd.snaps.RemoveAt(0);
            }
        }
        if (now >= nextCamLog && Camera.main)
        {
            nextCamLog = now + 5000;
            var ct = Camera.main.transform;
            LoggerInstance.Msg(string.Format(CultureInfo.InvariantCulture, "remotecam {0:F2} {1:F2} {2:F2} drones={3}", ct.position.x, ct.position.y, ct.position.z,
                string.Join(",", remotes.Where(kv => kv.Value.d != null && kv.Value.d.root).Select(kv => kv.Key + 1))));
        }
        if (!focusTried && WorldReady(now)) { focusTried = true; LoggerInstance.Msg("focus at world start: " + PadAlert.FocusGame()); }
        if (!srcCam || srcCam.name != "PlayerCameraKCC") { if (now >= nextRemoteCamFind) { nextRemoteCamFind = now + 1000; FindSource(); } }
        bool inWorld = WorldReady(now);   // same rule as the host: the player's camera exists (map open is fine) and nothing is loading
        foreach (var (idx, rd) in remotes)
        {
            bool want = inWorld && rd.lastMs > 0 && now - rd.lastMs < 3000;
            bool isSlime = rd.slimeType != null;
            string rname = string.IsNullOrWhiteSpace(rd.name) ? "Drone " + (idx + 1) : rd.name;
            var rcol = Pilot.ParseLook(rd.look).b;
            // a slime kid: no drone model (the slime itself comes through Ranching Together), just the tag / compass / map marker
            if (want && isSlime)
            {
                if (rd.d != null) { rd.d.Destroy(); rd.d = null; }
                if (!rd.slimeAnchor) { rd.slimeAnchor = new GameObject("KidSlimeRemote" + (idx + 1)); UnityEngine.Object.DontDestroyOnLoad(rd.slimeAnchor); }
                rd.slimeAnchor.transform.position = rd.slimePos;
                var sdef = SlimeBody.Find(rd.slimeType);
                rd.scompass.Set(rd.slimeAnchor, rname, rcol, sdef ? sdef.Icon : null);
                if (Camera.main) rd.scompass.Tick(rd.slimePos, Camera.main.transform.position);
                try { rd.tag.Set(rname, rcol, rd.slimePos + Vector3.up * (0.9f * rd.slimeScale + 0.5f), Camera.main); } catch { }
                continue;
            }
            if (rd.slimeAnchor) { rd.scompass.Clear(); UnityEngine.Object.Destroy(rd.slimeAnchor); rd.slimeAnchor = null; }
            if (want && (rd.d == null || !rd.d.root)) { var (lb, lt, ll) = Pilot.ParseLook(rd.look); rd.d = Drone.Build("KidDroneRemote" + (idx + 1), lb, lt, ll); rd.lookApplied = rd.look; }
            if (!want && rd.d != null) { rd.d.Destroy(); rd.d = null; }
            if (rd.d == null) { rd.tag.Hide(); continue; }
            if (rd.snaps.Count >= 2 && !double.IsNaN(clockOff)) { var (sp, sy, spi, sro) = SampleSnaps(rd.snaps, now - clockOff - InterpDelayMs); rd.d.Place(sp, sy, spi, sro, Time.deltaTime); }
            else
            {
                float t = (float)Math.Clamp((now - rd.prevT) / Math.Max(1, rd.nextT - rd.prevT), 0, 1);
                rd.d.Place(Vector3.Lerp(rd.prev, rd.next, t), Mathf.LerpAngle(rd.yawPrev, rd.yawNext, t), rd.pitch, rd.roll, Time.deltaTime);
            }
            rd.d.SetFill(rd.fill, rd.fillColor, rd.suck);
            if (rd.look != rd.lookApplied) { rd.lookApplied = rd.look; var (lb, lt, ll) = Pilot.ParseLook(rd.look); rd.d.SetLook(lb, lt, ll); }
            rd.d.compass.Set(rd.d.root, rname, rcol);
            if (Camera.main) rd.d.compass.Tick(rd.d.pos, Camera.main.transform.position);
            try { rd.tag.Set(rname, rcol, rd.d.pos + Vector3.up * 0.8f, Camera.main); } catch { }
        }
        if (inWorld)
            MapMarkers.Tick(remotes.Where(kv => (kv.Value.d != null && kv.Value.d.root) || kv.Value.slimeAnchor).Select(kv => new MapMarkers.Entry
            {
                key = "d" + (kv.Key + 1), name = string.IsNullOrWhiteSpace(kv.Value.name) ? "Drone " + (kv.Key + 1) : kv.Value.name,
                color = Pilot.ParseLook(kv.Value.look).b,
                pos = kv.Value.slimeAnchor ? kv.Value.slimePos : kv.Value.d.pos, yaw = kv.Value.slimeAnchor ? 0 : kv.Value.d.yaw,
                icon = kv.Value.slimeAnchor && SlimeBody.Find(kv.Value.slimeType) is { } sd ? sd.Icon : null,
            }).Concat(Pings.MapEntries()).ToList());
    }

    // ---------------- networking ----------------
    void AcceptLoop()
    {
        while (!stopping)
        {
            try
            {
                var tcp = listener.AcceptTcpClient();
                tcp.NoDelay = true;
                new Thread(() => HandleConn(tcp)) { IsBackground = true }.Start();
            }
            catch (Exception e) { if (stopping) return; MelonLogger.Warning("accept: " + e.Message); Thread.Sleep(200); }
        }
    }

    static void Respond(NetworkStream s, string type, byte[] body, int code = 200, bool cache = false)
    {
        var h = Encoding.ASCII.GetBytes($"HTTP/1.1 {code} OK\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nCache-Control: {(cache ? "max-age=86400" : "no-store")}\r\nConnection: close\r\n\r\n");
        s.Write(h); s.Write(body); s.Flush();
    }

    static string Query(string path, string key)
    {
        int q = path.IndexOf('?');
        if (q < 0) return null;
        foreach (var kv in path[(q + 1)..].Split('&'))
        {
            var pr = kv.Split('=', 2);
            if (pr[0] == key) return pr.Length > 1 ? Uri.UnescapeDataString(pr[1]) : "";
        }
        return null;
    }

    /// ?d=1 / ?d=2 picks a drone for the debug endpoints (default: drone 1).
    Pilot PilotFor(string path) => pilots[Math.Clamp((int.TryParse(Query(path, "d"), out var n) ? n : 1) - 1, 0, MaxPilots - 1)];

    void HandleConn(TcpClient tcp)
    {
        try
        {
            var s = tcp.GetStream();
            var req = ReadHeaders(s);
            if (req == null) { tcp.Close(); return; }
            var lines = req.Split("\r\n");
            var first = lines[0].Split(' ');
            var method = first[0];
            var path = first.ElementAtOrDefault(1) ?? "/";
            string Header(string n) => lines.Select(l => l.Split(':', 2)).Where(p => p.Length == 2 && p[0].Trim().Equals(n, StringComparison.OrdinalIgnoreCase)).Select(p => p[1].Trim()).FirstOrDefault();
            var key = Header("Sec-WebSocket-Key");
            if (key != null && (path.StartsWith("/ws") || path.StartsWith("/pose")))
            {
                var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                s.Write(Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n"));
                var ws = new WsClient(tcp, this);
                if (path.StartsWith("/pose"))
                {
                    lock (clientLock) poseSubs.Add(ws);
                    MelonLogger.Msg("pose subscriber from " + ws.Remote);
                }
                else
                {
                    ws.IsBot = path.Contains("bot");
                    var id = Query(path, "id");
                    var p = Claim(ws, string.IsNullOrEmpty(id) ? null : id);
                    if (p == null)
                    {
                        // every drone is being flown: tell the page to wait and try again
                        ws.EnqueueText("full");
                        new Thread(() => { Thread.Sleep(500); ws.Close(); }) { IsBackground = true }.Start();
                        MelonLogger.Msg($"{(ws.IsBot ? "bot" : "phone")} {ws.Remote} turned away: all drones busy");
                    }
                    else
                    {
                        ws.EnqueueText("you " + (p.idx + 1));
                        MelonLogger.Msg($"{(ws.IsBot ? "bot" : "phone")} {ws.Remote} flies {p.Name}");
                    }
                }
                ws.Run();
                return;
            }
            if (method == "POST" && path.StartsWith("/clientshot"))
            {
                var p = PilotFor(path);
                int len = int.Parse(Header("Content-Length") ?? "0");
                var body = new byte[len]; int o = 0;
                while (o < len) { int r = s.Read(body, o, len - o); if (r <= 0) break; o += r; }
                p.LastClientShot = body; p.clientShotVersion++;
                Respond(s, "text/plain", Encoding.ASCII.GetBytes("ok"));
            }
            else if (path.StartsWith("/droneto?"))
            {
                var tpv = new float[4];
                var names = new[] { "x", "y", "z", "yaw" };
                for (int i = 0; i < 4; i++) { var v = Query(path, names[i]); if (v != null) tpv[i] = float.Parse(v, CultureInfo.InvariantCulture); }
                PilotFor(path).teleport = tpv;
                Thread.Sleep(200); Respond(s, "text/plain", Encoding.ASCII.GetBytes("ok"));
            }
            else if (path.StartsWith("/icon/"))
            {
                var name = Uri.UnescapeDataString(path.Substring(6).Split('?')[0]).Replace(".png", "");
                var png = GameAssets.Run("icon:" + name, () => GameAssets.IconPng(name));
                if (png != null) Respond(s, "image/png", png); else Respond(s, "text/plain", Encoding.ASCII.GetBytes("none"));
            }
            else if (path.StartsWith("/asset/"))
            {
                var name = Uri.UnescapeDataString(path.Substring(7).Split('?')[0]).Replace(".png", "");
                var png = GameAssets.Run("asset:" + name, () => GameAssets.NamedPng(name, 1024));
                if (png != null) Respond(s, "image/png", png); else Respond(s, "text/plain", Encoding.ASCII.GetBytes("none"));
            }
            else if (path.StartsWith("/assets?"))
            {
                var q = Query(path, "q") ?? "";
                var txt = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(GameAssets.List(q)), 15000);
                Respond(s, "text/plain", txt ?? Encoding.ASCII.GetBytes("timeout"));
            }
            else if (path.StartsWith("/ui?"))
            {
                var q = Query(path, "q") ?? "";
                var txt = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(UiDump.Dump(q)), 15000);
                Respond(s, "text/plain", txt ?? Encoding.ASCII.GetBytes("timeout"));
            }
            else if (path.StartsWith("/shoot")) { PilotFor(path).vac.shootRequests++; Respond(s, "text/plain", Encoding.ASCII.GetBytes("ok")); }
            else if (path.StartsWith("/debug")) { debugAsked = NowMs; path_full = path.Contains("full"); Respond(s, "text/plain", Encoding.UTF8.GetBytes(debugInfo ?? "none")); }
            else if (path.StartsWith("/regions")) { var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(Probe.Regions()), 10000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path.StartsWith("/methods?")) { var q = Query(path, "q") ?? ""; var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(Probe.Methods(q)), 10000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path.StartsWith("/near?")) { float Qf(string n, float d) => float.TryParse(Query(path, n), NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : d; var c = new Vector3(Qf("x", 0), Qf("y", 0), Qf("z", 0)); var rr = Qf("r", 15); var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(Probe.Near(c, rr, Query(path, "list") != null)), 10000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path.StartsWith("/vacclear")) { PilotFor(path).vac.clearRequest = true; Respond(s, "text/plain", Encoding.ASCII.GetBytes("ok")); }
            else if (path.StartsWith("/tidy?")) { float Qf(string n, float d) => float.TryParse(Query(path, n), NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : d; var c = new Vector3(Qf("x", 0), Qf("y", 0), Qf("z", 0)); var rr = Qf("r", 10); var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(Probe.Tidy(c, rr)), 10000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path.StartsWith("/obj?")) { var q = Query(path, "q") ?? ""; var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(Probe.Obj(q)), 10000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path == "/fixnodes") { var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(Probe.FixNodes()), 10000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path.StartsWith("/tap?"))
            {
                var tp = PilotFor(path);
                float tx = float.Parse(Query(path, "x") ?? "0.5", CultureInfo.InvariantCulture), ty = float.Parse(Query(path, "y") ?? "0.5", CultureInfo.InvariantCulture);
                var r = GameAssets.Run(null, () => { if (!tp.cam) return Encoding.ASCII.GetBytes("no cam"); var ray = tp.cam.ViewportPointToRay(new Vector3(tx, 1 - ty, 0)); tp.vac.taps.Enqueue((ray.origin, ray.direction)); return Encoding.ASCII.GetBytes("queued"); }, 5000);
                Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout"));
            }
            else if (path.StartsWith("/objs?")) { var q = Query(path, "q") ?? ""; var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(Probe.Objects(q)), 15000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path.StartsWith("/dig?")) { var ty = Query(path, "t") ?? ""; var pa = Query(path, "p") ?? ""; var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(Probe.Dig(ty, pa)), 10000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path.StartsWith("/whohas?")) { var q = Query(path, "m") ?? ""; Respond(s, "text/plain", Encoding.UTF8.GetBytes(Probe.WhoHas(q))); }
            else if (path == "/input") { var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(Probe.InputInfo()), 10000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path.StartsWith("/rayhits")) { var pl = PilotFor(path); var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(pl.cam ? Probe.RayHits(pl.cam.transform.position, pl.cam.transform.forward) : "no cam"), 10000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path.StartsWith("/markers")) { var q = Uri.UnescapeDataString(Query(path, "q") ?? ""); var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(Probe.MapMarkers(q)), 10000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path.StartsWith("/mapspawn")) { var mk = Query(path, "k"); if (mk != null) mk = Uri.UnescapeDataString(mk); var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(MapState.Spawn(mk)), 20000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path == "/mapgone") { var r = GameAssets.Run(null, () => { MapState.Despawn(); return Encoding.ASCII.GetBytes("ok"); }, 5000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path.StartsWith("/mapdump")) { int dep = int.TryParse(Query(path, "d"), out var dd) ? dd : 2; var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(MapState.Dump(dep)), 10000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path == "/scenes" || path == "/scenes?full") { var r = GameAssets.Run(null, () => { var sb = new StringBuilder(); for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++) { var sc = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i); sb.Append($"{sc.name} loaded={sc.isLoaded} roots={sc.rootCount} active={(sc.isLoaded ? sc.GetRootGameObjects().Count(g => g && g.activeSelf) : 0)} colliders={(sc.isLoaded && path.Contains("full") ? sc.GetRootGameObjects().Sum(g => g ? g.GetComponentsInChildren<Collider>(false).Length : 0) : -1)}\n"); } return Encoding.UTF8.GetBytes(sb.ToString()); }, 5000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path == "/mapread") { var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(MapState.Read()), 20000); Respond(s, "application/json", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path == "/gordos") { var r = GameAssets.Run(null, () => { var sb = new StringBuilder(); var gm = Il2Cpp.SceneContext.Instance.GameModel; foreach (var kv in gm.AllGordos()) { var g = kv.Value; sb.Append($"{kv.Key} {g?.identifiableType?.name} seen={g?.GordoSeen} eaten={g?.GordoEatenCount}/{g?.targetCount} popped={g?.HasPopped()}\n"); } return Encoding.UTF8.GetBytes(sb.Length > 0 ? sb.ToString() : "none"); }, 5000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path.StartsWith("/portaltest?")) { portalReq = Tuple.Create(PilotFor(path), float.Parse(Query(path, "x"), CultureInfo.InvariantCulture), float.Parse(Query(path, "z"), CultureInfo.InvariantCulture)); Thread.Sleep(900); Respond(s, "text/plain", Encoding.ASCII.GetBytes("sent")); }
            else if (path == "/mapmarkers") { var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(MapMarkers.Dump()), 5000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path.StartsWith("/farmtest")) { farmReq = PilotFor(path); Thread.Sleep(900); Respond(s, "text/plain", Encoding.ASCII.GetBytes("sent")); }
            else if (path.StartsWith("/keepdrop?")) { var q = Query(path, "q") ?? "~"; var r = GameAssets.Run(null, () => { KeepIsland.Remove(); return Encoding.UTF8.GetBytes(KeepIsland.LoaderUnload(Il2Cpp.SystemContext.Instance.SceneLoader, n => q.Split(',').Any(x => n.Contains(x)))); }, 5000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path.StartsWith("/pingtest"))
            {
                // test: ping from this game's camera (like a middle click), or at x/y/z as someone else (name/c)
                var qx = Query(path, "x"); var rel = Query(path, "rel");
                var r = GameAssets.Run(null, () =>
                {
                    if (rel != null && PingCam)
                    {
                        // rel=fx,fy,fz : metres along the camera's right/up/forward
                        var v = rel.Split(',').Select(t => float.Parse(t, CultureInfo.InvariantCulture)).ToArray();
                        var ct = PingCam.transform; var at = ct.position + ct.right * v[0] + ct.up * v[1] + ct.forward * v[2];
                        qx = at.x.ToString(CultureInfo.InvariantCulture);
                        path = path + "&y=" + at.y.ToString(CultureInfo.InvariantCulture) + "&z=" + at.z.ToString(CultureInfo.InvariantCulture);
                    }
                    if (qx != null)
                    {
                        var pos = new Vector3(float.Parse(qx, CultureInfo.InvariantCulture), float.Parse(Query(path, "y"), CultureInfo.InvariantCulture), float.Parse(Query(path, "z"), CultureInfo.InvariantCulture));
                        var nm = Query(path, "name") ?? "Tester";
                        var m = string.Format(CultureInfo.InvariantCulture, "ping t{0} {1:F2} {2:F2} {3:F2} {4} {5}", (int)(NowMs % 1000000), pos.x, pos.y, pos.z, Query(path, "c") ?? "ff66cc", nm);
                        if (cfg.role == "remote") { ApplyPing(m); remoteOut.Enqueue(m); } else ApplyPing(m);
                        return Encoding.UTF8.GetBytes(m);
                    }
                    var cam = PingCam; if (!cam) return Encoding.ASCII.GetBytes("no player camera");
                    return Encoding.UTF8.GetBytes(MakePing(cam) ?? "pointing at nothing");
                }, 5000);
                Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout"));
            }
            else if (path.StartsWith("/dronehere"))
            {
                // test: put drone d at camera + right/up/forward metres
                var pp = PilotFor(path); float R = float.Parse(Query(path, "r") ?? "0", CultureInfo.InvariantCulture), U = float.Parse(Query(path, "u") ?? "0", CultureInfo.InvariantCulture), Fw = float.Parse(Query(path, "f") ?? "8", CultureInfo.InvariantCulture);
                var r = GameAssets.Run(null, () => { var ct = srcCam ? srcCam.transform : null; if (!ct) return Encoding.ASCII.GetBytes("no cam"); var at = ct.position + ct.right * R + ct.up * U + ct.forward * Fw; pp.teleport = new[] { at.x, at.y, at.z, ct.eulerAngles.y + 180f }; return Encoding.ASCII.GetBytes("drone" + (pp.idx + 1) + " -> " + at); }, 5000);
                Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout"));
            }
            else if (path.StartsWith("/rtlab")) { var rc = Uri.UnescapeDataString(Query(path, "c") ?? "state").Replace('+', ' '); var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(RtLab.Command(rc, PingCam)), 5000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path.StartsWith("/tagq")) { int q = int.Parse(Query(path, "q") ?? "3100"), o = int.Parse(Query(path, "o") ?? "1000"); var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(WorldTag.SetQueue(q, o)), 5000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path == "/pings") { var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(Pings.Dump(PingCam)), 5000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path == "/scenehandles") { var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(KeepIsland.Dump(Il2Cpp.SystemContext.Instance.SceneLoader)), 5000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path.StartsWith("/playerportal?")) { var nid = Uri.UnescapeDataString(Query(path, "n") ?? ""); var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(Probe.PlayerPortal(nid)), 10000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path.StartsWith("/ffto?")) { var hh = float.Parse(Query(path, "h"), CultureInfo.InvariantCulture); var r = GameAssets.Run(null, () => { var td = Il2Cpp.SceneContext.Instance.TimeDirector; float d = hh - td.CurrHour(); if (d <= 0) d += 24f; td.FastForwardTo(td.HoursFromNow(d)); return Encoding.ASCII.GetBytes($"fast-forwarding {d:F2} game hours to {hh}"); }, 5000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path == "/loaders") { var r = GameAssets.Run(null, () => {
                var sb = new StringBuilder();
                foreach (var l in Resources.FindObjectsOfTypeAll<Il2CppMonomiPark.SlimeRancher.Regions.RegionLoader>())
                {
                    if (!l) continue;
                    int npc = -1, nhc = -1; try { npc = l._nonProxiedRegions?.Count ?? -1; nhc = l._nonHibernatedRegions?.Count ?? -1; } catch { }
                    sb.Append($"loader on {l.gameObject.name} scene={l.gameObject.scene.name} en={l.enabled} act={l.gameObject.activeInHierarchy} np={npc} nh={nhc} pos={l.transform.position} ptr={l.Pointer}\n");
                }
                try { var parts = Il2Cpp.SceneContext.Instance.PlayerState._model.participants; sb.Append($"player model participants: {parts.Count}\n"); for (int i = 0; i < parts.Count; i++) { var o = parts[i]; var ob = o == null ? null : o.TryCast<Il2CppSystem.Object>(); sb.Append($"  [{i}] {(ob == null ? "null" : ob.GetIl2CppType().FullName)} ptr={(o == null ? IntPtr.Zero : o.Pointer)}\n"); } } catch (Exception e) { sb.Append("participants err " + e.Message + "\n"); }
                return Encoding.UTF8.GetBytes(sb.ToString()); }, 5000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path.StartsWith("/playerto?")) { float Qf(string n) => float.Parse(Query(path, n), CultureInfo.InvariantCulture); var to = new Vector3(Qf("x"), Qf("y"), Qf("z")); var r = GameAssets.Run(null, () => { var tp = UnityEngine.Object.FindObjectOfType<Il2Cpp.TeleportablePlayer>(); if (!tp) return Encoding.ASCII.GetBytes("no player"); tp.TeleportTo(to, tp.SceneGroup, new Il2CppSystem.Nullable<Vector3>(), false); return Encoding.ASCII.GetBytes("moved player to " + to); }, 5000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path == "/quitmenu") { var r = GameAssets.Run(null, () => { foreach (var m in Resources.FindObjectsOfTypeAll<Il2CppMonomiPark.SlimeRancher.UI.Pause.QuitPauseItemModel>()) { m.InvokeBehavior(); return Encoding.ASCII.GetBytes("invoked " + m.name); } return Encoding.ASCII.GetBytes("none"); }, 10000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path.StartsWith("/uiclick?")) { var q = Uri.UnescapeDataString(Query(path, "q") ?? ""); var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(Probe.UiClick(q)), 10000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path == "/mapproj") { var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(Probe.MapProj()), 10000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path.StartsWith("/typeinfo?")) { var q = Query(path, "t") ?? ""; Respond(s, "text/plain", Encoding.UTF8.GetBytes(Probe.TypeInfo(q))); }
            else if (path == "/silos") { var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(Probe.Silos()), 10000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path.StartsWith("/comps?")) { var q = Query(path, "q") ?? ""; var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(Probe.Comps(q)), 10000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path.StartsWith("/dronehome")) { PilotFor(path).goHome = true; Thread.Sleep(200); Respond(s, "text/plain", Encoding.ASCII.GetBytes("ok")); }
            else if (path.StartsWith("/frame.jpg")) Respond(s, "image/jpeg", PilotFor(path).LastJpeg ?? Array.Empty<byte>());
            else if (path.StartsWith("/main.jpg"))
            {
                int v = mainVersion; snapMain = true;
                for (int i = 0; i < 40 && mainVersion == v; i++) Thread.Sleep(50);
                Respond(s, "image/jpeg", LastMainJpeg ?? Array.Empty<byte>());
            }
            else if (path.StartsWith("/client.jpg"))
            {
                var p = PilotFor(path);
                int v = p.clientShotVersion;
                WsClient c; lock (clientLock) c = p.client;
                c?.EnqueueText("snap");
                for (int i = 0; i < 60 && p.clientShotVersion == v; i++) Thread.Sleep(50);
                Respond(s, "image/jpeg", p.LastClientShot ?? Array.Empty<byte>());
            }
            else if (path.StartsWith("/log")) { MelonLogger.Msg("page: " + Uri.UnescapeDataString(path)); Respond(s, "text/plain", Encoding.ASCII.GetBytes("ok")); }
            else if (path.StartsWith("/stats")) { var p = PilotFor(path); Respond(s, "application/json", Encoding.UTF8.GetBytes("{\"server\":" + p.LastStats + ",\"client\":" + p.LastClientStats + "}")); }
            else if (path == "/mapstate.json")
            {
                byte[] js;
                lock (mapStateLock)
                {
                    if (mapStateJson == null || NowMs - mapStateAt > 10000)
                    {
                        var r = GameAssets.Run(null, () => Encoding.UTF8.GetBytes(InWorld ? MapState.Read() : "{}"), 5000);
                        if (r != null) { mapStateJson = r; mapStateAt = NowMs; }
                    }
                    js = mapStateJson ?? Encoding.ASCII.GetBytes("{}");
                }
                Respond(s, "application/json", js);
            }
            else if (path.StartsWith("/mapfog/") || path == "/fog.json")
            {
                var name = path == "/fog.json" ? "fog.json" : Path.GetFileName(Uri.UnescapeDataString(path.Substring(8)));
                var f = path == "/fog.json" ? Path.Combine(dir, "fog.json") : Path.Combine(dir, "fog", name);
                if (File.Exists(f)) Respond(s, f.EndsWith(".png") ? "image/png" : "application/json", File.ReadAllBytes(f), 200, true);
                else Respond(s, "text/plain", Encoding.ASCII.GetBytes("none"), 404);
            }
            else if (path == "/map.jpg" || path == "/map.json")
            {
                var f = Path.Combine(dir, path.TrimStart('/'));
                if (File.Exists(f)) Respond(s, path.EndsWith(".jpg") ? "image/jpeg" : "application/json", File.ReadAllBytes(f), 200, true);
                else Respond(s, "text/plain", Encoding.ASCII.GetBytes("no map"), 404);
            }
            else if (path.StartsWith("/slimekill?")) { var pp = PilotFor(path); var src = Query(path, "src") ?? "test"; var kl = Query(path, "killer"); var r = GameAssets.Run(null, () => { if (pp.slime == null || !pp.slime.go) return Encoding.ASCII.GetBytes("no slime"); if (kl != null) pp.slime.killer = Uri.UnescapeDataString(kl); Il2Cpp.Destroyer.DestroyActor(pp.slime.go, src, false); return Encoding.ASCII.GetBytes("killed"); }, 5000); Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout")); }
            else if (path.StartsWith("/slimebody?")) { var pp = PilotFor(path); pp.bodyWant = Query(path, "b") ?? "drone"; Respond(s, "text/plain", Encoding.ASCII.GetBytes("ok " + pp.bodyWant)); }
            else if (path.StartsWith("/slimeeat?"))
            {
                float Qf(string n) => float.Parse(Query(path, n), CultureInfo.InvariantCulture);
                var pp = PilotFor(path); var at = new Vector3(Qf("x"), Qf("y"), Qf("z"));
                var r = GameAssets.Run(null, () =>
                {
                    if (pp.slime == null) return Encoding.ASCII.GetBytes("no slime");
                    Il2Cpp.Identifiable best = null; float bd = 3f;
                    foreach (var c in Physics.OverlapSphere(at, 3f)) { var idc = c ? c.GetComponentInParent<Il2Cpp.Identifiable>() : null; if (idc && (!pp.slime.go || idc.gameObject.Pointer != pp.slime.go.Pointer)) { var dd = (idc.transform.position - at).magnitude; if (dd < bd) { bd = dd; best = idc; } } }
                    return Encoding.ASCII.GetBytes(best ? best.identType.name + " -> " + pp.slime.WantEat(best.gameObject) : "nothing there");
                }, 5000);
                Respond(s, "text/plain", r ?? Encoding.ASCII.GetBytes("timeout"));
            }
            else if (path == "/slimes.json")
            {
                var r = GameAssets.Run(null, () =>
                {
                    var items = SlimeBody.BaseSlimes().Select(d => "{\"id\":\"" + JsonEsc(d.name) + "\",\"name\":\"" + JsonEsc(SafeName(d)) + "\",\"icon\":\"/slimeicon/" + Uri.EscapeDataString(d.name) + ".png\",\"known\":" + (SlimeBody.Known(d) ? "true" : "false") + "}");
                    return Encoding.UTF8.GetBytes("[" + string.Join(",", items) + "]");
                }, 10000);
                Respond(s, "application/json", r ?? Encoding.ASCII.GetBytes("[]"));
            }
            else if (path.StartsWith("/slimeicon/"))
            {
                var nm = Uri.UnescapeDataString(path["/slimeicon/".Length..]).Replace(".png", "");
                var r = GameAssets.Run("slimeicon:" + nm, () => { var d = SlimeBody.Find(nm); return d && d.Icon ? GameAssets.SpritePng(d.Icon, 256) : null; }, 10000);
                if (r != null) Respond(s, "image/png", r, 200, true); else Respond(s, "text/plain", Encoding.ASCII.GetBytes("no icon"), 404);
            }
            else if (path == "/manifest.json")
                Respond(s, "application/manifest+json", Encoding.UTF8.GetBytes("{\"name\":\"lil-buddy\",\"short_name\":\"lil-buddy\",\"start_url\":\"/\",\"display\":\"fullscreen\",\"orientation\":\"landscape\",\"background_color\":\"#1b2a4a\",\"theme_color\":\"#1b2a4a\",\"icons\":[{\"src\":\"/appicon.png\",\"sizes\":\"256x256\",\"type\":\"image/png\"}]}"));
            else if (path == "/appicon.png")
            {
                var r = GameAssets.Run("appicon", () => GameAssets.NamedPng("iconDroneHappy", 256), 10000);
                if (r != null) Respond(s, "image/png", r, 200, true); else Respond(s, "text/plain", Encoding.ASCII.GetBytes("no icon"), 404);
            }
            else if (path == "/" || path.StartsWith("/?") || path.StartsWith("/index"))
            {
                var over = Path.Combine(dir, "page.html");
                string html;
                if (File.Exists(over)) html = File.ReadAllText(over);
                else
                {
                    using var rs = typeof(DroneCamMod).Assembly.GetManifestResourceStream("DroneCam.page.html");
                    html = new StreamReader(rs).ReadToEnd();
                }
                Respond(s, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(html.Replace("__PAGEVER__", PageVer())));
            }
            else Respond(s, "text/plain", Encoding.ASCII.GetBytes("not found"), 404);
            tcp.Close();
        }
        catch (Exception e) { MelonLogger.Warning("conn: " + e.Message); try { tcp.Close(); } catch { } }
    }

    static string ReadHeaders(NetworkStream s)
    {
        var sb = new StringBuilder();
        var buf = new byte[1];
        while (sb.Length < 16384)
        {
            if (s.Read(buf, 0, 1) <= 0) return null;
            sb.Append((char)buf[0]);
            if (sb.Length >= 4 && sb[^1] == '\n' && sb[^2] == '\r' && sb[^3] == '\n' && sb[^4] == '\r') return sb.ToString();
        }
        return null;
    }
}

public class WsClient
{
    readonly TcpClient tcp;
    readonly NetworkStream s;
    readonly DroneCamMod mod;
    readonly BlockingCollection<(uint id, byte op, byte[] data)> outq = new();
    public volatile bool Alive = true;
    public bool IsBot;
    public volatile Pilot pilot;
    public readonly string Remote;

    internal WsClient(TcpClient t, DroneCamMod m) { tcp = t; s = t.GetStream(); mod = m; Remote = t.Client.RemoteEndPoint?.ToString() ?? "?"; }

    public void EnqueueBinary(uint id, byte[] d) { if (Alive) try { outq.Add((id, 2, d)); } catch { } }
    public void EnqueueText(string t) { if (Alive) try { outq.Add((0, 1, Encoding.UTF8.GetBytes(t))); } catch { } }

    public void Close()
    {
        if (!Alive) return;
        Alive = false;
        try { tcp.Close(); } catch { }
        try { outq.CompleteAdding(); } catch { }
        mod.OnDisconnect(this);
    }

    public void Run()
    {
        new Thread(SendLoop) { IsBackground = true, Name = "DroneCamSend" }.Start();
        try
        {
            while (Alive)
            {
                var (op, data) = ReadFrame();
                if (op == 8 || data == null) break;
                if (op == 9) { outq.Add((0, 10, data)); continue; }
                if (op != 1) continue;
                try { mod.OnText(this, Encoding.UTF8.GetString(data)); } catch (Exception e) { MelonLogger.Warning("msg: " + e.Message); }
            }
        }
        catch (Exception e) { if (Alive) MelonLogger.Msg("reader: " + e.GetBaseException().Message); }
        Close();
    }

    void SendLoop()
    {
        try
        {
            foreach (var (id, op, data) in outq.GetConsumingEnumerable())
            {
                var hdr = new byte[10];
                int n;
                hdr[0] = (byte)(0x80 | op);
                if (data.Length < 126) { hdr[1] = (byte)data.Length; n = 2; }
                else if (data.Length < 65536) { hdr[1] = 126; hdr[2] = (byte)(data.Length >> 8); hdr[3] = (byte)data.Length; n = 4; }
                else { hdr[1] = 127; for (int i = 0; i < 8; i++) hdr[9 - i] = (byte)((long)data.Length >> (8 * i)); n = 10; }
                s.Write(hdr, 0, n);
                s.Write(data, 0, data.Length);
                if (op == 2) pilot?.MarkSent(id);
            }
        }
        catch { }
        Close();
    }

    (int op, byte[] data) ReadFrame()
    {
        var h = ReadN(2);
        if (h == null) return (8, null);
        int op = h[0] & 0x0f;
        bool masked = (h[1] & 0x80) != 0;
        long len = h[1] & 0x7f;
        if (len == 126) { var e = ReadN(2); len = (e[0] << 8) | e[1]; }
        else if (len == 127) { var e = ReadN(8); len = 0; for (int i = 0; i < 8; i++) len = (len << 8) | e[i]; }
        var mask = masked ? ReadN(4) : null;
        var d = ReadN((int)len);
        if (d == null) return (8, null);
        if (masked) for (int i = 0; i < d.Length; i++) d[i] ^= mask[i & 3];
        return (op, d);
    }

    byte[] ReadN(int n)
    {
        var b = new byte[n];
        int o = 0;
        while (o < n)
        {
            int r = s.Read(b, o, n - o);
            if (r <= 0) return null;
            o += r;
        }
        return b;
    }
}
