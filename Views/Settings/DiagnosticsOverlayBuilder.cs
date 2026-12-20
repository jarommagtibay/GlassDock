using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GlassDock.Models;
using GlassDock.Services;
using GlassDock.Views.Controls;

namespace GlassDock.Views.Settings;

/// <summary>
/// Hidden Diagnostics sheet (About -> "Diagnostics") listing every item currently shown
/// in the dock, WHY it is shown (pinned vs running), and for each qualifying window its
/// Title, ClassName, ProcessName, Size, and passed Alt+Tab filter rules, plus Copy report.
/// </summary>
internal static class DiagnosticsOverlayBuilder
{
    public static UIElement Build(SettingsWindow host)
    {
        var panel = new GlassPanel
        {
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(18),
            MaxHeight = 456
        };

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Header
        var header = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        var title = new TextBlock { Text = "Dock Diagnostics", VerticalAlignment = VerticalAlignment.Center };
        title.SetResourceReference(FrameworkElement.StyleProperty, "GlassTitleTextStyle");

        var closeBtn = new Button
        {
            Width = 28,
            Height = 28,
            HorizontalAlignment = HorizontalAlignment.Right,
            Content = new TextBlock
            {
                Text = "\uE8BB",
                FontFamily = (FontFamily)Application.Current.Resources["GlassIconFontFamily"],
                FontSize = 11
            }
        };
        closeBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassCircleButtonStyle");
        closeBtn.Click += (_, _) => host.CloseOverlay();

        header.Children.Add(title);
        header.Children.Add(closeBtn);
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        string reportText = BuildDiagnosticsText(host);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var reportBox = new TextBox
        {
            Text = reportText,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Segoe UI"),
            FontSize = 11.5,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0)
        };
        reportBox.SetResourceReference(TextBox.ForegroundProperty, "TextPrimaryBrush");
        scroll.Content = reportBox;
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);

        // Footer: Refresh + Copy report
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };

        var refreshBtn = new Button { Content = "Refresh", Margin = new Thickness(0, 0, 8, 0) };
        refreshBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassSecondaryButtonStyle");
        refreshBtn.Click += (_, _) => reportBox.Text = BuildDiagnosticsText(host);

        var copyBtn = new Button { Content = "Copy report" };
        copyBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassPrimaryButtonStyle");
        copyBtn.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(reportBox.Text);
                SettingsService.ShowQuietToast("Diagnostics report copied to clipboard");
            }
            catch
            {
                // Ignore clipboard lock.
            }
        };

        footer.Children.Add(refreshBtn);
        footer.Children.Add(copyBtn);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        panel.Content = root;
        return panel;
    }

    private static string BuildDiagnosticsText(SettingsWindow host)
    {
        var sb = new StringBuilder(1024);
        var app = Application.Current as App;
        var dock = app?.PrimaryDock;

        sb.AppendLine($"GlassDock Diagnostics — {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"GlassDock elevated: {(Core.ElevationHelper.IsCurrentProcessElevated ? "Yes (Administrator)" : "No (Standard user)")}");
        string? fallbackReason = Core.GlassWindowHelper.GetAutomaticFallbackReason(host.SettingsService.Current.Appearance);
        sb.AppendLine($"Glass renderer: {(fallbackReason is null ? "Liquid Glass (Live Refraction Active)" : $"Automatic Fallback ({fallbackReason})")}");
        sb.AppendLine($"ShowInScreenshots: {host.SettingsService.Current.Appearance.ShowInScreenshots} | Shader supported: {Core.LiquidGlassShaderEffect.IsSupported} | Transparency enabled: {Core.GlassWindowHelper.IsSystemTransparencyEnabled()} | Battery Saver: {Core.GlassWindowHelper.IsBatterySaverActive()}");
        sb.AppendLine($"ShowAllRunningApps: {host.SettingsService.Current.Behavior.ShowAllRunningApps}");
        sb.AppendLine($"Config PinnedApps count: {host.SettingsService.Current.PinnedApps.Count}");
        sb.AppendLine();

        if (dock is null)
        {
            sb.AppendLine("Primary dock window is not currently active.");
            return sb.ToString();
        }

        sb.AppendLine($"=== PINNED ITEMS SHOWN IN DOCK ({dock.PinnedItems.Count}) ===");
        if (dock.PinnedItems.Count == 0) sb.AppendLine("  (none)");
        foreach (var item in dock.PinnedItems)
        {
            AppendItemDetails(sb, item, reason: "Pinned by user (Visible=True)");
        }

        sb.AppendLine();
        sb.AppendLine($"=== UNPINNED RUNNING ITEMS SHOWN IN DOCK ({dock.RunningItems.Count}) ===");
        if (dock.RunningItems.Count == 0) sb.AppendLine("  (none)");
        foreach (var item in dock.RunningItems)
        {
            AppendItemDetails(sb, item, reason: "Unpinned app with real visible top-level window(s)");
        }

        return sb.ToString();
    }

    private static void AppendItemDetails(StringBuilder sb, DockItemModel item, string reason)
    {
        sb.AppendLine($"• {item.Name}");
        sb.AppendLine($"  Why shown: {reason}");
        sb.AppendLine($"  Pinned: {(item.IsPinned ? "Yes" : "No")} | Running: {(item.IsRunning ? "Yes" : "No")} | Qualifying windows: {item.Windows.Count}");
        if (!string.IsNullOrWhiteSpace(item.TargetPath))
            sb.AppendLine($"  Target: {item.TargetPath}");

        foreach (var w in item.Windows)
        {
            sb.AppendLine($"    - Title: \"{w.Title}\" | Class: {w.ClassName} | Process: {w.ProcessName} | HWND: 0x{w.Handle.ToInt64():X}");
            sb.AppendLine($"      Integrity: {w.IntegrityLevel} | Elevated: {(w.IsElevated ? "Yes" : "No")} | Passed rules: {w.PassedRules}");
        }
    }
}
