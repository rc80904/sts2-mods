using RunWinRates;
using System.Text.Json;

var scratch = Path.Combine(Path.GetTempPath(), "RunWinRatesChecks-" + Guid.NewGuid().ToString("N"));
var main = Directory.CreateDirectory(Path.Combine(scratch, "current")).FullName;
var other = Directory.CreateDirectory(Path.Combine(scratch, "other")).FullName;
try
{
    Write(main, 1, "standard", false, true, 0, (42UL, "CHARACTER.IRONCLAD"));
    Write(main, 2, "standard", false, false, 10, (99UL, "CHARACTER.DEFECT"), (42UL, "CHARACTER.SILENT"));
    Write(other, 2, "standard", false, false, 10, (99UL, "CHARACTER.DEFECT"), (42UL, "CHARACTER.SILENT"));
    Write(main, 3, "standard", true, true, 2, (42UL, "CHARACTER.IRONCLAD"));
    Write(main, 4, "custom", false, false, 3, (42UL, "CHARACTER.IRONCLAD"));
    Write(main, 5, "daily", false, true, 0, (42UL, "CHARACTER.IRONCLAD"));
    Write(main, 6, "blitz", false, true, 7, (42UL, "CHARACTER.IRONCLAD"));
    Write(main, 7, "dread", false, false, 10, (42UL, "CHARACTER.IRONCLAD"));
    File.WriteAllText(Path.Combine(main, "bad.run"), "{");
    var sample = History.Read([main, other], 42, true, CancellationToken.None);
    Expect(sample.Get(StatsPage.Standard, PlayerFilter.All, null), new Score(1, 2));
    Expect(sample.Get(StatsPage.Standard, PlayerFilter.Solo, "CHARACTER.IRONCLAD"), new Score(1, 1));
    Expect(sample.Get(StatsPage.Standard, PlayerFilter.Coop, "CHARACTER.SILENT", RunMode.Standard, 10), new Score(0, 1));
    Expect(sample.Get(StatsPage.Standard, PlayerFilter.Coop, "CHARACTER.DEFECT"), default);
    Expect(sample.Get(StatsPage.Extra, PlayerFilter.All, null), new Score(3, 5));
    Expect(sample.Get(StatsPage.Extra, PlayerFilter.Solo, "CHARACTER.IRONCLAD", RunMode.Custom), new Score(1, 2));
    Expect(sample.Get(StatsPage.Extra, PlayerFilter.Solo, "CHARACTER.IRONCLAD", RunMode.Daily), new Score(1, 1));
    Expect(sample.Get(StatsPage.Extra, PlayerFilter.Solo, "CHARACTER.IRONCLAD", RunMode.Dread), new Score(0, 1));
    if (sample.SkippedFiles != 1 || !sample.Levels(StatsPage.Extra, PlayerFilter.Solo, null, RunMode.Blitz, 5)
        .SequenceEqual(new[] { 0, 1, 2, 3, 4, 5, 7 }))
        throw new Exception("Unreadable file or historical level handling failed.");
    Console.WriteLine("Synthetic history checks passed.");
}
finally
{
    foreach (var folder in new[] { main, other })
    {
        foreach (var file in Directory.EnumerateFiles(folder, "*.run")) File.Delete(file);
        Directory.Delete(folder);
    }
    Directory.Delete(scratch);
}

static void Expect(Score found, Score expected)
{
    if (found != expected) throw new Exception($"Expected {expected}, got {found}");
}

static void Write(string folder, int start, string mode, bool custom, bool win, int ascension, params (ulong Id, string Character)[] players)
{
    var json = JsonSerializer.Serialize(new
    {
        start_time = start, seed = "example", game_mode = mode, is_custom_game = custom, win, ascension,
        platform_type = "steam", players = players.Select(player => new { id = player.Id, character = player.Character })
    });
    File.WriteAllText(Path.Combine(folder, $"{start}.run"), json);
}
