using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Vfx;

[ModInitializer(nameof(Initialize))]
public static class HandVisibilityProbe
{
    private static readonly string LogPath = Path.Combine(
        Path.GetDirectoryName(typeof(HandVisibilityProbe).Assembly.Location)!, "HandVisibilityProbe.log");
    private static readonly Dictionary<CardModel, Observation> Observed = new(ReferenceEqualityComparer.Instance);
    private static readonly AccessTools.FieldRef<NPlayerHand, CombatState?> Combat =
        AccessTools.FieldRefAccess<NPlayerHand, CombatState?>("_combatState");
    private static NPlayerHand? _hand;
    private static SceneTree? _tree;
    private static NDeckViewScreen? _deck;
    private static Control? _deckSlots;
    private static Control? _choice;
    private static Control? _choiceSlots;
    private static readonly Dictionary<CardModel, Observation> ObservedDeck = new(ReferenceEqualityComparer.Instance);
    private static readonly Dictionary<CardModel, Observation> ObservedChoices = new(ReferenceEqualityComparer.Instance);
    private static ulong _nextSample;
    private static bool _snapshotHeld;

    private sealed record Observation(string Issue, ulong Since, bool Logged);

    public static void Initialize()
    {
        var harmony = new Harmony("chenr.HandVisibilityProbe");
        harmony.Patch(AccessTools.Method(typeof(NPlayerHand), nameof(NPlayerHand._Ready)),
            postfix: new HarmonyMethod(typeof(HandVisibilityProbe), nameof(Attach)));
        harmony.Patch(AccessTools.Method(typeof(NPlayerHand), nameof(NPlayerHand._ExitTree)),
            prefix: new HarmonyMethod(typeof(HandVisibilityProbe), nameof(Detach)));
        harmony.Patch(AccessTools.Method(typeof(NDeckViewScreen), nameof(NDeckViewScreen._Ready)),
            postfix: new HarmonyMethod(typeof(HandVisibilityProbe), nameof(AttachDeck)));
        harmony.Patch(AccessTools.Method(typeof(NDeckViewScreen), nameof(NDeckViewScreen._ExitTree)),
            prefix: new HarmonyMethod(typeof(HandVisibilityProbe), nameof(DetachDeck)));
        foreach (var type in new[] { typeof(NCardRewardSelectionScreen), typeof(NChooseACardSelectionScreen) })
        {
            harmony.Patch(AccessTools.DeclaredMethod(type, nameof(Node._Ready)),
                postfix: new HarmonyMethod(typeof(HandVisibilityProbe), nameof(AttachChoice)));
            harmony.Patch(AccessTools.DeclaredMethod(type, nameof(Node._ExitTree)),
                prefix: new HarmonyMethod(typeof(HandVisibilityProbe), nameof(DetachChoice)));
        }
        harmony.Patch(AccessTools.DeclaredMethod(typeof(NCardGridSelectionScreen), "ConnectSignalsAndInitGrid"),
            postfix: new HarmonyMethod(typeof(HandVisibilityProbe), nameof(AttachChoice)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(NCardGridSelectionScreen), nameof(Node._ExitTree)),
            prefix: new HarmonyMethod(typeof(HandVisibilityProbe), nameof(DetachChoice)));
        Log("Loaded. Watching hand, deck, rewards and card selection grids. Ctrl+Shift+F8 captures a snapshot.");
    }

    private static void Attach(NPlayerHand __instance)
    {
        if (_hand is not null) Detach(_hand);
        _hand = __instance;
        StartSampling(__instance);
        _nextSample = 0;
        _snapshotHeld = false;
    }

    private static void Detach(NPlayerHand __instance)
    {
        if (_hand != __instance) return;
        _hand = null;
        Observed.Clear();
        StopSamplingWhenIdle();
    }

    private static void AttachDeck(NDeckViewScreen __instance)
    {
        var grid = __instance.FindChildren("*", "", true, false).OfType<NCardGrid>().FirstOrDefault();
        if (grid?.GetNodeOrNull<Control>("%ScrollContainer") is not { } slots) return;
        _deck = __instance;
        _deckSlots = slots;
        ObservedDeck.Clear();
        StartSampling(__instance);
    }

    private static void DetachDeck(NDeckViewScreen __instance)
    {
        if (_deck != __instance) return;
        _deck = null;
        _deckSlots = null;
        ObservedDeck.Clear();
        StopSamplingWhenIdle();
    }

    private static void AttachChoice(Control __instance)
    {
        var slots = __instance switch
        {
            NCardRewardSelectionScreen => __instance.GetNodeOrNull<Control>("UI/CardRow"),
            NCardGridSelectionScreen => __instance.GetNodeOrNull<NCardGrid>("%CardGrid")
                ?.GetNodeOrNull<Control>("%ScrollContainer"),
            _ => __instance.GetNodeOrNull<Control>("CardRow")
        };
        if (slots is null) return;
        _choice = __instance;
        _choiceSlots = slots;
        ObservedChoices.Clear();
        StartSampling(__instance);
    }

    private static void DetachChoice(Control __instance)
    {
        if (_choice != __instance) return;
        _choice = null;
        _choiceSlots = null;
        ObservedChoices.Clear();
        StopSamplingWhenIdle();
    }

    private static void StartSampling(Node node)
    {
        if (_tree is not null) return;
        _tree = node.GetTree();
        _tree.ProcessFrame += OnFrame;
    }

    private static void StopSamplingWhenIdle()
    {
        if (_hand is not null || _deck is not null || _choice is not null) return;
        if (_tree is not null && GodotObject.IsInstanceValid(_tree)) _tree.ProcessFrame -= OnFrame;
        _tree = null;
    }

    private static void OnFrame()
    {
        try
        {
            bool snapshotHeld = Input.IsPhysicalKeyPressed(Key.F8) && Input.IsPhysicalKeyPressed(Key.Ctrl)
                && Input.IsPhysicalKeyPressed(Key.Shift);
            bool snapshot = snapshotHeld && !_snapshotHeld;
            _snapshotHeld = snapshotHeld;
            ulong now = Time.GetTicksMsec();
            if (!snapshot && now < _nextSample) return;
            _nextSample = now + 120;
            if (_deck is { } deck && GodotObject.IsInstanceValid(deck) && deck.IsVisibleInTree() &&
                _deckSlots is { } slots && GodotObject.IsInstanceValid(slots))
                SampleGrid(slots, ObservedDeck, "deck", now, snapshot);
            else if (_choice is { } choice && GodotObject.IsInstanceValid(choice) && choice.IsVisibleInTree() &&
                _choiceSlots is { } choiceSlots && GodotObject.IsInstanceValid(choiceSlots))
                SampleGrid(choiceSlots, ObservedChoices, choice switch
                {
                    NCardRewardSelectionScreen => "reward",
                    NDeckUpgradeSelectScreen => "upgrade",
                    NCardGridSelectionScreen => "grid-choice",
                    _ => "choose-card"
                }, now, snapshot);
            else if (_hand is { } hand && GodotObject.IsInstanceValid(hand) && hand.IsInsideTree())
                Sample(hand, now, snapshot);
        }
        catch (Exception error)
        {
            Log($"Probe error: {error}");
            if (_hand is { } hand) Detach(hand);
            if (_deck is { } deck) DetachDeck(deck);
            if (_choice is { } choice) DetachChoice(choice);
        }
    }

    private static void SampleGrid(Control slots, Dictionary<CardModel, Observation> observations,
        string screen, ulong now, bool snapshot)
    {
        var holders = slots.GetChildren().OfType<NGridCardHolder>()
            .Where(holder => holder.Visible && !holder.IsQueuedForDeletion()).ToList();
        if (snapshot) SaveSnapshot(holders, $"MANUAL screen={screen}");

        var viewport = slots.GetViewportRect();
        var seen = new HashSet<CardModel>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < holders.Count; i++)
        {
            var holder = holders[i];
            if (holder.CardNode?.Model is not { } model ||
                !viewport.HasPoint(holder.GetGlobalTransformWithCanvas().Origin)) continue;
            seen.Add(model);
            string? issue = ReadIssue(holder, viewport.Grow(100)) ?? ReadGridTransform(holder);
            if (IsPersistent(observations, model, issue, now))
                RecordCards(holders, $"ANOMALY screen={screen} model={model.Id} visibleIndex={i + 1} reason={issue}");
        }
        foreach (var previous in observations.Keys.ToArray())
            if (!seen.Contains(previous)) observations.Remove(previous);
    }

    private static void Sample(NPlayerHand hand, ulong now, bool snapshot)
    {
        var holders = hand.CardHolderContainer.GetChildren().OfType<NHandCardHolder>().ToList();
        var state = LocalContext.NetId is { } playerId ? Combat(hand)?.GetPlayer(playerId)?.PlayerCombatState : null;
        if (snapshot) SaveSnapshot(holders, $"MANUAL mode={hand.CurrentMode} turn={state?.TurnNumber}");
        if (!hand.IsVisibleInTree() || hand.IsInCardSelection || hand.InCardPlay || state?.Phase != PlayerTurnPhase.Play)
        {
            Observed.Clear();
            return;
        }

        var cards = state.Hand.Cards;
        foreach (var previous in Observed.Keys.ToArray())
            if (!cards.Contains(previous)) Observed.Remove(previous);

        var viewport = hand.GetViewportRect().Grow(100);
        foreach (var model in cards)
        {
            var holder = hand.GetCardHolder(model) as NHandCardHolder;
            if (hand.IsAwaitingPlay(holder))
            {
                Observed.Remove(model);
                continue;
            }

            string? issue = ReadIssue(holder, viewport);
            if (!IsPersistent(Observed, model, issue, now)) continue;
            int slot = holder is null ? -1 : holders.IndexOf(holder);
            RecordHand(hand, $"ANOMALY turn={state.TurnNumber} model={model.Id} slot={slot + 1} reason={issue}");
        }
    }

    private static bool IsPersistent(Dictionary<CardModel, Observation> observations, CardModel model,
        string? issue, ulong now)
    {
        if (issue is null)
        {
            observations.Remove(model);
            return false;
        }
        if (!observations.TryGetValue(model, out var current) || current.Issue != issue)
        {
            observations[model] = new(issue, now, false);
            return false;
        }
        if (current.Logged || now - current.Since < 350) return false;
        observations[model] = current with { Logged = true };
        return true;
    }

    private static string? ReadIssue(NCardHolder? holder, Rect2 viewport)
    {
        if (holder is null) return "holder-missing";
        if (holder.CardNode is not { } node || node.Body is not { } body) return "card-or-body-missing";
        if (!holder.IsVisibleInTree()) return "holder-hidden";
        if (!node.IsVisibleInTree()) return "card-hidden";
        if (!body.IsVisibleInTree()) return "body-hidden";
        float opacity = holder.Modulate.A * node.Modulate.A * body.Modulate.A;
        if (opacity < 0.025f) return "transparent";
        if (opacity < 0.98f) return "partially-transparent";
        Vector2 scale = body.GetGlobalTransformWithCanvas().Scale;
        if (!scale.IsFinite() || Math.Abs(scale.X) < 0.025f || Math.Abs(scale.Y) < 0.025f)
            return "invalid-or-tiny-scale";
        Vector2 position = body.GetGlobalTransformWithCanvas().Origin;
        if (!position.IsFinite() || !viewport.HasPoint(position))
            return "outside-viewport";
        return null;
    }

    private static string? ReadGridTransform(NGridCardHolder holder)
    {
        if (holder.CardNode is not { } card) return "card-missing";
        if (!holder.IsAncestorOf(card)) return "card-outside-holder-tree";

        // Grid animations transform the holder; the card normally stays centered within it.
        bool shrunken = Math.Abs(card.Scale.X) < 0.7f || Math.Abs(card.Scale.Y) < 0.7f;
        bool displaced = card.Position.LengthSquared() > 400f;
        if (shrunken && displaced) return "card-shrunken-and-displaced";
        if (shrunken) return "card-shrunken";
        return displaced ? "card-displaced" : null;
    }

    private static void RecordHand(NPlayerHand hand, string header)
        => RecordCards(hand.CardHolderContainer.GetChildren().OfType<NHandCardHolder>(), header);

    private static void SaveSnapshot(IEnumerable<NCardHolder> holders, string header)
    {
        bool saved = RecordCards(holders, header);
        string message = saved ? "诊断快照已保存" : "诊断快照保存失败";
        if (NGame.Instance is { } game && NFullscreenTextVfx.Create(message) is { } toast)
            game.AddChild(toast);
    }

    private static bool RecordCards(IEnumerable<NCardHolder> holders, string header)
    {
        var shots = new List<string> { header };
        int slot = 0;
        foreach (var holder in holders)
        {
            slot++;
            if (holder.CardNode is not { } card)
            {
                shots.Add($"  slot={slot} holder={holder.GetInstanceId()} card=missing");
                continue;
            }
            var frame = card.GetNodeOrNull<TextureRect>("%Frame");
            var portrait = card.GetNodeOrNull<TextureRect>("%Portrait");
            var cost = card.GetNodeOrNull<Label>("%EnergyLabel");
            shots.Add($"  slot={slot} model={card.Model?.Id} card={card.GetInstanceId()} holder={holder.GetInstanceId()} " +
                $"cardParent={card.GetParent()?.GetType().Name} underHolder={holder.IsAncestorOf(card)} " +
                $"holder[{Describe(holder)}] card[{Describe(card)}] body[{Describe(card.Body)}] " +
                $"frame[{Describe(frame)} texture={frame?.Texture?.GetSize()}] " +
                $"portrait[{Describe(portrait)} texture={portrait?.Texture?.GetSize()}] cost[{Describe(cost)}]");
        }
        return Log(string.Join(System.Environment.NewLine, shots));
    }

    private static string Describe(Control? node) => node is null ? "missing" :
        $"visible={node.Visible}/{node.IsVisibleInTree()} alpha={node.Modulate.A}/{node.SelfModulate.A} " +
        $"tint={node.Modulate} scale={node.Scale} local={node.Position} global={node.GetGlobalTransformWithCanvas().Origin} z={node.ZIndex} size={node.Size}";

    private static bool Log(string line)
    {
        try
        {
            File.AppendAllText(LogPath, $"{DateTimeOffset.Now:O} {line}{System.Environment.NewLine}");
            return true;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return false;
    }
}
