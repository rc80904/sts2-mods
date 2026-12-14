using Godot;
using MegaCrit.Sts2.Core.Localization.Fonts;
using Option = (string Group, string Label, System.Func<bool> Read, System.Func<bool, bool> Save, System.Func<bool>? Enabled);

namespace Sts2ModSettings;

internal sealed class SettingsWindow
{
    private static readonly Color Gold = new("edca85");
    private static readonly Color Ink = new("eee5d4");
    private static readonly Color Border = new("725735");

    private readonly Control _screen;
    private readonly List<SettingsPage> _pages;
    private readonly Button _launcher;
    private readonly Window _window;
    private readonly Label _title;
    private readonly Button _back;
    private readonly OptionButton _categories;
    private readonly Label _status;
    private readonly ScrollContainer _scroll;
    private readonly VBoxContainer _rows;
    private readonly List<(CheckBox Check, Option Option)> _checks = [];
    private readonly string _language;
    private SettingsPage? _page;

    internal SettingsWindow(Control screen, List<SettingsPage> pages, string language)
    {
        _screen = screen;
        _pages = pages;
        _language = language;
        string title = Text("Mod 设置", "Mod 設定", "Mod Settings");
        var theme = MakeTheme(language);
        _launcher = MakeButton(title);
        _launcher.Name = "SharedModSettings";
        _launcher.Theme = theme;
        _launcher.ZIndex = 5;

        _window = new Window
        {
            Name = "SharedModSettingsWindow",
            Title = title,
            Visible = false,
            Transient = true,
            Exclusive = true,
            Borderless = true,
            Unresizable = true,
            WrapControls = false,
            Theme = theme
        };
        var shell = new PanelContainer();
        shell.AddThemeStyleboxOverride("panel", Box("16222c", Border, 2, 8, 20, 14));
        _window.AddChild(shell);
        shell.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        var content = new VBoxContainer();
        content.AddThemeConstantOverride("separation", 12);
        shell.AddChild(content);
        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 12);
        content.AddChild(header);

        _back = MakeButton(Text("‹ 返回", "‹ 返回", "‹ Back"));
        _back.Pressed += ShowIndex;
        header.AddChild(_back);
        _title = new Label { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _title.AddThemeFontSizeOverride("font_size", 28);
        _title.AddThemeColorOverride("font_color", Gold);
        header.AddChild(_title);
        var close = MakeButton(Text("关闭", "關閉", "Close"));
        close.Pressed += Close;
        header.AddChild(close);

        _categories = new OptionButton
        {
            Visible = false,
            CustomMinimumSize = new Vector2(0, 42),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        _categories.ItemSelected += index => ShowOptions(_categories.GetItemMetadata((int)index).AsString());
        content.AddChild(_categories);

        _scroll = new ScrollContainer
        {
            FollowFocus = true,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        content.AddChild(_scroll);
        _rows = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _rows.AddThemeConstantOverride("separation", 6);
        _scroll.AddChild(_rows);

        _status = new Label { Visible = false };
        _status.AddThemeColorOverride("font_color", new Color("efae9a"));
        content.AddChild(_status);

        _window.CloseRequested += Close;
        _window.WindowInput += OnInput;
        _launcher.Pressed += Open;
        _screen.VisibilityChanged += () =>
        {
            if (!_screen.IsVisibleInTree())
                _window.Hide();
        };
        _screen.AddChild(_window);
        _screen.AddChild(_launcher);
        _launcher.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopLeft);
        _launcher.Position = new Vector2(29, 26);
        _launcher.Size = new Vector2(170, 48);
        foreach (var page in pages)
            page.OldLauncher?.Hide();
    }

    private void Open()
    {
        if (_window.Visible || !_screen.IsVisibleInTree())
            return;
        ShowIndex();
        _window.PopupCenteredClamped(new Vector2I(690, 560), 0.9f);
        if (_rows.GetChildOrNull<Button>(0) is { } first)
            first.GrabFocus();
    }

    private void OnInput(InputEvent input)
    {
        if (!input.IsAction("ui_cancel") && !input.IsAction("mega_pause_and_back")
            && input is not InputEventKey { Keycode: Key.Escape })
            return;
        _window.SetInputAsHandled();
        if (!input.IsReleased())
            return;
        if (_page is null)
            Close();
        else
            ShowIndex();
    }

    private void Close()
    {
        _window.Hide();
        if (_screen.IsVisibleInTree())
            _launcher.GrabFocus();
    }

    private void ClearRows()
    {
        _status.Hide();
        _checks.Clear();
        foreach (Node child in _rows.GetChildren())
        {
            _rows.RemoveChild(child);
            child.QueueFree();
        }
        _scroll.ScrollVertical = 0;
    }

    private void ShowIndex()
    {
        var previous = _page;
        _page = null;
        _back.Hide();
        _categories.Hide();
        _title.Text = Text("Mod 设置", "Mod 設定", "Mod Settings");
        ClearRows();
        Button? focus = null;
        foreach (var page in _pages)
        {
            var button = MakeButton(page.Title + "  ›");
            button.Alignment = HorizontalAlignment.Left;
            button.Pressed += () => ShowPage(page);
            _rows.AddChild(button);
            if (page == previous)
                focus = button;
        }
        if (_window.Visible)
            (focus ?? _rows.GetChildOrNull<Button>(0))?.GrabFocus();
    }

    private void ShowPage(SettingsPage page)
    {
        _page = page;
        _back.Show();
        _title.Text = page.Title;
        _categories.Clear();
        var groups = page.Options.Select(option => GroupKey(option.Group)).Distinct().ToArray();
        foreach (string group in groups)
        {
            _categories.AddItem(string.IsNullOrWhiteSpace(group)
                ? Text("通用", "一般", "General") : group);
            _categories.SetItemMetadata(_categories.ItemCount - 1, group);
        }
        _categories.Visible = groups.Length > 1;
        _categories.Select(0);
        ShowOptions(groups[0]);
        _back.GrabFocus();
    }

    private void ShowOptions(string selectedGroup)
    {
        if (_page is not { } page)
            return;
        ClearRows();
        foreach (var option in page.Options.Where(option => GroupKey(option.Group) == selectedGroup))
        {
            var check = new CheckBox
            {
                Text = option.Label,
                TooltipText = option.Label,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                CustomMinimumSize = new Vector2(0, 42),
                MouseDefaultCursorShape = Control.CursorShape.PointingHand
            };
            check.Toggled += value => Save(option, value);
            _rows.AddChild(check);
            _checks.Add((check, option));
        }

        if (page.HasAdvanced && page.OldLauncher is { } launcher)
        {
            var advanced = MakeButton(Text("外观与快捷键 ›", "外觀與快捷鍵 ›", "Appearance and hotkeys ›"));
            advanced.Pressed += () =>
            {
                Close();
                launcher.EmitSignal(BaseButton.SignalName.Pressed);
            };
            _rows.AddChild(advanced);
        }
        Refresh();
    }

    private void Save(Option option, bool value)
    {
        try
        {
            if (option.Save(value))
                _status.Hide();
            else
                ShowFailure();
        }
        catch (Exception error)
        {
            GD.PushWarning($"[Sts2ModSettings] {_page?.Title}: {error.GetBaseException().Message}");
            ShowFailure();
        }
        Refresh();
    }

    private void Refresh()
    {
        foreach (var (check, option) in _checks)
        {
            try
            {
                check.SetPressedNoSignal(option.Read());
                check.Disabled = option.Enabled?.Invoke() == false;
            }
            catch (Exception error)
            {
                GD.PushWarning($"[Sts2ModSettings] {_page?.Title}: {error.GetBaseException().Message}");
                check.Disabled = true;
            }
        }
    }

    private void ShowFailure()
    {
        _status.Text = Text("无法保存设置。", "無法儲存設定。", "Could not save settings.");
        _status.Show();
    }

    private string Text(string simplified, string traditional, string english) => _language switch
    {
        "zhs" or "zh" or "zh_CN" or "zh-CN" => simplified,
        "zht" or "zh_TW" or "zh-TW" => traditional,
        _ => english
    };

    private static string GroupKey(string group) => string.IsNullOrWhiteSpace(group) ? "" : group;

    private static Button MakeButton(string text) => new()
    {
        Text = text,
        CustomMinimumSize = new Vector2(0, 42),
        MouseDefaultCursorShape = Control.CursorShape.PointingHand
    };

    private static Theme MakeTheme(string language)
    {
        var theme = new Theme { DefaultFontSize = 21 };
        theme.DefaultFont = FontManager.GetSubstituteFont(language, FontType.Bold)
            ?? GD.Load<Font>("res://fonts/kreon_bold.ttf");

        foreach (string type in new[] { "Button", "CheckBox", "OptionButton" })
        {
            theme.SetStylebox("normal", type, Box("21323f", Border, 1, 6, 12, 6));
            theme.SetStylebox("hover", type, Box("30485a", Gold, 1, 6, 12, 6));
            theme.SetStylebox("pressed", type, Box("223b36", Border, 1, 6, 12, 6));
            theme.SetStylebox("hover_pressed", type, Box("30485a", Gold, 1, 6, 12, 6));
            theme.SetStylebox("disabled", type, Box("18242d", Border, 1, 6, 12, 6));
            theme.SetStylebox("focus", type, Box("00000000", Gold, 2, 6, 0, 0));
            theme.SetColor("font_color", type, Ink);
            theme.SetColor("font_hover_color", type, Colors.White);
            theme.SetColor("font_pressed_color", type, Ink);
        }
        theme.SetColor("font_color", "Label", Ink);
        theme.SetConstant("h_separation", "CheckBox", 12);
        theme.SetIcon("unchecked", "CheckBox", CheckIcon(false));
        theme.SetIcon("checked", "CheckBox", CheckIcon(true));
        return theme;
    }

    private static ImageTexture CheckIcon(bool selected)
    {
        var image = Image.CreateEmpty(18, 18, false, Image.Format.Rgba8);
        image.Fill(selected ? new Color("9dd9b9") : new Color("a4b1bc"));
        image.FillRect(new Rect2I(2, 2, 14, 14), selected ? new Color("285641") : new Color("17242f"));
        if (selected)
        {
            var mark = new Color("d9ffe8");
            image.FillRect(new Rect2I(4, 8, 2, 2), mark);
            image.FillRect(new Rect2I(6, 10, 3, 2), mark);
            image.FillRect(new Rect2I(8, 8, 3, 2), mark);
            image.FillRect(new Rect2I(10, 6, 3, 2), mark);
        }
        return ImageTexture.CreateFromImage(image);
    }

    private static StyleBoxFlat Box(string background, Color border, int width, int radius,
        int horizontalPadding, int verticalPadding)
    {
        var box = new StyleBoxFlat
        {
            BgColor = new Color(background),
            BorderColor = border,
            ContentMarginLeft = horizontalPadding,
            ContentMarginRight = horizontalPadding,
            ContentMarginTop = verticalPadding,
            ContentMarginBottom = verticalPadding
        };
        box.SetBorderWidthAll(width);
        box.SetCornerRadiusAll(radius);
        return box;
    }
}
