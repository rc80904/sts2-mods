using Godot;
using MegaCrit.Sts2.Core.Entities.Ascension;
using MegaCrit.Sts2.Core.Runs;

namespace RunWinRates;

internal sealed class RatesPanel
{
    private static readonly Color Gold = new("#efc950");
    private static readonly Color TextColor = new("#ebe5d4");
    private static readonly Color Secondary = new("#b9c5bf");
    private readonly string _language;
    private readonly Font _font;
    private readonly Dictionary<string, string> _names;
    private readonly Func<CancellationToken, History> _read;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly VBoxContainer _body;
    private readonly VBoxContainer _results = Stack(5);
    private readonly Label _status;
    private readonly Button _heading;
    private History? _history;
    private StatsPage _page = StatsPage.Standard;
    private PlayerFilter _filter = PlayerFilter.All;
    private bool _loading;

    public PanelContainer Root { get; } = new() { Name = "RunWinRates", MouseFilter = Control.MouseFilterEnum.Pass };

    public RatesPanel(string language, Font font, Dictionary<string, string> names, Func<CancellationToken, History> read)
    {
        _language = language;
        _font = font;
        _names = names;
        _read = read;
        Root.AddThemeStyleboxOverride("panel", Style("#1b282a", "#455758", 10));
        var stack = Stack(7);
        Root.AddChild(stack);
        _body = Stack(8);
        _heading = Fold(stack, _body, HeadingTitle, Gold, 26, 45, indent: 12);
        _heading.Pressed += () => { if (_body.Visible) _ = Load(); };
        _status = LabelText("", Secondary, 22);
        _body.AddChild(_status);
        Root.TreeExiting += _lifetime.Cancel;
    }

    private async Task Load()
    {
        if (_loading || _history is not null) return;
        _loading = true;
        _status.Text = T("正在读取跑局记录…", "正在讀取遊戲紀錄…", "Reading run history…");
        var token = _lifetime.Token;
        try
        {
            _history = await Task.Run(() => _read(token), token);
            if (token.IsCancellationRequested) return;
            _status.Text = T("胜场 / 总局数 · 计入放弃局", "勝場 / 總局數 · 計入放棄局",
                "Wins / runs  ·  Includes abandoned runs");
            if (_history.SkippedFiles > 0)
                _status.Text += $"  ·  {T("无法读取", "無法讀取", "Unreadable")}: {_history.SkippedFiles}";
            AddChoices(_page, page => { _page = page; Render(); },
                (StatsPage.Standard, PageTitle(StatsPage.Standard)),
                (StatsPage.Extra, PageTitle(StatsPage.Extra)));
            AddChoices(_filter, filter => { _filter = filter; Render(); },
                (PlayerFilter.All, T("合计", "合計", "All runs")),
                (PlayerFilter.Solo, T("单人", "單人", "Solo")),
                (PlayerFilter.Coop, T("联机", "連線", "Co-op")));
            _body.AddChild(_results);
            Render();
            GD.Print($"[RunWinRates] History ready. Standard: {_history.Get(StatsPage.Standard, PlayerFilter.All, null).Format()}; " +
                $"custom and extra: {_history.Get(StatsPage.Extra, PlayerFilter.All, null).Format()}.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            _history = null;
            if (!token.IsCancellationRequested)
            {
                _status.Text = T("读取失败，收起后重新展开可重试。", "讀取失敗，收起後重新展開可重試。",
                    "Could not read run history. Collapse and reopen to retry.");
                GD.PushWarning($"[RunWinRates] Could not read run history: {error}");
            }
        }
        finally { _loading = false; }
    }

    private void AddChoices<TChoice>(TChoice selected, Action<TChoice> onSelect, params (TChoice Value, string Title)[] choices)
        where TChoice : struct, Enum
    {
        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        row.AddThemeConstantOverride("separation", 6);
        _body.AddChild(row);
        var group = new ButtonGroup();
        foreach (var (value, title) in choices)
        {
            var button = MakeButton(title, TextColor, 22, 36);
            button.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            button.ToggleMode = true;
            button.ButtonGroup = group;
            button.SetPressedNoSignal(EqualityComparer<TChoice>.Default.Equals(selected, value));
            button.Pressed += () =>
            {
                if (EqualityComparer<TChoice>.Default.Equals(selected, value)) return;
                selected = value;
                onSelect(value);
            };
            row.AddChild(button);
        }
    }

    private void Render()
    {
        var history = _history!;
        foreach (var node in _results.GetChildren())
        {
            _results.RemoveChild(node);
            node.QueueFree();
        }
        _heading.Text = $"{(_body.Visible ? "▾" : "▸")}  {HeadingTitle()}";
        AddScope(null, T("全部角色", "全部角色", "All characters"));
        foreach (var (id, title) in _names) AddScope(id, title);
        foreach (var id in history.Characters.Except(_names.Keys).Order()) AddScope(id, id.Split('.').Last());

        void AddScope(string? id, string title)
        {
            var details = Stack(4);
            var score = history.Get(_page, _filter, id);
            var button = Fold(_results, details, () => $"{title}   ·   {score.Format()}",
                id is null ? Gold : TextColor, 23, 38, indent: 26);
            button.Pressed += () =>
            {
                if (!details.Visible || details.GetChildCount() != 0) return;
                if (_page == StatsPage.Standard)
                {
                    var rows = DifficultyGrid();
                    details.AddChild(rows);
                    PopulateLevels(rows, id, RunMode.Standard, MaxAscension("Standard"));
                    return;
                }
                AddMode(details, id, RunMode.Custom, T("自定义", "自訂", "Custom"));
                AddMode(details, id, RunMode.Daily, T("每日挑战", "每日挑戰", "Daily"));
                AddMode(details, id, RunMode.Blitz, T("速战", "速戰", "Blitz"),
                    MaxAscension("Blitz"));
                AddMode(details, id, RunMode.Dread, T("恐惧", "恐懼", "Dread"));
            };
        }
    }

    private static readonly Func<GameMode, int>? GetMaxAscension =
        typeof(AscensionManager).GetMethod("GetMaxAllowed", new[] { typeof(GameMode) })
            ?.CreateDelegate<Func<GameMode, int>>();

    private static int? MaxAscension(string mode) =>
        GetMaxAscension is { } getMax && Enum.TryParse<GameMode>(mode, out var gameMode)
            ? getMax(gameMode)
            : mode == "Standard" ? 10 : null;

    private void AddMode(VBoxContainer parent, string? character, RunMode mode, string title, int? supportedMax = null)
    {
        var rows = DifficultyGrid();
        var modeScore = _history!.Get(_page, _filter, character, mode);
        var button = Fold(parent, rows, () => $"{title}   ·   {modeScore.Format()}", Secondary, 21, 35, indent: 25);
        button.Pressed += () =>
        {
            if (!rows.Visible || rows.GetChildCount() != 0) return;
            PopulateLevels(rows, character, mode, supportedMax);
        };
    }

    private void PopulateLevels(GridContainer rows, string? character, RunMode mode, int? supportedMax)
    {
        var history = _history!;
        foreach (var level in history.Levels(_page, _filter, character, mode, supportedMax))
        {
            var score = history.Get(_page, _filter, character, mode, level);
            var label = LabelText($"A{level}     {score.Format()}", score.Games == 0 ? Secondary : TextColor, 21);
            label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            rows.AddChild(label);
        }
        if (rows.GetChildCount() == 0)
            rows.AddChild(LabelText(T("暂无记录", "暫無紀錄", "No runs"), Secondary, 21));
    }

    private static GridContainer DifficultyGrid()
    {
        var rows = new GridContainer { Columns = 3, MouseFilter = Control.MouseFilterEnum.Pass };
        rows.AddThemeConstantOverride("h_separation", 12);
        rows.AddThemeConstantOverride("v_separation", 4);
        return rows;
    }

    private Button Fold(VBoxContainer parent, Control body, Func<string> title, Color color, int size, float height, int indent)
    {
        var button = MakeButton("", color, size, height);
        button.Alignment = HorizontalAlignment.Left;
        var inset = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Pass, Visible = false };
        inset.AddThemeConstantOverride("margin_left", indent);
        inset.AddThemeConstantOverride("margin_right", 8);
        inset.AddChild(body);
        void Update() => button.Text = $"{(inset.Visible ? "▾" : "▸")}  {title()}";
        body.Hide();
        Update();
        button.Pressed += () =>
        {
            body.Visible = inset.Visible = !inset.Visible;
            Update();
        };
        parent.AddChild(button);
        parent.AddChild(inset);
        return button;
    }

    private string HeadingTitle()
    {
        var title = T("胜率统计", "勝率統計", "Win rates");
        return _history is null ? title : $"{title}   ·   {PageTitle(_page)}   {_history.Get(_page, _filter, null).Format()}";
    }

    private string PageTitle(StatsPage page) => page == StatsPage.Standard
        ? T("标准", "標準", "Standard")
        : T("自定义与额外", "自訂與額外", "Custom & extra");

    private Button MakeButton(string title, Color color, int fontSize, float height)
    {
        var button = new Button { Text = title, CustomMinimumSize = new Vector2(0, height) };
        button.AddThemeFontOverride("font", _font);
        button.AddThemeFontSizeOverride("font_size", fontSize);
        button.AddThemeColorOverride("font_color", color);
        button.AddThemeColorOverride("font_focus_color", Gold);
        button.AddThemeColorOverride("font_hover_color", Gold);
        button.AddThemeColorOverride("font_pressed_color", Gold);
        button.AddThemeStyleboxOverride("normal", Style("#27383b", "#435458", 9));
        button.AddThemeStyleboxOverride("hover", Style("#394748", "#9f8551", 9));
        button.AddThemeStyleboxOverride("pressed", Style("#3b4541", "#b3934f", 9));
        return button;
    }

    private Label LabelText(string title, Color color, int fontSize)
    {
        var label = new Label { Text = title };
        label.AddThemeFontOverride("font", _font);
        label.AddThemeFontSizeOverride("font_size", fontSize);
        label.AddThemeColorOverride("font_color", color);
        return label;
    }

    private static VBoxContainer Stack(int spacing)
    {
        var stack = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        stack.AddThemeConstantOverride("separation", spacing);
        return stack;
    }

    private static StyleBoxFlat Style(string background, string border, int inset)
    {
        var style = new StyleBoxFlat { BgColor = new Color(background), BorderColor = new Color(border) };
        style.SetBorderWidthAll(1);
        style.SetCornerRadiusAll(5);
        style.ContentMarginLeft = style.ContentMarginRight = inset;
        style.ContentMarginTop = style.ContentMarginBottom = 4;
        return style;
    }

    private string T(string simplified, string traditional, string english) =>
        _language switch { "zhs" => simplified, "zht" => traditional, _ => english };
}
