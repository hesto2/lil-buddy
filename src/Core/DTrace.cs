using Il2Cpp;
using UnityEngine;

namespace DroneCam;

/// Test tool: logs every way the game deletes an object (Destroyer.* and GameModel.Destroy*Model) with the object's id,
/// type and the "source" text the game passes, to UserData/DroneCam/dtrace.log. Used to find deletes that Ranching
/// Together doesn't send to the other game. rt dtrace on|off
public static class DTrace
{
    static HarmonyLib.Harmony h;
    static readonly object fileLock = new();
    static string path;

    public static string Set(bool on)
    {
        if (!on)
        {
            try { h?.UnpatchSelf(); } catch { }
            h = null; return "dtrace off";
        }
        if (h != null) return "dtrace already on";
        path = System.IO.Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, Core.Folder, "dtrace.log");
        h = new HarmonyLib.Harmony("lilbuddy.dtrace");
        var pre = new HarmonyLib.HarmonyMethod(typeof(DTrace).GetMethod(nameof(Prefix), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic));
        int n = 0; var names = new List<string>();
        var targets = new List<System.Reflection.MethodInfo>();
        foreach (var m in typeof(Destroyer).GetMethods(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly))
            if (m.Name.StartsWith("Destroy")) targets.Add(m);
        foreach (var m in typeof(Il2CppMonomiPark.SlimeRancher.DataModel.GameModel).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly))
            if (m.Name == "DestroyIdentifiableModel") targets.Add(m);
        foreach (var m in typeof(ResourceCycle).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly))
            if (m.Name == "DestroyWithFX" || m.Name == "ImmediatelyRot") targets.Add(m);
        foreach (var m in targets)
        {
            try { h.Patch(m, prefix: pre); n++; names.Add(m.DeclaringType.Name + "." + m.Name + "(" + string.Join(",", m.GetParameters().Select(p => p.ParameterType.Name)) + ")"); }
            catch (Exception e) { names.Add("FAILED " + m.Name + ": " + e.Message); }
        }
        Write("---- dtrace on: " + string.Join(" ; ", names));
        return $"dtrace on ({n} methods)";
    }

    static void Write(string s)
    {
        try { lock (fileLock) System.IO.File.AppendAllText(path, $"[{DateTime.Now:HH:mm:ss.fff}] {s}\n"); } catch { }
    }

    static string Describe(object o)
    {
        try
        {
            switch (o)
            {
                case null: return "null";
                case string s: return "\"" + s + "\"";
                case GameObject go:
                {
                    var ia = go ? go.GetComponent<IdentifiableActor>() : null;
                    if (ia && ia._model != null) return $"#{ia._model.actorId.Value}:{ia._model.ident?.name}";
                    return "go:" + (go ? go.name : "dead");
                }
                case Il2CppMonomiPark.SlimeRancher.DataModel.IdentifiableModel im: return $"#{im.actorId.Value}:{im.ident?.name}{(im.GetGameObject() ? "" : "(no go)")}";
                case Component c:
                {
                    if (!c) return "dead";
                    var ia = c.GetComponent<IdentifiableActor>();
                    return ia && ia._model != null ? $"#{ia._model.actorId.Value}:{ia._model.ident?.name}" : c.GetType().Name + ":" + c.name;
                }
                case Il2CppMonomiPark.SlimeRancher.DataModel.ActorId id: return "#" + id.Value;
                default: return o.ToString();
            }
        }
        catch { return "?"; }
    }

    static void Prefix(System.Reflection.MethodBase __originalMethod, object[] __args, object __instance)
    {
        try
        {
            var who = __instance is ResourceCycle rc ? Describe(rc) + " " : "";
            Write($"{__originalMethod.DeclaringType.Name}.{__originalMethod.Name} {who}" + string.Join(" ", (__args ?? Array.Empty<object>()).Select(Describe)));
        }
        catch { }
    }
}
