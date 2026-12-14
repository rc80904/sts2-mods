using System.Reflection;
using Godot;
using Option = (string Group, string Label, System.Func<bool> Read, System.Func<bool, bool> Save, System.Func<bool>? Enabled);

namespace Sts2ModSettings;

internal sealed record SettingsPage(string Title, Option[] Options, Button? OldLauncher = null, bool HasAdvanced = false);

internal static class Catalog
{
    private const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
    private const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    internal static List<SettingsPage> Load(Control screen, string language)
    {
        var pages = new List<SettingsPage>();
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            string? name = assembly.GetName().Name;
            try
            {
                var provider = assembly.GetType("Sts2ModSettings.Provider")?
                    .GetMethod("GetPageV1", BindingFlags.Public | BindingFlags.Static, [typeof(string)]);
                var oldLauncher = name switch
                {
                    "OpeningHand" => screen.GetNodeOrNull<Button>("OpeningHandSettings"),
                    "PrivateForeseer" => screen.GetNodeOrNull<Button>("PrivateForeseerSettings/OpenSettings"),
                    _ => null
                };
                if (provider?.Invoke(null, [language]) is ValueTuple<string, Option[]> (var title, var options)
                    && !string.IsNullOrWhiteSpace(title) && options is { Length: > 0 })
                {
                    pages.Add(new SettingsPage(title, options, oldLauncher, name == "OpeningHand"));
                    continue;
                }

                if (oldLauncher is null)
                    continue;

                var page = name == "OpeningHand"
                    ? OpeningHand(assembly, oldLauncher, language)
                    : Foreseer(assembly, oldLauncher);
                if (page.Options.Length != 0)
                    pages.Add(page);
            }
            catch (Exception error)
            {
                GD.PushWarning($"[Sts2ModSettings] Could not read {name}: {error.GetBaseException().Message}");
            }
        }

        return pages.OrderBy(page => page.Title, StringComparer.CurrentCulture).ToList();
    }

    private static SettingsPage Foreseer(Assembly assembly, Button launcher)
    {
        var optionsType = assembly.GetType("RandomForeseer.Settings.ForecastOptions", throwOnError: true)!;
        var localization = assembly.GetType("RandomForeseer.Localization.ModLocalization", throwOnError: true)!;
        var text = localization.GetMethod("Text", Static, [typeof(string)])!;
        string Translate(string key) => ((MegaCrit.Sts2.Core.Localization.LocString)text.Invoke(null, [key])!).GetRawText();

        var options = new List<Option>();
        var groups = (Array)optionsType.GetMethod("Create", Static)!.Invoke(null, null)!;
        foreach (object group in groups)
        {
            string section = Translate(Read<string>(group, "LabelKey"));
            foreach (object option in Read<Array>(group, "Options"))
            {
                options.Add((section, Translate(Read<string>(option, "LabelKey")),
                    Read<Func<bool>>(option, "Read"), Read<Func<bool, bool>>(option, "Save"), null));
            }
        }
        return new SettingsPage(Translate("settings.title"), options.ToArray(), launcher);
    }

    private static SettingsPage OpeningHand(Assembly assembly, Button launcher, string language)
    {
        var mod = assembly.GetType("OpeningHand.Mod", throwOnError: true)!;
        var settings = assembly.GetType("OpeningHand.Settings", throwOnError: true)!;
        var textType = assembly.GetType("OpeningHand.SettingsText", throwOnError: true)!;
        var text = textType.GetMethod("ForLanguage", Static)!.Invoke(null, [language])!;
        var current = settings.GetProperty("Current", Static)!;
        var preferences = current.PropertyType;
        var clone = preferences.GetConstructor(Instance, [preferences])!;
        var save = settings.GetMethod("Save", Static, [preferences])!;
        var enabled = mod.GetField("Enabled", Static)!;
        if (enabled.GetValue(null) is not true || clone is null || save is null)
            throw new InvalidOperationException("Opening Hand's settings are unavailable.");

        object GetCurrent() => current.GetValue(null)!;
        bool Get(string property) => Read<bool>(GetCurrent(), property);

        string group = Read<string>(text, "Features");
        Option Toggle(string property, string label, Func<bool>? condition = null)
        {
            var setting = preferences.GetProperty(property, Instance)!;
            if (!setting.CanWrite || setting.PropertyType != typeof(bool))
                throw new InvalidOperationException($"Opening Hand does not expose {property}.");
            bool Set(bool value)
            {
                if (enabled.GetValue(null) is not true)
                    return false;
                var updated = clone.Invoke([GetCurrent()]);
                setting.SetValue(updated, value);
                return save.Invoke(null, [updated]) is true;
            }
            return (group, Read<string>(text, label), () => (bool)setting.GetValue(GetCurrent())!, Set,
                () => enabled.GetValue(null) is true && (condition?.Invoke() ?? true));
        }

        return new SettingsPage(Read<string>(text, "Title"),
        [
            Toggle("AutoSort", "AutoSort"),
            Toggle("SortLateDraws", "LateSort", () => !Get("InsertLateDraws")),
            Toggle("InsertLateDraws", "LateInsert"),
            Toggle("ShowInRun", "ShowInRun"),
            Toggle("ShowOnMap", "ShowOnMap", () => Get("ShowInRun")),
            Toggle("ShowDuringCombat", "ShowDuringCombat", () => Get("ShowInRun"))
        ], launcher, HasAdvanced: true);
    }

    private static T Read<T>(object instance, string property) =>
        (T)instance.GetType().GetProperty(property, Instance)!.GetValue(instance)!;
}
