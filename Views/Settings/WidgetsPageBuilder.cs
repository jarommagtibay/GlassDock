using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GlassDock.Services;

namespace GlassDock.Views.Settings;

/// <summary>
/// Section 4: Widgets page — drag handle to reorder, on/off toggle, and expandable chevron
/// revealing per-widget preferences (Clock 12/24h, Weather city & units, Pomodoro lengths, Spotify Client ID).
/// </summary>
internal static class WidgetsPageBuilder
{
    private const string WidgetDragFormat = "GlassDock.Settings.WidgetRow";

    public static UIElement Build(SettingsWindow host)
    {
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var stack = new StackPanel { Margin = new Thickness(0, 0, 6, 8) };

        var title = new TextBlock { Text = "Widgets", Margin = new Thickness(0, 0, 0, 14) };
        title.SetResourceReference(FrameworkElement.StyleProperty, "GlassTitleTextStyle");
        stack.Children.Add(title);

        var listPanel = new StackPanel();
        stack.Children.Add(listPanel);

        void RenderWidgets()
        {
            listPanel.Children.Clear();
            var cfg = host.SettingsService.Current;

            var ordered = new List<WidgetDescriptor>();
            foreach (string id in cfg.EnabledWidgets)
            {
                var d = host.AvailableWidgets.FirstOrDefault(w => w.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                if (d is not null && !ordered.Contains(d)) ordered.Add(d);
            }
            foreach (var d in host.AvailableWidgets)
            {
                if (!ordered.Contains(d)) ordered.Add(d);
            }

            foreach (var desc in ordered)
            {
                listPanel.Children.Add(CreateWidgetRow(host, desc, RenderWidgets));
            }
        }

        RenderWidgets();
        scroll.Content = stack;
        return scroll;
    }

    private static UIElement CreateWidgetRow(SettingsWindow host, WidgetDescriptor desc, Action rerender)
    {
        var cfg = host.SettingsService.Current;
        bool enabled = cfg.EnabledWidgets.Any(id => id.Equals(desc.Id, StringComparison.OrdinalIgnoreCase));
        UIElement? optionsBody = BuildWidgetOptions(host, desc.Id);

        var outer = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 6),
            AllowDrop = true
        };
        outer.SetResourceReference(Border.BackgroundProperty, "GlassSubtleFillBrush");

        var container = new StackPanel();

        var topGrid = new Grid { MinHeight = 36 };
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var handle = new TextBlock
        {
            Text = "\uE700",
            FontFamily = (FontFamily)Application.Current.Resources["GlassIconFontFamily"],
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.SizeAll,
            ToolTip = "Drag to reorder"
        };
        handle.SetResourceReference(TextBlock.ForegroundProperty, "TextDisabledBrush");
        Point dragStart = default;
        handle.PreviewMouseLeftButtonDown += (_, e) => dragStart = e.GetPosition(outer);
        handle.MouseMove += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                var cur = e.GetPosition(outer);
                if (Math.Abs(cur.Y - dragStart.Y) > 4)
                {
                    DragDrop.DoDragDrop(outer, new DataObject(WidgetDragFormat, desc.Id), DragDropEffects.Move);
                }
            }
        };

        var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 8, 0) };
        var nameLbl = new TextBlock { Text = desc.Title, FontSize = 13, FontWeight = FontWeights.SemiBold };
        nameLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        var descLbl = new TextBlock { Text = desc.Description, TextTrimming = TextTrimming.CharacterEllipsis };
        descLbl.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");
        infoStack.Children.Add(nameLbl);
        infoStack.Children.Add(descLbl);

        var toggle = new CheckBox { IsChecked = enabled, Margin = new Thickness(4, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        toggle.SetResourceReference(FrameworkElement.StyleProperty, "GlassToggleSwitchStyle");
        toggle.Click += (_, _) =>
        {
            if (toggle.IsChecked == true)
            {
                if (!cfg.EnabledWidgets.Any(x => x.Equals(desc.Id, StringComparison.OrdinalIgnoreCase)))
                    cfg.EnabledWidgets.Add(desc.Id);
            }
            else
            {
                cfg.EnabledWidgets.RemoveAll(x => x.Equals(desc.Id, StringComparison.OrdinalIgnoreCase));
            }
            host.NotifyDockLive("Widgets", saveNow: true);
            rerender();
        };

        Grid.SetColumn(handle, 0);
        Grid.SetColumn(infoStack, 1);
        Grid.SetColumn(toggle, 2);
        topGrid.Children.Add(handle);
        topGrid.Children.Add(infoStack);
        topGrid.Children.Add(toggle);

        container.Children.Add(topGrid);

        if (optionsBody is not null)
        {
            var expandWrap = new Border
            {
                Margin = new Thickness(24, 8, 4, 2),
                Visibility = Visibility.Collapsed,
                Child = optionsBody
            };

            var chevGlyph = new TextBlock
            {
                Text = "\uE70D",
                FontFamily = (FontFamily)Application.Current.Resources["GlassIconFontFamily"],
                FontSize = 11
            };

            var chevBtn = new Button { Width = 28, Height = 28, Content = chevGlyph };
            chevBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassCircleButtonStyle");
            chevBtn.Click += (_, _) =>
            {
                bool open = expandWrap.Visibility == Visibility.Visible;
                expandWrap.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
                chevGlyph.Text = open ? "\uE70D" : "\uE70E";
            };

            Grid.SetColumn(chevBtn, 3);
            topGrid.Children.Add(chevBtn);
            container.Children.Add(expandWrap);
        }

        outer.Child = container;

        outer.DragOver += (_, e) =>
        {
            if (e.Data.GetDataPresent(WidgetDragFormat))
            {
                e.Effects = DragDropEffects.Move;
                e.Handled = true;
            }
        };

        outer.Drop += (_, e) =>
        {
            if (e.Data.GetDataPresent(WidgetDragFormat) && e.Data.GetData(WidgetDragFormat) is string draggedId
                && !draggedId.Equals(desc.Id, StringComparison.OrdinalIgnoreCase))
            {
                int oldIdx = cfg.EnabledWidgets.FindIndex(x => x.Equals(draggedId, StringComparison.OrdinalIgnoreCase));
                int newIdx = cfg.EnabledWidgets.FindIndex(x => x.Equals(desc.Id, StringComparison.OrdinalIgnoreCase));
                if (oldIdx >= 0 && newIdx >= 0)
                {
                    string moved = cfg.EnabledWidgets[oldIdx];
                    cfg.EnabledWidgets.RemoveAt(oldIdx);
                    cfg.EnabledWidgets.Insert(newIdx, moved);
                    host.NotifyDockLive("Widgets", saveNow: true);
                    rerender();
                }
                e.Handled = true;
            }
        };

        return outer;
    }

    private static UIElement? BuildWidgetOptions(SettingsWindow host, string widgetId)
    {
        var w = host.SettingsService.Current.Widgets;
        var panel = new StackPanel();

        switch (widgetId.ToLowerInvariant())
        {
            case "clock":
            {
                var cb = new CheckBox { Content = "Use 24-hour clock", IsChecked = w.Use24HourClock };
                cb.SetResourceReference(FrameworkElement.StyleProperty, "GlassToggleSwitchStyle");
                cb.Click += (_, _) => { w.Use24HourClock = cb.IsChecked == true; host.NotifyDockLive("Widgets", saveNow: true); };
                panel.Children.Add(cb);
                return panel;
            }
            case "weather":
            {
                var lbl = new TextBlock { Text = "Location (leave blank for automatic IP lookup)", Margin = new Thickness(0, 0, 0, 4) };
                lbl.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");
                var box = new TextBox { Text = w.WeatherLocation, Padding = new Thickness(8, 5, 8, 5), FontSize = 12.5, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 8) };
                box.SetResourceReference(TextBox.BackgroundProperty, "GlassSubtleFillBrush");
                box.SetResourceReference(TextBox.BorderBrushProperty, "IconPlateBorderBrush");
                box.SetResourceReference(TextBox.ForegroundProperty, "TextPrimaryBrush");
                box.LostFocus += (_, _) => { w.WeatherLocation = box.Text.Trim(); host.NotifyDockLive("Widgets", saveNow: true); };

                var fToggle = new CheckBox { Content = "Use Fahrenheit (°F)", IsChecked = w.UseFahrenheit };
                fToggle.SetResourceReference(FrameworkElement.StyleProperty, "GlassToggleSwitchStyle");
                fToggle.Click += (_, _) => { w.UseFahrenheit = fToggle.IsChecked == true; host.NotifyDockLive("Widgets", saveNow: true); };

                panel.Children.Add(lbl);
                panel.Children.Add(box);
                panel.Children.Add(fToggle);
                return panel;
            }
            case "pomodoro":
            {
                var workLbl = new TextBlock { Text = $"Focus duration: {w.PomodoroWorkMinutes} min", Margin = new Thickness(0, 0, 0, 2) };
                workLbl.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");
                var workSlider = new Slider { Minimum = 5, Maximum = 90, TickFrequency = 5, IsSnapToTickEnabled = true, Value = w.PomodoroWorkMinutes, Margin = new Thickness(0, 0, 0, 8) };
                workSlider.SetResourceReference(FrameworkElement.StyleProperty, "GlassSliderStyle");
                workSlider.ValueChanged += (_, e) => { w.PomodoroWorkMinutes = (int)Math.Round(e.NewValue); workLbl.Text = $"Focus duration: {w.PomodoroWorkMinutes} min"; };
                workSlider.PreviewMouseLeftButtonUp += (_, _) => host.NotifyDockLive("Widgets", saveNow: true);

                var brkLbl = new TextBlock { Text = $"Break duration: {w.PomodoroBreakMinutes} min", Margin = new Thickness(0, 0, 0, 2) };
                brkLbl.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");
                var brkSlider = new Slider { Minimum = 1, Maximum = 30, TickFrequency = 1, IsSnapToTickEnabled = true, Value = w.PomodoroBreakMinutes };
                brkSlider.SetResourceReference(FrameworkElement.StyleProperty, "GlassSliderStyle");
                brkSlider.ValueChanged += (_, e) => { w.PomodoroBreakMinutes = (int)Math.Round(e.NewValue); brkLbl.Text = $"Break duration: {w.PomodoroBreakMinutes} min"; };
                brkSlider.PreviewMouseLeftButtonUp += (_, _) => host.NotifyDockLive("Widgets", saveNow: true);

                panel.Children.Add(workLbl);
                panel.Children.Add(workSlider);
                panel.Children.Add(brkLbl);
                panel.Children.Add(brkSlider);
                return panel;
            }
            case "media":
            {
                var lbl = new TextBlock { Text = "Optional Spotify Web API Client ID (OAuth PKCE)", Margin = new Thickness(0, 0, 0, 4) };
                lbl.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");
                var box = new TextBox { Text = w.SpotifyClientId, Padding = new Thickness(8, 5, 8, 5), FontSize = 12.5, BorderThickness = new Thickness(1) };
                box.SetResourceReference(TextBox.BackgroundProperty, "GlassSubtleFillBrush");
                box.SetResourceReference(TextBox.BorderBrushProperty, "IconPlateBorderBrush");
                box.SetResourceReference(TextBox.ForegroundProperty, "TextPrimaryBrush");
                box.LostFocus += (_, _) => { w.SpotifyClientId = box.Text.Trim(); host.NotifyDockLive("Widgets", saveNow: true); };

                panel.Children.Add(lbl);
                panel.Children.Add(box);
                return panel;
            }
            default:
                return null;
        }
    }
}
