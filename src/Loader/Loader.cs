using System.Reflection;
using MelonLoader;

[assembly: MelonInfo(typeof(DroneCamLoader.Loader), "lil-buddy", "1.0.0", "hesto")]
[assembly: MelonGame("MonomiPark", "SlimeRancher2")]

namespace DroneCamLoader;

/// Loads UserData/DroneCam/DroneCam.Core.dll from bytes and swaps in a new copy whenever the file changes,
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
        path = Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, "DroneCam", "DroneCam.Core.dll");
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
