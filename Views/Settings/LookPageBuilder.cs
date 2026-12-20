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
        GlassStyleMode Style,
        double Blur,
        double Tint,
        double Radius,
        Color SwatchA,
        Color SwatchB);

    private static readonly LookPreset[] Presets =
    [
        new("Frosted Light", ThemeMode.Light, "#0A84FF", GlassStyleMode.Frosted, 1.0, 1.0, 24, Color.FromRgb(0xE8, 0xF1, 0xFF), Color.FromRgb(0x0A, 0x84, 0xFF)),
        new("Smoked Dark", ThemeMode.Dark, "#0A84FF", GlassStyleMode.Frosted, 1.15, 1.15, 24, Color.FromRgb(0x1E, 0x20, 0x2C), Color.FromRgb(0x0A, 0x84, 0xFF)),
        new("Clear Minimal", ThemeMode.System, "#32ADE6", GlassStyleMode.Clear, 0.85, 0.72, 26, Color.FromRgb(0xD6, 0xEC, 0xF8), Color.FromRgb(0x32, 0xAD, 0xE6)),
        new("Neon Night", ThemeMode.Dark, "#BF5AF2", GlassStyleMode.Frosted, 1.25, 1.10, 22, Color.FromRgb(0x1B, 0x10, 0x33), Color.FromRgb(0xBF, 0x5A, 0xF2)),
        new("Solid Mono", ThemeMode.Dark, "#8E8E93", GlassStyleMode.Solid, 0.50, 1.25, 16, Color.FromRgb(0x28, 0x28, 0x2D), Color.FromRgb(0x8E, 0x8E, 0x93))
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
                app.GlassStyle = captured.Style;
                app.GlassQuality = captured.Style == GlassStyleMode.Solid ? GlassQuality.Low : GlassQuality.High;
                app.ReducedTransparency = captured.Style == GlassStyleMode.Solid;
                app.BlurStrength = captured.Blur;
                app.TintStrength = captured.Tint;
                app.CornerRadius = captured.Radius;

                host.NotifyDockLive("Look", saveNow: true);
                host.RefreshCurrentTab();
                host.ShowUndoToast($"Applied \"{captured.Name}\"", () => _ = host.SettingsService.RestoreSnapshotAsync(undoSnap).ContinueWith(_ =>
                {
                    host.Dispatcher.BeginInvoke(() =>
                    {
                        host.NotifyDockLive("All", saveNow: true);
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

        // 4. Glass Style Segmented Control (Clear / Frosted / Solid)
        AddSectionLabel(stack, "Glass style");
        var segWrap = new Border
        {
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(3),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 14)
        };
        segWrap.SetResourceReference(Border.BackgroundProperty, "GlassSubtleFillBrush");

        var segStack = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (GlassStyleMode mode in new[] { GlassStyleMode.Clear, GlassStyleMode.Frosted, GlassStyleMode.Solid })
        {
            var captured = mode;
            var rb = new RadioButton { Content = captured.ToString(), IsChecked = app.GlassStyle == captured, GroupName = "GlassStyleSeg" };
            rb.SetResourceReference(FrameworkElement.StyleProperty, "GlassSegmentItemStyle");
            rb.Checked += (_, _) =>
            {
                app.GlassStyle = captured;
                app.GlassQuality = captured == GlassStyleMode.Solid ? GlassQuality.Low : GlassQuality.High;
                app.ReducedTransparency = captured == GlassStyleMode.Solid;
                host.NotifyDockLive("Look", saveNow: true);
            };
            segStack.Children.Add(rb);
        }
        segWrap.Child = segStack;
        stack.Children.Add(segWrap);

        var styleHint = new TextBlock
        {
            Text = "Clear: Liquid Glass edge refraction  ·  Frosted: Acrylic glass  ·  Solid: Reduced transparency",
            Margin = new Thickness(0, -8, 0, 12),
            TextWrapping = TextWrapping.Wrap
        };
        styleHint.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");
        stack.Children.Add(styleHint);

        // 5. Sliders (Blur strength, Tint strength, Corner roundness 8-32px) — 30fps throttled, save on release
        AddLiveSlider(stack, "Blur strength", 0.25, 1.5, 0.05, app.BlurStrength, v => $"{Math.Round(v * 100)}%",
            v => { app.BlurStrength = Math.Round(v, 2); NotifyThrottled(); },
            () => host.NotifyDockLive("Look", saveNow: true));

        AddLiveSlider(stack, "Tint strength", 0.50, 1.5, 0.05, app.TintStrength, v => $"{Math.Round(v * 100)}%",
            v => { app.TintStrength = Math.Round(v, 2); NotifyThrottled(); },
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
