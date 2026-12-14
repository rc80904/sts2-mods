using System.Reflection;
using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.ValueProps;

namespace LocalCombatDamage;

[ModInitializer(nameof(Initialize))]
public static class Mod
{
    internal const ulong Unassigned = 0;
    private static ICombatState? _combat;
    private static DamagePanel? _panel;
    private static readonly Dictionary<PoisonPower, Dictionary<ulong, decimal>> PoisonStacks = new();
    private static readonly Dictionary<PlayerChoiceContext, KeyValuePair<ulong, decimal>[]> PoisonTicks = new();

    public static void Initialize()
    {
        var harmony = new Harmony("chenr.LocalCombatDamage");
        Prefix(harmony, typeof(Hook), nameof(Hook.AfterDamageGiven), nameof(RecordDamage));
        Prefix(harmony, typeof(Hook), nameof(Hook.AfterPowerAmountChanged), nameof(RecordPoisonStacks));
        harmony.Patch(AccessTools.Method(typeof(NCombatUi), nameof(NCombatUi.Activate)),
            postfix: new HarmonyMethod(typeof(Mod), nameof(OnCombatUiActivated)));

        MethodInfo trigger = AccessTools.Method(typeof(PoisonPower), nameof(PoisonPower.Trigger));
        Type stateMachine = trigger.GetCustomAttribute<AsyncStateMachineAttribute>()!.StateMachineType;
        harmony.Patch(AccessTools.Method(stateMachine, "MoveNext"),
            transpiler: new HarmonyMethod(typeof(Mod), nameof(IdentifyPoisonTicks)));
        GD.Print("[LocalCombatDamage] Combat and run rankings ready.");
    }

    private static void Prefix(Harmony harmony, Type type, string target, string hook) =>
        harmony.Patch(AccessTools.Method(type, target), prefix: new HarmonyMethod(typeof(Mod), hook));

    private static void OnCombatUiActivated(CombatState state)
    {
        if (ReferenceEquals(_combat, state) || NRun.Instance is not { } run)
            return;

        if (_panel is null || _panel.Root.GetParent() != run)
        {
            var panel = new DamagePanel(run, state.Players);
            _panel = panel;
            panel.Root.TreeExiting += () =>
            {
                if (!ReferenceEquals(_panel, panel))
                    return;
                _panel = null;
                _combat = null;
                PoisonStacks.Clear();
                PoisonTicks.Clear();
            };
        }

        _combat = state;
        PoisonStacks.Clear();
        _panel.StartCombat();
    }

    private static ulong? PlayerId(Creature? creature, CardModel? card) =>
        (creature?.Player ?? creature?.PetOwner ?? card?.Owner)?.NetId;

    private static void RecordPoisonStacks(ICombatState combatState, PowerModel power, decimal amount,
        Creature? applier, CardModel? cardSource)
    {
        if (!ReferenceEquals(_combat, combatState) || power is not PoisonPower poison || !poison.Owner.IsEnemy)
            return;
        if (poison.Amount <= 0)
        {
            PoisonStacks.Remove(poison);
            return;
        }

        if (!PoisonStacks.TryGetValue(poison, out var stacks))
        {
            stacks = new Dictionary<ulong, decimal>();
            int existing = poison.Amount - (int)amount;
            if (existing > 0)
                stacks[PlayerId(poison.Applier, null) ?? Unassigned] = existing;
            PoisonStacks.Add(poison, stacks);
        }

        if (amount > 0)
        {
            ulong id = PlayerId(applier, cardSource) ?? Unassigned;
            stacks[id] = stacks.GetValueOrDefault(id) + (int)amount;
        }

        decimal total = stacks.Values.Sum();
        if (total > 0 && total != poison.Amount)
        {
            foreach (ulong id in stacks.Keys.ToArray())
                stacks[id] *= poison.Amount / total;
        }
    }

    private static IEnumerable<CodeInstruction> IdentifyPoisonTicks(IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo damage = AccessTools.Method(typeof(CreatureCmd), nameof(CreatureCmd.Damage),
            [typeof(PlayerChoiceContext), typeof(Creature), typeof(decimal), typeof(ValueProp), typeof(CardModel), typeof(MegaCrit.Sts2.Core.Entities.Cards.CardPlay)]);
        MethodInfo track = AccessTools.Method(typeof(Mod), nameof(DamageFromPoison));
        foreach (CodeInstruction instruction in instructions)
        {
            if (instruction.Calls(damage))
                instruction.operand = track;
            yield return instruction;
        }
    }

    private static async Task<IEnumerable<DamageResult>> DamageFromPoison(PlayerChoiceContext context,
        Creature target, decimal amount, ValueProp props, CardModel? cardSource,
        MegaCrit.Sts2.Core.Entities.Cards.CardPlay? cardPlay)
    {
        if (!ReferenceEquals(_combat, target.CombatState) || target.GetPower<PoisonPower>() is not { } poison)
            return await CreatureCmd.Damage(context, target, amount, props, cardSource, cardPlay);

        PoisonTicks[context] = PoisonStacks.TryGetValue(poison, out var stacks) && stacks.Count > 0
            ? stacks.ToArray()
            : [new(PlayerId(poison.Applier, null) ?? Unassigned, 1)];
        try
        {
            // Preserve the game's null dealer so damage hooks and combat synchronization see the original inputs.
            return await CreatureCmd.Damage(context, target, amount, props, cardSource, cardPlay);
        }
        finally
        {
            PoisonTicks.Remove(context);
        }
    }

    private static void RecordDamage(ICombatState combatState, PlayerChoiceContext choiceContext,
        Creature target, Creature? dealer, DamageResult results, CardModel? cardSource)
    {
        if (!ReferenceEquals(_combat, combatState) || !target.IsEnemy || results.UnblockedDamage <= 0 ||
            _panel is not { } panel)
            return;

        if (dealer is null && cardSource is null && PoisonTicks.TryGetValue(choiceContext, out var shares))
        {
            decimal total = shares.Sum(share => share.Value);
            decimal remaining = results.UnblockedDamage;
            for (int i = 0; i < shares.Length; i++)
            {
                decimal credit = i == shares.Length - 1 ? remaining :
                    Math.Min(remaining, results.UnblockedDamage * (shares[i].Value / total));
                panel.AddDamage(shares[i].Key, credit);
                remaining -= credit;
            }
            return;
        }

        ulong? id = PlayerId(dealer, cardSource);
        if (id.HasValue || dealer is null)
            panel.AddDamage(id ?? Unassigned, results.UnblockedDamage);
    }
}
