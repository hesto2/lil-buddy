using MelonLoader;

namespace DroneCam;

/// The Ally kept showing "Your controller may have been disconnected" while its built-in controller was fine.
/// Log every disconnect the game reports, and skip the popup when the device is still plugged in and working.
public static class PadAlert
{
    static HarmonyLib.Harmony h;
    public static int Skipped, Shown;

    public static void Setup()
    {
        if (h != null) return;
        try
        {
            h = new HarmonyLib.Harmony("lilbuddy.padalert");
            h.UnpatchSelf();
            var t = typeof(Il2CppMonomiPark.SlimeRancher.Input.InputDeviceTracker);
            var bf = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            var m = t.GetMethod("NotifyDeviceDisconnected", bf);
            if (m == null) { MelonLogger.Warning("pad alert: NotifyDeviceDisconnected not found"); return; }
            h.Patch(m, prefix: new HarmonyLib.HarmonyMethod(typeof(PadAlert).GetMethod(nameof(Prefix), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)));
            // the popup itself: InputInterruptedHandler (OnDeviceDisconnected -> HandleDeviceDisconnected shows it)
            var ih = typeof(Il2CppMonomiPark.SlimeRancher.Input.InputInterruptedHandler);
            var od = ih.GetMethod("OnDeviceDisconnected", bf);
            if (od != null) h.Patch(od, prefix: new HarmonyLib.HarmonyMethod(typeof(PadAlert).GetMethod(nameof(Prefix), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)));
            foreach (var n in new[] { "HandleDeviceDisconnected", "RetryNotifyDeviceDisconnected", "HandleDeviceDisconnectPostSceneGroupLoaded", "HandleDeviceDisconnectAfterDeathLockChanged" })
            {
                var hm = ih.GetMethod(n, bf);
                if (hm != null) h.Patch(hm, prefix: new HarmonyLib.HarmonyMethod(typeof(PadAlert).GetMethod(nameof(HandlerPrefix), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)));
                else MelonLogger.Warning("pad alert: no " + n);
            }
            MelonLogger.Msg("pad alert guard on (tracker + interrupted handler, " + (od != null) + ")");
        }
        catch (Exception e) { MelonLogger.Warning("pad alert: " + e.Message); try { h?.UnpatchSelf(); } catch { } h = null; }
    }

    /// Whoever opened it: if a "controller may have been disconnected" popup is up while a gamepad is connected,
    /// close it with its own Resume action (so the game unlocks input/unpauses the normal way). Call ~1/s.
    public static string Watch(bool force = false)
    {
        string res = null;
        try
        {
            if (!force && UnityEngine.InputSystem.Gamepad.all.Count == 0) return null;
            // the game lost track of its input device altogether: give it the gamepad back
            foreach (var tr in UnityEngine.Object.FindObjectsOfType<Il2CppMonomiPark.SlimeRancher.Input.InputDeviceTracker>())
            {
                if (!tr || tr.CurrentDevice != null) continue;
                UnityEngine.InputSystem.Gamepad gp = null; foreach (var g in UnityEngine.InputSystem.Gamepad.all) { gp = g; break; }
                if (gp == null) break;
                bool ok = false; try { ok = tr.SetInputDevice(gp, true); } catch (Exception e) { MelonLogger.Warning("pad alert set device: " + e.Message); }
                Restored++;
                MelonLogger.Msg($"pad alert: the game had no input device; gave it {gp.name} -> {ok}, now {(tr.CurrentDevice != null ? tr.CurrentDevice.name : "null")} (x{Restored})");
            }
            foreach (var pp in UnityEngine.Object.FindObjectsOfType<Il2CppMonomiPark.SlimeRancher.UI.Popup.PopupPrompt>())
            {
                if (!pp || !pp.gameObject.activeInHierarchy) continue;
                string txt = "";
                foreach (var t in pp.GetComponentsInChildren<Il2CppTMPro.TextMeshProUGUI>(true)) if (t && t.text != null) txt += t.text + " ";
                if (!txt.ToLowerInvariant().Contains("disconnected")) continue;
                string how;
                if (tried.Add((IntPtr)pp.GetInstanceID()))
                {
                    try { pp.PerformPositiveAction(); how = "resume"; }
                    catch (Exception e) { how = "resume failed (" + e.Message + "), removed"; pp.gameObject.SetActive(false); UnityEngine.Object.Destroy(pp.gameObject); }
                }
                else { how = "still open after resume: removed"; pp.gameObject.SetActive(false); UnityEngine.Object.Destroy(pp.gameObject); }
                Closed++;
                res = $"closed the controller-disconnected popup #{pp.GetInstanceID()} ({how}, pads={UnityEngine.InputSystem.Gamepad.all.Count}, popups={UnityEngine.Object.FindObjectsOfType<Il2CppMonomiPark.SlimeRancher.UI.Popup.PopupPrompt>().Length}, x{Closed})";
                MelonLogger.Msg("pad alert: " + res);
            }
        }
        catch (Exception e) { if (!watchErr) { watchErr = true; MelonLogger.Warning("pad alert watch: " + e.Message); } }
        return res;
    }
    static bool watchErr; public static int Closed, Restored; static readonly HashSet<IntPtr> tried = new();

    // ---------- window focus ----------
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, IntPtr extra);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

    static IntPtr GameWindow() { try { return System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle; } catch { return IntPtr.Zero; } }
    public static bool GameFocused { get { var w = GameWindow(); return w != IntPtr.Zero && GetForegroundWindow() == w; } }

    /// Bring the game window to the front (a game started remotely never gets focus: keyboard/mouse then go nowhere
    /// and the Ally's buttons act on Windows). Returns a status line.
    public static string FocusGame()
    {
        var w = GameWindow();
        if (w == IntPtr.Zero) return "no game window";
        var fg = GetForegroundWindow();
        if (fg == w) return "already focused";
        try
        {
            uint fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0, me = GetCurrentThreadId();
            if (fgThread != 0 && fgThread != me) AttachThreadInput(me, fgThread, true);
            keybd_event(0x12, 0, 0, IntPtr.Zero); keybd_event(0x12, 0, 2, IntPtr.Zero);   // a tap of Alt lets a background app take the foreground
            ShowWindow(w, 9); BringWindowToTop(w); SetForegroundWindow(w);
            if (fgThread != 0 && fgThread != me) AttachThreadInput(me, fgThread, false);
        }
        catch (Exception e) { return "focus failed: " + e.Message; }
        return GetForegroundWindow() == w ? $"focused the game (was {fg})" : $"could not take focus (foreground {GetForegroundWindow()})";
    }

    public static void Remove() { try { h?.UnpatchSelf(); } catch { } h = null; }

    /// The popup step: skip it if the device it's about is still connected.
    static bool HandlerPrefix(Il2CppMonomiPark.SlimeRancher.Input.InputInterruptedHandler __instance, System.Reflection.MethodBase __originalMethod)
    {
        try
        {
            UnityEngine.InputSystem.InputDevice d = null;
            try { d = __instance._pendingDisconnectedDevice; } catch { }
            int pads = UnityEngine.InputSystem.Gamepad.all.Count;
            bool still = d != null ? d.added : pads > 0;
            MelonLogger.Msg($"pad alert: {__originalMethod.Name} device='{(d != null ? d.name : "null")}' added={d?.added} enabled={d?.enabled} pads={pads} -> {(still ? "no popup" : "popup")}");
            if (!still) return true;
            if (d != null && !d.enabled) UnityEngine.InputSystem.InputSystem.EnableDevice(d);
            try { __instance._pendingDisconnectedDevice = null; } catch { }
            Skipped++;
            return false;
        }
        catch (Exception e) { MelonLogger.Warning("pad alert handler: " + e.Message); return true; }
    }

    static bool Prefix(UnityEngine.InputSystem.InputDevice __0)
    {
        try
        {
            var d = __0;
            bool still = d != null && d.added;
            if (still && !d.enabled) UnityEngine.InputSystem.InputSystem.EnableDevice(d);   // switched off (focus change), not gone
            int pads = UnityEngine.InputSystem.Gamepad.all.Count;
            if (still || (d == null && pads > 0))
            {
                Skipped++;
                MelonLogger.Msg($"pad alert: game said '{(d != null ? d.name : "null")}' disconnected but it's still connected (added={d?.added} enabled={d?.enabled}, pads={pads}) -> no popup (x{Skipped})");
                return false;
            }
            Shown++;
            MelonLogger.Msg($"pad alert: '{(d != null ? d.name : "null")}' really disconnected (added={d?.added} enabled={d?.enabled}, pads={pads}) -> popup");
        }
        catch (Exception e) { MelonLogger.Warning("pad alert prefix: " + e.Message); }
        return true;
    }
}
