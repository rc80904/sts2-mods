using System.Globalization;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;

namespace OpeningHand;

internal static class SettingsMenu
{
    internal static void AttachRun(NRun run)
    {
        var layer = new CanvasLayer { Name = "OpeningHandRunSettings", Layer = 8 };
        var surface = new Control { MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
        run.AddChild(layer);
        layer.AddChild(surface);
        surface.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        Button? button = null;
        var tree = run.GetTree();
        void Update()
        {
            if (!Mod.Enabled) { surface.Hide(); return; }
            Mod.Guard(() =>
            {
                var context = ActiveScreenContext.Instance;
                bool onMap = run.GlobalUi?.MapScreen is { IsOpen: true } map && context.IsCurrent(map);
                bool inCombat = NCombatRoom.Instance is { } room && context.IsCurrent(room)
                    && CombatManager.Instance.IsInProgress && !CombatManager.Instance.IsOverOrEnding
                    && NPlayerHand.Instance is { IsInCardSelection: false, InCardPlay: false };
                bool visible = onMap || inCombat;
                bool enabledHere = Settings.Current.ShowsRunButton(onMap, inCombat);
                if (enabledHere && button is null) button = Attach(surface, inRun: true);
                if (button is not null) button.Visible = enabledHere;
                surface.Visible = visible;
            });
        }
        tree.ProcessFrame += Update;
        run.TreeExiting += () => tree.ProcessFrame -= Update;
    }

    internal static Button Attach(Control screen, bool inRun = false)
    {
        if (screen.GetNodeOrNull<Button>("OpeningHandSettings") is { } existing) return existing;
        var open = new Button { Name = "OpeningHandSettings" };
        var dragHandle = inRun ? new Control
        {
            MouseFilter = Control.MouseFilterEnum.Stop,
            MouseDefaultCursorShape = Control.CursorShape.Drag
        } : null;
        var dialog = new Window
        {
            Visible = false,
            Transient = true,
            Exclusive = true,
            Unresizable = true,
            // The wrapping shortcut hint can report a temporary minimum height when its tab appears.
            // Keep that measurement from resizing the shared window.
            WrapControls = false,
            TransparentBg = true
        };
        var shell = new PanelContainer();
        var body = new VBoxContainer();
        body.AddThemeConstantOverride("separation", 10);
        var tabs = new TabContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        var appearance = new VBoxContainer { Name = "Appearance" };
        var features = new VBoxContainer { Name = "Features" };
        var shortcuts = new VBoxContainer { Name = "Shortcuts" };
        var auto = new CheckBox();
        var showInRun = new CheckBox();
        var locationChoices = new VBoxContainer();
        var locations = new MarginContainer();
        locations.AddThemeConstantOverride("margin_left", 24);
        var showOnMap = new CheckBox();
        var showDuringCombat = new CheckBox();
        var lateSort = new CheckBox();
        var lateInsert = new CheckBox();
        StyleCheckBoxes(auto, showInRun, showOnMap, showDuringCombat, lateSort, lateInsert);
        var bind = new Button();
        var clear = new Button();
        var row = new HBoxContainer();
        var message = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MaxLinesVisible = 3
        };
        var saveError = new Label { Visible = false };
        var flash = new GridContainer { Columns = 2 };
        flash.AddThemeConstantOverride("h_separation", 18);
        flash.AddThemeConstantOverride("v_separation", 8);
        var costDownLabel = new Label();
        var costUpLabel = new Label();
        var durationLabel = new Label();
        var costDown = new ColorPickerButton { EditAlpha = false, CustomMinimumSize = new Vector2(56, 28) };
        var costUp = new ColorPickerButton { EditAlpha = false, CustomMinimumSize = new Vector2(56, 28) };
        var duration = new HSlider
        {
            MinValue = Preferences.MinFlashMs,
            MaxValue = Preferences.MaxFlashMs,
            Step = 100,
            CustomMinimumSize = new Vector2(108, 0),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        var durationValue = new Label { CustomMinimumSize = new Vector2(30, 0) };
        var durationRow = new HBoxContainer();
        var text = SettingsText.ForLanguage(null);
        bool capturing = false;
        bool durationDragging = false;
        bool closing = false;
        Tween? transition = null;

        void SyncLanguage()
        {
            text = SettingsText.ForLanguage(LocManager.Instance?.Language ?? TranslationServer.GetLocale());
            open.Text = dialog.Title = text.Title;
            auto.Text = text.AutoSort;
            showInRun.Text = text.ShowInRun;
            showOnMap.Text = text.ShowOnMap;
            showDuringCombat.Text = text.ShowDuringCombat;
            lateSort.Text = text.LateSort;
            lateInsert.Text = text.LateInsert;
            tabs.SetTabTitle(0, text.Appearance);
            tabs.SetTabTitle(1, text.Features);
            tabs.SetTabTitle(2, text.Shortcuts);
            saveError.Text = text.SaveError;
            clear.Text = text.ClearBinding;
            costDownLabel.Text = text.CostDown;
            costUpLabel.Text = text.CostUp;
            durationLabel.Text = text.Duration;
            var size = open.GetCombinedMinimumSize();
            if (dragHandle is not null)
            {
                dragHandle.TooltipText = text.DragEntryHint;
                open.Size = size + new Vector2(24, 12);
                PositionRunButton(screen, open);
                return;
            }
            open.OffsetLeft = -size.X / 2 - 12;
            open.OffsetRight = size.X / 2 + 12;
            open.OffsetTop = 22;
            open.OffsetBottom = open.OffsetTop + size.Y + 12;
        }

        void Refresh(string feedback)
        {
            var preferences = Settings.Current;
            auto.SetPressedNoSignal(preferences.AutoSort);
            showInRun.SetPressedNoSignal(preferences.ShowInRun);
            locations.Visible = preferences.ShowInRun;
            showOnMap.SetPressedNoSignal(preferences.ShowOnMap);
            showDuringCombat.SetPressedNoSignal(preferences.ShowDuringCombat);
            lateSort.SetPressedNoSignal(preferences.SortLateDraws);
            lateSort.Disabled = preferences.InsertLateDraws;
            lateInsert.SetPressedNoSignal(preferences.InsertLateDraws);
            bind.Text = text.SortHand + (preferences.Hotkey?.Label ?? text.Unbound);
            clear.Disabled = preferences.Hotkey is null;
            costDown.Color = Preferences.ToColor(preferences.CostDownRgb);
            costUp.Color = Preferences.ToColor(preferences.CostUpRgb);
            duration.SetValueNoSignal(preferences.FlashMs);
            ShowDuration(preferences.FlashMs);
            message.Text = feedback;
        }

        void ShowDuration(double ms) => durationValue.Text = (ms / 1000).ToString("0.0", CultureInfo.InvariantCulture);

        void Save(Preferences preferences)
        {
            saveError.Visible = !Settings.Save(preferences);
            Refresh(text.Hint);
        }

        void StopCapture()
        {
            if (!capturing) return;
            capturing = false;
            message.Text = text.Hint;
        }

        costDown.Pressed += StopCapture;
        costUp.Pressed += StopCapture;
        costDown.PopupClosed += () =>
        {
            uint rgb = costDown.Color.ToRgba32() >> 8;
            if (rgb != Settings.Current.CostDownRgb) Save(Settings.Current with { CostDownRgb = rgb });
        };
        costUp.PopupClosed += () =>
        {
            uint rgb = costUp.Color.ToRgba32() >> 8;
            if (rgb != Settings.Current.CostUpRgb) Save(Settings.Current with { CostUpRgb = rgb });
        };
        void SaveDuration()
        {
            int ms = (int)duration.Value;
            if (ms != Settings.Current.FlashMs) Save(Settings.Current with { FlashMs = ms });
        }
        duration.DragStarted += () =>
        {
            StopCapture();
            durationDragging = true;
        };
        duration.DragEnded += _ =>
        {
            durationDragging = false;
            SaveDuration();
        };
        duration.ValueChanged += ms =>
        {
            ShowDuration(ms);
            if (!durationDragging) SaveDuration();
        };

        auto.Toggled += value => Save(Settings.Current with { AutoSort = value });
        showInRun.Toggled += value => Save(Settings.Current with { ShowInRun = value });
        showOnMap.Toggled += value => Save(Settings.Current with { ShowOnMap = value });
        showDuringCombat.Toggled += value => Save(Settings.Current with { ShowDuringCombat = value });
        lateSort.Toggled += value => Save(Settings.Current with { SortLateDraws = value });
        lateInsert.Toggled += value => Save(Settings.Current with { InsertLateDraws = value });
        tabs.TabChanged += _ => StopCapture();
        clear.Pressed += () =>
        {
            capturing = false;
            Save(Settings.Current with { Hotkey = null });
        };
        bind.Pressed += () =>
        {
            capturing = true;
            message.Text = text.Capture;
        };
        dialog.WindowInput += input =>
        {
            if (input is not InputEventKey { Pressed: true, Echo: false } key) return;
            if (!capturing)
            {
                if (key.Keycode == Key.Escape)
                {
                    dialog.SetInputAsHandled();
                    CloseAnimated();
                }
                return;
            }
            dialog.SetInputAsHandled();
            switch (key.Keycode)
            {
                case Key.Escape:
                    capturing = false;
                    Refresh(text.Hint);
                    return;
                case Key.None or Key.Ctrl or Key.Alt or Key.Shift or Key.Meta:
                    return;
            }
            if (Settings.IsGameBinding(key))
            {
                message.Text = text.Conflict;
                return;
            }
            capturing = false;
            Save(Settings.Current with { Hotkey = Hotkey.From(key) });
        };
        void HideImmediately()
        {
            transition?.Kill();
            dialog.Hide();
            closing = false;
        }

        void CloseAnimated()
        {
            if (closing || !dialog.Visible) return;
            StopCapture();
            closing = true;
            transition?.Kill();
            transition = dialog.CreateTween().SetPauseMode(Tween.TweenPauseMode.Process);
            transition.TweenProperty(shell, "modulate:a", 0.0f, 0.14)
                .SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.In);
            transition.Finished += () =>
            {
                dialog.Hide();
                closing = false;
            };
        }

        dialog.CloseRequested += CloseAnimated;
        void ShowDialog()
        {
            capturing = false;
            SyncLanguage();
            Refresh(text.Hint);
            saveError.Hide();
            durationDragging = false;
            closing = false;
            transition?.Kill();
            shell.Modulate = new Color(1, 1, 1, 0);
            dialog.PopupCentered(new Vector2I(570, 285));
            transition = dialog.CreateTween().SetPauseMode(Tween.TweenPauseMode.Process);
            transition.TweenProperty(shell, "modulate:a", 1.0f, 0.18)
                .SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.Out);
        }
        open.Pressed += ShowDialog;
        screen.VisibilityChanged += () =>
        {
            if (screen.IsVisibleInTree()) SyncLanguage();
            else HideImmediately();
        };

        row.AddChild(bind);
        row.AddChild(clear);
        durationRow.AddChild(duration);
        durationRow.AddChild(durationValue);
        flash.AddChild(costDownLabel);
        flash.AddChild(costDown);
        flash.AddChild(costUpLabel);
        flash.AddChild(costUp);
        flash.AddChild(durationLabel);
        flash.AddChild(durationRow);
        appearance.AddChild(flash);
        features.AddChild(auto);
        features.AddChild(showInRun);
        locationChoices.AddChild(showOnMap);
        locationChoices.AddChild(showDuringCombat);
        locations.AddChild(locationChoices);
        features.AddChild(locations);
        features.AddChild(lateSort);
        features.AddChild(lateInsert);
        shortcuts.AddChild(row);
        shortcuts.AddChild(message);
        foreach (var tab in new[] { appearance, features, shortcuts })
        {
            var inset = Inset(tab, 12);
            inset.Name = tab.Name;
            tabs.AddChild(inset);
        }
        body.AddChild(tabs);
        body.AddChild(saveError);
        shell.AddChild(Inset(body, 12));
        dialog.AddChild(shell);
        shell.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        screen.AddChild(open);
        open.SetAnchorsAndOffsetsPreset(inRun ? Control.LayoutPreset.TopLeft : Control.LayoutPreset.CenterTop);
        if (dragHandle is not null) EnableEntryDrag(screen, open, dragHandle, ShowDialog);
        screen.AddChild(dialog);
        SyncLanguage();
        return open;
    }

    private static Vector2 RunButtonTravel(Control surface, Button button) =>
        (surface.Size - button.Size - new Vector2(16, 16)).Max(Vector2.Zero);

    private static void PositionRunButton(Control surface, Button button)
    {
        var preferences = Settings.Current;
        button.Position = new Vector2(8, 8) + RunButtonTravel(surface, button)
            * new Vector2(preferences.RunButtonX, preferences.RunButtonY);
    }

    private static void EnableEntryDrag(Control surface, Button button, Control handle, Action open)
    {
        var margin = new Vector2(8, 8);
        bool pressed = false;
        bool dragged = false;
        Vector2 startPointer = default;
        Vector2 startButton = default;
        button.MouseFilter = Control.MouseFilterEnum.Ignore;
        button.AddChild(handle);
        handle.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        surface.Resized += () => PositionRunButton(surface, button);
        handle.VisibilityChanged += () =>
        {
            if (!handle.IsVisibleInTree()) pressed = false;
        };
        handle.GuiInput += input =>
        {
            if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left } mouse)
            {
                handle.AcceptEvent();
                if (mouse.Pressed)
                {
                    pressed = true;
                    dragged = false;
                    startPointer = surface.GetGlobalMousePosition();
                    startButton = button.Position;
                }
                else if (pressed)
                {
                    pressed = false;
                    if (!dragged) open();
                    else
                    {
                        var travel = RunButtonTravel(surface, button);
                        var pos = button.Position - margin;
                        var prefs = Settings.Current;
                        if (!Settings.Save(prefs with
                        {
                            RunButtonX = travel.X > 0 ? pos.X / travel.X : prefs.RunButtonX,
                            RunButtonY = travel.Y > 0 ? pos.Y / travel.Y : prefs.RunButtonY
                        })) PositionRunButton(surface, button);
                    }
                }
            }
            else if (input is InputEventMouseMotion motion && pressed
                && (motion.ButtonMask & MouseButtonMask.Left) != 0)
            {
                Vector2 delta = surface.GetGlobalMousePosition() - startPointer;
                if (!dragged && delta.LengthSquared() < 25) return;
                dragged = true;
                button.Position = (startButton + delta).Clamp(margin, margin + RunButtonTravel(surface, button));
                handle.AcceptEvent();
            }
        };
    }

    private static MarginContainer Inset(Control child, int padding)
    {
        var margin = new MarginContainer();
        foreach (string side in new[] { "left", "top", "right", "bottom" })
            margin.AddThemeConstantOverride("margin_" + side, padding);
        margin.AddChild(child);
        return margin;
    }

    private static void StyleCheckBoxes(params CheckBox[] boxes)
    {
        var uncheckedIcon = CheckIcon("#a7b3bf", "#222a32");
        var checkedIcon = CheckIcon("#a6e0ca", "#426f65", "#ffffff");
        var uncheckedDisabled = CheckIcon("#656e79", "#222a32");
        var checkedDisabled = CheckIcon("#77848a", "#41494f", "#c1c9cc");
        foreach (var box in boxes)
        {
            box.AddThemeConstantOverride("h_separation", 10);
            box.AddThemeIconOverride("unchecked", uncheckedIcon);
            box.AddThemeIconOverride("checked", checkedIcon);
            box.AddThemeIconOverride("unchecked_disabled", uncheckedDisabled);
            box.AddThemeIconOverride("checked_disabled", checkedDisabled);
        }
    }

    private static Texture2D CheckIcon(string border, string fill, string? check = null)
    {
        var mark = check is null ? "" :
            $"""<path d="M4.5 9l3 3L13.5 6" fill="none" stroke="{check}" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"/>""";
        var image = new Image();
        var error = image.LoadSvgFromString(
            $"""<svg xmlns="http://www.w3.org/2000/svg" width="18" height="18" viewBox="0 0 18 18"><rect x="1" y="1" width="16" height="16" rx="3" fill="{fill}" stroke="{border}" stroke-width="1.5"/>{mark}</svg>""");
        if (error != Error.Ok) throw new InvalidOperationException($"Could not render checkbox: {error}");
        return ImageTexture.CreateFromImage(image);
    }
}
