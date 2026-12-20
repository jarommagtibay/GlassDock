using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GlassDock.Models;
using GlassDock.Services;
using GlassDock.Views.Controls;
using Microsoft.Win32;

namespace GlassDock.Views.Settings;

/// <summary>
/// Step 6: Minimal Item Edit glass popup with Name, Target, Arguments, Working folder,
/// Run as administrator, Always open a new window, Icon selector (app icon / custom image / glyph set)
/// with live preview, and "Remove from dock" text button at the bottom.
/// </summary>
internal static class ItemEditOverlayBuilder
{
    private static readonly string[] BuiltInGlyphs =
    [
        "\uE713", "\uE8B7", "\uE774", "\uE756", "\uEC4F", "\uE70B",
        "\uE701", "\uE702", "\uE7F4", "\uE767", "\uE823", "\uE896"
    ];

    public static UIElement Build(SettingsWindow host, PinnedAppConfig item)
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
        var title = new TextBlock { Text = "Edit item", VerticalAlignment = VerticalAlignment.Center };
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

        // Scrollable form body
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var form = new StackPanel();

        // Live Icon Preview + Icon Picker controls
        var iconRow = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        iconRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
        iconRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var previewImg = new Image { Width = 44, Height = 44, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(previewImg, BitmapScalingMode.HighQuality);

        var previewBorder = new Border
        {
            Width = 52,
            Height = 52,
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Child = previewImg,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        previewBorder.SetResourceReference(Border.BackgroundProperty, "IconPlateFillBrush");
        previewBorder.SetResourceReference(Border.BorderBrushProperty, "IconPlateBorderBrush");

        void RefreshPreview()
        {
            _ = Task.Run(async () =>
            {
                var src = await host.IconCache.GetItemIconAsync(item.Type, item.TargetPath, item.IconPath, item.CustomIcon, item.Name, 96);
                await previewImg.Dispatcher.InvokeAsync(() => previewImg.Source = src);
            });
        }

        var iconActions = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var iconBtns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };

        var useAppIconBtn = CreateSmallBtn("App icon");
        useAppIconBtn.Click += (_, _) =>
        {
            item.CustomIcon = null;
            RefreshPreview();
            host.NotifyDockLive("Items");
        };

        var chooseImgBtn = CreateSmallBtn("Image...");
        chooseImgBtn.Margin = new Thickness(6, 0, 0, 0);
        chooseImgBtn.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog { Title = "Choose custom icon", Filter = "Images (*.png;*.ico;*.jpg;*.bmp)|*.png;*.ico;*.jpg;*.bmp" };
            if (dlg.ShowDialog() == true)
            {
                item.CustomIcon = dlg.FileName;
                RefreshPreview();
                host.NotifyDockLive("Items");
            }
        };

        iconBtns.Children.Add(useAppIconBtn);
        iconBtns.Children.Add(chooseImgBtn);

        // Compact built-in Fluent glyph picker
        var glyphRow = new WrapPanel();
        foreach (string g in BuiltInGlyphs)
        {
            string glyph = g;
            var gBtn = new Button
            {
                Width = 26,
                Height = 26,
                Margin = new Thickness(0, 0, 4, 4),
                Content = new TextBlock
                {
                    Text = glyph,
                    FontFamily = (FontFamily)Application.Current.Resources["GlassIconFontFamily"],
                    FontSize = 12
                }
            };
            gBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassCircleButtonStyle");
            gBtn.Click += (_, _) =>
            {
                item.CustomIcon = "glyph:" + glyph;
                RefreshPreview();
                host.NotifyDockLive("Items");
            };
            glyphRow.Children.Add(gBtn);
        }

        iconActions.Children.Add(iconBtns);
        iconActions.Children.Add(glyphRow);

        Grid.SetColumn(previewBorder, 0);
        Grid.SetColumn(iconActions, 1);
        iconRow.Children.Add(previewBorder);
        iconRow.Children.Add(iconActions);
        form.Children.Add(iconRow);

        // Text fields (live update on edit)
        var nameBox = CreateField(form, "Name", item.Name);
        nameBox.TextChanged += (_, _) =>
        {
            item.Name = nameBox.Text;
            host.NotifyDockLive("Items");
        };

        var targetBox = CreateFieldWithBrowse(form, "Target", item.TargetPath, () =>
        {
            var dlg = new OpenFileDialog { Title = "Locate target", Filter = "All Files (*.*)|*.*" };
            return dlg.ShowDialog() == true ? dlg.FileName : null;
        });
        targetBox.TextChanged += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(targetBox.Text)) return;
            item.TargetPath = targetBox.Text.Trim();
            item.Type = SettingsService.InferItemType(item.TargetPath, item.IsUwp);
            RefreshPreview();
            host.NotifyDockLive("Items");
        };

        var argsBox = CreateField(form, "Arguments", item.Arguments ?? string.Empty);
        argsBox.TextChanged += (_, _) =>
        {
            item.Arguments = string.IsNullOrWhiteSpace(argsBox.Text) ? null : argsBox.Text;
            host.NotifyDockLive("Items");
        };

        var workDirBox = CreateFieldWithBrowse(form, "Working folder", item.WorkingDirectory ?? string.Empty, () =>
        {
            var dlg = new OpenFolderDialog { Title = "Choose working folder" };
            return dlg.ShowDialog() == true ? dlg.FolderName : null;
        });
        workDirBox.TextChanged += (_, _) =>
        {
            item.WorkingDirectory = string.IsNullOrWhiteSpace(workDirBox.Text) ? null : workDirBox.Text;
            host.NotifyDockLive("Items");
        };

        var adminToggle = new CheckBox { Content = "Run as administrator", IsChecked = item.RunAsAdmin };
        adminToggle.SetResourceReference(FrameworkElement.StyleProperty, "GlassToggleSwitchStyle");
        adminToggle.Click += (_, _) =>
        {
            item.RunAsAdmin = adminToggle.IsChecked == true;
            host.NotifyDockLive("Items");
        };
        form.Children.Add(adminToggle);

        var newWinToggle = new CheckBox { Content = "Always open a new window", IsChecked = item.OpenNewInstance };
        newWinToggle.SetResourceReference(FrameworkElement.StyleProperty, "GlassToggleSwitchStyle");
        newWinToggle.Click += (_, _) =>
        {
            item.OpenNewInstance = newWinToggle.IsChecked == true;
            host.NotifyDockLive("Items");
        };
        form.Children.Add(newWinToggle);

        scroll.Content = form;
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);

        // Footer: "Remove from dock" text button + "Done" button
        var footer = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        var removeBtn = new Button
        {
            Content = "Remove from dock",
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = (Brush)Application.Current.Resources["DangerBrush"],
            FontSize = 12.5,
            FontWeight = FontWeights.Medium,
            Cursor = System.Windows.Input.Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };
        removeBtn.Click += (_, _) =>
        {
            host.CloseOverlay();
            ItemsPageBuilder.RemoveWithUndo(host, item);
        };

        var doneBtn = new Button
        {
            Content = "Done",
            HorizontalAlignment = HorizontalAlignment.Right,
            Padding = new Thickness(16, 6, 16, 6)
        };
        doneBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassPrimaryButtonStyle");
        doneBtn.Click += (_, _) =>
        {
            host.NotifyDockLive("Items", saveNow: true);
            host.InvalidateTab("Items");
            host.RefreshCurrentTab();
            host.CloseOverlay();
        };

        footer.Children.Add(removeBtn);
        footer.Children.Add(doneBtn);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        RefreshPreview();
        panel.Content = root;
        return panel;
    }

    private static Button CreateSmallBtn(string text)
    {
        var btn = new Button { Content = text, FontSize = 11.5, Padding = new Thickness(10, 4, 10, 4) };
        btn.SetResourceReference(FrameworkElement.StyleProperty, "GlassSecondaryButtonStyle");
        return btn;
    }

    private static TextBox CreateField(StackPanel parent, string label, string value)
    {
        var lbl = new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 4) };
        lbl.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");

        var box = new TextBox
        {
            Text = value,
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

    private static TextBox CreateFieldWithBrowse(StackPanel parent, string label, string value, Func<string?> browseAction)
    {
        var lbl = new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 4) };
        lbl.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");
        parent.Children.Add(lbl);

        var row = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var box = new TextBox
        {
            Text = value,
            Padding = new Thickness(10, 6, 10, 6),
            FontSize = 13,
            BorderThickness = new Thickness(1)
        };
        box.SetResourceReference(TextBox.BackgroundProperty, "GlassSubtleFillBrush");
        box.SetResourceReference(TextBox.BorderBrushProperty, "IconPlateBorderBrush");
        box.SetResourceReference(TextBox.ForegroundProperty, "TextPrimaryBrush");
        box.SetResourceReference(TextBox.CaretBrushProperty, "AccentBrush");

        var btn = CreateSmallBtn("Browse...");
        btn.Margin = new Thickness(8, 0, 0, 0);
        btn.Click += (_, _) =>
        {
            if (browseAction() is { } picked) box.Text = picked;
        };

        Grid.SetColumn(box, 0);
        Grid.SetColumn(btn, 1);
        row.Children.Add(box);
        row.Children.Add(btn);
        parent.Children.Add(row);
        return box;
    }
}
