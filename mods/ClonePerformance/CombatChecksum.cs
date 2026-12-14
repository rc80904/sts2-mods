using System.Collections.Concurrent;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

namespace ClonePerformance;

[HarmonyPatch]
internal static class CombatChecksum
{
    private const int LargeDeckSize = 128;
    private static readonly Type ModelType = typeof(AbstractModel);
    private static readonly Type[] EnergyParameters = [typeof(CardModel), typeof(decimal), typeof(decimal).MakeByRefType()];
    private static readonly Type[] KeywordParameters = [typeof(CardModel), typeof(ISet<CardKeyword>)];
    private static readonly MethodInfo EarlyBase = ModelType.GetMethod(nameof(AbstractModel.TryModifyEnergyCostInCombat), EnergyParameters)!;
    private static readonly MethodInfo LateBase = ModelType.GetMethod(nameof(AbstractModel.TryModifyEnergyCostInCombatLate), EnergyParameters)!;
    private static readonly MethodInfo KeywordBase = ModelType.GetMethod(nameof(AbstractModel.TryModifyKeywordsInCombat), KeywordParameters)!;
    private static readonly ConcurrentDictionary<Type, HookMethods> MethodsByType = new();

    [ThreadStatic]
    private static Snapshot? _current;

    private sealed record HookMethods(MethodInfo Early, MethodInfo Late, MethodInfo Keywords);
    private sealed class Listeners
    {
        public readonly List<AbstractModel> Early = [];
        public readonly List<AbstractModel> Late = [];
        public readonly List<AbstractModel> Keywords = [];
    }

    private sealed class Snapshot
    {
        public readonly Dictionary<CombatState, Listeners?> ByCombat = new(ReferenceEqualityComparer.Instance);
    }

    [HarmonyPatch(typeof(NetFullCombatState), nameof(NetFullCombatState.FromRun))]
    [HarmonyPrefix]
    private static void BeginSnapshot(IRunState runState, out Snapshot? __state)
    {
        __state = _current;
        _current = null;
        if (CombatManager.Instance.IsInProgress &&
            runState.Players.Sum(player => player.PlayerCombatState?.AllPiles.Sum(pile => pile.Cards.Count) ?? 0) >= LargeDeckSize &&
            !IsPatched(EarlyBase) && !IsPatched(LateBase) && !IsPatched(KeywordBase))
            _current = new Snapshot();
    }

    [HarmonyPatch(typeof(NetFullCombatState), nameof(NetFullCombatState.FromRun))]
    [HarmonyFinalizer]
    private static void EndSnapshot(Snapshot? __state) => _current = __state;

    [HarmonyPatch(typeof(Hook), nameof(Hook.ModifyEnergyCostInCombat))]
    [HarmonyPrefix]
    [HarmonyPriority(Priority.Last)]
    private static bool CalculateEnergy(ICombatState combatState, CardModel card, decimal originalCost, ref decimal __result)
    {
        if (_current is null || GetListeners(combatState) is not { } listeners)
            return true;

        decimal cost = originalCost;
        if (cost >= 0m && !CombatManager.Instance.ShouldSkipCombatEffect)
        {
            foreach (AbstractModel model in listeners.Early)
                model.TryModifyEnergyCostInCombat(card, cost, out cost);
            foreach (AbstractModel model in listeners.Late)
                model.TryModifyEnergyCostInCombatLate(card, cost, out cost);
        }

        __result = cost;
        return false;
    }

    [HarmonyPatch(typeof(Hook), nameof(Hook.ModifyKeywordsInCombat))]
    [HarmonyPrefix]
    [HarmonyPriority(Priority.Last)]
    private static bool ApplyKeywords(ICombatState combatState, CardModel card, ISet<CardKeyword> keywords)
    {
        if (_current is null || GetListeners(combatState) is not { } listeners)
            return true;

        foreach (AbstractModel model in listeners.Keywords)
            model.TryModifyKeywordsInCombat(card, keywords);
        return false;
    }

    private static Listeners? GetListeners(ICombatState state)
    {
        if (state is not CombatState combat || _current is not { } snapshot)
            return null;

        if (!snapshot.ByCombat.TryGetValue(combat, out var listeners))
        {
            snapshot.ByCombat.Add(combat, null);
            listeners = BuildListeners(combat);
            snapshot.ByCombat[combat] = listeners;
        }

        return listeners;
    }

    private static Listeners? BuildListeners(CombatState combat)
    {
        // The stock snapshot only reads state. External hook implementations or patches
        // may change the active listener set, so defer to the game when they are present.
        if (HasOtherPatch(AccessTools.Method(typeof(CombatState), nameof(CombatState.IterateHookListeners))) ||
            HasOtherPatch(AccessTools.Method(typeof(Hook), nameof(Hook.ModifyEnergyCostInCombat))) ||
            HasOtherPatch(AccessTools.Method(typeof(Hook), nameof(Hook.ModifyKeywordsInCombat))))
            return null;

        var listeners = new Listeners();
        var approved = new HashSet<HookMethods>();
        foreach (AbstractModel model in combat.IterateHookListeners())
        {
            HookMethods methods = MethodsByType.GetOrAdd(model.GetType(), type => new HookMethods(
                FindOverride(type, EarlyBase, EnergyParameters),
                FindOverride(type, LateBase, EnergyParameters),
                FindOverride(type, KeywordBase, KeywordParameters)));
            if (approved.Add(methods) && !(IsStock(methods.Early) && IsStock(methods.Late) && IsStock(methods.Keywords)))
                return null;

            if (methods.Early != EarlyBase)
                listeners.Early.Add(model);
            if (methods.Late != LateBase)
                listeners.Late.Add(model);
            if (methods.Keywords != KeywordBase)
                listeners.Keywords.Add(model);
        }

        return listeners;
    }

    private static MethodInfo FindOverride(Type type, MethodInfo original, Type[] parameters)
    {
        while (type != ModelType)
        {
            MethodInfo? method = type.GetMethod(original.Name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly,
                null, parameters, null);
            if (method?.GetBaseDefinition() == original)
                return method;
            type = type.BaseType!;
        }

        return original;
    }

    private static bool IsPatched(MethodBase method) => Harmony.GetPatchInfo(method) is not null;
    private static bool IsStock(MethodInfo method) => method.DeclaringType?.Assembly == ModelType.Assembly && !IsPatched(method);
    private static bool HasOtherPatch(MethodBase method) =>
        Harmony.GetPatchInfo(method)?.Owners.Any(owner => owner != "chenr.ClonePerformance") == true;
}
