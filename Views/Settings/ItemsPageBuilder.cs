using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using GlassDock.Models;
using GlassDock.Services;
using Microsoft.Win32;

namespace GlassDock.Views.Settings;

/// <summary>
/// Section 1: Items page — search, "Add item" button, 52px rows with drag handle reorder,
/// type caption, missing-target warning + Locate, Show in dock toggle, "..." menu (Edit/Duplicate/Remove),
/// 5-second Undo toast, and calm empty state.
/// </summary>
internal static class ItemsPageBuilder
{
    private const string RowDragFormat = "GlassDock.Settings.ItemRow";

    public static string? HighlightItemId { get; set; }

    public static UIElement Build(SettingsWindow host)
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Optional welcome row
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Header
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Search
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // List

        if (host.ShowWelcomeBanner)
        {
            var welcome = new Border
            {
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 12)
            };
            welcome.SetResourceReference(Border.BackgroundProperty, "AccentSubtleBrush");

            var wStack = new StackPanel();
            var wGrid = new Grid();
            wGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            wGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var wText = new TextBlock
            {
                Text = "Add the apps you want in your dock",
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center
            };
            wText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

            var dismissBtn = new Button
            {
                Content = "Got it",
                Padding = new Thickness(10, 3, 10, 3),
                FontSize = 11.5
            };
            dismissBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassSecondaryButtonStyle");
            dismissBtn.Click += (_, _) =>
            {
                host.ShowWelcomeBanner = false;
                welcome.Visibility = Visibility.Collapsed;
            };

            Grid.SetColumn(wText, 0);
            Grid.SetColumn(dismissBtn, 1);
            wGrid.Children.Add(wText);
            wGrid.Children.Add(dismissBtn);

            var beh = host.SettingsService.Current.Behavior;
            var replaceToggle = new CheckBox
            {
                Content = "Replace Windows taskbar",
                IsChecked = beh.HideWindowsTaskbar && beh.ReserveScreenSpace,
                Margin = new Thickness(0, 8, 0, 0)
            };
            replaceToggle.SetResourceReference(FrameworkElement.StyleProperty, "GlassToggleSwitchStyle");
            replaceToggle.Click += (_, _) =>
            {
                bool on = replaceToggle.IsChecked == true;
                beh.HideWindowsTaskbar = on;
                beh.ReserveScreenSpace = on;
                if (on) beh.AutoHide = false;
                host.NotifyDockLive("Dock", saveNow: true);
                host.InvalidateTab("Dock");
            };

            wStack.Children.Add(wGrid);
            wStack.Children.Add(replaceToggle);
            welcome.Child = wStack;
            Grid.SetRow(welcome, 0);
            root.Children.Add(welcome);
        }

        // Header: "Dock items" + "Add item" button
        var headerGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var title = new TextBlock { Text = "Dock items", VerticalAlignment = VerticalAlignment.Center };
        title.SetResourceReference(FrameworkElement.StyleProperty, "GlassTitleTextStyle");

        var addBtn = new Button { Content = "Add item", Padding = new Thickness(14, 7, 14, 7) };
        addBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassPrimaryButtonStyle");
        System.Windows.Automation.AutomationProperties.SetName(addBtn, "Add item to dock");
        addBtn.Click += (_, _) => host.OpenAddItemSheet();

        Grid.SetColumn(title, 0);
        Grid.SetColumn(addBtn, 1);
        headerGrid.Children.Add(title);
        headerGrid.Children.Add(addBtn);
        Grid.SetRow(headerGrid, 1);
        root.Children.Add(headerGrid);

        // Small quiet search box
        var searchBorder = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 0, 0, 12)
        };
        searchBorder.SetResourceReference(Border.BackgroundProperty, "GlassSubtleFillBrush");

        var searchGrid = new Grid();
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var searchIcon = new TextBlock
        {
            Text = "\uE721",
            FontFamily = (FontFamily)Application.Current.Resources["GlassIconFontFamily"],
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        searchIcon.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        var searchBox = new TextBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            FontSize = 13,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        searchBox.SetResourceReference(TextBox.ForegroundProperty, "TextPrimaryBrush");
        searchBox.SetResourceReference(TextBox.CaretBrushProperty, "AccentBrush");
        System.Windows.Automation.AutomationProperties.SetName(searchBox, "Filter dock items");

        var placeholder = new TextBlock
        {
            Text = "Search items or drop files here...",
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        placeholder.SetResourceReference(TextBlock.ForegroundProperty, "TextDisabledBrush");

        Grid.SetColumn(searchIcon, 0);
        Grid.SetColumn(searchBox, 1);
        Grid.SetColumn(placeholder, 1);
        searchGrid.Children.Add(searchIcon);
        searchGrid.Children.Add(searchBox);
        searchGrid.Children.Add(placeholder);
        searchBorder.Child = searchGrid;
        Grid.SetRow(searchBorder, 2);
        root.Children.Add(searchBorder);

        // Scrollable items list (never more than ~7-8 rows visible without smooth thin scrollbar)
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var listPanel = new StackPanel();
        scroll.Content = listPanel;
        Grid.SetRow(scroll, 3);
        root.Children.Add(scroll);

        void RenderRows()
        {
            listPanel.Children.Clear();
            string filter = searchBox.Text.Trim();
            placeholder.Visibility = string.IsNullOrEmpty(filter) ? Visibility.Visible : Visibility.Collapsed;

            var items = host.SettingsService.Current.PinnedApps;
            var filtered = string.IsNullOrEmpty(filter)
                ? items
                : items.Where(x => x.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                                || x.TargetPath.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();

            if (items.Count == 0)
            {
                // Calm empty state
                var emptyStack = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 72, 0, 0)
                };
                var emptyTitle = new TextBlock
                {
                    Text = "Nothing here yet",
                    FontSize = 15,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 12)
                };
                emptyTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

                var emptyBtn = new Button { Content = "Add an app" };
                emptyBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassPrimaryButtonStyle");
                emptyBtn.Click += (_, _) => host.OpenAddItemSheet();

                emptyStack.Children.Add(emptyTitle);
                emptyStack.Children.Add(emptyBtn);
                listPanel.Children.Add(emptyStack);
                return;
            }

            if (filtered.Count == 0)
            {
                var none = new TextBlock
                {
                    Text = "No matching items",
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 48, 0, 0)
                };
                none.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");
                listPanel.Children.Add(none);
                return;
            }

            foreach (var item in filtered)
            {
                listPanel.Children.Add(CreateItemRow(host, item, RenderRows));
            }

            HighlightItemId = null;
        }

        searchBox.TextChanged += (_, _) => RenderRows();
        RenderRows();

        return root;
    }

    private static UIElement CreateItemRow(SettingsWindow host, PinnedAppConfig item, Action rerender)
    {
        bool isMissing = !RunningAppsService.ValidateTargetExists(item.Type, item.TargetPath);
        bool isHighlighted = string.Equals(HighlightItemId, item.Id, StringComparison.OrdinalIgnoreCase);

        var rowBorder = new Border
        {
            Height = 52,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(0, 0, 0, 6),
            AllowDrop = true,
            Cursor = Cursors.Hand
        };
        rowBorder.SetResourceReference(Border.BackgroundProperty, isHighlighted ? "AccentSubtleBrush" : "GlassSubtleFillBrush");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) }); // Drag handle
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) }); // Icon
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Name + Type
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Locate if missing
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Show toggle
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // "..." menu

        // 1. Drag handle
        var handle = new TextBlock
        {
            Text = "\uE700",
            FontFamily = (FontFamily)Application.Current.Resources["GlassIconFontFamily"],
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            Cursor = Cursors.SizeAll,
            ToolTip = "Drag to reorder"
        };
        handle.SetResourceReference(TextBlock.ForegroundProperty, "TextDisabledBrush");
        Point dragStart = default;
        handle.PreviewMouseLeftButtonDown += (_, e) => dragStart = e.GetPosition(rowBorder);
        handle.MouseMove += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                var cur = e.GetPosition(rowBorder);
                if (Math.Abs(cur.Y - dragStart.Y) > 4 || Math.Abs(cur.X - dragStart.X) > 4)
                {
                    DragDrop.DoDragDrop(rowBorder, new DataObject(RowDragFormat, item), DragDropEffects.Move);
                }
            }
        };

        // 2. Icon + missing warning dot
        var iconHost = new Grid { Width = 32, Height = 32, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        var img = new Image { Width = 30, Height = 30, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        iconHost.Children.Add(img);

        if (isMissing)
        {
            var warnDot = new Ellipse
            {
                Width = 9,
                Height = 9,
                Fill = (Brush)Application.Current.Resources["WarningBrush"],
                Stroke = Brushes.Black,
                StrokeThickness = 1,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                ToolTip = "Can't find this app"
            };
            iconHost.Children.Add(warnDot);
        }

        _ = LoadIconIntoAsync(host.IconCache, item, img);

        // 3. Name + quiet type caption
        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0) };
        var nameBlock = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(item.Name) ? "Untitled" : item.Name,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        nameBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        string caption = isMissing ? "Can't find this app" : item.Type switch
        {
            DockItemType.StoreApp => "Store app",
            DockItemType.Folder => "Folder",
            DockItemType.File => "File",
            DockItemType.Website => "Website",
            DockItemType.ShellTarget => "Windows setting",
            _ => "App"
        };

        var captionBlock = new TextBlock { Text = caption, Margin = new Thickness(0, 1, 0, 0) };
        if (isMissing) captionBlock.Foreground = (Brush)Application.Current.Resources["WarningBrush"];
        else captionBlock.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");
        captionBlock.FontSize = 11;

        textStack.Children.Add(nameBlock);
        textStack.Children.Add(captionBlock);

        // 4. Locate button when target is missing
        if (isMissing)
        {
            var locateBtn = new Button
            {
                Content = "Locate...",
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            locateBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassSecondaryButtonStyle");
            locateBtn.Click += (_, e) =>
            {
                e.Handled = true;
                var dlg = new OpenFileDialog { Title = $"Locate {item.Name}", Filter = "All Files (*.*)|*.*" };
                if (dlg.ShowDialog() == true)
                {
                    item.TargetPath = dlg.FileName;
                    item.Type = SettingsService.InferItemType(dlg.FileName);
                    host.NotifyDockLive("Items", saveNow: true);
                    rerender();
                }
            };
            Grid.SetColumn(locateBtn, 3);
            grid.Children.Add(locateBtn);
        }

        // 5. Show in dock toggle
        var toggle = new CheckBox
        {
            IsChecked = item.Visible,
            Margin = new Thickness(4, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Show in dock"
        };
        toggle.SetResourceReference(FrameworkElement.StyleProperty, "GlassToggleSwitchStyle");
        System.Windows.Automation.AutomationProperties.SetName(toggle, $"Show {item.Name} in dock");
        toggle.Click += (_, e) =>
        {
            e.Handled = true;
            item.Visible = toggle.IsChecked == true;
            host.NotifyDockLive("Items");
        };

        // 6. "..." context menu button (Edit, Duplicate, Remove)
        var moreBtn = new Button
        {
            Width = 30,
            Height = 30,
            VerticalAlignment = VerticalAlignment.Center,
            Content = new TextBlock
            {
                Text = "\uE712",
                FontFamily = (FontFamily)Application.Current.Resources["GlassIconFontFamily"],
                FontSize = 14
            }
        };
        moreBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassCircleButtonStyle");
        System.Windows.Automation.AutomationProperties.SetName(moreBtn, $"Actions for {item.Name}");
        moreBtn.Click += (_, e) =>
        {
            e.Handled = true;
            var menu = new ContextMenu { Style = (Style)Application.Current.Resources["GlassContextMenuStyle"] };
            var itemStyle = (Style)Application.Current.Resources["GlassMenuItemStyle"];

            var editMi = new MenuItem { Header = "Edit", Style = itemStyle };
            editMi.Click += (_, _) => host.OpenItemEditOverlay(item);
            menu.Items.Add(editMi);

            var dupMi = new MenuItem { Header = "Duplicate", Style = itemStyle };
            dupMi.Click += (_, _) =>
            {
                var list = host.SettingsService.Current.PinnedApps;
                int idx = list.IndexOf(item);
                var clone = new PinnedAppConfig
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Type = item.Type,
                    Name = item.Name + " Copy",
                    TargetPath = item.TargetPath,
                    Arguments = item.Arguments,
                    WorkingDirectory = item.WorkingDirectory,
                    IconPath = item.IconPath,
                    CustomIcon = item.CustomIcon,
                    RunAsAdmin = item.RunAsAdmin,
                    OpenNewInstance = item.OpenNewInstance,
                    Visible = item.Visible,
                    Source = "user",
                    IsUwp = item.IsUwp
                };
                list.Insert(idx >= 0 ? idx + 1 : list.Count, clone);
                host.NotifyDockLive("Items", saveNow: true);
                rerender();
            };
            menu.Items.Add(dupMi);

            var remMi = new MenuItem { Header = "Remove", Style = itemStyle };
            remMi.Click += (_, _) => RemoveWithUndo(host, item, rerender);
            menu.Items.Add(remMi);

            menu.PlacementTarget = moreBtn;
            menu.IsOpen = true;
        };

        Grid.SetColumn(handle, 0);
        Grid.SetColumn(iconHost, 1);
        Grid.SetColumn(textStack, 2);
        Grid.SetColumn(toggle, 4);
        Grid.SetColumn(moreBtn, 5);

        grid.Children.Add(handle);
        grid.Children.Add(iconHost);
        grid.Children.Add(textStack);
        grid.Children.Add(toggle);
        grid.Children.Add(moreBtn);

        rowBorder.Child = grid;

        // Clicking row opens Edit popup
        rowBorder.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is FrameworkElement fe && (fe is Button || fe is CheckBox)) return;
            host.OpenItemEditOverlay(item);
        };

        // Live drag-and-drop reorder
        rowBorder.DragOver += (_, e) =>
        {
            if (e.Data.GetDataPresent(RowDragFormat))
            {
                e.Effects = DragDropEffects.Move;
                e.Handled = true;
            }
        };

        rowBorder.Drop += (_, e) =>
        {
            if (e.Data.GetDataPresent(RowDragFormat) && e.Data.GetData(RowDragFormat) is PinnedAppConfig dragged && !ReferenceEquals(dragged, item))
            {
                var list = host.SettingsService.Current.PinnedApps;
                int oldIdx = list.IndexOf(dragged);
                int newIdx = list.IndexOf(item);
                if (oldIdx >= 0 && newIdx >= 0)
                {
                    list.RemoveAt(oldIdx);
                    list.Insert(newIdx, dragged);
                    host.NotifyDockLive("Items", saveNow: true);
                    rerender();
                }
                e.Handled = true;
            }
        };

        return rowBorder;
    }

    public static void RemoveWithUndo(SettingsWindow host, PinnedAppConfig item, Action? afterRemove = null)
    {
        var list = host.SettingsService.Current.PinnedApps;
        int removedIndex = list.IndexOf(item);
        if (removedIndex < 0) return;

        list.RemoveAt(removedIndex);
        host.NotifyDockLive("Items", saveNow: true);

        if (afterRemove is not null) afterRemove();
        else host.RefreshCurrentTab();

        host.ShowUndoToast($"Removed \"{item.Name}\"", () =>
        {
            int insertAt = Math.Clamp(removedIndex, 0, list.Count);
            list.Insert(insertAt, item);
            host.NotifyDockLive("Items", saveNow: true);
            host.InvalidateTab("Items");
            host.RefreshCurrentTab();
        });
    }

    private static async Task LoadIconIntoAsync(IconCacheService cache, PinnedAppConfig item, Image target)
    {
        try
        {
            var icon = await cache.GetItemIconAsync(item.Type, item.TargetPath, item.IconPath, item.CustomIcon, item.Name, 64);
            await target.Dispatcher.InvokeAsync(() => target.Source = icon);
        }
        catch
        {
            // Ignore.
        }
    }
}
