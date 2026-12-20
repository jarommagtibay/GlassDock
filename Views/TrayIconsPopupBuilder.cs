using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GlassDock.Services;

namespace GlassDock.Views;

/// <summary>
/// Builds the neutral glass System Tray popup shown from the dock's Tray chevron button.
/// Refreshes strictly on open (and manual refresh button) — zero background polling.
/// </summary>
public static class TrayIconsPopupBuilder
{
    public static UIElement CreateView(IconCacheService iconCache, Action closePopup)
    {
        var root = new StackPanel { Width = 304 };

        var listHost = new StackPanel();
        var loading = new TextBlock
        {
            Text = "Reading system tray...",
            FontSize = 12,
            Margin = new Thickness(4, 8, 4, 8),
            Opacity = 0.7
        };
        loading.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        listHost.Children.Add(loading);

        var scroll = new ScrollViewer
        {
            MaxHeight = 290,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = listHost
        };
        scroll.SetResourceReference(FrameworkElement.StyleProperty, "GlassScrollViewerStyle");
        root.Children.Add(scroll);

        var footerNote = new TextBlock
        {
            Text = "Icons of administrator apps cannot be clicked unless GlassDock runs as administrator.",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, 10, 4, 2),
            Opacity = 0.72
        };
        footerNote.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        root.Children.Add(footerNote);

        async Task PopulateAsync()
        {
            var result = await SystemTrayEnumerationService.EnumerateAsync(iconCache);
            listHost.Children.Clear();

            if (result.Items.Count == 0)
            {
                var emptyText = new TextBlock
                {
                    Text = "Tray icons aren't available on this Windows build.",
                    FontSize = 13,
                    FontWeight = FontWeights.Medium,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(4, 8, 4, 4)
                };
                emptyText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                listHost.Children.Add(emptyText);

                var hintText = new TextBlock
                {
                    Text = "Turn off 'Hide Windows taskbar' in Settings > Dock to access the native Windows system tray.",
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(4, 0, 4, 8)
                };
                hintText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                listHost.Children.Add(hintText);
            }
            else
            {
                foreach (var item in result.Items)
                {
                    listHost.Children.Add(BuildTrayRow(item, closePopup));
                }
            }

            if (result.OverflowChevron is not null)
            {
                var ovBtn = new Button
                {
                    Content = "Open Windows hidden icons",
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(4, 8, 4, 2),
                    Padding = new Thickness(12, 6, 12, 6)
                };
                ovBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassPillButtonStyle");
                ovBtn.Click += (_, _) =>
                {
                    closePopup();
                    SystemTrayEnumerationService.InvokeOverflowChevron(result.OverflowChevron);
                };
                listHost.Children.Add(ovBtn);
            }

            footerNote.Text = result.MethodUsed == "UIAutomation"
                ? "Windows 11 XAML tray (UI Automation): left-click activates icons. Turn off 'Hide Windows taskbar' for full native overflow & right-click menus."
                : "Left-click or right-click an icon to interact. Icons of elevated apps require running GlassDock as administrator.";
        }

        _ = PopulateAsync();
        return root;
    }

    private static Border BuildTrayRow(TrayIconItem item, Action closePopup)
    {
        var row = new Border
        {
            Height = 44,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 2, 0, 2),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = string.IsNullOrWhiteSpace(item.Tooltip) ? item.Title : item.Tooltip
        };

        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "GlassHoverFillBrush");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        if (item.Icon is not null)
        {
            var img = new Image
            {
                Source = item.Icon,
                Width = 20,
                Height = 20,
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
                Text = "\uE71D",
                FontSize = 15,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            glyph.SetResourceReference(TextBlock.FontFamilyProperty, "GlassIconFontFamily");
            glyph.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            Grid.SetColumn(glyph, 0);
            grid.Children.Add(glyph);
        }

        var title = new TextBlock
        {
            Text = item.Title,
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        Grid.SetColumn(title, 1);
        grid.Children.Add(title);

        row.Child = grid;

        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            closePopup();
            SystemTrayEnumerationService.ForwardLeftClick(item);
        };

        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            closePopup();
            SystemTrayEnumerationService.ForwardRightClick(item);
        };

        return row;
    }
}
