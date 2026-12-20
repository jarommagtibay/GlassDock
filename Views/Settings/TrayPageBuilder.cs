using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using GlassDock.Models;
using GlassDock.Services;

namespace GlassDock.Views.Settings;

/// <summary>
/// Settings > Tray page:
/// - Toggle System Tray chevron & flyout (Beta, OFF by default on Windows 11 XAML tray builds)
/// - Honest Windows build limitation note + "Hide Windows taskbar" guidance
/// - Lists every discovered tray icon with per-icon placement: Show in bar / Keep in flyout / Hide
/// </summary>
internal static class TrayPageBuilder
{
    public static UIElement Build(SettingsWindow host)
    {
        var cfg = host.SettingsService.Current;
        var beh = cfg.Behavior;

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var stack = new StackPanel { Margin = new Thickness(0, 0, 6, 8) };

        // Header row with title + Refresh button
        var header = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var title = new TextBlock { Text = "Tray", VerticalAlignment = VerticalAlignment.Center };
        title.SetResourceReference(FrameworkElement.StyleProperty, "GlassTitleTextStyle");
        Grid.SetColumn(title, 0);
        header.Children.Add(title);

        var refreshBtn = new Button
        {
            Content = "Refresh icons",
            Padding = new Thickness(12, 6, 12, 6),
            FontSize = 12
        };
        refreshBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassSecondaryButtonStyle");
        Grid.SetColumn(refreshBtn, 1);
        header.Children.Add(refreshBtn);
        stack.Children.Add(header);

        // Master enable toggle (OFF by default on Win11 XAML builds)
        var enableToggle = new CheckBox
        {
            Content = "Show System Tray chevron & flyout (Beta)",
            IsChecked = beh.ShowTrayButton,
            Margin = new Thickness(0, 0, 0, 6)
        };
        enableToggle.SetResourceReference(FrameworkElement.StyleProperty, "GlassToggleSwitchStyle");
        enableToggle.Click += (_, _) =>
        {
            beh.ShowTrayButton = enableToggle.IsChecked == true;
            host.NotifyDockLive("Dock", saveNow: true);
        };
        stack.Children.Add(enableToggle);

        var noteText = new TextBlock
        {
            Text = "Windows provides no public API to host third-party tray icons. On Windows 11 XAML builds, GlassDock reads visible notification icons via UI Automation; hidden overflow items are only exposed while the native taskbar is shown. Turn off 'Hide Windows taskbar' in Settings > Dock to bring back the native Windows tray.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 14)
        };
        noteText.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");
        stack.Children.Add(noteText);

        var statusCaption = new TextBlock
        {
            Text = "Scanning system tray...",
            FontSize = 11.5,
            Margin = new Thickness(0, 0, 0, 10)
        };
        statusCaption.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        stack.Children.Add(statusCaption);

        var listHost = new StackPanel();
        stack.Children.Add(listHost);

        async Task LoadDiscoveredAsync()
        {
            statusCaption.Text = "Scanning system tray...";
            listHost.Children.Clear();

            bool quickSettingsOn = cfg.EnabledWidgets.Any(w => w.Equals("quicksettings", StringComparison.OrdinalIgnoreCase));
            var result = await SystemTrayEnumerationService.EnumerateAsync(host.IconCache, includeSystemStatusIcons: !quickSettingsOn);

            statusCaption.Text = result.MethodUsed switch
            {
                "ToolbarWindow32" => $"Source: Classic Shell Toolbar ({result.Items.Count} icon(s) discovered)",
                "UIAutomation" => $"Source: Windows 11 UI Automation ({result.Items.Count} icon(s) discovered)",
                _ => "Tray icons aren't available on this Windows build"
            };

            if (result.Items.Count == 0)
            {
                var emptyCard = new Border
                {
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(14, 12, 14, 12),
                    BorderThickness = new Thickness(1)
                };
                emptyCard.SetResourceReference(Border.BackgroundProperty, "GlassSubtleFillBrush");
                emptyCard.SetResourceReference(Border.BorderBrushProperty, "IconPlateBorderBrush");

                var emptyLbl = new TextBlock
                {
                    Text = "No tray icons were discovered. Turning off 'Hide Windows taskbar' in Settings > Dock restores the full native Windows tray.",
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12.5
                };
                emptyLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                emptyCard.Child = emptyLbl;
                listHost.Children.Add(emptyCard);
                return;
            }

            foreach (var item in result.Items)
            {
                listHost.Children.Add(BuildIconPreferenceRow(host, cfg, item));
            }
        }

        refreshBtn.Click += (_, _) => _ = LoadDiscoveredAsync();
        _ = LoadDiscoveredAsync();

        scroll.Content = stack;
        return scroll;
    }

    private static Border BuildIconPreferenceRow(SettingsWindow host, DockConfig cfg, TrayIconItem item)
    {
        var rowCard = new Border
        {
            MinHeight = 52,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 6),
            BorderThickness = new Thickness(1)
        };
        rowCard.SetResourceReference(Border.BackgroundProperty, "GlassSubtleFillBrush");
        rowCard.SetResourceReference(Border.BorderBrushProperty, "IconPlateBorderBrush");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Icon or Fluent glyph
        if (item.Icon is not null)
        {
            var img = new Image
            {
                Source = item.Icon,
                Width = 20,
                Height = 20,
                Opacity = item.DisplayOpacity,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            Grid.SetColumn(img, 0);
            grid.Children.Add(img);
        }
        else
        {
            var glyph = new TextBlock
            {
                Text = item.GlyphFallback,
                FontSize = 16,
                Opacity = item.DisplayOpacity,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            glyph.SetResourceReference(TextBlock.FontFamilyProperty, "GlassIconFontFamily");
            glyph.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            Grid.SetColumn(glyph, 0);
            grid.Children.Add(glyph);
        }

        // Title + quiet caption
        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        var nameLbl = new TextBlock
        {
            Text = item.Title,
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        nameLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        string sub = item.IsElevated
            ? "Runs as administrator (read-only unless GlassDock runs elevated)"
            : (item.IsSystemIcon ? "System status" : (item.IsVisibleInWindowsBar ? "Visible in tray" : "Hidden overflow"));
        var subLbl = new TextBlock { Text = sub, FontSize = 11 };
        subLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        textStack.Children.Add(nameLbl);
        textStack.Children.Add(subLbl);
        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);

        // 3-way choice: Show in bar / Keep in flyout / Hide
        var currentVis = SystemTrayEnumerationService.ResolveVisibility(item, cfg.Behavior.TrayIconPreferences);
        var seg = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(2), VerticalAlignment = VerticalAlignment.Center };
        seg.SetResourceReference(Border.BackgroundProperty, "GlassSubtleFillBrush");

        var segGrid = new UniformGrid { Columns = 3 };
        var buttons = new List<(TrayIconVisibility Mode, Button Btn)>();

        void SyncStyles(TrayIconVisibility active)
        {
            foreach (var (m, b) in buttons)
            {
                bool sel = m == active;
                b.SetResourceReference(FrameworkElement.StyleProperty, sel ? "GlassPillButtonStyle" : "GlassSecondaryButtonStyle");
                if (!sel) b.Background = Brushes.Transparent;
                b.FontWeight = sel ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        foreach (var (mode, label) in new[]
        {
            (TrayIconVisibility.ShowInBar, "Bar"),
            (TrayIconVisibility.KeepInFlyout, "Flyout"),
            (TrayIconVisibility.Hide, "Hide")
        })
        {
            var captured = mode;
            var btn = new Button
            {
                Content = label,
                Padding = new Thickness(8, 4, 8, 4),
                FontSize = 11.5,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = mode switch
                {
                    TrayIconVisibility.ShowInBar => "Show in bar",
                    TrayIconVisibility.KeepInFlyout => "Keep in flyout",
                    _ => "Hide"
                }
            };
            buttons.Add((captured, btn));

            btn.Click += (_, _) =>
            {
                cfg.Behavior.TrayIconPreferences ??= [];
                var pref = cfg.Behavior.TrayIconPreferences.FirstOrDefault(
                    p => string.Equals(p.Key, item.Key, StringComparison.OrdinalIgnoreCase));
                if (pref is null)
                {
                    cfg.Behavior.TrayIconPreferences.Add(new TrayIconPreference
                    {
                        Key = item.Key,
                        Name = item.Title,
                        Visibility = captured
                    });
                }
                else
                {
                    pref.Visibility = captured;
                }

                SyncStyles(captured);
                host.NotifyDockLive("Dock", saveNow: true);
            };
            segGrid.Children.Add(btn);
        }

        SyncStyles(currentVis);
        seg.Child = segGrid;
        Grid.SetColumn(seg, 2);
        grid.Children.Add(seg);

        rowCard.Child = grid;
        return rowCard;
    }
}
