using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Screens.StatsScreen;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;

namespace RunWinRates;

[ModInitializer(nameof(Initialize))]
public static class Mod
{
    public static void Initialize()
    {
        var harmony = new Harmony("chenr.RunWinRates");
        harmony.Patch(
            AccessTools.Method(typeof(NGeneralStatsGrid), nameof(NGeneralStatsGrid.LoadStats)),
            postfix: new HarmonyMethod(typeof(Mod), nameof(Attach)));
        GD.Print("[RunWinRates] Installed statistics screen patch.");
    }

    private static void Attach(NGeneralStatsGrid __instance)
    {
        try
        {
            var header = __instance.GetNode<Label>("%CharacterStatsHeader");
            var layout = (VBoxContainer)header.GetParent();
            var previous = layout.GetNodeOrNull<Control>("RunWinRates");
            if (previous is not null)
            {
                layout.RemoveChild(previous);
                previous.QueueFree();
            }

            var profile = SaveManager.Instance.CurrentProfileId;
            var account = ProjectSettings.GlobalizePath(UserDataPathProvider.GetAccountScopedBasePath(null));
            var active = UserDataPathProvider.IsRunningModded;
            string[] folders = [
                Path.Combine(account, RunHistorySaveManager.GetHistoryPath(profile, active)),
                Path.Combine(account, RunHistorySaveManager.GetHistoryPath(profile, !active))
            ];
            var platform = PlatformUtil.PrimaryPlatform;
            var localId = PlatformUtil.GetLocalPlayerId(platform);
            var names = ModelDb.AllCharacters.ToDictionary(c => c.Id.ToString(), c => c.Title.GetRawText());
            var panel = new RatesPanel(LocManager.Instance.Language, header.GetThemeFont("font"), names,
                token => History.Read(folders, localId, platform == PlatformType.Steam, token));
            layout.AddChild(panel.Root);
            layout.MoveChild(panel.Root, header.GetIndex() + 1);
        }
        catch (Exception error)
        {
            GD.PushWarning($"[RunWinRates] Could not add statistics panel: {error}");
        }
    }
}
