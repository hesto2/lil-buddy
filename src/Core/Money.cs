using Il2CppMonomiPark.SlimeRancher.Economy;
using UnityEngine;

namespace DroneCam;

/// The player's newbucks, read from the game (PlayerState.GetCurrency), for the phones' money counter.
public static class Money
{
    static ICurrency cur; static float nextFind;
    public static int Amount = -1;

    public static void Refresh()
    {
        try
        {
            if (cur == null && Time.unscaledTime >= nextFind)
            {
                nextFind = Time.unscaledTime + 5f;
                foreach (var d in Resources.FindObjectsOfTypeAll<CurrencyDefinition>())
                    if (d && d.name.ToLowerInvariant().Contains("newbuck")) { cur = new ICurrency(d.Pointer); break; }
            }
            var ps = Il2Cpp.SceneContext.Instance ? Il2Cpp.SceneContext.Instance.PlayerState : null;
            if (cur == null || !ps) return;
            Amount = ps.GetCurrency(cur);
        }
        catch (Exception e) { cur = null; MelonLoader.MelonLogger.Warning("money: " + e.Message); }
    }
}
