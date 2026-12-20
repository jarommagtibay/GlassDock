using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GlassDock.Models;
using GlassDock.Services;

namespace GlassDock.Views;

/// <summary>
/// Windows 11-style "Show Hidden Icons" grid flyout in GlassDock's neutral glass:
/// - 5 icons per row, 36x36 cells, 8px gaps, wrapping cleanly to more rows
/// - Hover shows neutral plate + GlassToolTipStyle tooltip
/// - Elevated app icons shown dimmed with "Runs as administrator" tooltip
/// - Refreshes ONLY when opened (zero polling)
/// </summary>
public static class TrayIconsPopupBuilder
{
    private const int Columns = 5;
    private const double CellSize = 36.0;
    private const double CellGap = 8.0;

    public static UIElement CreateView(
        DockConfig config,
        IconCacheService iconCache,
        Action closePopup,
        Action<TrayEnumerationResult>? onEnumerated = null)
    {
        bool quickSettingsOn = config.EnabledWidgets.Any(w => w.Equals("quicksettings", StringComparison.OrdinalIgnoreCase));

        var root = new StackPanel { MinWidth = (Columns * (CellSize + CellGap)) };

        var gridHost = new WrapPanel
        {
            MaxWidth = Columns * (CellSize + CellGap),
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left
        };

        var loading = new TextBlock
        {
            Text = "Loading...",
            FontSize = 11.5,
            Margin = new Thickness(6, 8, 6, 8),
            Opacity = 0.7
        };
        loading.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        gridHost.Children.Add(loading);

        root.Children.Add(gridHost);

        async Task PopulateAsync()
        {
            var result = await SystemTrayEnumerationService.EnumerateAsync(iconCache, includeSystemStatusIcons: !quickSettingsOn);
            onEnumerated?.Invoke(result);

            gridHost.Children.Clear();

            var prefs = config.Behavior.TrayIconPreferences;
            var flyoutItems = result.Items
                .Where(it => SystemTrayEnumerationService.ResolveVisibility(it, prefs) == TrayIconVisibility.KeepInFlyout)
                .ToList();

            // If every discovered icon is pinned to the bar (none left for flyout), show all non-hidden icons in the flyout too
            if (flyoutItems.Count == 0 && result.Items.Count > 0)
            {
                flyoutItems = result.Items
                    .Where(it => SystemTrayEnumerationService.ResolveVisibility(it, prefs) != TrayIconVisibility.Hide)
                    .ToList();
            }

            if (flyoutItems.Count == 0)
            {
                var emptyStack = new StackPanel { Width = 248, Margin = new Thickness(4) };
                var emptyText = new TextBlock
                {
                    Text = "Tray icons aren't available on this Windows build",
                    FontSize = 12.5,
                    FontWeight = FontWeights.Medium,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 4)
                };
                emptyText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                emptyStack.Children.Add(emptyText);

                var hintText = new TextBlock
                {
                    Text = "Turn off 'Hide Windows taskbar' in Settings > Dock to bring back the native Windows tray.",
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap
                };
                hintText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                emptyStack.Children.Add(hintText);

                gridHost.Children.Add(emptyStack);
                return;
            }

            foreach (var item in flyoutItems)
            {
                gridHost.Children.Add(BuildGridCell(item, closePopup));
            }
        }

        _ = PopulateAsync();
        return root;
    }

    private static Border BuildGridCell(TrayIconItem item, Action closePopup)
    {
        var hoverBg = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
        hoverBg.Freeze();
        var hoverBorder = new SolidColorBrush(Color.FromArgb(0x47, 0xFF, 0xFF, 0xFF));
        hoverBorder.Freeze();

        var tip = new ToolTip { Content = item.DisplayTooltip };
        tip.SetResourceReference(FrameworkElement.StyleProperty, "GlassToolTipStyle");

        var cell = new Border
        {
            Width = CellSize,
            Height = CellSize,
            Margin = new Thickness(CellGap / 2.0),
            CornerRadius = new CornerRadius(9),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Opacity = item.DisplayOpacity,
            ToolTip = tip
        };

        cell.MouseEnter += (_, _) =>
        {
            cell.Background = hoverBg;
            cell.BorderBrush = hoverBorder;
        };
        cell.MouseLeave += (_, _) =>
        {
            cell.Background = Brushes.Transparent;
            cell.BorderBrush = Brushes.Transparent;
        };

        if (item.Icon is not null)
        {
            var img = new Image
            {
                Source = item.Icon,
                Width = 20,
                Height = 20,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            cell.Child = img;
        }
        else
        {
            var glyph = new TextBlock
            {
                Text = item.GlyphFallback,
                FontSize = 16,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            glyph.SetResourceReference(TextBlock.FontFamilyProperty, "GlassIconFontFamily");
            glyph.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            cell.Child = glyph;
        }

        cell.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            closePopup();
            SystemTrayEnumerationService.ForwardLeftClick(item);
        };

        cell.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            closePopup();
            SystemTrayEnumerationService.ForwardRightClick(item);
        };

        return cell;
    }
}
