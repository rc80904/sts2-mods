using System.Reflection;
using Godot;
using MegaCrit.Sts2.Core.Nodes;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;

namespace OpeningHand;

[ModInitializer(nameof(Initialize))]
public static class Mod
{
    internal const string HarmonyId = "chenr.OpeningHand";
    internal static bool Enabled;
    private static readonly string LogPath = Path.Combine(Path.GetDirectoryName(typeof(Mod).Assembly.Location)!, "OpeningHand.log");

    public static void Initialize()
    {
        if (Enabled) return;
        var harmony = new Harmony(HarmonyId);
        try
        {
            PatchSet.Validate();
            harmony.PatchAll(typeof(Mod).Assembly);
            Enabled = true;
            Log($"Loaded {typeof(Mod).Assembly.GetName().Version!.ToString(3)}. UI-only; no game model registration or pile reordering.");
        }
        catch (Exception error)
        {
            harmony.UnpatchAll(HarmonyId);
            Log("Not enabled: incompatible game API. " + error);
        }
    }

    internal static void Guard(Action action)
    {
        if (!Enabled) return;
        try { action(); }
        catch (Exception error)
        {
            Enabled = false;
            Log("Disabled after UI error; battle state has not been modified. " + error);
            try { Runtime.Reset(); } catch { /* Never propagate UI errors into a game action. */ }
        }
    }

    internal static void Log(string message)
    {
        try { File.AppendAllText(LogPath, $"{DateTimeOffset.Now:O} {message}{System.Environment.NewLine}"); }
        catch { /* A read-only installation must not prevent playing. */ }
    }
}

internal static class PatchSet
{
    internal static readonly FieldInfo DraggedIndex = RequiredField(typeof(NPlayerHand), "_draggedHolderIndex");
    internal static readonly FieldInfo CurrentPlay = RequiredField(typeof(NPlayerHand), "_currentCardPlay");
    internal static readonly FieldInfo EnergyLabel = RequiredField(typeof(NCard), "_energyLabel");
    internal static readonly FieldInfo StateOwner = RequiredField(typeof(PlayerCombatState), "_player");

    private static FieldInfo RequiredField(Type type, string name) =>
        AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);

    internal static void Validate()
    {
        // Resolve everything before patching anything. Changed APIs fail closed on future branches.
        _ = DraggedIndex; _ = CurrentPlay; _ = EnergyLabel; _ = StateOwner;
        Need(typeof(PlayerCombatState), "set_Phase", typeof(PlayerTurnPhase));
        Need(typeof(CardPile), nameof(CardPile.AddInternal), typeof(CardModel), typeof(int), typeof(bool));
        Need(typeof(CardPile), nameof(CardPile.RemoveInternal), typeof(CardModel), typeof(bool));
        Need(typeof(Hook), nameof(Hook.AfterCardDrawn), typeof(ICombatState),
            typeof(MegaCrit.Sts2.Core.GameActions.Multiplayer.PlayerChoiceContext), typeof(CardModel), typeof(bool));
        Need(typeof(NPlayerHand), "_Ready");
        Need(typeof(NPlayerHand), "_ExitTree");
        Need(typeof(NPlayerHand), "_UnhandledInput", typeof(InputEvent));
        Need(typeof(NCharacterSelectScreen), "_Ready");
        Need(typeof(NRun), "_Ready");
        Need(typeof(NPlayerHand), "RefreshLayout");
        Need(typeof(NPlayerHand), "GetHandInsertIndex", typeof(CardModel));
        Need(typeof(NCard), "UpdateEnergyCostVisuals", typeof(PileType));
        Need(typeof(NCard), "UpdateEnergyCostColor", typeof(PileType));
    }

    private static void Need(Type type, string name, params Type[] args)
    {
        if (AccessTools.Method(type, name, args) is null) throw new MissingMethodException(type.FullName, name);
    }
}

[HarmonyPatch(typeof(NCharacterSelectScreen), nameof(NCharacterSelectScreen._Ready))]
internal static class CharacterSettingsPatch
{
    private static void Postfix(NCharacterSelectScreen __instance) => Mod.Guard(() => SettingsMenu.Attach(__instance));
}

[HarmonyPatch(typeof(NRun), nameof(NRun._Ready))]
internal static class RunSettingsPatch
{
    private static void Postfix(NRun __instance) => Mod.Guard(() => SettingsMenu.AttachRun(__instance));
}

[HarmonyPatch(typeof(NPlayerHand), nameof(NPlayerHand._UnhandledInput))]
internal static class HandHotkeyPatch
{
    private static bool Prefix(NPlayerHand __instance, InputEvent __0)
    {
        bool handled = false;
        Mod.Guard(() => handled = Runtime.TrySort(__instance, __0));
        return !handled;
    }
}

[HarmonyPatch(typeof(PlayerCombatState), "set_Phase")]
internal static class PhasePatch
{
    private static void Prefix(PlayerCombatState __instance, PlayerTurnPhase value) =>
        Mod.Guard(() => Runtime.BeforePhase(__instance, value));

    private static void Postfix(PlayerCombatState __instance, PlayerTurnPhase value) =>
        Mod.Guard(() => Runtime.AfterPhase(__instance, value));
}

[HarmonyPatch(typeof(CardPile), nameof(CardPile.AddInternal))]
internal static class EnterPatch
{
    private static void Postfix(CardPile __instance, CardModel card) =>
        Mod.Guard(() => Runtime.Enter(__instance, card));
}

[HarmonyPatch(typeof(CardPile), nameof(CardPile.RemoveInternal))]
internal static class LeavePatch
{
    private static void Postfix(CardPile __instance, CardModel card) =>
        Mod.Guard(() => Runtime.Leave(__instance, card));
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterCardDrawn))]
internal static class DrawnPatch
{
    // Called for every real draw, including nested draws without fromHandDraw=true.
    // Generated cards during an AfterCardDrawn hook never pass through this themselves.
    private static void Prefix(CardModel card) => Mod.Guard(() => Runtime.Drawn(card));
}

[HarmonyPatch(typeof(NPlayerHand), nameof(NPlayerHand._Ready))]
internal static class HandReadyPatch
{
    private static void Postfix(NPlayerHand __instance) => Mod.Guard(() => Runtime.Attach(__instance));
}

[HarmonyPatch(typeof(NPlayerHand), nameof(NPlayerHand._ExitTree))]
internal static class HandExitPatch
{
    private static void Prefix(NPlayerHand __instance) => Mod.Guard(() => Runtime.Detach(__instance));
}

[HarmonyPatch(typeof(NPlayerHand), "RefreshLayout")]
internal static class LayoutPatch
{
    private static void Prefix(NPlayerHand __instance) => Mod.Guard(() => Runtime.BeforeLayout(__instance));
    private static void Postfix(NPlayerHand __instance) => Mod.Guard(() => Runtime.AfterLayout(__instance));
}

[HarmonyPatch(typeof(NPlayerHand), "GetHandInsertIndex")]
internal static class InsertPatch
{
    private static void Postfix(NPlayerHand __instance, CardModel card, ref int __result)
    {
        int? replacement = null;
        Mod.Guard(() => replacement = Runtime.InsertIndex(__instance, card));
        if (replacement.HasValue) __result = replacement.Value;
    }
}

[HarmonyPatch(typeof(NCard), "UpdateEnergyCostVisuals")]
internal static class CostPatch
{
    private static void Postfix(NCard __instance, PileType pileType) =>
        Mod.Guard(() => Runtime.ObserveCost(__instance, pileType));
}

[HarmonyPatch(typeof(NCard), "UpdateEnergyCostColor")]
internal static class CostColorPatch
{
    private static void Postfix(NCard __instance) => Mod.Guard(() => Runtime.CaptureBaseColor(__instance));
}
