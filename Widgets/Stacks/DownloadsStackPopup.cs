using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GlassDock.Core;
using GlassDock.Services;

namespace GlassDock.Widgets.Stacks;

/// <summary>
/// Builds a macOS-style Downloads fan-out stack view showing the most recent files
/// with gentle fanned curve transforms, cached Shell icons, and one-click open.
/// </summary>
public static class DownloadsStackPopup
{
    private const int MaxFanItems = 9;
    private static readonly SolidColorBrush CardBgBrush = FreezeBrush(Color.FromArgb(0x28, 0x80, 0x80, 0x80));

    public static UIElement CreateView(string downloadsPath, IconCacheService iconCache, Action closePopup)
    {
        var root = new StackPanel { Width = 310 };
        var fanPanel = new StackPanel();
        root.Children.Add(fanPanel);

        var loadingText = new TextBlock
        {
            Text = "Loading Downloads...",
            FontSize = 12,
            Opacity = 0.65,
            Margin = new Thickness(4, 8, 4, 8)
        };
        loadingText.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");
        fanPanel.Children.Add(loadingText);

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

        // Enumerate recent files asynchronously (never block UI thread)
        _ = Task.Run(() =>
        {
            try
            {
                if (!Directory.Exists(downloadsPath)) return Array.Empty<FileSystemInfo>();

                return new DirectoryInfo(downloadsPath)
                    .EnumerateFileSystemInfos()
                    .Where(f => (f.Attributes & FileAttributes.Hidden) == 0)
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Take(MaxFanItems)
                    .ToArray();
            }
            catch
            {
                return Array.Empty<FileSystemInfo>();
            }
        }).ContinueWith(async t =>
        {
            var entries = await t;
            await Application.Current.Dispatcher.InvokeAsync(async () =>
            {
                fanPanel.Children.Clear();
                if (entries.Length == 0)
                {
                    var empty = new TextBlock
                    {
                        Text = "Downloads folder is empty.",
                        FontSize = 12,
                        Opacity = 0.65,
                        Margin = new Thickness(4, 8, 4, 8)
                    };
                    empty.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");
                    fanPanel.Children.Add(empty);
                    return;
                }

                // Subtle macOS fan-out curve: top entries gently fan outward/rotated
                for (int i = 0; i < entries.Length; i++)
                {
                    var entry = entries[i];
                    double fanNorm = entries.Length > 1 ? (double)(entries.Length - 1 - i) / (entries.Length - 1) : 0;
                    double fanOffsetX = Math.Pow(fanNorm, 1.4) * 10.0;
                    double fanAngle = -fanNorm * 1.4;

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

                    string meta = entry is FileInfo fi
                        ? $"{FormatBytes(fi.Length)} · {fi.LastWriteTime:MMM d, h:mm tt}"
                        : $"Folder · {entry.LastWriteTime:MMM d}";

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

                    var itemTransform = new TransformGroup();
                    itemTransform.Children.Add(new RotateTransform(fanAngle));
                    itemTransform.Children.Add(new TranslateTransform(fanOffsetX, 0));

                    var btn = new Button
                    {
                        Content = rowGrid,
                        HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Padding = new Thickness(8, 5, 8, 5),
                        Margin = new Thickness(0, 0, 0, 4),
                        Background = CardBgBrush,
                        BorderThickness = new Thickness(0),
                        Cursor = System.Windows.Input.Cursors.Hand,
                        RenderTransformOrigin = new Point(0.0, 0.5),
                        RenderTransform = itemTransform
                    };

                    string fullPath = entry.FullName;
                    btn.Click += (_, _) =>
                    {
                        OpenPathSafe(fullPath);
                        closePopup();
                    };

                    fanPanel.Children.Add(btn);

                    // Load icon asynchronously from shared cache
                    var icon = await iconCache.GetIconAsync(fullPath, entry.Name, 64);
                    img.Source = icon;
                }
            });
        });

        return root;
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
