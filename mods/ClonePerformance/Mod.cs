using System.Diagnostics;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Enchantments;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Vfx.Utilities;
using MegaCrit.Sts2.Core.Runs;

namespace ClonePerformance;

[ModInitializer(nameof(Initialize))]
[HarmonyPatch]
public static class Mod
{
    private const int LargeBatchSize = 16;
    private const int PreviewLimit = 8;
    private const double FrameBudgetMs = 6;
    private static readonly AsyncLocal<PreviewBudget?> ActivePreviews = new();

    private static readonly Func<RestSiteOption, Player> GetOwner = AccessTools.MethodDelegate<Func<RestSiteOption, Player>>(
        AccessTools.PropertyGetter(typeof(RestSiteOption), "Owner"));

    private sealed class PreviewBudget(Player owner)
    {
        public Player Owner { get; } = owner;
        public int Remaining { get; set; } = PreviewLimit;
    }

    public static void Initialize()
    {
        new Harmony("chenr.ClonePerformance").PatchAll(typeof(Mod).Assembly);
        GD.Print("[ClonePerformance] Rest-site clone optimization loaded.");
    }

    [HarmonyPatch(typeof(CloneRestSiteOption), nameof(CloneRestSiteOption.OnSelect))]
    [HarmonyPrefix]
    private static bool SelectClone(CloneRestSiteOption __instance, ref Task<bool> __result)
    {
        Player player = GetOwner(__instance);
        if (player.Deck.Cards.Count < LargeBatchSize)
            return true;

        CardModel[] originals = player.Deck.Cards.Where(card => card.Enchantment is Clone).ToArray();
        if (originals.Length < LargeBatchSize)
            return true;

        __result = CloneCards(player, originals);
        return false;
    }

    private static async Task<bool> CloneCards(Player player, CardModel[] originals)
    {
        PreviewBudget? previousBudget = ActivePreviews.Value;
        var budget = new PreviewBudget(player);
        ActivePreviews.Value = budget;

        try
        {
            // Keep native network/replay timing. Only solo runs yield between card adds.
            NGame? frameOwner = RunManager.Instance.NetService?.Type == NetGameType.Singleplayer
                ? NGame.Instance
                : null;
            long frameStart = Stopwatch.GetTimestamp();
            var previews = new List<CardPileAddResult>(PreviewLimit);
            foreach (CardModel original in originals)
            {
                if (frameOwner != null && Stopwatch.GetElapsedTime(frameStart).TotalMilliseconds >= FrameBudgetMs)
                {
                    await frameOwner.ToSignal(frameOwner.GetTree(), SceneTree.SignalName.ProcessFrame);
                    frameStart = Stopwatch.GetTimestamp();
                }

                // The one-at-a-time native command preserves pile order, history and relic hooks.
                CardModel copy = player.RunState.CloneCard(original);
                CardPileAddResult added = await CardPileCmd.Add(copy, PileType.Deck);
                if (added.success && previews.Count < PreviewLimit)
                    previews.Add(added);
            }

            CardCmd.PreviewCardPileAdd(previews.Take(budget.Remaining).ToArray(), 1.2f, CardPreviewStyle.MessyLayout);
            return true;
        }
        finally
        {
            ActivePreviews.Value = previousBudget;
        }
    }

    [HarmonyPatch(typeof(CardCmd), nameof(CardCmd.PreviewCardPileAdd),
        [typeof(CardPileAddResult), typeof(float), typeof(CardPreviewStyle)])]
    [HarmonyPrefix]
    private static bool AllowBonusPreview(CardPileAddResult result)
    {
        // Relics such as Bing Bong can request their own previews while a clone is being added.
        PreviewBudget? budget = ActivePreviews.Value;
        if (budget is null || !result.success || result.targetPile != PileType.Deck ||
            result.cardAdded.Owner != budget.Owner || !LocalContext.IsMine(result.cardAdded))
            return true;

        if (budget.Remaining == 0)
            return false;

        budget.Remaining--;
        return true;
    }
}
