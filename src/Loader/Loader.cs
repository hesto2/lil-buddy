using System.Reflection;
using MelonLoader;

[assembly: MelonInfo(typeof(DroneCamLoader.Loader), "lil-buddy", "0.1.0", "hesto2")]
[assembly: MelonGame("MonomiPark", "SlimeRancher2")]

namespace DroneCamLoader;

/// Loads UserData/LilBuddy/LilBuddy.Core.dll from bytes and swaps in a new copy whenever the file changes,
/// so the drone can be rebuilt and redeployed without restarting the game.
public class Loader : MelonMod
{
    string path;
    DateTime stamp;
    double nextCheck;
    readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    Action lateUpdate, stop;
    bool failed;
    int gen;

    public override void OnInitializeMelon()
    {
        var userData = MelonLoader.Utils.MelonEnvironment.UserDataDirectory;
        var dir = Path.Combine(userData, "LilBuddy");
        // installs from before the rename used UserData/DroneCam/DroneCam.Core.dll: move them over once
        try
        {
            var old = Path.Combine(userData, "DroneCam");
            if (!Directory.Exists(dir) && Directory.Exists(old)) { Directory.Move(old, dir); LoggerInstance.Msg("moved UserData/DroneCam to UserData/LilBuddy"); }
            var oldCore = Path.Combine(dir, "DroneCam.Core.dll");
            if (File.Exists(oldCore) && !File.Exists(Path.Combine(dir, "LilBuddy.Core.dll"))) File.Move(oldCore, Path.Combine(dir, "LilBuddy.Core.dll"));
        }
        catch (Exception e) { LoggerInstance.Warning("moving the old folder failed: " + e.Message); }
        path = Path.Combine(dir, "LilBuddy.Core.dll");
        Load();
    }

    void Load()
    {
        try
        {
            if (!File.Exists(path)) { LoggerInstance.Warning("missing " + path); return; }
            var t = File.GetLastWriteTimeUtc(path);
            if (DateTime.UtcNow - t < TimeSpan.FromMilliseconds(600)) return; // still being written
            byte[] bytes = File.ReadAllBytes(path);
            stamp = t;
            if (stop != null)
            {
                try { stop(); } catch (Exception e) { LoggerInstance.Warning("stop: " + e.Message); }
                stop = null; lateUpdate = null;
            }
            var asm = new System.Runtime.Loader.AssemblyLoadContext("DroneCamCore" + (++gen)).LoadFromStream(new MemoryStream(bytes));
            var core = asm.GetType("DroneCam.Core", true);
            var start = (Action)Delegate.CreateDelegate(typeof(Action), core.GetMethod("Start"));
            lateUpdate = (Action)Delegate.CreateDelegate(typeof(Action), core.GetMethod("LateUpdate"));
            stop = (Action)Delegate.CreateDelegate(typeof(Action), core.GetMethod("Stop"));
            start();
            failed = false;
            LoggerInstance.Msg($"loaded core {core.GetField("Version")?.GetValue(null)} ({bytes.Length / 1024} KB)");
        }
        catch (Exception e) { LoggerInstance.Error("load failed: " + e); }
    }

    public override void OnLateUpdate()
    {
        double now = clock.Elapsed.TotalSeconds;
        if (now >= nextCheck)
        {
            nextCheck = now + 1.0;
            try { if (File.Exists(path) && File.GetLastWriteTimeUtc(path) != stamp) Load(); } catch { }
        }
        if (lateUpdate == null) return;
        try { lateUpdate(); }
        catch (Exception e) { if (!failed) { failed = true; LoggerInstance.Error("core: " + e); } }
    }

    public override void OnApplicationQuit() { try { stop?.Invoke(); } catch { } }
}
