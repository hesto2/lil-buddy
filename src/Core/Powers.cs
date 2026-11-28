using UnityEngine;

namespace DroneCam;

/// The drones get what the host player has unlocked: tank size (Tank upgrades), Resource Harvester, Water Tank.
/// Read from the game every couple of seconds on the main thread.
public static class Powers
{
    public static int Capacity = 20;          // same as one vacpack slot
    public static bool Harvester = true;      // Resource Harvester upgrade: pull goodies out of ore rocks / spouts
    public static bool Water = true;          // Water Tank (LiquidSlot) upgrade: fill up at ponds
    public static string Info = "not read yet";

    static float next;
    static readonly Dictionary<string, Il2Cpp.UpgradeDefinition> defs = new();

    public static void Refresh()
    {
        if (Time.unscaledTime < next) return;
        next = Time.unscaledTime + 2f;
        try
        {
            var ps = Il2Cpp.SceneContext.Instance ? Il2Cpp.SceneContext.Instance.PlayerState : null;
            if (!ps) return;
            var sb = new System.Text.StringBuilder();
            // tank size: the biggest normal (non-liquid) unlocked slot
            var slots = ps.Ammo?.Slots;
            int cap = 0;
            if (slots != null)
                for (int i = 0; i < slots.Length; i++)
                {
                    var s = slots[i]; if (s == null) continue;
                    var dn = s.Definition ? s.Definition.name : "?";
                    sb.Append($"slot{i} {dn} unlocked={s.IsUnlocked} max={s.MaxCount}; ");
                    if (s.IsUnlocked && !dn.Contains("Liquid") && !dn.Contains("Water")) cap = Math.Max(cap, s.MaxCount);
                }
            if (cap > 0) Capacity = cap;
            var um = ps._model?.upgradeModel;
            if (um != null)
            {
                Harvester = Level(um, "ResourceNodeHarvester") > 0;
                Water = Level(um, "LiquidSlot") > 0;
            }
            Info = $"capacity {Capacity} harvester {Harvester} water {Water} | {sb}";
        }
        catch (Exception e) { Info = "error " + e.Message; }
    }

    static int Level(Il2CppMonomiPark.SlimeRancher.DataModel.UpgradeModel um, string name)
    {
        if (!defs.TryGetValue(name, out var d) || !d)
        {
            d = null;
            foreach (var u in Resources.FindObjectsOfTypeAll<Il2Cpp.UpgradeDefinition>()) if (u && u.name == name) { d = u; break; }
            if (!d) return 1;                 // can't tell: don't take anything away
            defs[name] = d;
        }
        return um.GetUpgradeLevel(d);
    }
}
