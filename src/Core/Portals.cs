using Il2CppMonomiPark.SlimeRancher.World.Teleportation;
using UnityEngine;

namespace DroneCam;

/// Drones use teleporters like the player: fly into a portal / teleporter pad and come out at its other end,
/// using the game's own teleport network (same links, same destinations). Only works when the other end is
/// loaded (someone is on that island); otherwise the drone is nudged back out and the phone is told.
public static class Portals
{
    public enum Result { None, Warped, Far }

    static TeleportNetwork net;

    /// Called a few times a second per drone. Returns where to go when the drone is inside a teleporter's trigger.
    public static Result Check(Vector3 pos, GameObject self, out Vector3 to, out float yaw, out string name)
    {
        to = default; yaw = 0; name = null;
        TeleporterNode node = null;
        foreach (var c in Physics.OverlapSphere(pos, 0.45f, ~0, QueryTriggerInteraction.Collide))
        {
            if (!c || !c.isTrigger || (self && c.transform.IsChildOf(self.transform))) continue;
            node = c.GetComponent<TeleporterNode>() ?? c.GetComponentInParent<TeleporterNode>();
            if (node && node.isActiveAndEnabled) break;
            node = null;
        }
        if (!node) return Result.None;
        name = node.name;
        if (!net) net = UnityEngine.Object.FindObjectOfType<TeleportNetwork>();
        if (!net) return Result.None;
        string src = node.NodeId;
        if (string.IsNullOrEmpty(src)) return Result.None;
        if (!net._sourceNodeIdToTeleporterModelLookup.TryGetValue(src, out var model) || model == null) return Result.None;   // an arrival-only pad
        Il2CppMonomiPark.SlimeRancher.DataModel.TeleporterNodeModel dest = null;
        try { dest = net.PickDestination(model); } catch { }
        if (dest == null) return Result.None;
        if (!net._nodeIdToTeleporterNodeDict.TryGetValue(dest.NodeId, out var there) || !there) return Result.Far;   // other island not loaded
        var at = there._destinationLocation ? there._destinationLocation : there.transform;
        to = at.position + Vector3.up * 1.2f;
        yaw = at.eulerAngles.y;
        name = $"{node.name} -> {there.name}";
        return Result.Warped;
    }
}
