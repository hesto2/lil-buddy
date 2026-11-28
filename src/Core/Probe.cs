using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.Player.PlayerItems;
using Il2Cpp;
using UnityEngine;

namespace DroneCam;

/// Debug: dump components (type + readable fields/properties) whose type name matches q, across the scene.
public static class Probe
{
    public static string Regions()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var r in UnityEngine.Object.FindObjectsOfType<Il2CppMonomiPark.SlimeRancher.Regions.Region>())
        {
            string b = "?";
            try { var bb = r.Bounds; b = $"center {bb.center} size {bb.size}"; } catch { b = "pos " + r.transform.position; }
            sb.Append($"{r.name} proxied={r.Proxied} hibernated={r.Hibernated} {b}\n");
        }
        return sb.ToString();
    }

    /// Debug: list the methods/properties of components whose type name is exactly q.
    public static string Methods(string q)
    {
        foreach (var c in Resources.FindObjectsOfTypeAll<Component>())
        {
            if (!c) continue;
            var t = c.GetIl2CppType();
            if (t.Name != q) continue;
            var sb = new System.Text.StringBuilder(t.FullName + "\n");
            for (var tt = t; tt != null && tt.Name != "MonoBehaviour"; tt = tt.BaseType)
                foreach (var m in tt.GetMethods(Il2CppSystem.Reflection.BindingFlags.Instance | Il2CppSystem.Reflection.BindingFlags.Static | Il2CppSystem.Reflection.BindingFlags.Public | Il2CppSystem.Reflection.BindingFlags.NonPublic | Il2CppSystem.Reflection.BindingFlags.DeclaredOnly))
                {
                    var ps = string.Join(", ", m.GetParameters().Select(x => x.ParameterType.Name + " " + x.Name));
                    sb.Append($"  {tt.Name}: {m.ReturnType.Name} {m.Name}({ps})\n");
                }
            return sb.ToString();
        }
        return "nothing";
    }

    public static string TypeMethods(Il2CppSystem.Type t)
    {
        var sb = new System.Text.StringBuilder(t.FullName + "\n");
        foreach (var m in t.GetMethods(Il2CppSystem.Reflection.BindingFlags.Instance | Il2CppSystem.Reflection.BindingFlags.Public | Il2CppSystem.Reflection.BindingFlags.NonPublic | Il2CppSystem.Reflection.BindingFlags.DeclaredOnly))
            sb.Append($"  {m.ReturnType.Name} {m.Name}({string.Join(", ", m.GetParameters().Select(x => x.ParameterType.Name + " " + x.Name))})\n");
        return sb.ToString();
    }

    public static string Near(Vector3 c, float r, bool list = false)
    {
        if (list)
            return string.Join("\n", UnityEngine.Object.FindObjectsOfType<Vacuumable>().Where(v => v && (v.transform.position - c).magnitude <= r)
                .Select(v => string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} {1:F1} {2:F1} {3:F1}", v.name.Replace("(Clone)", ""), v.transform.position.x, v.transform.position.y, v.transform.position.z)));
        var counts = new SortedDictionary<string, int>();
        foreach (var v in UnityEngine.Object.FindObjectsOfType<Vacuumable>())
            if (v && (v.transform.position - c).magnitude <= r) { var k = v.name.Replace("(Clone)", ""); counts[k] = counts.GetValueOrDefault(k) + 1; }
        return string.Join("\n", counts.Select(kv => $"{kv.Key} x{kv.Value}"));
    }

    /// Debug cleanup: put loose plorts within r of c back into the nearest active collector/silo (what the collector does itself).
    public static string Tidy(Vector3 c, float r)
    {
        SiloStorage best = null; float bd = 1e9f;
        foreach (var st in UnityEngine.Object.FindObjectsOfType<SiloStorage>())
            if (st.IsActive() && (st.transform.position - c).magnitude < bd) { best = st; bd = (st.transform.position - c).magnitude; }
        if (!best) return "no storage";
        int moved = 0, full = 0;
        foreach (var v in UnityEngine.Object.FindObjectsOfType<Vacuumable>())
        {
            if (!v || (v.transform.position - c).magnitude > r || v.IsCaptive() || v.IsHeld()) continue;
            var id = v._identifiable ? v._identifiable.identType : null;
            if (!id || !id.name.EndsWith("Plort")) continue;
            int slot = -1;
            for (int i = 0; i < 12; i++)
            {
                try { var t = best.GetSlotIdentifiable(i); if (t && t.name == id.name) { slot = i; break; } if (slot < 0 && best.GetSlotCount(i) == 0 && !t) slot = -2 - i; } catch { break; }
            }
            if (slot < -1) slot = -2 - slot;
            if (slot < 0 || !best.MaybeAddAsResource(id, slot, 1, false)) { full++; continue; }
            Destroyer.DestroyActor(v.gameObject, "DroneCam.tidy", false);
            moved++;
        }
        return $"put {moved} back into {best.name} ({full} didn't fit)";
    }

    /// Debug: every component on (and under) the first object whose name contains q.
    public static string Obj(string q)
    {
        q = q.ToLowerInvariant();
        foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
        {
            if (!t || !t.gameObject.scene.IsValid() || !t.name.ToLowerInvariant().Contains(q)) continue;
            var sb = new System.Text.StringBuilder($"{t.name} act={t.gameObject.activeInHierarchy} pos={t.position}\n");
            foreach (var c in t.GetComponentsInChildren<Component>(true))
                if (c) sb.Append($"  {c.name}: {c.GetIl2CppType().FullName}{(c.TryCast<Collider>() is Collider col ? $" trigger={col.isTrigger} layer={LayerMask.LayerToName(c.gameObject.layer)}" : "")}\n");
            return sb.ToString();
        }
        return "nothing";
    }

    /// Repair: any resource node knocked off its spawner goes back on it, frozen in place.
    public static string FixNodes()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var n in UnityEngine.Object.FindObjectsOfType<ResourceNode>())
        {
            var sp = n.transform.parent;
            if (!sp) continue;
            var rb = n.GetComponent<Rigidbody>();
            sb.Append($"{sp.name}: node at {n.transform.position} spawner {sp.position} kinematic {(rb ? rb.isKinematic : false)}\n");
            if ((n.transform.position - sp.position).magnitude < 0.5f) continue;
            if (rb) { rb.velocity = Vector3.zero; rb.angularVelocity = Vector3.zero; rb.isKinematic = true; }
            n.transform.SetPositionAndRotation(sp.position, sp.rotation);
            sb.Append($"   -> moved back to {n.transform.position}\n");
        }
        return sb.ToString();
    }

    public static string Objects(string q)
    {
        var sb = new System.Text.StringBuilder(); q = q.ToLowerInvariant();
        foreach (var o in Resources.FindObjectsOfTypeAll<UnityEngine.Object>())
        {
            if (!o || sb.Length > 40000) continue;
            var tn = o.GetIl2CppType().FullName;
            if (tn.StartsWith("UnityEngine.") && !tn.Contains("Sprite") && !tn.Contains("Texture")) continue;
            if (tn.ToLowerInvariant().Contains(q) || o.name.ToLowerInvariant().Contains(q)) sb.Append($"{tn} '{o.name}'\n");
        }
        return sb.ToString();
    }

    /// Debug: dump an il2cpp object's fields, following a dotted path of field names from a component.
    public static string Dig(string type, string path)
    {
        Il2CppSystem.Object cur = null;
        foreach (var c in Resources.FindObjectsOfTypeAll<Component>()) if (c && c.GetIl2CppType().Name == type) { cur = c; break; }
        if (cur == null) return "no " + type;
        var flags = Il2CppSystem.Reflection.BindingFlags.Instance | Il2CppSystem.Reflection.BindingFlags.Public | Il2CppSystem.Reflection.BindingFlags.NonPublic;
        foreach (var step in (path ?? "").Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            Il2CppSystem.Reflection.FieldInfo f = null;
            for (var t = cur.GetIl2CppType(); t != null && f == null; t = t.BaseType) f = t.GetField(step, flags);
            if (f == null) return "no field " + step + " on " + cur.GetIl2CppType().FullName;
            cur = f.GetValue(cur);
            if (cur == null) return step + " is null";
        }
        var sb = new System.Text.StringBuilder(cur.GetIl2CppType().FullName + " = " + cur.ToString() + "\n");
        for (var t = cur.GetIl2CppType(); t != null && t.Name != "Object" && t.Name != "MonoBehaviour"; t = t.BaseType)
            foreach (var f in t.GetFields(flags | Il2CppSystem.Reflection.BindingFlags.DeclaredOnly))
            {
                string v; try { var o = f.GetValue(cur); v = o == null ? "null" : o.ToString(); } catch { v = "?"; }
                sb.Append($"  {t.Name}.{f.Name} : {f.FieldType.Name} = {v}\n");
            }
        return sb.ToString();
    }

    /// Debug: which managed interop types have a method named m (and their declaring field types).
    public static string WhoHas(string m)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (!a.GetName().Name.Contains("Assembly-CSharp")) continue;
            Type[] ts; try { ts = a.GetTypes(); } catch (System.Reflection.ReflectionTypeLoadException e) { ts = e.Types.Where(t => t != null).ToArray(); }
            foreach (var t in ts)
                foreach (var mi in t.GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly))
                    if (mi.Name == m) sb.Append($"{t.FullName}.{mi.Name}({string.Join(", ", mi.GetParameters().Select(p => p.ParameterType.Name))}) : {mi.ReturnType.Name}\n");
        }
        return sb.ToString();
    }

    /// Debug: click a uGUI element (path ends with q) through the EventSystem, like a mouse click + submit.
    public static string UiClick(string q)
    {
        foreach (var rt in Resources.FindObjectsOfTypeAll<RectTransform>())
        {
            if (!rt || !rt.gameObject.activeInHierarchy) continue;
            var path = rt.name; var p = rt.parent;
            while (p) { path = p.name + "/" + path; p = p.parent; }
            if (!path.EndsWith(q)) continue;
            var es = UnityEngine.EventSystems.EventSystem.current;
            var ev = new UnityEngine.EventSystems.PointerEventData(es) { button = UnityEngine.EventSystems.PointerEventData.InputButton.Left };
            var go = rt.gameObject;
            UnityEngine.EventSystems.ExecuteEvents.Execute(go, ev, UnityEngine.EventSystems.ExecuteEvents.pointerEnterHandler);
            UnityEngine.EventSystems.ExecuteEvents.Execute(go, ev, UnityEngine.EventSystems.ExecuteEvents.pointerDownHandler);
            UnityEngine.EventSystems.ExecuteEvents.Execute(go, ev, UnityEngine.EventSystems.ExecuteEvents.pointerUpHandler);
            bool c = UnityEngine.EventSystems.ExecuteEvents.Execute(go, ev, UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
            bool sbm = false;
            if (!c) sbm = UnityEngine.EventSystems.ExecuteEvents.Execute(go, new UnityEngine.EventSystems.BaseEventData(es), UnityEngine.EventSystems.ExecuteEvents.submitHandler);
            return $"clicked {path} click={c} submit={sbm}";
        }
        return "not found";
    }

    public static string TypeInfo(string full)
    {
        var t = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(full)).FirstOrDefault(x => x != null);
        if (t == null) return "no type";
        var sb = new System.Text.StringBuilder($"{t.FullName} : {t.BaseType?.FullName}\n");
        foreach (var pi in t.GetProperties(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly)) sb.Append($"  prop {pi.PropertyType.Name} {pi.Name}\n");
        foreach (var mi in t.GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly)) if (!mi.Name.StartsWith("get_") && !mi.Name.StartsWith("set_")) sb.Append($"  {(mi.IsStatic ? "static " : "")}{mi.ReturnType.Name} {mi.Name}({string.Join(", ", mi.GetParameters().Select(p => p.ParameterType.Name))})\n");
        foreach (var c in t.GetConstructors()) sb.Append($"  ctor({string.Join(", ", c.GetParameters().Select(p => p.ParameterType.Name))})\n");
        return sb.ToString();
    }

    public static string MapProj()
    {
        var go = new GameObject("DroneCamMapProbe");
        var rt = go.AddComponent<RectTransform>();
        rt.sizeDelta = new Vector2(6400, 6400);
        var sb = new System.Text.StringBuilder();
        foreach (var w in new[] { new Vector3(0, 0, 0), new Vector3(100, 0, 0), new Vector3(0, 0, 100), new Vector3(500, 17, 370), new Vector3(139, 12, 413) })
        {
            try { var m = Vector3.zero; sb.Append($"{w} -> {m}\n"); }
            catch (Exception e) { sb.Append($"{w} -> err {e.Message}\n"); }
        }
        UnityEngine.Object.Destroy(go);
        return sb.ToString();
    }

    public static string Silos()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var st in UnityEngine.Object.FindObjectsOfType<SiloStorage>())
        {
            sb.Append($"{st.transform.parent?.name}/{st.name} active={st.IsActive()}:");
            for (int i = 0; i < 12; i++)
            {
                try { var n = st.GetSlotCount(i); var t = st.GetSlotIdentifiable(i); sb.Append($" [{i}] {(t ? t.name : "-")} x{n}/{st.GetSlotMaxCount(i)}"); }
                catch { break; }
            }
            sb.Append("\n");
        }
        return sb.ToString();
    }

    public static string Comps(string q)
    {
        var sb = new System.Text.StringBuilder();
        q = q.ToLowerInvariant();
        foreach (var c in Resources.FindObjectsOfTypeAll<Component>())
        {
            if (!c || sb.Length > 60000) continue;
            if (!c.gameObject.scene.IsValid()) continue;
            var t = c.GetIl2CppType();
            if (!t.FullName.ToLowerInvariant().Contains(q)) continue;
            var path = c.name; var p = c.transform.parent;
            for (int i = 0; i < 6 && p; i++) { path = p.name + "/" + path; p = p.parent; }
            sb.Append($"{t.FullName} on {path} act={c.gameObject.activeInHierarchy} pos={c.transform.position}\n");
            try
            {
                foreach (var f in t.GetFields(Il2CppSystem.Reflection.BindingFlags.Instance | Il2CppSystem.Reflection.BindingFlags.Public | Il2CppSystem.Reflection.BindingFlags.NonPublic))
                {
                    string v; try { var o = f.GetValue(c); v = o == null ? "null" : o.ToString(); } catch { v = "?"; }
                    sb.Append($"   f {f.FieldType.Name} {f.Name} = {v}\n");
                }
            }
            catch (Exception e) { sb.Append("   fields err " + e.Message + "\n"); }
        }
        return sb.Length > 0 ? sb.ToString() : "nothing";
    }

    /// Debug: what Unity's input system sees (devices, enabled, last update) and the focus state.
    public static string InputInfo()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append($"focused={Application.isFocused} runInBackground={Application.runInBackground} t={UnityEngine.InputSystem.LowLevel.InputState.currentTime:F1}\n");
        try { sb.Append($"backgroundBehavior={UnityEngine.InputSystem.InputSystem.settings.backgroundBehavior} updateMode={UnityEngine.InputSystem.InputSystem.settings.updateMode}\n"); } catch (Exception e) { sb.Append("settings: " + e.Message + "\n"); }
        foreach (var d in UnityEngine.InputSystem.InputSystem.devices)
            sb.Append($"  {d.path} '{d.displayName}' enabled={d.enabled} bg={d.canRunInBackground} lastUpdate={d.lastUpdateTime:F1} id={d.deviceId}\n");
        try { var g = UnityEngine.InputSystem.Gamepad.current; sb.Append("Gamepad.current=" + (g == null ? "null" : g.path + " south=" + g.buttonSouth.isPressed) + "\n"); } catch (Exception e) { sb.Append("gp: " + e.Message + "\n"); }
        return sb.ToString();
    }

    /// Debug: everything along a ray (layer, trigger, identifiable).
    public static string RayHits(Vector3 o, Vector3 dir)
    {
        var hits = new List<RaycastHit>(Physics.RaycastAll(o, dir, 30f, ~0, QueryTriggerInteraction.Collide));
        hits.Sort((a, b) => a.distance.CompareTo(b.distance));
        var sb = new System.Text.StringBuilder();
        foreach (var h in hits)
        {
            var c = h.collider; var ia = c.GetComponentInParent<Il2Cpp.IdentifiableActor>();
            var path = c.name; var p = c.transform.parent; for (int i = 0; i < 3 && p; i++) { path = p.name + "/" + path; p = p.parent; }
            sb.Append($"{h.distance:F1}m layer {c.gameObject.layer}:{LayerMask.LayerToName(c.gameObject.layer)} trig={c.isTrigger} {path} {(ia && ia.identType != null ? "ID " + ia.identType.name : "")}\n");
        }
        return sb.Length > 0 ? sb.ToString() : "no hits";
    }

    /// Debug: the game's map markers (MapDirector.Markers), grouped by type, with a few samples' fields.
    public static string MapMarkers(string filter)
    {
        var all = Resources.FindObjectsOfTypeAll<Il2CppMonomiPark.SlimeRancher.Map.MapDirector>();
        var md = all.OrderByDescending(m => m.Markers?.Count ?? 0).FirstOrDefault();
        if (md == null) return "no MapDirector";
        var sb = new System.Text.StringBuilder();
        var counts = new Dictionary<string, int>();
        var flags = Il2CppSystem.Reflection.BindingFlags.Instance | Il2CppSystem.Reflection.BindingFlags.Public | Il2CppSystem.Reflection.BindingFlags.NonPublic;
        foreach (var kv in md.Markers)
        {
            var v = kv.Value; var tn = v == null ? "null" : v.GetIl2CppType().FullName;
            counts[tn] = counts.TryGetValue(tn, out var n) ? n + 1 : 1;
            if (!string.IsNullOrEmpty(filter) && !(kv.Key + " " + tn).ToLowerInvariant().Contains(filter.ToLowerInvariant())) continue;
            if (counts[tn] > 3 && string.IsNullOrEmpty(filter)) continue;
            sb.Append($"{kv.Key} : {tn}\n");
            if (v == null) continue;
            for (var t = v.GetIl2CppType(); t != null && t.Name != "Object"; t = t.BaseType)
                foreach (var f in t.GetFields(flags | Il2CppSystem.Reflection.BindingFlags.DeclaredOnly))
                {
                    string val; try { var o = f.GetValue(v); val = o == null ? "null" : o.ToString(); } catch { val = "?"; }
                    sb.Append($"   {t.Name}.{f.Name} : {f.FieldType.Name} = {val}\n");
                }
        }
        sb.Insert(0, $"{all.Length} directors, markers {string.Join(",", all.Select(m => m.Markers?.Count ?? -1))}\n" + string.Join("\n", counts.Select(c => $"{c.Value} x {c.Key}")) + "\n----\n");
        return sb.ToString();
    }

    /// Test only: send the player through a static teleporter by node id (the game's own teleport).
    public static string PlayerPortal(string nodeId)
    {
        var net = UnityEngine.Object.FindObjectOfType<Il2CppMonomiPark.SlimeRancher.World.Teleportation.TeleportNetwork>();
        if (!net) return "no network";
        var tp = UnityEngine.Object.FindObjectOfType<Il2Cpp.TeleportablePlayer>();
        if (!tp) return "no TeleportablePlayer";
        foreach (var n in Resources.FindObjectsOfTypeAll<Il2CppMonomiPark.SlimeRancher.World.Teleportation.StaticTeleporterNode>())
            if (n && n.gameObject.scene.isLoaded && n.NodeId == nodeId) { net.Teleport(tp, n); return "teleporting via " + n.name; }
        return "no node " + nodeId;
    }
}
