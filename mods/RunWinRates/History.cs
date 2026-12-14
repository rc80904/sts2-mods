using System.Text.Json;

namespace RunWinRates;

internal enum PlayerFilter { All, Solo, Coop }
internal enum StatsPage { Standard, Extra }
internal enum RunMode { Standard, Custom, Daily, Blitz, Dread }

internal readonly record struct Score(int Wins, int Games)
{
    public Score Add(bool won) => new(Wins + (won ? 1 : 0), Games + 1);
    public string Format() => Games == 0 ? "—   (0/0)" : $"{(100.0 * Wins / Games):0.0}%   ({Wins}/{Games})";
}

internal sealed class History
{
    private readonly record struct RunKey(long Start, string Seed);
    private readonly record struct StatKey(StatsPage Page, PlayerFilter Players, string? Character, RunMode? Mode, int? Ascension);
    private readonly Dictionary<StatKey, Score> _scores = new();
    public HashSet<string> Characters { get; } = new(StringComparer.Ordinal);
    public int SkippedFiles { get; private set; }

    public Score Get(StatsPage page, PlayerFilter players, string? character, RunMode? mode = null, int? ascension = null) =>
        _scores.GetValueOrDefault(new StatKey(page, players, character, mode, ascension));

    public IEnumerable<int> Levels(StatsPage page, PlayerFilter players, string? character, RunMode mode, int? supportedMax)
    {
        var recorded = _scores.Keys
            .Where(k => k.Page == page && k.Players == players && k.Character == character &&
                k.Mode == mode && k.Ascension.HasValue)
            .Select(k => k.Ascension!.Value);
        var supported = supportedMax.HasValue ? Enumerable.Range(0, supportedMax.Value + 1) : Enumerable.Empty<int>();
        return supported.Union(recorded).Order();
    }

    public static History Read(string[] directories, ulong localPlayerId, bool isSteam, CancellationToken cancellation)
    {
        var result = new History();
        var seen = new HashSet<RunKey>();
        foreach (var directory in directories)
        {
            if (!Directory.Exists(directory)) continue;
            foreach (var file in Directory.EnumerateFiles(directory, "*.run"))
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var json = JsonDocument.Parse(stream);
                    result.AddRun(json.RootElement, seen, localPlayerId, isSteam);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or
                    InvalidOperationException or KeyNotFoundException or FormatException)
                {
                    result.SkippedFiles++;
                }
            }
        }
        return result;
    }

    private void AddRun(JsonElement run, HashSet<RunKey> seen, ulong localPlayerId, bool isSteam)
    {
        var mode = ReadMode(run);
        if (mode is null) return;
        var page = mode == RunMode.Standard ? StatsPage.Standard : StatsPage.Extra;

        var level = run.GetProperty("ascension").GetInt32();
        // Keep the original levels recorded by older builds.
        if (level < 0) throw new FormatException("Invalid ascension.");
        var won = run.GetProperty("win").GetBoolean();
        var players = run.GetProperty("players");
        var playerCount = players.GetArrayLength();
        if (playerCount == 0) throw new FormatException("Run has no players.");
        var filter = playerCount == 1 ? PlayerFilter.Solo : PlayerFilter.Coop;

        string? character = null;
        if (filter == PlayerFilter.Solo)
        {
            character = ReadCharacter(players[0]);
        }
        else if (run.TryGetProperty("platform_type", out var platform)
            && platform.GetString() == (isSteam ? "steam" : "none"))
        {
            foreach (var player in players.EnumerateArray())
            {
                if (!player.TryGetProperty("id", out var id) || !id.TryGetUInt64(out var value) || value != localPlayerId) continue;
                character = ReadCharacter(player);
                break;
            }
        }

        var key = new RunKey(run.GetProperty("start_time").GetInt64(), run.GetProperty("seed").GetString() ?? "");
        if (!seen.Add(key)) return;

        AddScope(page, PlayerFilter.All, null, mode.Value, level, won);
        AddScope(page, filter, null, mode.Value, level, won);
        if (character is null) return;
        Characters.Add(character);
        AddScope(page, PlayerFilter.All, character, mode.Value, level, won);
        AddScope(page, filter, character, mode.Value, level, won);
    }

    private static RunMode? ReadMode(JsonElement run)
    {
        if (run.TryGetProperty("is_custom_game", out var custom) && custom.GetBoolean())
            return RunMode.Custom;
        if (!run.TryGetProperty("game_mode", out var savedMode)) return RunMode.Standard;
        return savedMode.GetString() switch
        {
            "standard" => RunMode.Standard,
            "custom" => RunMode.Custom,
            "daily" => RunMode.Daily,
            "blitz" => RunMode.Blitz,
            "dread" => RunMode.Dread,
            _ => null
        };
    }

    private static string? ReadCharacter(JsonElement player) =>
        player.TryGetProperty("character", out var id) && id.GetString() is { Length: > 0 } value ? value : null;

    private void AddScope(StatsPage page, PlayerFilter players, string? character, RunMode mode, int level, bool won)
    {
        Add(new StatKey(page, players, character, null, null));
        Add(new StatKey(page, players, character, mode, null));
        Add(new StatKey(page, players, character, mode, level));
        void Add(StatKey key) => _scores[key] = _scores.GetValueOrDefault(key).Add(won);
    }
}
