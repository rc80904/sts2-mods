using Godot;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;

namespace LocalCombatDamage;

internal sealed class DamagePanel
{
    private sealed class Row(string name, Color color)
    {
        public string Name { get; } = name;
        public decimal Combat { get; set; }
        public decimal Run { get; set; }
        public Label Label { get; } = new()
        {
            MouseFilter = Control.MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            Modulate = color
        };
        public Label Amount { get; } = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        public HBoxContainer Line { get; } = new() { MouseFilter = Control.MouseFilterEnum.Ignore };

        public decimal Damage(bool run) => run ? Run : Combat;
    }

    private static readonly Color[] Colors = [new("eb9179"), new("79c7a1"), new("83bdf4"), new("e2b679")];
    private const float Width = 254;
    private readonly NRun _owner;
    private readonly VBoxContainer _layout = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Label _title = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Godot.Timer _timer = new() { OneShot = true, WaitTime = 0.1, IgnoreTimeScale = true };
    private readonly Dictionary<ulong, Row> _players = new();
    private readonly Row _unknown;
    private readonly bool _chinese;
    private bool _run;
    private bool _hover;
    private bool _pressed;
    private bool _dragging;
    private Vector2 _dragOffset;
    private Vector2 _startPosition;

    public PanelContainer Root { get; } = new()
    {
        Name = "LocalCombatDamage",
        ZIndex = 10,
        MouseFilter = Control.MouseFilterEnum.Stop,
        MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        CustomMinimumSize = new Vector2(Width, 0)
    };

    public DamagePanel(NRun owner, IReadOnlyList<Player> players)
    {
        _owner = owner;
        _chinese = SaveManager.Instance.SettingsSave.Language?.StartsWith("zh", StringComparison.OrdinalIgnoreCase) == true;
        _unknown = new Row(_chinese ? "来源不明" : "Unassigned", new Color("aab5c2"));
        Root.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("111923ec"),
            ContentMarginLeft = 11, ContentMarginRight = 11,
            ContentMarginTop = 8, ContentMarginBottom = 8,
            CornerRadiusTopLeft = 7, CornerRadiusTopRight = 7,
            CornerRadiusBottomLeft = 7, CornerRadiusBottomRight = 7
        });
        Root.AddChild(_layout);
        _layout.AddThemeConstantOverride("separation", 3);
        _title.AddThemeColorOverride("font_color", new Color("e3eaf4"));
        _layout.AddChild(_title);

        string[] names = players.Select(player => GetPlayerName(player, players.Count)).ToArray();
        var duplicates = names.GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < players.Count; i++)
        {
            ulong id = players[i].NetId;
            string name = duplicates.Contains(names[i]) ? $"{i + 1}. {names[i]}" : names[i];
            var row = new Row(name, Colors[i % Colors.Length]);
            _players.Add(id, row);
            AddRow(row);
        }
        AddRow(_unknown);

        Root.AddChild(_timer);
        _timer.Timeout += Refresh;
        Root.GuiInput += HandleInput;
        Root.MouseEntered += () => SetHover(true);
        Root.MouseExited += () => SetHover(false);
        Root.Resized += ClampPosition;
        _owner.Resized += ClampPosition;
        Root.TreeExiting += () => _owner.Resized -= ClampPosition;
        owner.AddChild(Root);
        Root.Position = new Vector2(Math.Max(0, owner.Size.X - Width - 22), 103);
        ClampPosition();
    }

    public void StartCombat()
    {
        foreach (Row row in _players.Values)
            row.Combat = 0;
        _unknown.Combat = 0;
        Refresh();
    }

    public void AddDamage(ulong id, decimal amount)
    {
        Row row = _players.GetValueOrDefault(id, _unknown);
        row.Combat += amount;
        row.Run += amount;
        if (_timer.IsStopped())
            _timer.Start();
    }

    private string GetPlayerName(Player player, int count)
    {
        if (count == 1)
            return player.Character.Title.GetFormattedText();
        string name = PlatformUtil.GetPlayerNameRaw(RunManager.Instance.NetService.Platform, player.NetId);
        return string.IsNullOrWhiteSpace(name) ? $"#{player.NetId}" : name;
    }

    private void AddRow(Row row)
    {
        row.Label.AddThemeFontSizeOverride("font_size", 16);
        row.Amount.AddThemeFontSizeOverride("font_size", 16);
        row.Line.AddChild(row.Label);
        row.Line.AddChild(row.Amount);
        _layout.AddChild(row.Line);
    }

    private void HandleInput(InputEvent input)
    {
        if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left } button)
        {
            if (button.Pressed)
            {
                _pressed = true;
                _dragging = false;
                _dragOffset = Vector2.Zero;
                _startPosition = Root.Position;
            }
            else if (_pressed)
            {
                _pressed = false;
                if (!_dragging)
                    _run = !_run;
                _dragging = false;
                _hover = new Rect2(Vector2.Zero, Root.Size).HasPoint(Root.GetLocalMousePosition());
                Refresh();
            }
            Root.AcceptEvent();
        }
        else if (_pressed && input is InputEventMouseMotion motion)
        {
            _dragOffset += motion.Relative;
            if (_dragOffset.LengthSquared() >= 36f)
                _dragging = true;
            if (_dragging)
            {
                Root.Position = _startPosition + _dragOffset;
                ClampPosition();
            }
            Root.AcceptEvent();
        }
    }

    private void ClampPosition()
    {
        if (!Root.IsInsideTree())
            return;
        Root.Position = Root.Position.Clamp(Vector2.Zero, (_owner.Size - Root.Size).Max(Vector2.Zero));
    }

    private void SetHover(bool hover)
    {
        _hover = hover;
        Refresh();
    }

    private void Refresh()
    {
        _title.Text = _chinese ? (_run ? "整局伤害排名" : "本场伤害排名") : (_run ? "Run damage ranking" : "Combat damage ranking");
        decimal total = _hover ? _players.Values.Sum(row => row.Damage(_run)) + _unknown.Damage(_run) : 0;
        int rank = 0;
        foreach (Row row in _players.Values.OrderByDescending(row => row.Damage(_run)))
        {
            _layout.MoveChild(row.Line, ++rank);
            row.Label.Text = $"{rank}  {row.Name}";
            row.Line.Visible = _hover || rank == 1;
            UpdateAmount(row, total);
        }

        _unknown.Label.Text = _unknown.Name;
        _unknown.Line.Visible = _hover && _unknown.Damage(_run) > 0;
        UpdateAmount(_unknown, total);
        Root.ResetSize();
        ClampPosition();
    }

    private void UpdateAmount(Row row, decimal total)
    {
        row.Amount.Visible = _hover;
        if (_hover)
        {
            decimal damage = row.Damage(_run);
            decimal share = total > 0 ? damage / total : 0;
            row.Amount.Text = $"{damage:#,0.#}  ·  {share:P1}";
        }
    }
}
