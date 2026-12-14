using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.Nodes.Vfx.Utilities;

namespace LocalCombatTurbo;

[ModInitializer(nameof(Initialize))]
public static class Mod
{
    private const int Speed = 20;
    private static readonly MethodInfo CreateTween = AccessTools.Method(typeof(Node), nameof(Node.CreateTween));
    private static readonly MethodInfo ProcessDelta = AccessTools.Method(typeof(Node), nameof(Node.GetProcessDeltaTime));
    private static readonly ConditionalWeakTable<NCard, TrailLifetime> CardTrails = new();
    private static readonly ConditionalWeakTable<NCard, List<Tween>> ChoiceTweens = new();
    private static readonly ConditionalWeakTable<NCardTrailVfx, TrailOrigin> TrailOrigins = new();
    private static readonly AccessTools.FieldRef<NCardTrailVfx, Tween?> TrailIntro =
        AccessTools.FieldRefAccess<NCardTrailVfx, Tween?>("_introTween");
    private static readonly Dictionary<MethodInfo, MethodInfo> Replacements = new()
    {
        [CreateTween] = OwnMethod(nameof(CreateFastTween)),
        [ProcessDelta] = OwnMethod(nameof(FastDelta)),
    };

    private static readonly ConditionalWeakTable<NCard, TrailLifetime> ReusedTrails = new();
    private static bool? _traceEnabled;
    private static int _traceCount;

    private sealed class TrailOrigin(TrailLifetime lifetime, string caller, ulong id)
    {
        public TrailLifetime Lifetime { get; } = lifetime;
        public string Caller { get; } = caller;
        public ulong Id { get; } = id;
    }

    private sealed class TrailLifetime
    {
        public bool Recycled;
        public ulong CardId;
        public string? OldModel;
        public string? NewModel;
        public string? FreePath;
        public readonly List<(Tween Tween, TrailOrigin Origin)> Tweens = new();
        public readonly List<TrailOrigin> Stopped = new();
    }

    public static void Initialize()
    {
        var harmony = new Harmony("chenr.LocalCombatTurbo");
        harmony.Patch(AccessTools.Method(typeof(NHitStop), nameof(NHitStop.DoHitStop)),
            prefix: new HarmonyMethod(OwnMethod(nameof(SkipCombatHitStop))));
        harmony.Patch(AccessTools.Method(typeof(NCombatRoom), nameof(NCombatRoom._Ready)),
            postfix: new HarmonyMethod(OwnMethod(nameof(WatchEffects))));

        harmony.Patch(AccessTools.Method(typeof(Cmd), nameof(Cmd.Wait),
                [typeof(float), typeof(CancellationToken), typeof(bool)]),
            prefix: new HarmonyMethod(OwnMethod(nameof(ScaleCombatWait))));
        harmony.Patch(AccessTools.Method(typeof(CardCmd), "PreviewInternal"),
            prefix: new HarmonyMethod(OwnMethod(nameof(SkipEnemyStatusPreview))));

        harmony.Patch(AccessTools.Method(typeof(NCardFlyPowerVfx), nameof(NCardFlyPowerVfx.PlayAnim)),
            prefix: new HarmonyMethod(OwnMethod(nameof(PlayPowerFlight))));
        harmony.Patch(AccessTools.Method(typeof(NCardTrailVfx), nameof(NCardTrailVfx.Create)),
            postfix: new HarmonyMethod(OwnMethod(nameof(TrackCardTrail))));
        harmony.Patch(AccessTools.Method(typeof(NCardTrailVfx), nameof(NCardTrailVfx._Ready)),
            postfix: new HarmonyMethod(OwnMethod(nameof(TrackTrailTween))));
        harmony.Patch(AccessTools.Method(typeof(NCard), nameof(NCard.OnReturnedFromPool)),
            prefix: new HarmonyMethod(OwnMethod(nameof(StopRecycledCardTrails))));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(NMultiplayerPlayerIntentHandler),
                "BeforeActionPausedForPlayerChoice"),
            transpiler: new HarmonyMethod(OwnMethod(nameof(TrackChoiceTweenCreation))));

        harmony.Patch(AccessTools.Method(typeof(CardPileCmd), nameof(CardPileCmd.GetTweenForCardsChangingPiles),
                [typeof(IEnumerable<CardPileAddResult>), typeof(bool)]),
            postfix: new HarmonyMethod(OwnMethod(nameof(ScalePileTransition))));

        harmony.Patch(AccessTools.Method(typeof(GodotTreeExtensions), nameof(GodotTreeExtensions.QueueFreeSafely)),
            prefix: new HarmonyMethod(OwnMethod(nameof(TraceQueuedRecycle))));
        harmony.Patch(AccessTools.Method(typeof(NCard), nameof(NCard.OnFreedToPool)),
            prefix: new HarmonyMethod(OwnMethod(nameof(TraceDirectRecycle))));
        harmony.Patch(AccessTools.Method(typeof(NCard), nameof(NCard.OnFreedToPool)),
            prefix: new HarmonyMethod(OwnMethod(nameof(StopRecycledChoiceTweens))));
        harmony.Patch(AccessTools.Method(typeof(NCard), nameof(NCard.Create)),
            postfix: new HarmonyMethod(OwnMethod(nameof(TraceReusedCard))));

        var targets = new (Type Type, string[] Methods)[]
        {
            (typeof(CardPileCmd), [nameof(CardPileCmd.AddDuringManualCardPlay),
                nameof(CardPileCmd.GetTweenForCardsChangingPiles), nameof(CardPileCmd.Shuffle),
                nameof(CardPileCmd.RemoveFromCombat)]),
            (typeof(NCardPlayQueue), ["TweenCardToQueuePosition", "TweenCardForCancellation"]),
            // Hand layout lerps need the normal frame delta, especially at lower FPS.
            (typeof(NHandCardHolder), ["SetCard", nameof(NHandCardHolder.Flash)]),
            (typeof(NCombatCardPile), []),
            (typeof(NCardFlyVfx), ["PlayAnim"]),
            (typeof(NCardFlyShuffleVfx), ["PlayAnim"]),
            (typeof(NCardTrailVfx), ["FadeOut"]),
            (typeof(NDamageNumVfx), []),
            (typeof(NDamageBlockedVfx), []),
            (typeof(NHitSparkVfx), []),
            (typeof(NBlockSparkVfx), []),
            (typeof(NPoisonImpactVfx), [])
        };
        int patched = 0;
        var transpiler = new HarmonyMethod(OwnMethod(nameof(ScaleVisualCalls)));
        foreach (var (type, names) in targets)
        {
            foreach (MethodInfo method in VisualMethods(type, names))
            {
                if (!PatchProcessor.GetOriginalInstructions(method).Any(i =>
                    i.operand is MethodInfo called && Replacements.ContainsKey(called)))
                    continue;

                harmony.Patch(method, transpiler: transpiler);
                patched++;
            }
        }
        GD.Print($"[LocalCombatTurbo] 20x; {patched} visual methods patched.");
    }

    private static IEnumerable<MethodInfo> VisualMethods(Type type, string[] names)
    {
        foreach (MethodInfo method in AccessTools.GetDeclaredMethods(type))
        {
            if (method.ContainsGenericParameters)
                continue;

            if (names.Length > 0 && !names.Any(name =>
                method.Name == name || method.Name.StartsWith($"<{name}>", StringComparison.Ordinal)))
                continue;

            MethodInfo? body = method.GetCustomAttribute<AsyncStateMachineAttribute>() is { } async
                ? AccessTools.Method(async.StateMachineType, "MoveNext")
                : method;
            if (body?.GetMethodBody() is not null)
                yield return body;
        }
    }

    private static MethodInfo OwnMethod(string name) => AccessTools.Method(typeof(Mod), name);

    private static IEnumerable<CodeInstruction> ScaleVisualCalls(IEnumerable<CodeInstruction> instructions)
    {
        foreach (CodeInstruction instruction in instructions)
        {
            if (instruction.operand is MethodInfo method && Replacements.TryGetValue(method, out var replacement)
                && (instruction.opcode == OpCodes.Call || instruction.opcode == OpCodes.Callvirt))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = replacement;
            }
            yield return instruction;
        }
    }

    private static bool SkipCombatHitStop() => NCombatRoom.Instance is null;

    private static IEnumerable<CodeInstruction> TrackChoiceTweenCreation(IEnumerable<CodeInstruction> instructions)
    {
        foreach (CodeInstruction instruction in instructions)
        {
            if (instruction.Calls(CreateTween))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = OwnMethod(nameof(CreateChoiceTween));
            }
            yield return instruction;
        }
    }

    private static Tween CreateChoiceTween(Node owner)
    {
        Tween tween = owner.CreateTween();
        if (owner is NCard card)
        {
            var tweens = ChoiceTweens.GetOrCreateValue(card);
            tweens.RemoveAll(old => !GodotObject.IsInstanceValid(old) || !old.IsValid());
            tweens.Add(tween);
        }
        return tween;
    }

    private static void StopRecycledChoiceTweens(NCard __instance)
    {
        if (!ChoiceTweens.TryGetValue(__instance, out var tweens)) return;
        ChoiceTweens.Remove(__instance);
        // The stock choice handler does not store this tween in NCard.PlayPileTween.
        bool stopped = false;
        foreach (var tween in tweens)
        {
            if (!GodotObject.IsInstanceValid(tween) || !tween.IsValid()) continue;
            tween.Kill();
            stopped = true;
        }
        if (stopped && TraceEnabled && _traceCount < 40)
        {
            _traceCount++;
            GD.Print($"[LocalCombatTurbo] choice-tween-pool-stop card={__instance.GetInstanceId()} old={__instance.Model?.Id}");
        }
    }

    private static bool TraceEnabled => _traceEnabled ??=
        AppDomain.CurrentDomain.GetAssemblies().Any(assembly => assembly.GetName().Name == "HandVisibilityProbe");

    private static string CallPath() => string.Join(" <- ", new StackTrace(2, false).GetFrames()
        .Select(frame => frame.GetMethod())
        .Where(method => method is not null && method.DeclaringType != typeof(Mod))
        .Take(8)
        .Select(method => $"{method!.DeclaringType?.Name}.{method.Name}"));

    private static void TraceQueuedRecycle(Node node)
    {
        if (_traceEnabled == true && node is NCard card && CardTrails.TryGetValue(card, out var life))
            life.FreePath ??= CallPath();
    }

    private static void TraceDirectRecycle(NCard __instance)
    {
        if (_traceEnabled == true && CardTrails.TryGetValue(__instance, out var life))
            life.FreePath ??= CallPath();
    }

    private static void TraceReusedCard(CardModel __0, NCard? __result)
    {
        if (_traceEnabled != true || __result is null || !ReusedTrails.TryGetValue(__result, out var life))
            return;

        ReusedTrails.Remove(__result);
        life.NewModel = __0.Id.ToString();
        foreach (TrailOrigin origin in life.Stopped)
            ReportTrail(origin, "active-at-reuse");
        life.Stopped.Clear();
    }

    private static void ReportTrail(TrailOrigin origin, string phase)
    {
        TrailLifetime life = origin.Lifetime;
        if (_traceEnabled != true || _traceCount >= 40)
            return;

        _traceCount++;
        GD.Print($"[LocalCombatTurbo] trail-cross-recycle phase={phase} card={life.CardId} trail={origin.Id} " +
            $"old={life.OldModel} new={life.NewModel ?? "pending"} create={origin.Caller} free={life.FreePath ?? "unobserved"}");
    }

    private static void TrackCardTrail(Control __0, NCardTrailVfx? __result)
    {
        if (__0 is not NCard card || __result is null)
            return;

        var lifetime = CardTrails.GetValue(card, _ => new TrailLifetime
        {
            CardId = card.GetInstanceId(),
            OldModel = card.Model?.Id.ToString()
        });
        string caller = TraceEnabled && _traceCount < 40 ? CallPath() : "";
        TrailOrigins.Add(__result, new TrailOrigin(lifetime, caller, __result.GetInstanceId()));
    }

    private static void TrackTrailTween(NCardTrailVfx __instance)
    {
        if (!TrailOrigins.TryGetValue(__instance, out var origin) || TrailIntro(__instance) is not { } tween)
            return;
        var lifetime = origin.Lifetime;
        if (lifetime.Recycled)
        {
            // A trail queued for insertion can become ready after its card has already been reused.
            tween.Kill();
            ReportTrail(origin, "ready-after-reuse");
            return;
        }
        lifetime.Tweens.RemoveAll(old => !GodotObject.IsInstanceValid(old.Tween) || !old.Tween.IsValid());
        lifetime.Tweens.Add((tween, origin));
    }

    private static void StopRecycledCardTrails(NCard __instance)
    {
        if (!CardTrails.TryGetValue(__instance, out var lifetime))
            return;

        CardTrails.Remove(__instance);
        lifetime.Recycled = true;
        if (_traceEnabled == true)
        {
            ReusedTrails.Remove(__instance);
            ReusedTrails.Add(__instance, lifetime);
        }
        // The trail owns this tween, so the stock card pool cannot stop it before resetting the card.
        foreach (var (tween, origin) in lifetime.Tweens)
        {
            if (!GodotObject.IsInstanceValid(tween) || !tween.IsValid())
                continue;
            tween.Kill();
            if (_traceEnabled == true)
                lifetime.Stopped.Add(origin);
        }
        lifetime.Tweens.Clear();
    }

    private static Tween CreateFastTween(Node owner)
    {
        Tween tween = owner.CreateTween();
        return NCombatRoom.Instance is null ? tween : tween.SetSpeedScale(Speed);
    }

    private static void ScalePileTransition((Tween? tween, bool) __result)
    {
        // Draw and autoplay wait for this tween, including its native hand-attachment callback.
        if (NCombatRoom.Instance is not null)
            __result.tween?.SetSpeedScale(Speed);
    }

    private static double FastDelta(Node owner) =>
        owner.GetProcessDeltaTime() * (NCombatRoom.Instance is null ? 1 : Speed);

    private static void ScaleCombatWait(ref float seconds)
    {
        CombatManager combat = CombatManager.Instance;
        if (NCombatRoom.Instance is not null && (combat.IsInProgress || combat.IsStarting))
            seconds /= Speed;
    }

    private static bool SkipEnemyStatusPreview(CardModel card, bool isAddingCardsToPile)
    {
        var pile = card.Pile;
        if (!isAddingCardsToPile || !CombatManager.Instance.IsEnemyTurnStarted ||
            card.Type is not (CardType.Status or CardType.Curse) ||
            pile?.Type is not (PileType.Draw or PileType.Discard or PileType.Exhaust))
            return true;

        // The card is already in the pile. Its skipped flight normally signals this on landing.
        pile.InvokeCardAddFinished();
        return false;
    }

    private static bool PlayPowerFlight(NCardFlyPowerVfx __instance, ref Task __result)
    {
        var card = __instance.CardNode;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        __result = completion.Task;

        void RemoveCard()
        {
            if (!GodotObject.IsInstanceValid(card) || card.IsQueuedForDeletion())
                return;

            card.Hide();
            card.QueueFree();
        }

        void Complete()
        {
            RemoveCard();
            completion.TrySetResult();
        }

        __instance.TreeExiting += Complete;
        var path = __instance.GetNodeOrNull<Path2D>("SwooshPath");
        if (!GodotObject.IsInstanceValid(card) || path?.Curve is not { } curve)
        {
            Complete();
            __instance.QueueFree();
            return false;
        }

        // The regular flight integrates elapsed frames. At 20x it can cross the end
        // of the path in one step and ask Godot to tween a negative remaining time.
        float length = curve.GetBakedLength();
        double duration = Math.Max(0.001, length / (3000.0 * Speed));
        Vector2 origin = __instance.GlobalPosition;
        SfxCmd.Play("event:/sfx/ui/cards/card_movement_B_power");
        var tween = __instance.CreateTween().SetParallel();
        tween.TweenMethod(Callable.From<float>(progress =>
        {
            if (!GodotObject.IsInstanceValid(card) || card.IsQueuedForDeletion())
                return;

            Transform2D sample = curve.SampleBakedWithRotation(Mathf.Clamp(progress, 0f, 1f) * length);
            card.GlobalPosition = origin + sample.Origin;
            card.Rotation = sample.Rotation;
        }), 0f, 1f, duration).SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.In);
        tween.TweenProperty(card, "scale", Vector2.Zero, duration);
        tween.Finished += () =>
        {
            Complete();
            __instance.QueueFree();
            NGame.Instance?.ScreenShake(ShakeStrength.Medium, ShakeDuration.Short);
        };
        return false;
    }

    private static void WatchEffects(NCombatRoom __instance)
    {
        __instance.CombatVfxContainer.ChildEnteredTree += ScaleEffectTree;
        __instance.BackCombatVfxContainer.ChildEnteredTree += ScaleEffectTree;
    }

    private static void ScaleEffectTree(Node node)
    {
        switch (node)
        {
            case AnimationPlayer animation:
                animation.SpeedScale *= Speed;
                break;
            case GpuParticles2D { OneShot: true } particles:
                particles.SpeedScale *= Speed;
                break;
            case CpuParticles2D { OneShot: true } particles:
                particles.SpeedScale *= Speed;
                break;
        }
        foreach (Node child in node.GetChildren())
            ScaleEffectTree(child);
    }
}
