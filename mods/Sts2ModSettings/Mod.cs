using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;

namespace Sts2ModSettings;

[ModInitializer(nameof(Initialize))]
public static class Mod
{
    public static void Initialize()
    {
        new Harmony("chenr.Sts2ModSettings").PatchAll(typeof(Mod).Assembly);
        GD.Print("[Sts2ModSettings] Character-selection settings ready.");
    }

    [HarmonyPatch(typeof(NSubmenuStack), nameof(NSubmenuStack.Push))]
    private static class CharacterSelect
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(NSubmenu __0)
        {
            if (__0 is ICharacterSelectButtonDelegate)
                Callable.From(() => Attach(__0)).CallDeferred();
        }
    }

    private static void Attach(NSubmenu screen)
    {
        if (!GodotObject.IsInstanceValid(screen) || !screen.IsVisibleInTree()
            || screen.HasNode("SharedModSettings"))
            return;

        try
        {
            var language = MegaCrit.Sts2.Core.Localization.LocManager.Instance.Language;
            var pages = Catalog.Load(screen, language);
            if (pages.Count != 0)
                _ = new SettingsWindow(screen, pages, language);
        }
        catch (Exception error)
        {
            GD.PushWarning($"[Sts2ModSettings] Could not attach settings: {error}");
        }
    }
}
