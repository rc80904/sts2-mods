using System.Text.Json;
using System.Text.Json.Serialization;
using Godot;

namespace OpeningHand;

internal sealed record Hotkey(Key Keycode, bool Ctrl, bool Alt, bool Shift, bool Meta)
{
    internal static Hotkey From(InputEventKey key) =>
        new(key.Keycode, key.CtrlPressed, key.AltPressed, key.ShiftPressed, key.MetaPressed);

    internal bool Matches(InputEventKey key) => this == From(key);

    internal string Label => string.Concat(Ctrl ? "Ctrl+" : "", Alt ? "Alt+" : "",
        Shift ? "Shift+" : "", Meta ? "Meta+" : "", OS.GetKeycodeString(Keycode));
}

internal sealed record Preferences(
    bool AutoSort = true, Hotkey? Hotkey = null,
    uint CostDownRgb = 0x5CFF7A, uint CostUpRgb = 0xFF6157, int FlashMs = 400,
    [property: JsonPropertyName("ShowInCombat")] bool ShowInRun = false,
    bool SortLateDraws = false, bool InsertLateDraws = false,
    float RunButtonX = 0.86f, float RunButtonY = 0.10f,
    bool ShowOnMap = true, bool ShowDuringCombat = true)
{
    internal const int MinFlashMs = 100;
    internal const int MaxFlashMs = 2000;

    internal Preferences Normalize() => this with
    {
        CostDownRgb = CostDownRgb & 0xFFFFFF,
        CostUpRgb = CostUpRgb & 0xFFFFFF,
        FlashMs = Math.Clamp(FlashMs, MinFlashMs, MaxFlashMs),
        SortLateDraws = SortLateDraws || InsertLateDraws,
        RunButtonX = Math.Clamp(RunButtonX, 0, 1),
        RunButtonY = Math.Clamp(RunButtonY, 0, 1)
    };

    internal static Color ToColor(uint rgb) => new((rgb << 8) | 0xFFu);

    internal bool ShowsRunButton(bool onMap, bool inCombat) =>
        ShowInRun && ((onMap && ShowOnMap) || (inCombat && ShowDuringCombat));
}

internal static class Settings
{
    private const string PathInGame = "user://OpeningHand.settings.json";
    private static Preferences? _current;
    internal static Preferences Current => _current ??= Load();

    private static Preferences Load()
    {
        try
        {
            string path = ProjectSettings.GlobalizePath(PathInGame);
            if (File.Exists(path))
                return JsonSerializer.Deserialize<Preferences>(File.ReadAllText(path))?.Normalize() ?? new();
        }
        catch (Exception error) { Mod.Log("Could not read settings: " + error.Message); }
        return new();
    }

    internal static bool Save(Preferences preferences)
    {
        try
        {
            preferences = preferences.Normalize();
            string path = ProjectSettings.GlobalizePath(PathInGame);
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(preferences));
            File.Move(temporary, path, overwrite: true);
            _current = preferences;
            return true;
        }
        catch (Exception error)
        {
            Mod.Log("Could not save settings: " + error.Message);
            return false;
        }
    }

    internal static bool IsGameBinding(InputEventKey key)
    {
        foreach (var action in InputMap.GetActions())
            if (InputMap.EventIsAction(key, action)) return true;
        return false;
    }
}
