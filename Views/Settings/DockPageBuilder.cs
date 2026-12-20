using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GlassDock.Models;
using GlassDock.Services;

namespace GlassDock.Views.Settings;

/// <summary>
/// Section 3: Dock page — Icon size (32-72px), Magnification (Off-2.0x), Spacing (2-14px),
/// Position icon buttons (Bottom/Left/Right), Auto-hide + delay slider (0-1s),
/// Hide Windows taskbar, Running dots, Labels, Uniform icon plates, Show all running apps,
/// Show on all monitors, Start with Windows, and configurable Settings Hotkey capture.
/// </summary>
internal static class DockPageBuilder
{
    public static UIElement Build(SettingsWindow host)
    {
        var app = host.SettingsService.Current.Appearance;
        var beh = host.SettingsService.Current.Behavior;
        long lastThrottleTicks = 0;

        void NotifyThrottled()
        {
            long now = Environment.TickCount64;
            if (now - lastThrottleTicks < 33) return;
            lastThrottleTicks = now;
            host.NotifyDockLive("Dock", saveNow: false);
        }

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var stack = new StackPanel { Margin = new Thickness(0, 0, 6, 8) };

        var title = new TextBlock { Text = "Dock", Margin = new Thickness(0, 0, 0, 14) };
        title.SetResourceReference(FrameworkElement.StyleProperty, "GlassTitleTextStyle");
        stack.Children.Add(title);

        // Auto-fit icon size toggle (default ON; dragging Icon size manually turns it off)
        CheckBox? autoFitToggle = null;
        autoFitToggle = new CheckBox { Content = "Auto-fit icon size", IsChecked = beh.AutoFitIconSize, Margin = new Thickness(0, 0, 0, 6) };
        autoFitToggle.SetResourceReference(FrameworkElement.StyleProperty, "GlassToggleSwitchStyle");
        autoFitToggle.Click += (_, _) =>
        {
            beh.AutoFitIconSize = autoFitToggle.IsChecked == true;
            host.NotifyDockLive("Dock", saveNow: true);
        };
        stack.Children.Add(autoFitToggle);

        // Live Sliders (Icon size, Magnification, Spacing)
        AddSlider(stack, "Icon size", 28, 72, 2, app.IconSize, v => $"{Math.Round(v)} px",
            v =>
            {
                app.IconSize = Math.Round(v);
                if (beh.AutoFitIconSize)
                {
                    beh.AutoFitIconSize = false;
                    autoFitToggle.IsChecked = false;
                }
                NotifyThrottled();
            },
            () => host.NotifyDockLive("Dock", saveNow: true));

        AddSlider(stack, "Magnification", 1.0, 2.0, 0.05, app.MagnificationScale,
            v => v <= 1.01 ? "Off" : $"{v:F2}×",
            v => { app.MagnificationScale = Math.Round(v, 2); NotifyThrottled(); },
            () => host.NotifyDockLive("Dock", saveNow: true));

        AddSlider(stack, "Icon spacing", 2, 14, 1, app.IconSpacing, v => $"{Math.Round(v)} px",
            v => { app.IconSpacing = Math.Round(v); NotifyThrottled(); },
            () => host.NotifyDockLive("Dock", saveNow: true));

        // Position: 3 compact icon buttons (Bottom, Left, Right)
        var posLabel = new TextBlock { Text = "Position", FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 8) };
        posLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        stack.Children.Add(posLabel);

        var posRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        posRow.Children.Add(CreatePositionBtn(host, DockPosition.Bottom, "\uE74B", "Bottom"));
        posRow.Children.Add(CreatePositionBtn(host, DockPosition.Left, "\uE72B", "Left"));
        posRow.Children.Add(CreatePositionBtn(host, DockPosition.Right, "\uE72A", "Right"));
        stack.Children.Add(posRow);

        // Behavior toggles
        AddSlider(stack, "Screen edge margin", 0, 48, 1, app.ScreenEdgeMargin, v => $"{v:F0} px",
            v => { app.ScreenEdgeMargin = v; NotifyThrottled(); },
            () => host.NotifyDockLive("Dock", saveNow: true));
        AddToggle(stack, "Reserve screen space", beh.ReserveScreenSpace, v =>
        {
            beh.ReserveScreenSpace = v;
            host.NotifyDockLive("Dock", saveNow: true);
            host.RefreshCurrentTab();
        });

        if (beh.ReserveScreenSpace)
        {
            var resLabel = new TextBlock { Text = "Reserved space", FontSize = 13, Margin = new Thickness(0, 4, 0, 6) };
            resLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            stack.Children.Add(resLabel);

            var resSeg = new Border
            {
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(3),
                Margin = new Thickness(0, 0, 0, 8)
            };
            resSeg.SetResourceReference(Border.BackgroundProperty, "GlassSubtleFillBrush");
            var resGrid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3 };
            foreach (var (rMode, rText) in new[]
            {
                (ReservedSpaceMode.MatchWindowsTaskbar, "Match taskbar"),
                (ReservedSpaceMode.FitDock, "Fit dock"),
                (ReservedSpaceMode.Custom, "Custom")
            })
            {
                var captured = rMode;
                bool isSel = beh.ReservedSpaceMode == captured;
                var btn = new Button
                {
                    Content = rText,
                    Padding = new Thickness(8, 6, 8, 6),
                    FontSize = 12,
                    FontWeight = isSel ? FontWeights.SemiBold : FontWeights.Normal,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand
                };
                btn.SetResourceReference(FrameworkElement.StyleProperty, isSel ? "GlassPillButtonStyle" : "GlassSecondaryButtonStyle");
                if (!isSel) btn.Background = Brushes.Transparent;
                btn.Click += (_, _) =>
                {
                    beh.ReservedSpaceMode = captured;
                    host.NotifyDockLive("Dock", saveNow: true);
                    host.RefreshCurrentTab();
                };
                resGrid.Children.Add(btn);
            }
            resSeg.Child = resGrid;
            stack.Children.Add(resSeg);

            if (beh.ReservedSpaceMode == ReservedSpaceMode.Custom)
            {
                AddSlider(stack, "Custom reserved space", 32, 120, 2, beh.CustomReservedSpaceDips, v => $"{Math.Round(v)} DIPs",
                    v => { beh.CustomReservedSpaceDips = Math.Round(v); NotifyThrottled(); },
                    () => host.NotifyDockLive("Dock", saveNow: true));
            }
        }

        AddToggle(stack, "Auto-hide dock", beh.AutoHide, v =>
        {
            beh.AutoHide = v;
            if (v) beh.ReserveScreenSpace = false;
            host.NotifyDockLive("Dock", saveNow: true);
        });

        AddSlider(stack, "Auto-hide delay", 0.0, 1.0, 0.05, beh.AutoHideDelaySeconds, v => $"{v:F2} s",
            v => { beh.AutoHideDelaySeconds = Math.Round(v, 2); NotifyThrottled(); },
            () => host.NotifyDockLive("Dock", saveNow: true));

        AddToggle(stack, "Hide Windows taskbar", beh.HideWindowsTaskbar, v =>
        {
            beh.HideWindowsTaskbar = v;
            host.NotifyDockLive("Dock", saveNow: true);
        });

        AddToggle(stack, "Show running-app dots", beh.ShowRunningDots, v =>
        {
            beh.ShowRunningDots = v;
            host.NotifyDockLive("Dock", saveNow: true);
        });

        AddToggle(stack, "Show labels on hover", beh.ShowLabels, v =>
        {
            beh.ShowLabels = v;
            host.NotifyDockLive("Dock", saveNow: true);
        });

        AddToggle(stack, "Uniform icon plates", app.UniformIconPlates, v =>
        {
            app.UniformIconPlates = v;
            host.NotifyDockLive("Dock", saveNow: true);
        });

        AddToggle(stack, "Show all running apps", beh.ShowAllRunningApps, v =>
        {
            beh.ShowAllRunningApps = v;
            host.NotifyDockLive("Items", saveNow: true);
        });

        AddToggle(stack, "Show on all monitors", beh.ShowOnAllMonitors, v =>
        {
            beh.ShowOnAllMonitors = v;
            host.NotifyDockLive("Dock", saveNow: true);
        });

        AddToggle(stack, "Start with Windows", StartupService.IsEnabled(), v =>
        {
            beh.LaunchAtStartup = v;
            StartupService.SetEnabled(v);
            host.NotifyDockLive("Dock", saveNow: true);
        });

        // Optional Windows Taskbar Buttons (Start & Show Desktop are always shown)
        var tbLabel = new TextBlock
        {
            Text = "Optional taskbar buttons",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 10, 0, 4)
        };
        tbLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        stack.Children.Add(tbLabel);

        AddToggle(stack, "Show Search", beh.ShowSearchButton, v =>
        {
            beh.ShowSearchButton = v;
            host.NotifyDockLive("Dock", saveNow: true);
        });

        AddToggle(stack, "Task View button", beh.ShowTaskViewButton, v =>
        {
            beh.ShowTaskViewButton = v;
            host.NotifyDockLive("Dock", saveNow: true);
        });

        AddToggle(stack, "Notification Center button (Win+N)", beh.ShowNotificationCenterButton, v =>
        {
            beh.ShowNotificationCenterButton = v;
            host.NotifyDockLive("Dock", saveNow: true);
        });

        AddToggle(stack, "System Tray popup (Beta)", beh.ShowTrayButton, v =>
        {
            beh.ShowTrayButton = v;
            host.NotifyDockLive("Dock", saveNow: true);
        });

        var trayNote = new TextBlock
        {
            Text = "Shows a Tray chevron button on the dock (best effort; Windows 11 XAML builds only expose pinned/open tray icons). Turning off 'Hide Windows taskbar' restores the native Windows system tray.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        };
        trayNote.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");
        stack.Children.Add(trayNote);

        // Settings Global Hotkey capture row
        var hkGrid = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        hkGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hkGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var hkLbl = new TextBlock { Text = "Open Settings hotkey", FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        hkLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        var hkBox = new TextBox
        {
            Text = beh.SettingsHotkey,
            Width = 136,
            IsReadOnly = true,
            Padding = new Thickness(10, 6, 10, 6),
            TextAlignment = TextAlignment.Center,
            FontSize = 12.5,
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            ToolTip = "Click and press your shortcut (e.g. Ctrl+Alt+D)"
        };
        hkBox.SetResourceReference(TextBox.BackgroundProperty, "GlassSubtleFillBrush");
        hkBox.SetResourceReference(TextBox.BorderBrushProperty, "IconPlateBorderBrush");
        hkBox.SetResourceReference(TextBox.ForegroundProperty, "TextPrimaryBrush");
        hkBox.GotFocus += (_, _) => hkBox.Text = "Press keys...";
        hkBox.LostFocus += (_, _) => hkBox.Text = beh.SettingsHotkey;
        hkBox.PreviewKeyDown += (_, e) =>
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
                return;

            var mods = Keyboard.Modifiers;
            if (mods == ModifierKeys.None) return;

            e.Handled = true;
            var parts = new List<string>();
            if ((mods & ModifierKeys.Control) != 0) parts.Add("Ctrl");
            if ((mods & ModifierKeys.Alt) != 0) parts.Add("Alt");
            if ((mods & ModifierKeys.Shift) != 0) parts.Add("Shift");
            parts.Add(key.ToString());

            beh.SettingsHotkey = string.Join("+", parts);
            hkBox.Text = beh.SettingsHotkey;
            host.NotifyDockLive("Dock", saveNow: true);
        };

        Grid.SetColumn(hkLbl, 0);
        Grid.SetColumn(hkBox, 1);
        hkGrid.Children.Add(hkLbl);
        hkGrid.Children.Add(hkBox);
        stack.Children.Add(hkGrid);

        // Advanced section
        var advLabel = new TextBlock
        {
            Text = "Performance & Advanced",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 14, 0, 6)
        };
        advLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        stack.Children.Add(advLabel);

        // Performance segmented control: Auto (default) / Always smooth / Battery saver
        var perfLabel = new TextBlock { Text = "Performance mode", FontSize = 13, Margin = new Thickness(0, 0, 0, 6) };
        perfLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        stack.Children.Add(perfLabel);

        var perfSeg = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(3),
            Margin = new Thickness(0, 0, 0, 6)
        };
        perfSeg.SetResourceReference(Border.BackgroundProperty, "GlassSubtleFillBrush");
        var perfGrid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3 };
        foreach (var (pMode, pText) in new[]
        {
            (PerformanceMode.Auto, "Auto"),
            (PerformanceMode.AlwaysSmooth, "Always smooth"),
            (PerformanceMode.BatterySaver, "Battery saver")
        })
        {
            var capturedMode = pMode;
            bool isSel = host.SettingsService.Current.Appearance.Performance == capturedMode;
            var btn = new Button
            {
                Content = pText,
                Padding = new Thickness(8, 6, 8, 6),
                FontSize = 12,
                FontWeight = isSel ? FontWeights.SemiBold : FontWeights.Normal,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            btn.SetResourceReference(FrameworkElement.StyleProperty, isSel ? "GlassPillButtonStyle" : "GlassSecondaryButtonStyle");
            if (!isSel) btn.Background = Brushes.Transparent;
            btn.Click += (_, _) =>
            {
                host.SettingsService.Current.Appearance.Performance = capturedMode;
                host.NotifyDockLive("Look", saveNow: true);
                host.RefreshCurrentTab();
            };
            perfGrid.Children.Add(btn);
        }
        perfSeg.Child = perfGrid;
        stack.Children.Add(perfSeg);

        var perfCaption = new TextBlock
        {
            Text = "Auto uses 60 fps while active and 10 fps at idle, pausing completely during fullscreen games, lock screen, or display off. Battery saver caps backdrop capture at 30 fps and disables the specular highlight arc and tap pulse.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        };
        perfCaption.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");
        stack.Children.Add(perfCaption);

        var adminToggle = new CheckBox
        {
            Content = "Run GlassDock as administrator",
            IsChecked = Core.ElevationHelper.IsElevatedScheduledTaskEnabled()
        };
        adminToggle.SetResourceReference(FrameworkElement.StyleProperty, "GlassToggleSwitchStyle");
        adminToggle.Click += (_, _) =>
        {
            bool desired = adminToggle.IsChecked == true;
            bool ok = Core.ElevationHelper.SetElevatedScheduledTask(desired);
            if (!ok)
            {
                adminToggle.IsChecked = !desired;
            }
            else if (desired)
            {
                SettingsService.ShowQuietToast("Elevated logon task created (applies on next sign-in)");
            }
        };
        stack.Children.Add(adminToggle);

        var adminWarn = new TextBlock
        {
            Text = "Creates a logon scheduled task with highest privileges so GlassDock can control elevated apps (such as Task Manager). Warning: apps launched from the dock will also run elevated as administrator.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        };
        adminWarn.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");
        stack.Children.Add(adminWarn);

        AddToggle(stack, "Experimental: window genie effect", beh.ExperimentalGenieEffect, v =>
        {
            beh.ExperimentalGenieEffect = v;
            host.NotifyDockLive("Dock", saveNow: true);
        });

        var genieHint = new TextBlock
        {
            Text = "Plays a 3D mesh genie squeeze toward the dock icon on minimize, restore, and close. Temporarily disables Windows' native minimize animation while on and restores it automatically on exit or toggle off. Skips elevated or uncapturable windows.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        };
        genieHint.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");
        stack.Children.Add(genieHint);

        scroll.Content = stack;
        return scroll;
    }

    private static Button CreatePositionBtn(SettingsWindow host, DockPosition pos, string glyph, string label)
    {
        bool active = host.SettingsService.Current.Behavior.Position == pos;
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = (FontFamily)Application.Current.Resources["GlassIconFontFamily"],
            FontSize = 13,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        sp.Children.Add(new TextBlock { Text = label, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });

        var btn = new Button
        {
            Content = sp,
            Margin = new Thickness(0, 0, 8, 0),
            Padding = new Thickness(12, 7, 12, 7)
        };
        btn.SetResourceReference(FrameworkElement.StyleProperty, active ? "GlassPrimaryButtonStyle" : "GlassSecondaryButtonStyle");
        btn.Click += (_, _) =>
        {
            host.SettingsService.Current.Behavior.Position = pos;
            host.NotifyDockLive("Dock", saveNow: true);
            host.RefreshCurrentTab();
        };
        return btn;
    }

    private static void AddToggle(StackPanel parent, string label, bool initial, Action<bool> onChanged)
    {
        var cb = new CheckBox { Content = label, IsChecked = initial };
        cb.SetResourceReference(FrameworkElement.StyleProperty, "GlassToggleSwitchStyle");
        cb.Click += (_, _) => onChanged(cb.IsChecked == true);
        parent.Children.Add(cb);
    }

    private static void AddSlider(
        StackPanel parent,
        string label,
        double min,
        double max,
        double step,
        double initial,
        Func<double, string> format,
        Action<double> onSlide,
        Action onRelease)
    {
        var header = new Grid { Margin = new Thickness(0, 4, 0, 2) };
        var lbl = new TextBlock { Text = label, FontSize = 13 };
        lbl.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        var valText = new TextBlock { Text = format(initial), HorizontalAlignment = HorizontalAlignment.Right, Opacity = 0.65 };
        valText.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");

        header.Children.Add(lbl);
        header.Children.Add(valText);

        var slider = new Slider { Minimum = min, Maximum = max, TickFrequency = step, IsSnapToTickEnabled = true, Value = initial, Margin = new Thickness(0, 0, 0, 8) };
        slider.SetResourceReference(FrameworkElement.StyleProperty, "GlassSliderStyle");
        System.Windows.Automation.AutomationProperties.SetName(slider, label);

        slider.ValueChanged += (_, e) =>
        {
            valText.Text = format(e.NewValue);
            valText.Opacity = 1.0;
            onSlide(e.NewValue);
        };
        slider.PreviewMouseLeftButtonUp += (_, _) =>
        {
            valText.Opacity = 0.65;
            onRelease();
        };

        parent.Children.Add(header);
        parent.Children.Add(slider);
    }
}
