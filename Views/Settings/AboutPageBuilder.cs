using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GlassDock.Core;
using GlassDock.Services;
using Microsoft.Win32;

namespace GlassDock.Views.Settings;

/// <summary>
/// Section 5: About page — Version info, Export settings (JSON), Import settings (JSON),
/// and Reset to default with inline confirmation.
/// </summary>
internal static class AboutPageBuilder
{
    public static UIElement Build(SettingsWindow host)
    {
        var stack = new StackPanel();

        var title = new TextBlock { Text = "About GlassDock", Margin = new Thickness(0, 0, 0, 14) };
        title.SetResourceReference(FrameworkElement.StyleProperty, "GlassTitleTextStyle");
        stack.Children.Add(title);

        // Version card
        var card = new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 14, 16, 14),
            Margin = new Thickness(0, 0, 0, 16)
        };
        card.SetResourceReference(Border.BackgroundProperty, "GlassSubtleFillBrush");

        var cardStack = new StackPanel();
        string appVersion = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.1.0";
        var ver = new TextBlock { Text = $"GlassDock · Version {appVersion} · 2xOps", FontSize = 14.5, FontWeight = FontWeights.SemiBold };
        ver.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        var sub = new TextBlock
        {
            Text = $"C# 12 · .NET 10 WPF · Config schema v{Models.DockConfig.CurrentSchemaVersion}\nConfig stored at {host.SettingsService.ConfigFilePath}\n\nNote: Optional best-effort System Tray flyout is available in Settings > Tray (off by default on Windows 11 XAML builds).",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 10)
        };
        sub.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");

        var openFolderBtn = new Button { Content = "Open Config Folder", HorizontalAlignment = HorizontalAlignment.Left, FontSize = 12, Margin = new Thickness(0, 0, 8, 0) };
        openFolderBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassSecondaryButtonStyle");
        openFolderBtn.Click += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = Logger.AppDataDirectory, UseShellExecute = true });
            }
            catch
            {
                // Ignore.
            }
        };

        var diagBtn = new Button { Content = "Diagnostics", HorizontalAlignment = HorizontalAlignment.Left, FontSize = 12 };
        diagBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassSecondaryButtonStyle");
        diagBtn.Click += (_, _) => host.ShowOverlay(DiagnosticsOverlayBuilder.Build(host));

        var cardBtns = new StackPanel { Orientation = Orientation.Horizontal };
        cardBtns.Children.Add(openFolderBtn);
        cardBtns.Children.Add(diagBtn);

        cardStack.Children.Add(ver);
        cardStack.Children.Add(sub);
        cardStack.Children.Add(cardBtns);
        card.Child = cardStack;
        stack.Children.Add(card);

        // Export / Import row
        var ioRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16) };

        var exportBtn = new Button { Content = "Export settings...", Margin = new Thickness(0, 0, 10, 0) };
        exportBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassSecondaryButtonStyle");
        exportBtn.Click += async (_, _) =>
        {
            var dlg = new SaveFileDialog
            {
                Title = "Export GlassDock Settings",
                Filter = "JSON Files (*.json)|*.json",
                FileName = "glassdock-settings.json"
            };
            if (dlg.ShowDialog() == true)
            {
                try { await host.SettingsService.ExportToFileAsync(dlg.FileName); }
                catch (Exception) { SettingsService.ShowQuietToast("Could not write settings file"); return; }
                SettingsService.ShowQuietToast("Settings exported");
            }
        };

        var importBtn = new Button { Content = "Import settings..." };
        importBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassSecondaryButtonStyle");
        importBtn.Click += async (_, _) =>
        {
            var dlg = new OpenFileDialog
            {
                Title = "Import GlassDock Settings",
                Filter = "JSON Files (*.json)|*.json"
            };
            if (dlg.ShowDialog() == true)
            {
                bool ok = await host.SettingsService.ImportFromFileAsync(dlg.FileName);
                if (ok)
                {
                    host.RefreshLive("All");
                    host.InvalidateTab("Items");
                    host.InvalidateTab("Look");
                    host.InvalidateTab("Dock");
                    host.InvalidateTab("Widgets");
                    SettingsService.ShowQuietToast("Settings imported");
                }
                else
                {
                    SettingsService.ShowQuietToast("Could not import settings file");
                }
            }
        };

        ioRow.Children.Add(exportBtn);
        ioRow.Children.Add(importBtn);
        stack.Children.Add(ioRow);

        // Always-visible Taskbar Recovery & Quit controls
        var safetyRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };

        var restoreTaskbarBtn = new Button { Content = "Restore Windows taskbar", Margin = new Thickness(0, 0, 10, 0) };
        restoreTaskbarBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassSecondaryButtonStyle");
        restoreTaskbarBtn.Click += (_, _) =>
        {
            host.SettingsService.Current.Behavior.HideWindowsTaskbar = false;
            host.SettingsService.Current.Behavior.ReserveScreenSpace = false;
            TaskbarHelper.RestoreAllTaskbars(force: true);
            AppBarHelper.UnregisterAll();
            host.NotifyDockLive("Dock", saveNow: true);
            host.InvalidateTab("Dock");
            SettingsService.ShowQuietToast("Windows taskbar restored");
        };

        var quitBtn = new Button
        {
            Content = "Quit GlassDock",
            Foreground = (Brush)Application.Current.Resources["DangerBrush"]
        };
        quitBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassSecondaryButtonStyle");
        quitBtn.Foreground = (Brush)Application.Current.Resources["DangerBrush"];
        quitBtn.Click += (_, _) =>
        {
            AppBarHelper.UnregisterAll();
            TaskbarHelper.RestoreAllTaskbars(force: true);
            Application.Current.Shutdown(0);
        };

        safetyRow.Children.Add(restoreTaskbarBtn);
        safetyRow.Children.Add(quitBtn);
        stack.Children.Add(safetyRow);

        // Reset to default with calm inline confirmation
        var confirmPanel = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed
        };
        confirmPanel.SetResourceReference(Border.BackgroundProperty, "GlassSubtleFillBrush");

        var confirmRow = new Grid();
        confirmRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        confirmRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        confirmRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var confirmLbl = new TextBlock { Text = "Reset all settings and dock items to defaults?", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        confirmLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        var cancelResetBtn = new Button { Content = "Cancel", Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(8, 0, 6, 0), FontSize = 12 };
        cancelResetBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassSecondaryButtonStyle");
        cancelResetBtn.Click += (_, _) => confirmPanel.Visibility = Visibility.Collapsed;

        var doResetBtn = new Button
        {
            Content = "Confirm Reset",
            Padding = new Thickness(12, 5, 12, 5),
            FontSize = 12,
            Background = (Brush)Application.Current.Resources["DangerBrush"]
        };
        doResetBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassPrimaryButtonStyle");
        doResetBtn.Background = (Brush)Application.Current.Resources["DangerBrush"];
        doResetBtn.Click += async (_, _) =>
        {
            confirmPanel.Visibility = Visibility.Collapsed;
            await host.SettingsService.ResetToDefaultsAsync();
            host.RefreshLive("All");
            host.InvalidateTab("Items");
            host.InvalidateTab("Look");
            host.InvalidateTab("Dock");
            host.InvalidateTab("Widgets");
            SettingsService.ShowQuietToast("Settings were reset to defaults");
        };

        Grid.SetColumn(confirmLbl, 0);
        Grid.SetColumn(cancelResetBtn, 1);
        Grid.SetColumn(doResetBtn, 2);
        confirmRow.Children.Add(confirmLbl);
        confirmRow.Children.Add(cancelResetBtn);
        confirmRow.Children.Add(doResetBtn);
        confirmPanel.Child = confirmRow;

        var resetBtn = new Button
        {
            Content = "Reset to default",
            HorizontalAlignment = HorizontalAlignment.Left,
            Foreground = (Brush)Application.Current.Resources["DangerBrush"]
        };
        resetBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassSecondaryButtonStyle");
        resetBtn.Foreground = (Brush)Application.Current.Resources["DangerBrush"];
        resetBtn.Click += (_, _) => confirmPanel.Visibility = Visibility.Visible;

        stack.Children.Add(resetBtn);
        stack.Children.Add(confirmPanel);

        return stack;
    }
}
