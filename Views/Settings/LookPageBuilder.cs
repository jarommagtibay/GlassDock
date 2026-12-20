using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using GlassDock.Models;

namespace GlassDock.Views.Settings;

/// <summary>
/// Section 2: Look page — 5 one-click visual presets (with Undo), Theme swatches (Auto/Light/Dark),
/// 8 Accent swatches + Hue strip + Hex input + Match Windows accent toggle,
/// Glass style segmented control (Clear/Frosted/Solid), Blur & Tint sliders (30fps throttled),
/// Corner roundness (8-32px), and Wallpaper adaptive tint toggle.
/// </summary>
internal static class LookPageBuilder
{
    private sealed record LookPreset(
        string Name,
        ThemeMode Theme,
        string AccentHex,
        double Radius,
        Color SwatchA,
        Color SwatchB);

    private static readonly LookPreset[] Presets =
    [
        new("Crystal Light", ThemeMode.Light, "#0A84FF", 24, Color.FromRgb(0xE8, 0xF3, 0xFF), Color.FromRgb(0x0A, 0x84, 0xFF)),
        new("Midnight Glass", ThemeMode.Dark, "#0A84FF", 24, Color.FromRgb(0x1E, 0x22, 0x30), Color.FromRgb(0x0A, 0x84, 0xFF)),
        new("Sky Tint", ThemeMode.System, "#32ADE6", 26, Color.FromRgb(0xD6, 0xEC, 0xF8), Color.FromRgb(0x32, 0xAD, 0xE6)),
        new("Aurora Violet", ThemeMode.Dark, "#BF5AF2", 24, Color.FromRgb(0x1B, 0x12, 0x33), Color.FromRgb(0xBF, 0x5A, 0xF2)),
        new("Graphite", ThemeMode.Dark, "#8E8E93", 20, Color.FromRgb(0x28, 0x2A, 0x30), Color.FromRgb(0x8E, 0x8E, 0x93))
    ];

    private static readonly (string Name, string Hex)[] AccentSwatches =
    [
        ("Blue", "#0A84FF"),
        ("Purple", "#BF5AF2"),
        ("Pink", "#FF375F"),
        ("Red", "#FF453A"),
        ("Orange", "#FF9F0A"),
        ("Yellow", "#FFD60A"),
        ("Green", "#30D158"),
        ("Graphite", "#8E8E93")
    ];

    public static UIElement Build(SettingsWindow host)
    {
        var app = host.SettingsService.Current.Appearance;
        long lastThrottleTicks = 0;

        void NotifyThrottled()
        {
            long now = Environment.TickCount64;
            if (now - lastThrottleTicks < 33) return; // 30 fps slider throttle
            lastThrottleTicks = now;
            host.NotifyDockLive("Look", saveNow: false);
        }

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var stack = new StackPanel { Margin = new Thickness(0, 0, 6, 8) };

        var title = new TextBlock { Text = "Look", Margin = new Thickness(0, 0, 0, 14) };
        title.SetResourceReference(FrameworkElement.StyleProperty, "GlassTitleTextStyle");
        stack.Children.Add(title);

        // 1. 5 Visual Presets Row
        AddSectionLabel(stack, "Presets");
        var presetGrid = new UniformGrid { Columns = 5, Margin = new Thickness(-3, 0, -3, 16) };
        foreach (var preset in Presets)
        {
            var captured = preset;
            var card = new Border
            {
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(8, 10, 8, 8),
                Margin = new Thickness(3, 0, 3, 0),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            card.SetResourceReference(Border.BackgroundProperty, "GlassSubtleFillBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "IconPlateBorderBrush");

            var pStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var dot = new Border
            {
                Width = 30,
                Height = 18,
                CornerRadius = new CornerRadius(9),
                Margin = new Thickness(0, 0, 0, 6),
                Background = new LinearGradientBrush(captured.SwatchA, captured.SwatchB, new Point(0, 0), new Point(1, 1))
            };
            var lbl = new TextBlock
            {
                Text = captured.Name,
                FontSize = 10.5,
                FontWeight = FontWeights.Medium,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            lbl.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

            pStack.Children.Add(dot);
            pStack.Children.Add(lbl);
            card.Child = pStack;

            card.MouseLeftButtonUp += (_, _) =>
            {
                string undoSnap = host.SettingsService.SerializeSnapshot();
                app.Theme = captured.Theme;
                app.MatchWindowsAccent = false;
                app.CustomAccentHex = captured.AccentHex;
                app.GlassStyle = GlassStyleMode.LiquidGlass;
                app.GlassQuality = GlassQuality.High;
                app.ReducedTransparency = false;
                app.CornerRadius = captured.Radius;

                host.NotifyDockLive("Look", saveNow: true);
                host.RefreshCurrentTab();
                host.ShowUndoToast($"Applied \"{captured.Name}\"", () => _ = host.SettingsService.RestoreSnapshotAsync(undoSnap).ContinueWith(_ =>
                {
                    host.Dispatcher.BeginInvoke(() =>
                    {
                        host.RefreshLive("All");
                        host.RefreshCurrentTab();
                    });
                }));
            };

            presetGrid.Children.Add(card);
        }
        stack.Children.Add(presetGrid);

        // 2. Theme: 3 Round Swatches (Auto, Light, Dark)
        AddSectionLabel(stack, "Theme");
        var themeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16) };
        themeRow.Children.Add(CreateThemeSwatch(host, "Auto", ThemeMode.System,
            new LinearGradientBrush(Color.FromRgb(0xF4, 0xF6, 0xFA), Color.FromRgb(0x16, 0x18, 0x22), new Point(0, 0), new Point(1, 1))));
        themeRow.Children.Add(CreateThemeSwatch(host, "Light", ThemeMode.Light, new SolidColorBrush(Color.FromRgb(0xF2, 0xF5, 0xFA))));
        themeRow.Children.Add(CreateThemeSwatch(host, "Dark", ThemeMode.Dark, new SolidColorBrush(Color.FromRgb(0x18, 0x1A, 0x24))));
        stack.Children.Add(themeRow);

        // 3. Accent Color (8 Swatches + Match Windows Accent + Custom Hue Strip & Hex)
        AddSectionLabel(stack, "Accent color");
        var matchWinToggle = new CheckBox { Content = "Match Windows accent", IsChecked = app.MatchWindowsAccent, Margin = new Thickness(0, 0, 0, 10) };
        matchWinToggle.SetResourceReference(FrameworkElement.StyleProperty, "GlassToggleSwitchStyle");
        matchWinToggle.Click += (_, _) =>
        {
            app.MatchWindowsAccent = matchWinToggle.IsChecked == true;
            host.NotifyDockLive("Look", saveNow: true);
            host.RefreshCurrentTab();
        };
        stack.Children.Add(matchWinToggle);

        var accentRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        foreach (var sw in AccentSwatches)
        {
            string hex = sw.Hex;
            Color c = (Color)ColorConverter.ConvertFromString(hex);
            bool selected = !app.MatchWindowsAccent && string.Equals(app.CustomAccentHex, hex, StringComparison.OrdinalIgnoreCase);

            var swatch = CreateRingSwatch(new SolidColorBrush(c), selected, sw.Name, () =>
            {
                app.MatchWindowsAccent = false;
                app.CustomAccentHex = hex;
                host.NotifyDockLive("Look", saveNow: true);
                host.RefreshCurrentTab();
            });
            accentRow.Children.Add(swatch);
        }
        stack.Children.Add(accentRow);

        // Custom Hue Strip + Hex Input
        var customColorGrid = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        customColorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        customColorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        customColorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(94) });

        var hueStrip = new Border
        {
            Height = 20,
            CornerRadius = new CornerRadius(10),
            Cursor = Cursors.Hand,
            Background = CreateHueRainbowBrush()
        };
        var hexBox = new TextBox
        {
            Text = app.CustomAccentHex,
            Padding = new Thickness(8, 4, 8, 4),
            FontSize = 12,
            BorderThickness = new Thickness(1),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        hexBox.SetResourceReference(TextBox.BackgroundProperty, "GlassSubtleFillBrush");
        hexBox.SetResourceReference(TextBox.BorderBrushProperty, "IconPlateBorderBrush");
        hexBox.SetResourceReference(TextBox.ForegroundProperty, "TextPrimaryBrush");
        hexBox.SetResourceReference(TextBox.CaretBrushProperty, "AccentBrush");

        void ApplyHueFromPoint(Point pt)
        {
            double norm = Math.Clamp(pt.X / Math.Max(1.0, hueStrip.ActualWidth), 0.0, 1.0);
            Color picked = HsvToRgb(norm * 360.0, 0.85, 0.98);
            string hex = $"#{picked.R:X2}{picked.G:X2}{picked.B:X2}";
            hexBox.Text = hex;
            app.MatchWindowsAccent = false;
            app.CustomAccentHex = hex;
            NotifyThrottled();
        }

        hueStrip.MouseLeftButtonDown += (_, e) => ApplyHueFromPoint(e.GetPosition(hueStrip));
        hueStrip.MouseMove += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) ApplyHueFromPoint(e.GetPosition(hueStrip)); };
        hueStrip.MouseLeftButtonUp += (_, _) => host.NotifyDockLive("Look", saveNow: true);

        hexBox.LostFocus += (_, _) =>
        {
            string val = hexBox.Text.Trim();
            if (!val.StartsWith('#')) val = "#" + val;
            try
            {
                if (ColorConverter.ConvertFromString(val) is Color)
                {
                    app.MatchWindowsAccent = false;
                    app.CustomAccentHex = val.ToUpperInvariant();
                    host.NotifyDockLive("Look", saveNow: true);
                }
            }
            catch
            {
                hexBox.Text = app.CustomAccentHex;
            }
        };

        Grid.SetColumn(hueStrip, 0);
        Grid.SetColumn(hexBox, 2);
        customColorGrid.Children.Add(hueStrip);
        customColorGrid.Children.Add(hexBox);
        stack.Children.Add(customColorGrid);

        // 4. Neutral Glassmorphism & Liquid Glass Tuning Section
        var lgHeader = new Grid { Margin = new Thickness(0, 2, 0, 8) };
        var lgTitle = new TextBlock { Text = "Liquid Glass", FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        lgTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        var resetGlassBtn = new Button
        {
            Content = "Reset to defaults",
            HorizontalAlignment = HorizontalAlignment.Right,
            Padding = new Thickness(10, 4, 10, 4),
            FontSize = 11.5
        };
        resetGlassBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassSecondaryButtonStyle");
        resetGlassBtn.Click += (_, _) =>
        {
            var def = new AppearanceConfig();
            app.GlassTint = def.GlassTint;
            app.CustomGlassTintHex = def.CustomGlassTintHex;
            app.GlassTransparency = def.GlassTransparency;
            app.GlassFrost = def.GlassFrost;
            app.LiquidRefraction = def.LiquidRefraction;
            app.LiquidEdgeThickness = def.LiquidEdgeThickness;
            app.LiquidClarity = def.LiquidClarity;
            app.LiquidTint = def.LiquidTint;
            app.LiquidHighlight = def.LiquidHighlight;
            app.CornerRadius = def.CornerRadius;
            host.NotifyDockLive("Look", saveNow: true);
            host.RefreshCurrentTab();
        };
        lgHeader.Children.Add(lgTitle);
        lgHeader.Children.Add(resetGlassBtn);
        stack.Children.Add(lgHeader);

        // Glass tint selector: Neutral (default) / Follow accent / Custom color
        var tintRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        tintRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tintRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tintLbl = new TextBlock { Text = "Glass tint", FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        tintLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        var tintSegWrap = new Border { CornerRadius = new CornerRadius(11), Padding = new Thickness(3) };
        tintSegWrap.SetResourceReference(Border.BackgroundProperty, "GlassSubtleFillBrush");
        var tintSegStack = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (mode, label) in new[] { (GlassTintMode.Neutral, "Neutral"), (GlassTintMode.FollowAccent, "Follow accent"), (GlassTintMode.Custom, "Custom") })
        {
            var captured = mode;
            var rb = new RadioButton { Content = label, IsChecked = app.GlassTint == captured, GroupName = "GlassTintSeg" };
            rb.SetResourceReference(FrameworkElement.StyleProperty, "GlassSegmentItemStyle");
            rb.Checked += (_, _) =>
            {
                app.GlassTint = captured;
                host.NotifyDockLive("Look", saveNow: true);
                host.RefreshCurrentTab();
            };
            tintSegStack.Children.Add(rb);
        }
        tintSegWrap.Child = tintSegStack;
        Grid.SetColumn(tintLbl, 0);
        Grid.SetColumn(tintSegWrap, 1);
        tintRow.Children.Add(tintLbl);
        tintRow.Children.Add(tintSegWrap);
        stack.Children.Add(tintRow);

        if (app.GlassTint == GlassTintMode.Custom)
        {
            var customTintRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            var customLbl = new TextBlock { Text = "Custom glass hex", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            customLbl.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");
            var customBox = new TextBox
            {
                Text = app.CustomGlassTintHex,
                Width = 96,
                Padding = new Thickness(8, 4, 8, 4),
                FontSize = 12,
                BorderThickness = new Thickness(1)
            };
            customBox.SetResourceReference(TextBox.BackgroundProperty, "GlassSubtleFillBrush");
            customBox.SetResourceReference(TextBox.BorderBrushProperty, "IconPlateBorderBrush");
            customBox.SetResourceReference(TextBox.ForegroundProperty, "TextPrimaryBrush");
            customBox.LostFocus += (_, _) =>
            {
                string v = customBox.Text.Trim();
                if (!v.StartsWith('#')) v = "#" + v;
                try
                {
                    if (ColorConverter.ConvertFromString(v) is Color)
                    {
                        app.CustomGlassTintHex = v.ToUpperInvariant();
                        host.NotifyDockLive("Look", saveNow: true);
                    }
                }
                catch { customBox.Text = app.CustomGlassTintHex; }
            };
            customTintRow.Children.Add(customLbl);
            customTintRow.Children.Add(customBox);
            stack.Children.Add(customTintRow);
        }

        AddLiveSlider(stack, "Transparency", 0.0, 0.60, 0.02, app.GlassTransparency, v => $"{Math.Round(v * 100)}%",
            v => { app.GlassTransparency = Math.Round(v, 2); app.LiquidTint = app.GlassTransparency; NotifyThrottled(); },
            () => host.NotifyDockLive("Look", saveNow: true));

        AddLiveSlider(stack, "Frost", 0.0, 16.0, 0.5, app.GlassFrost, v => $"{v:F1} px",
            v => { app.GlassFrost = Math.Round(v, 1); NotifyThrottled(); },
            () => host.NotifyDockLive("Look", saveNow: true));

        AddLiveSlider(stack, "Refraction", 0.0, 2.0, 0.05, app.LiquidRefraction, v => $"{Math.Round(v * 100)}%",
            v => { app.LiquidRefraction = Math.Round(v, 2); NotifyThrottled(); },
            () => host.NotifyDockLive("Look", saveNow: true));

        AddLiveSlider(stack, "Edge thickness", 0.15, 0.75, 0.02, app.LiquidEdgeThickness, v => $"{Math.Round(v * 100)}%",
            v => { app.LiquidEdgeThickness = Math.Round(v, 2); NotifyThrottled(); },
            () => host.NotifyDockLive("Look", saveNow: true));

        AddLiveSlider(stack, "Highlight", 0.0, 2.0, 0.05, app.LiquidHighlight, v => $"{Math.Round(v * 100)}%",
            v => { app.LiquidHighlight = Math.Round(v, 2); NotifyThrottled(); },
            () => host.NotifyDockLive("Look", saveNow: true));

        AddLiveSlider(stack, "Corner roundness", 8, 32, 1, app.CornerRadius, v => $"{Math.Round(v)} px",
            v => { app.CornerRadius = Math.Round(v); NotifyThrottled(); },
            () => host.NotifyDockLive("Look", saveNow: true));

        // 6. Wallpaper adaptive tint toggle
        var adaptToggle = new CheckBox
        {
            Content = "Wallpaper adaptive tint",
            IsChecked = app.WallpaperAdaptiveTint,
            Margin = new Thickness(0, 6, 0, 0)
        };
        adaptToggle.SetResourceReference(FrameworkElement.StyleProperty, "GlassToggleSwitchStyle");
        adaptToggle.Click += (_, _) =>
        {
            app.WallpaperAdaptiveTint = adaptToggle.IsChecked == true;
            host.NotifyDockLive("Look", saveNow: true);
        };
        stack.Children.Add(adaptToggle);

        // 7. Screen capture visibility trade-off toggle (Part 3.6)
        var captureToggle = new CheckBox
        {
            Content = "Show GlassDock in screenshots and recordings",
            IsChecked = app.ShowInScreenshots,
            Margin = new Thickness(0, 8, 0, 2)
        };
        captureToggle.SetResourceReference(FrameworkElement.StyleProperty, "GlassToggleSwitchStyle");
        captureToggle.Click += (_, _) =>
        {
            app.ShowInScreenshots = captureToggle.IsChecked == true;
            host.NotifyDockLive("Look", saveNow: true);
        };
        stack.Children.Add(captureToggle);

        var captureHint = new TextBlock
        {
            Text = "When on, GlassDock stays visible in screenshots and recordings using clear fallback glass. Turn off to enable live Liquid Glass edge refraction (Windows hides capture-excluded windows from screenshots).",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6)
        };
        captureHint.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");
        stack.Children.Add(captureHint);

        scroll.Content = stack;
        return scroll;
    }

    private static UIElement CreateThemeSwatch(SettingsWindow host, string label, ThemeMode mode, Brush fill)
    {
        bool selected = host.SettingsService.Current.Appearance.Theme == mode;
        var col = new StackPanel { Margin = new Thickness(0, 0, 18, 0), HorizontalAlignment = HorizontalAlignment.Center };
        var ring = CreateRingSwatch(fill, selected, $"Theme {label}", () =>
        {
            host.SettingsService.Current.Appearance.Theme = mode;
            host.NotifyDockLive("Look", saveNow: true);
            host.RefreshCurrentTab();
        });
        ring.Margin = new Thickness(0);

        var cap = new TextBlock { Text = label, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        cap.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");

        col.Children.Add(ring);
        col.Children.Add(cap);
        return col;
    }

    /// <summary>
    /// 28px circle swatch; selected state has a 2px white ring and 3px gap.
    /// </summary>
    private static Border CreateRingSwatch(Brush fill, bool selected, string name, Action onClick)
    {
        var outer = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(19),
            BorderThickness = new Thickness(selected ? 2 : 0),
            BorderBrush = selected ? Brushes.White : Brushes.Transparent,
            Padding = new Thickness(3),
            Margin = new Thickness(0, 0, 6, 0),
            Cursor = Cursors.Hand,
            ToolTip = name
        };

        var circle = new Ellipse { Width = 28, Height = 28, Fill = fill };
        outer.Child = circle;
        System.Windows.Automation.AutomationProperties.SetName(outer, name);
        outer.MouseLeftButtonUp += (_, _) => onClick();
        return outer;
    }

    private static void AddLiveSlider(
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

    private static void AddSectionLabel(StackPanel parent, string text)
    {
        var lbl = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
        lbl.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        parent.Children.Add(lbl);
    }

    private static LinearGradientBrush CreateHueRainbowBrush()
    {
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        g.GradientStops.Add(new GradientStop(Color.FromRgb(255, 59, 48), 0.00));
        g.GradientStops.Add(new GradientStop(Color.FromRgb(255, 204, 0), 0.17));
        g.GradientStops.Add(new GradientStop(Color.FromRgb(48, 209, 88), 0.34));
        g.GradientStops.Add(new GradientStop(Color.FromRgb(50, 173, 230), 0.50));
        g.GradientStops.Add(new GradientStop(Color.FromRgb(10, 132, 255), 0.67));
        g.GradientStops.Add(new GradientStop(Color.FromRgb(191, 90, 242), 0.84));
        g.GradientStops.Add(new GradientStop(Color.FromRgb(255, 55, 95), 1.00));
        g.Freeze();
        return g;
    }

    private static Color HsvToRgb(double h, double s, double v)
    {
        double c = v * s;
        double x = c * (1 - Math.Abs(((h / 60.0) % 2) - 1));
        double m = v - c;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }
}
