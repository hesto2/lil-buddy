using System.Collections.Concurrent;
using UnityEngine;

namespace DroneCam;

/// One kid's drone: their phone connection, the drone itself, its vac + container, paint job, camera, stream state and stats.
public class Pilot
{
    public double lastPingAt;
    public readonly int idx;
    public string Name => "drone" + (idx + 1);

    // phone
    public WsClient client;           // guarded by DroneCamMod.clientLock
    public bool ownerIsBot;           // the owner is a test bot (bots may only reuse drones bots own)
    public string phoneId;            // the phone that last flew this drone (it gets it back on reconnect)
    public double lastSeen;
    public readonly object inputLock = new();
    public DroneInput input;

    // drone + vac
    public Drone drone;
    public readonly DroneVac vac;
    public bool HasDrone => drone != null && drone.root;
    public Vector3 Where => slime != null && slime.go ? slime.Pos : drone != null ? drone.pos : Vector3.zero;
    public int slotSentVersion = -1; public WsClient slotSentTo; public bool aimSent;
    public volatile float[] teleport;
    public volatile bool goHome;
    // slime mode: what the kid picked ("drone" or a slime's IdentifiableType name), and the live slime body
    public volatile string bodyWant = "drone"; public string bodyHave = "drone";
    public SlimeBody slime; public string bodySent = ""; public WsClient bodySentTo;
    public float camDyaw, camDpitch; public readonly object camLock = new();
    public volatile int actRequests;
    public readonly WorldTag tag = new();
    public int statsSent = -1;
    public bool hadVacError;
    public double nextPortal, lastFarMsg; public bool portalLock; public Vector3 outsidePos;   // teleporter use
    public double nextLoaderTry; public bool loggedUnreg;
    public string seenSent = ""; public WsClient seenSentTo; public double nextSeen;   // what the crosshair is on (game-style name + info)

    // paint job: shell, trim, lights (hex), persisted per drone
    public volatile string look; public volatile int lookVersion;
    public volatile string nick = "";      // the name the kid typed on the start screen
    public int lookApplied = -1, lookSentVersion = -1; public WsClient lookSentTo;
    readonly string lookPath, ownerPath;
    static readonly string[] DefaultLooks = { "ffc21a 4a5478 5af2ff", "ff7eb6 4a5478 5fd068" };

    // camera + capture
    public Camera cam;
    public RenderTexture rt;
    public int curW, curH;
    public double lastCapture, captureCt;
    public bool wantAsync;
    public readonly ConcurrentDictionary<uint, (double capture, double sent)> inflight = new();
    public byte[] LastJpeg, LastClientShot;
    public volatile int clientShotVersion;

    // stats (one line per second per drone)
    public readonly object statLock = new();
    public int sSent, sAcked, sSkipped, sErr, sFrames;
    public double sCapture, sEncode, sBytes, sFrameMs, sQueue, sGpuWait, sStall;
    public readonly List<double> sRtt = new(), sAge = new(), sDecode = new();
    public string LastStats = "{}", LastClientStats = "{}";

    // adaptive quality
    public int abrLevel, abrGood; public double abrHoldUntil;
    public volatile int effQ = 55;

    public Pilot(int i, string dir)
    {
        idx = i;
        vac = new DroneVac(i);
        lookPath = Path.Combine(dir, i == 0 ? "look.txt" : $"look{i + 1}.txt");
        look = DefaultLooks[Math.Min(i, DefaultLooks.Length - 1)];
        try { if (File.Exists(lookPath)) look = NormLook(File.ReadAllText(lookPath)); } catch { }
        // remember which phone flies this drone, so a reload or game restart gives every phone its own drone back
        ownerPath = Path.Combine(dir, i == 0 ? "owner.txt" : $"owner{i + 1}.txt");
        try { if (File.Exists(ownerPath)) phoneId = File.ReadAllText(ownerPath).Trim() is { Length: > 0 } o ? o : null; } catch { }
    }

    public void SetOwner(string id)
    {
        if (id == phoneId) return;
        phoneId = id;
        try { File.WriteAllText(ownerPath, id ?? ""); } catch { }
    }

    public static (Color b, Color t, Color l) ParseLook(string s)
    {
        var a = (s ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Color G(int i, Color d) => a.Length > i ? Drone.Hex(a[i], d) : d;
        return (G(0, new Color(1f, .76f, .1f)), G(1, new Color(.29f, .33f, .47f)), G(2, new Color(.35f, .95f, 1f)));
    }
    public static string NormLook(string s) { var (b, t, l) = ParseLook(s); return $"{Drone.Hex(b)} {Drone.Hex(t)} {Drone.Hex(l)}"; }

    /// From the phone's start screen: "rrggbb name with spaces". The colour paints the shell; trim and lights stay friendly defaults.
    public void SetIdentity(string s)
    {
        var a = (s ?? "").Trim().Split(' ', 2);
        var col = Drone.Hex(a[0], new Color(1f, .76f, .1f));
        var n = a.Length > 1 ? new string(a[1].Where(ch => char.IsLetterOrDigit(ch) || ch == ' ' || ch == '-' || ch == '_').ToArray()).Trim() : "";
        nick = n.Length > 14 ? n[..14] : n;
        var l = ParseLook(look);
        SetLook($"{Drone.Hex(col)} {Drone.Hex(l.t)} {Drone.Hex(l.l)}");
    }

    public string DisplayName => string.IsNullOrWhiteSpace(nick) ? "Drone " + (idx + 1) : nick;

    public void SetLook(string s)
    {
        look = NormLook(s);
        lookVersion++;
        try { File.WriteAllText(lookPath, look); } catch { }
    }

    public void MarkSent(uint id)
    {
        if (inflight.TryGetValue(id, out var v)) inflight[id] = (v.capture, DroneCamMod.NowMs);
    }

    public void DestroyDrone()
    {
        try { drone?.Destroy(); } catch { }
        drone = null;
        try { slime?.Destroy(); } catch { }
        slime = null; bodyHave = "drone";
        try { tag.Destroy(); } catch { }
    }

    public void ReleaseCamera()
    {
        try { if (cam) UnityEngine.Object.Destroy(cam.gameObject); } catch { }
        try { if (rt) { rt.Release(); UnityEngine.Object.Destroy(rt); } } catch { }
        cam = null; rt = null; curW = curH = 0;
    }
}
