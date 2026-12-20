using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GlassDock.Models;
using GlassDock.Services;
using GlassDock.Views.Controls;
using Microsoft.Win32;

namespace GlassDock.Views.Settings;

/// <summary>
/// Step 5: Sliding glass "Add item" sheet with 3 quiet tabs:
/// 1) Installed apps (auto-focused search, Start Menu + Store UWP, multi-select Add -> Checkmark)
/// 2) Windows shortcuts (16 one-click presets)
/// 3) Custom (Browse .exe/file, Choose folder, Website URL with favicon, Name/Target/Args/Admin form)
/// </summary>
internal static class AddItemSheetBuilder
{
    public static UIElement Build(SettingsWindow host)
    {
        var panel = new GlassPanel
        {
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(18),
            MaxHeight = 452
        };

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Sheet header
        var header = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        var title = new TextBlock { Text = "Add item", VerticalAlignment = VerticalAlignment.Center };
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

        // 3-tab Segmented Control
        var segBorder = new Border
        {
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(3),
            Margin = new Thickness(0, 0, 0, 12),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        segBorder.SetResourceReference(Border.BackgroundProperty, "GlassSubtleFillBrush");

        var segStack = new StackPanel { Orientation = Orientation.Horizontal };
        var tabApps = CreateSegRadio("Installed apps", isChecked: true);
        var tabWin = CreateSegRadio("Windows shortcuts", isChecked: false);
        var tabCustom = CreateSegRadio("Custom", isChecked: false);
        segStack.Children.Add(tabApps);
        segStack.Children.Add(tabWin);
        segStack.Children.Add(tabCustom);
        segBorder.Child = segStack;
        Grid.SetRow(segBorder, 1);
        root.Children.Add(segBorder);

        var contentHost = new ContentPresenter();
        Grid.SetRow(contentHost, 2);
        root.Children.Add(contentHost);

        UIElement? appsTab = null;
        UIElement? winTab = null;
        UIElement? customTab = null;

        void ShowTab()
        {
            if (tabApps.IsChecked == true)
            {
                appsTab ??= BuildInstalledAppsTab(host);
                contentHost.Content = appsTab;
            }
            else if (tabWin.IsChecked == true)
            {
                winTab ??= BuildWindowsShortcutsTab(host);
                contentHost.Content = winTab;
            }
            else
            {
                customTab ??= BuildCustomTab(host);
                contentHost.Content = customTab;
            }
        }

        tabApps.Checked += (_, _) => ShowTab();
        tabWin.Checked += (_, _) => ShowTab();
        tabCustom.Checked += (_, _) => ShowTab();
        ShowTab();

        panel.Content = root;
        return panel;
    }

    private static UIElement BuildInstalledAppsTab(SettingsWindow host)
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var searchBorder = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 0, 0, 10)
        };
        searchBorder.SetResourceReference(Border.BackgroundProperty, "GlassSubtleFillBrush");

        var searchBox = new TextBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            FontSize = 13
        };
        searchBox.SetResourceReference(TextBox.ForegroundProperty, "TextPrimaryBrush");
        searchBox.SetResourceReference(TextBox.CaretBrushProperty, "AccentBrush");
        searchBox.Loaded += (_, _) => searchBox.Focus();
        searchBorder.Child = searchBox;
        Grid.SetRow(searchBorder, 0);
        grid.Children.Add(searchBorder);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var listPanel = new StackPanel();
        scroll.Content = listPanel;
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);

        var loading = new TextBlock { Text = "Loading installed apps...", Margin = new Thickness(4, 12, 4, 12) };
        loading.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");
        listPanel.Children.Add(loading);

        IReadOnlyList<DiscoveredAppEntry>? allApps = null;

        void RenderFiltered()
        {
            if (allApps is null) return;
            listPanel.Children.Clear();
            string q = searchBox.Text.Trim();
            var matches = string.IsNullOrEmpty(q)
                ? allApps.Take(60)
                : allApps.Where(a => a.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(60);

            foreach (var app in matches)
            {
                listPanel.Children.Add(CreateAddableRow(host, app));
            }
        }

        searchBox.TextChanged += (_, _) => RenderFiltered();

        _ = Task.Run(async () =>
        {
            var found = await InstalledAppsService.GetInstalledAppsAsync().ConfigureAwait(false);
            await host.Dispatcher.InvokeAsync(() =>
            {
                allApps = found;
                RenderFiltered();
            });
        });

        return grid;
    }

    private static UIElement BuildWindowsShortcutsTab(SettingsWindow host)
    {
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var panel = new StackPanel();
        foreach (var preset in InstalledAppsService.GetWindowsShortcuts())
        {
            panel.Children.Add(CreateAddableRow(host, preset));
        }
        scroll.Content = panel;
        return scroll;
    }

    private static UIElement BuildCustomTab(SettingsWindow host)
    {
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var stack = new StackPanel();

        // Quick picker buttons
        var pickers = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        var browseFileBtn = CreateSecondaryBtn("Browse .exe or file...");
        var browseFolderBtn = CreateSecondaryBtn("Choose a folder...");
        browseFolderBtn.Margin = new Thickness(8, 0, 8, 0);
        var websiteBtn = CreateSecondaryBtn("Website URL");

        pickers.Children.Add(browseFileBtn);
        pickers.Children.Add(browseFolderBtn);
        pickers.Children.Add(websiteBtn);
        stack.Children.Add(pickers);

        var nameBox = CreateField(stack, "Name");
        var targetBox = CreateField(stack, "Target (path, folder, or https:// URL)");
        var argsBox = CreateField(stack, "Arguments (optional)");

        var adminToggle = new CheckBox { Content = "Run as administrator", Margin = new Thickness(0, 4, 0, 12) };
        adminToggle.SetResourceReference(FrameworkElement.StyleProperty, "GlassToggleSwitchStyle");
        stack.Children.Add(adminToggle);

        DockItemType chosenType = DockItemType.ClassicApp;

        browseFileBtn.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog { Title = "Select an application or file", Filter = "Apps & Shortcuts (*.exe;*.lnk)|*.exe;*.lnk|All Files (*.*)|*.*" };
            if (dlg.ShowDialog() == true)
            {
                targetBox.Text = dlg.FileName;
                chosenType = SettingsService.InferItemType(dlg.FileName);
                if (string.IsNullOrWhiteSpace(nameBox.Text))
                    nameBox.Text = Path.GetFileNameWithoutExtension(dlg.FileName);
            }
        };

        browseFolderBtn.Click += (_, _) =>
        {
            var dlg = new OpenFolderDialog { Title = "Choose a folder to add to GlassDock" };
            if (dlg.ShowDialog() == true)
            {
                targetBox.Text = dlg.FolderName;
                chosenType = DockItemType.Folder;
                if (string.IsNullOrWhiteSpace(nameBox.Text))
                    nameBox.Text = new DirectoryInfo(dlg.FolderName).Name;
            }
        };

        websiteBtn.Click += (_, _) =>
        {
            chosenType = DockItemType.Website;
            if (string.IsNullOrWhiteSpace(targetBox.Text)) targetBox.Text = "https://";
            targetBox.Focus();
            targetBox.CaretIndex = targetBox.Text.Length;
        };

        var addBtn = new Button { Content = "Add to Dock", HorizontalAlignment = HorizontalAlignment.Right };
        addBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassPrimaryButtonStyle");
        addBtn.Click += (_, _) =>
        {
            string target = targetBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(target)) return;

            var inferred = SettingsService.InferItemType(target);
            var finalType = chosenType == DockItemType.Website && target.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? DockItemType.Website
                : inferred;

            string name = nameBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                name = finalType == DockItemType.Website && Uri.TryCreate(target, UriKind.Absolute, out var u)
                    ? u.Host
                    : Path.GetFileNameWithoutExtension(target);
            }

            if (TryAddOrHighlightDuplicate(host, new PinnedAppConfig
            {
                Id = Guid.NewGuid().ToString("N"),
                Type = finalType,
                Name = string.IsNullOrWhiteSpace(name) ? target : name,
                TargetPath = target,
                Arguments = string.IsNullOrWhiteSpace(argsBox.Text) ? null : argsBox.Text.Trim(),
                RunAsAdmin = adminToggle.IsChecked == true,
                Visible = true,
                Source = "user"
            }))
            {
                host.CloseOverlay();
            }
        };
        stack.Children.Add(addBtn);

        scroll.Content = stack;
        return scroll;
    }

    private static UIElement CreateAddableRow(SettingsWindow host, DiscoveredAppEntry entry)
    {
        bool alreadyAdded = host.SettingsService.Current.PinnedApps
            .Any(p => p.TargetPath.Equals(entry.TargetPath, StringComparison.OrdinalIgnoreCase));

        var border = new Border
        {
            Height = 46,
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(10, 0, 10, 0),
            Margin = new Thickness(0, 0, 0, 5)
        };
        border.SetResourceReference(Border.BackgroundProperty, "GlassSubtleFillBrush");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var img = new Image { Width = 26, Height = 26, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        _ = LoadDiscoveredIconAsync(host.IconCache, entry, img);

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var nameBlock = new TextBlock { Text = entry.Name, FontSize = 13, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis };
        nameBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        textStack.Children.Add(nameBlock);

        var addBtn = new Button
        {
            Content = alreadyAdded ? "✓" : "Add",
            MinWidth = 54,
            Padding = new Thickness(12, 5, 12, 5),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        addBtn.SetResourceReference(FrameworkElement.StyleProperty, alreadyAdded ? "GlassSecondaryButtonStyle" : "GlassPrimaryButtonStyle");
        addBtn.Click += (_, _) =>
        {
            var cfg = new PinnedAppConfig
            {
                Id = Guid.NewGuid().ToString("N"),
                Type = entry.Type,
                Name = entry.Name,
                TargetPath = entry.TargetPath,
                CustomIcon = entry.CustomGlyph,
                IsUwp = entry.Type == DockItemType.StoreApp,
                Visible = true,
                Source = "user"
            };

            if (TryAddOrHighlightDuplicate(host, cfg))
            {
                addBtn.Content = "✓";
                addBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassSecondaryButtonStyle");
            }
            else
            {
                host.CloseOverlay();
            }
        };

        Grid.SetColumn(img, 0);
        Grid.SetColumn(textStack, 1);
        Grid.SetColumn(addBtn, 2);
        grid.Children.Add(img);
        grid.Children.Add(textStack);
        grid.Children.Add(addBtn);

        border.Child = grid;
        return border;
    }

    private static bool TryAddOrHighlightDuplicate(SettingsWindow host, PinnedAppConfig newItem)
    {
        var existing = host.SettingsService.Current.PinnedApps
            .FirstOrDefault(p => p.TargetPath.Equals(newItem.TargetPath, StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
        {
            ItemsPageBuilder.HighlightItemId = existing.Id;
            host.InvalidateTab("Items");
            host.RefreshCurrentTab();
            return false;
        }

        host.SettingsService.Current.PinnedApps.Add(newItem);
        host.NotifyDockLive("Items", saveNow: true);
        host.InvalidateTab("Items");
        host.RefreshCurrentTab();
        return true;
    }

    private static async Task LoadDiscoveredIconAsync(IconCacheService cache, DiscoveredAppEntry entry, Image target)
    {
        try
        {
            var icon = await cache.GetItemIconAsync(entry.Type, entry.TargetPath, null, entry.CustomGlyph, entry.Name, 64);
            await target.Dispatcher.InvokeAsync(() => target.Source = icon);
        }
        catch
        {
            // Ignore.
        }
    }

    private static RadioButton CreateSegRadio(string text, bool isChecked)
    {
        var rb = new RadioButton { Content = text, IsChecked = isChecked, GroupName = "AddSheetTabs" };
        rb.SetResourceReference(FrameworkElement.StyleProperty, "GlassSegmentItemStyle");
        return rb;
    }

    private static Button CreateSecondaryBtn(string text)
    {
        var b = new Button { Content = text, FontSize = 12, Padding = new Thickness(11, 6, 11, 6) };
        b.SetResourceReference(FrameworkElement.StyleProperty, "GlassSecondaryButtonStyle");
        return b;
    }

    private static TextBox CreateField(StackPanel parent, string label)
    {
        var lbl = new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 4) };
        lbl.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");

        var box = new TextBox
        {
            Padding = new Thickness(10, 6, 10, 6),
            FontSize = 13,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 10)
        };
        box.SetResourceReference(TextBox.BackgroundProperty, "GlassSubtleFillBrush");
        box.SetResourceReference(TextBox.BorderBrushProperty, "IconPlateBorderBrush");
        box.SetResourceReference(TextBox.ForegroundProperty, "TextPrimaryBrush");
        box.SetResourceReference(TextBox.CaretBrushProperty, "AccentBrush");

        parent.Children.Add(lbl);
        parent.Children.Add(box);
        return box;
    }
}
