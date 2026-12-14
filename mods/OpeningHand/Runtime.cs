using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;

namespace OpeningHand;

internal static class Runtime
{
    private static NPlayerHand? _hand;
    private static SceneTree? _tree;
    private static Session? _session;
    private static bool _orderRefreshPending;

    private sealed class Session(Player owner)
    {
        public readonly Player Owner = owner;
        public readonly PlayerCombatState State = owner.PlayerCombatState!;
        public readonly HandOrder<CardModel> Order = new();
        public readonly Dictionary<CardModel, int?> LastCosts = new(ReferenceEqualityComparer.Instance);
        public readonly Dictionary<NCard, Pulse> Pulses = new(ReferenceEqualityComparer.Instance);
    }

    private sealed class Pulse(Label label, Color baseColor, Color tint, ulong durationMs)
    {
        public readonly Label Label = label;
        public Color BaseColor = baseColor;
        public readonly Color Tint = tint;
        public readonly ulong DurationMs = durationMs;
        public readonly ulong Started = Time.GetTicksMsec();
    }

    private static Session Ensure(Player owner)
    {
        if (_session is null || !ReferenceEquals(_session.State, owner.PlayerCombatState))
        {
            ClearPulses();
            _session = new(owner);
        }
        return _session;
    }

    internal static void Attach(NPlayerHand hand)
    {
        if (ReferenceEquals(_hand, hand)) return;
        Reset();
        _hand = hand;
        _tree = hand.GetTree();
        _tree.ProcessFrame += OnFrame;
    }

    internal static void Detach(NPlayerHand hand)
    {
        if (ReferenceEquals(_hand, hand)) Reset();
    }

    internal static void Reset()
    {
        ClearPulses();
        if (_tree is not null && GodotObject.IsInstanceValid(_tree)) _tree.ProcessFrame -= OnFrame;
        _tree = null;
        _hand = null;
        _session = null;
        _orderRefreshPending = false;
    }

    internal static void BeforePhase(PlayerCombatState state, PlayerTurnPhase next)
    {
        if (state.Phase == next) return;
        var player = (Player)PatchSet.StateOwner.GetValue(state)!;
        if (!LocalContext.IsMe(player)) return;
        if (next == PlayerTurnPhase.Start && CombatManager.Instance.IsPartOfPlayerTurn(player))
        {
            var session = Ensure(player);
            var previous = ValidHand()
                ? Holders(_hand!).Select(h => h.CardNode?.Model).OfType<CardModel>()
                    .Where(state.Hand.Cards.Contains).ToList()
                : session.Order.InDisplayOrder(state.Hand.Cards).ToList();
            foreach (var card in state.Hand.Cards)
            {
                if (!previous.Contains(card)) previous.Add(card);
                if (!session.Order.Contains(card)) RecordEntry(session, card, ReadCost(card));
            }
            session.Order.Begin(previous);
            // Retained cards keep their visual order; their current cost is only a flash baseline.
            foreach (var card in previous)
                if (!session.LastCosts.ContainsKey(card)) session.LastCosts[card] = ReadCost(card);
            Mod.Log($"Begin local turn {state.TurnNumber}; retained={previous.Count}.");
        }
    }

    internal static void AfterPhase(PlayerCombatState state, PlayerTurnPhase next)
    {
        if (_session is not { } session || !ReferenceEquals(state, session.State)) return;
        if (next == PlayerTurnPhase.Play && session.Order.Opening)
        {
            session.Order.Finish(Settings.Current.AutoSort);
            // SetupPlayerTurn awaits pile-entry animations and nested draw hooks before Play.
            // This is a phase boundary, never a fixed delay or a global multiplayer turn event.
            if (session.Order.Committed && ValidHand()) RefreshOrder(_hand!, session.Order);
            if (session.Order.Committed)
                Mod.Log($"Committed local turn {state.TurnNumber}; hand={session.Order.Display.Count}.");
        }
    }

    internal static void Enter(CardPile pile, CardModel card)
    {
        if (pile.Type != PileType.Hand || !LocalContext.IsMe(card.Owner)) return;
        var session = Ensure(card.Owner);
        if (!ReferenceEquals(pile, session.State.Hand)) return;
        int? cost = ReadCost(card);
        RecordEntry(session, card, cost);
        session.LastCosts[card] = cost;
    }

    private static void RecordEntry(Session session, CardModel card, int? cost)
    {
        int kind = card.EnergyCost.CostsX ? 1 : cost.HasValue ? 0 : 2;
        session.Order.Enter(card, TypeRank(card.Type), kind, cost ?? 0, identity: card.Id.ToString());
    }

    internal static bool TrySort(NPlayerHand hand, InputEvent input)
    {
        if (!IsOurHand(hand) || input is not InputEventKey { Pressed: true, Echo: false } key
            || Settings.Current.Hotkey is not { } hotkey || !hotkey.Matches(key)
            || Settings.IsGameBinding(key) || !hand.IsVisibleInTree()
            || hand.IsInCardSelection || hand.InCardPlay
            || NCombatRoom.Instance is not { } room || !ActiveScreenContext.Instance.IsCurrent(room)
            || CombatManager.Instance.IsOverOrEnding || CombatManager.Instance.PlayerActionsDisabled
            || _session!.State.Phase != PlayerTurnPhase.Play)
            return false;

        var session = _session;
        var cards = session.State.Hand.Cards;
        var visible = hand.ActiveHolders.Select(holder => holder.CardNode?.Model).OfType<CardModel>().ToArray();
        if (visible.Length != cards.Count || visible.Any(card => !cards.Contains(card))) return false;
        foreach (var card in cards)
            if (!session.Order.Contains(card)) RecordEntry(session, card, ReadCost(card));
        if (!session.Order.TryToggleSort(visible, out bool restored)) return false;
        RefreshOrder(hand, session.Order);
        hand.GetViewport().SetInputAsHandled();
        Mod.Log($"Manual hand order: {(restored ? "restored" : "sorted")}; hand={visible.Length}.");
        return true;
    }

    internal static void Leave(CardPile pile, CardModel card)
    {
        if (_session is not { } session || !ReferenceEquals(pile, session.State.Hand)) return;
        session.Order.Leave(card);
        session.LastCosts.Remove(card);
        foreach (var node in session.Pulses.Keys.Where(n => ReferenceEquals(n.Model, card)).ToArray())
            EndPulse(node);
    }

    internal static void Drawn(CardModel card)
    {
        if (_session is { } session && ReferenceEquals(card.Owner, session.Owner))
            session.Order.MarkDrawn(card, Settings.Current.SortLateDraws);
    }

    private static int TypeRank(CardType type) => type switch
    {
        CardType.Attack => 0,
        CardType.Skill => 1,
        CardType.Power => 2,
        CardType.Status => 3,
        CardType.Curse => 4,
        _ => 5
    };

    private static int? ReadCost(CardModel card)
    {
        if (card.EnergyCost.CostsX) return null;
        int value = card.EnergyCost.GetWithModifiers(CostModifiers.All);
        return value < 0 ? null : value;
    }

    private static bool ValidHand() => _hand is not null && GodotObject.IsInstanceValid(_hand)
        && _hand.IsInsideTree() && _hand.CardHolderContainer is not null;

    private static bool IsOurHand(NPlayerHand hand) => ValidHand() && ReferenceEquals(_hand, hand)
        && _session is not null;

    private static bool ControlsOrder(HandOrder<CardModel> order) =>
        order.Committed || (order.Opening && Settings.Current.AutoSort);

    private static List<NHandCardHolder> Holders(NPlayerHand hand) =>
        hand.CardHolderContainer.GetChildren().OfType<NHandCardHolder>().ToList();

    internal static int? InsertIndex(NPlayerHand hand, CardModel card)
    {
        if (!IsOurHand(hand) || !ControlsOrder(_session!.Order) || !_session.Order.Contains(card)) return null;
        return _session.Order.InsertIndex(card,
            Holders(hand).Select(h => h.CardNode?.Model).OfType<CardModel>());
    }

    private static bool ArrangeHolders(NPlayerHand hand, HandOrder<CardModel> order)
    {
        var byCard = new Dictionary<CardModel, NHandCardHolder>(ReferenceEqualityComparer.Instance);
        foreach (var holder in Holders(hand))
            if (holder.CardNode?.Model is { } model) byCard[model] = holder;
        bool moved = false;
        int target = 0;
        foreach (var card in order.Display)
        {
            if (!byCard.TryGetValue(card, out var holder)) continue;
            if (holder.GetIndex() != target)
            {
                hand.CardHolderContainer.MoveChild(holder, target);
                moved = true;
            }
            target++;
        }
        return moved;
    }

    private static void RefreshOrder(NPlayerHand hand, HandOrder<CardModel> order)
    {
        ArrangeHolders(hand, order);
        hand.ForceRefreshCardIndices();
        _orderRefreshPending = false;
    }

    internal static void BeforeLayout(NPlayerHand hand)
    {
        if (!IsOurHand(hand)) return;
        var session = _session!;
        if (!ControlsOrder(session.Order)) return;
        // Focus callbacks can refresh layout while Godot is still removing a holder.
        // Reconcile the live children on the next process frame.
        if (session.Order.Committed) _orderRefreshPending = true;
        // Only the actively dragged card gets a gap; queued cards remain excluded as in the game.
        int currentGap = (int)PatchSet.DraggedIndex.GetValue(hand)!;
        if (currentGap >= 0 && PatchSet.CurrentPlay.GetValue(hand) is NCardPlay play
            && GodotObject.IsInstanceValid(play) && !play.IsQueuedForDeletion()
            && play.Holder?.CardNode?.Model is { } dragged)
        {
            var present = hand.ActiveHolders.Select(h => h.CardNode!.Model!).ToList();
            int index = session.Order.DragIndex(dragged, present, currentGap);
            PatchSet.DraggedIndex.SetValue(hand, index);
        }
    }

    internal static void AfterLayout(NPlayerHand hand)
    {
        if (!IsOurHand(hand) || !ControlsOrder(_session!.Order) || hand.IsInCardSelection) return;
        int gap = (int)PatchSet.DraggedIndex.GetValue(hand)!;
        var holders = hand.ActiveHolders;
        if (gap < 0 || gap > holders.Count) return;
        // The base layout leaves the shortcut-number gap but closes the visual gap.
        // Preserve a real slot for the picked-up card, including when opening sort moves its slot.
        int count = holders.Count + 1;
        // A holder can still be in the fan while the game creates the drag gap.
        // The ten-slot layout on older branches cannot reserve an eleventh slot.
        if (count > 10) return;
        for (int i = 0; i < holders.Count; i++)
        {
            var holder = holders[i];
            int slot = i < gap ? i : i + 1;
            var position = HandPosHelper.GetPosition(count, slot);
            if (ReferenceEquals(holder, hand.FocusedHolder))
            {
                position.Y = -holder.Hitbox.Size.Y * 0.5f + 2;
                holder.SetTargetAngle(0);
                holder.SetTargetScale(Vector2.One);
            }
            else
            {
                holder.SetTargetAngle(HandPosHelper.GetAngle(count, slot));
                holder.SetTargetScale(HandPosHelper.GetScale(count));
            }
            holder.SetTargetPosition(position);
        }
    }

    internal static void ObserveCost(NCard node, PileType pile)
    {
        if (pile != PileType.Hand || !IsActualHandNode(node) || _session is not { } session) return;
        var card = node.Model!;
        if (PatchSet.EnergyLabel.GetValue(node) is not Label label) return;
        int? cost = int.TryParse(label.Text, out int numeric) && numeric >= 0 ? numeric : null;
        if (session.LastCosts.TryGetValue(card, out int? previous)
            && cost.HasValue && previous.HasValue && cost.Value != previous.Value)
        {
            EndPulse(node);
            var preferences = Settings.Current;
            var tint = Preferences.ToColor(cost.Value < previous.Value ? preferences.CostDownRgb : preferences.CostUpRgb);
            session.Pulses[node] = new(label, label.GetThemeColor("font_color"), tint, (ulong)preferences.FlashMs);
            ApplyPulse(session.Pulses[node]);
        }
        session.LastCosts[card] = cost;
    }

    private static bool IsActualHandNode(NCard node) => _session is { } session
        && node.Model is { } card && session.Order.Contains(card)
        && ReferenceEquals(card.Owner, session.Owner) && session.State.Hand.Cards.Contains(card)
        && ValidHand() && ReferenceEquals(_hand!.GetCard(card), node);

    internal static void CaptureBaseColor(NCard node)
    {
        if (_session is { } session && session.Pulses.TryGetValue(node, out var pulse)
            && GodotObject.IsInstanceValid(pulse.Label))
        {
            // Original game just refreshed its current color (including insufficient-energy red).
            pulse.BaseColor = pulse.Label.GetThemeColor("font_color");
            ApplyPulse(pulse);
        }
    }

    private static void ApplyPulse(Pulse pulse)
    {
        float elapsed = (Time.GetTicksMsec() - pulse.Started) / (float)pulse.DurationMs;
        float strength = Math.Clamp(1 - elapsed, 0, 1) * 0.7f;
        pulse.Label.AddThemeColorOverride("font_color", pulse.BaseColor.Lerp(pulse.Tint, strength));
    }

    private static void EndPulse(NCard node)
    {
        if (_session is { } session && session.Pulses.Remove(node, out var pulse)
            && GodotObject.IsInstanceValid(pulse.Label))
            pulse.Label.AddThemeColorOverride("font_color", pulse.BaseColor);
    }

    private static void ClearPulses()
    {
        if (_session is { } session)
            foreach (var node in session.Pulses.Keys.ToArray()) EndPulse(node);
    }

    private static void OnFrame() => Mod.Guard(() =>
    {
        if (_session is not { } session) return;
        if (session.Order.LateSortPending)
        {
            var preferences = Settings.Current;
            if (!preferences.SortLateDraws) session.Order.ClearPendingLateSort();
            else if (ValidHand() && _hand!.IsVisibleInTree() && !_hand.IsInCardSelection && !_hand.InCardPlay)
            {
                var visible = _hand.ActiveHolders.Select(holder => holder.CardNode?.Model).OfType<CardModel>().ToArray();
                var actual = session.State.Hand.Cards;
                if (visible.Length == actual.Count && visible.All(actual.Contains)
                    && session.Order.TryApplyLateSort(visible, preferences.InsertLateDraws))
                    RefreshOrder(_hand, session.Order);
            }
        }
        if (_orderRefreshPending)
        {
            if (session.Order.Committed && ValidHand() && ArrangeHolders(_hand!, session.Order))
                _hand!.ForceRefreshCardIndices();
            _orderRefreshPending = false;
        }
        foreach (var (node, pulse) in session.Pulses.ToArray())
        {
            if (!GodotObject.IsInstanceValid(node) || !GodotObject.IsInstanceValid(pulse.Label)
                || !IsActualHandNode(node) || Time.GetTicksMsec() - pulse.Started >= pulse.DurationMs)
                EndPulse(node);
            else ApplyPulse(pulse);
        }
    });
}
