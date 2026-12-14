using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using System.Reflection;

namespace TouhouAncients115Compat;

[ModInitializer(nameof(Initialize))]
public static class Mod
{
    private const string Id = "TouhouAncients115Compat";
    private const string SyncAccessType =
        "TouhouAncients.Scripts.Patches.AncientMultiplayerVotePatch+SyncAccess";

    public static void Initialize()
    {
        var harmony = new Harmony(Id);
        InstallHighQuality(harmony);
        if (AccessTools.Field(typeof(EventSynchronizer), "_events") != null)
            return;

        var accessorType = AccessTools.TypeByName(SyncAccessType);
        var getEvents = accessorType?.GetMethod(
            "GetEvents", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null, [typeof(EventSynchronizer)], modifiers: null);

        if (getEvents?.ReturnType != typeof(List<EventModel>))
        {
            Log.Warn($"[{Id}] Could not find the TouhouAncients event accessor.");
            return;
        }


        harmony.Patch(getEvents, prefix: new HarmonyMethod(
            AccessTools.DeclaredMethod(typeof(Mod), nameof(GetPlayerEvents))));
        harmony.Patch(AccessTools.PropertyGetter(typeof(MonsterModel), "VisualsPath"),
            postfix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(Mod), nameof(UsePackagedTewiScene))));
        Log.Info($"[{Id}] Installed the event vote and Tewi scene compatibility fixes.");
    }

    private static void InstallHighQuality(Harmony harmony)
    {
        var type = AccessTools.TypeByName("TouhouAncients.Scripts.Enchantment.HighQuality");
        var apply = type?.GetMethod("ApplyEnergyDelta", BindingFlags.Instance | BindingFlags.NonPublic,
            null, [typeof(int)], null);
        if (apply?.ReturnType != typeof(void) || !typeof(EnchantmentModel).IsAssignableFrom(type))
        {
            Log.Warn($"[{Id}] HighQuality.ApplyEnergyDelta unavailable, skipping cost fix.");
            return;
        }
        harmony.Patch(apply, prefix: new HarmonyMethod(typeof(Mod), nameof(SetHighQualityCost)));
        Log.Info($"[{Id}] Installed HighQuality cost fix.");
    }

    // The original counts other copies and persists that total. It is not an
    // incremental discount. Use a fresh, unenchanted copy to recover upgrade
    // changes even when the previous discount was capped at zero.
    private static bool SetHighQualityCost(EnchantmentModel __instance, int __0)
    {
        var card = __instance.Card;
        if (card == null || card.EnergyCost.CostsX)
            return false;

        var cost = card.EnergyCost;
        int basis = cost.Canonical;
        if (card.CurrentUpgradeLevel > 0)
        {
            var save = card.ToSerializable();
            save.Enchantment = null;
            basis = CardModel.FromSerializable(save).EnergyCost.GetWithModifiers(0);
        }
        if (basis < 0)
            return false;

        int target = Math.Max(0, basis - Math.Max(0, __0));
        int current = cost.GetWithModifiers(0);
        if (current != target)
            cost.UpgradeBy(target - current);
        return false;
    }

    private static bool GetPlayerEvents(EventSynchronizer __0, ref List<EventModel> __result)
    {
        __result = __0.Events.ToList();
        return false;
    }

    private static void UsePackagedTewiScene(ref string __result)
    {
        const string defaultPath = "res://scenes/creature_visuals/touhouancients-inaba_tewi_monster.tscn";
        const string packagedPath = "res://scenes/creature_visuals/InabaTewiMonster.tscn";

        if (__result == defaultPath && !ResourceLoader.Exists(defaultPath) && ResourceLoader.Exists(packagedPath))
            __result = packagedPath;
    }
}
