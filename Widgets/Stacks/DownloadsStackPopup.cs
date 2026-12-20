using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GlassDock.Core;
using GlassDock.Services;

namespace GlassDock.Widgets.Stacks;

/// <summary>
/// Shows recent files from the Windows Downloads folder.
/// </summary>
public static class DownloadsStackPopup
{
    private static readonly HashSet<string> PartialExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".crdownload", ".part", ".partial", ".download", ".tmp", ".opdownload"
    };

    internal static FileInfo[] RecentFiles(string path) =>
        new DirectoryInfo(path).EnumerateFiles()
            .Where(file => (file.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 &&
                !PartialExtensions.Contains(file.Extension))
            .OrderByDescending(file => file.CreationTimeUtc)
            .ThenByDescending(file => file.LastWriteTimeUtc)
            .ThenBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
            .Take(9)
            .ToArray();

    private static readonly SolidColorBrush CardBgBrush = FreezeBrush(Color.FromArgb(0x28, 0x80, 0x80, 0x80));

    public static UIElement CreateView(string downloadsPath, IconCacheService iconCache, Action closePopup)
    {
        var root = new StackPanel { Width = 310 };
        var listPanel = new StackPanel();
        root.Children.Add(listPanel);

        var loadingText = new TextBlock
        {
            Text = "Loading Downloads...",
            FontSize = 12,
            Opacity = 0.65,
            Margin = new Thickness(4, 8, 4, 8)
        };
        loadingText.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");
        listPanel.Children.Add(loadingText);

        var openFolderBtn = new Button
        {
            Content = "Open Downloads in Explorer ›",
            Margin = new Thickness(0, 10, 0, 0),
            Padding = new Thickness(12, 7, 12, 7),
            Background = CardBgBrush,
            BorderThickness = new Thickness(0),
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            Cursor = System.Windows.Input.Cursors.Hand
        };
        openFolderBtn.SetResourceReference(Button.ForegroundProperty, "TooltipForegroundBrush");
        openFolderBtn.Click += (_, _) =>
        {
            OpenPathSafe(downloadsPath);
            closePopup();
        };
        root.Children.Add(openFolderBtn);

        _ = LoadAsync();
        return root;

        async Task LoadAsync()
        {
            try
            {
                var entries = await Task.Run(() => RecentFiles(downloadsPath));
                if (entries.Length == 0)
                {
                    loadingText.Text = "No completed downloads found.";
                    return;
                }

                listPanel.Children.Clear();
                var icons = new List<Task>();
                foreach (var entry in entries)
                {
                    var rowGrid = new Grid();
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    var img = new Image
                    {
                        Width = 26,
                        Height = 26,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

                    var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    var nameBlock = new TextBlock
                    {
                        Text = entry.Name,
                        FontSize = 12,
                        FontWeight = FontWeights.Medium,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    nameBlock.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

                    string meta = $"{FormatBytes(entry.Length)} · {entry.CreationTime:MMM d, h:mm tt}";
                    var metaBlock = new TextBlock
                    {
                        Text = meta,
                        FontSize = 10,
                        Opacity = 0.58
                    };
                    metaBlock.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

                    textStack.Children.Add(nameBlock);
                    textStack.Children.Add(metaBlock);

                    Grid.SetColumn(img, 0);
                    Grid.SetColumn(textStack, 1);
                    rowGrid.Children.Add(img);
                    rowGrid.Children.Add(textStack);

                    var btn = new Button
                    {
                        Content = rowGrid,
                        HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Padding = new Thickness(8, 5, 8, 5),
                        Margin = new Thickness(0, 0, 0, 4),
                        Background = CardBgBrush,
                        BorderThickness = new Thickness(0),
                        Cursor = System.Windows.Input.Cursors.Hand
                    };

                    string fullPath = entry.FullName;
                    btn.Click += (_, _) =>
                    {
                        OpenPathSafe(fullPath);
                        closePopup();
                    };

                    listPanel.Children.Add(btn);

                    icons.Add(LoadIconAsync(img, entry));
                }
                await Task.WhenAll(icons);
            }
            catch (Exception ex)
            {
                Logger.Warn($"Downloads unavailable: {ex.Message}");
                if (listPanel.Children.Contains(loadingText))
                    loadingText.Text = "Could not read the Downloads folder.";
            }
        }

        async Task LoadIconAsync(Image image, FileInfo file)
        {
            image.Source = await iconCache.GetIconAsync(file.FullName, file.Name, 64);
        }
    }

    private static void OpenPathSafe(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not open '{path}': {ex.Message}");
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F0} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):F1} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
    }

    private static SolidColorBrush FreezeBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
