using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BigFiles.Services;

namespace BigFiles;

public partial class StartupWindow : Window
{
    private List<StartupItem> _items = new List<StartupItem>();

    public StartupWindow()
    {
        InitializeComponent();
        SourceInitialized += (s, e) => ThemeService.ApplyTitleBar(this);
        Load();
    }

    private void Load()
    {
        list.Children.Clear();
        txtCount.Text = Loc.T("SysLoading");
        Task.Run(() =>
        {
            List<StartupItem> res;
            try { res = StartupService.GetAll(); } catch { res = new List<StartupItem>(); }
            Dispatcher.BeginInvoke(new Action(() => { _items = res; Render(); }));
        });
    }

    private void UpdateCount() =>
        txtCount.Text = Loc.F("StartupCount", _items.Count, _items.Count(i => i.Enabled));

    private void Render()
    {
        list.Children.Clear();
        UpdateCount();
        if (_items.Count == 0)
        {
            var none = new TextBlock { Text = Loc.T("StartupNone"), Margin = new Thickness(0, 10, 0, 0) };
            none.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            list.Children.Add(none);
            return;
        }

        foreach (var it in _items)
        {
            var card = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 8) };
            card.SetResourceReference(Border.BackgroundProperty, "CardBrush");

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var cb = new CheckBox
            {
                IsChecked = it.Enabled,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 14, 0),
                LayoutTransform = new ScaleTransform(1.25, 1.25)
            };

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock { Text = it.Name, FontWeight = FontWeights.SemiBold, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
            var cmd = new TextBlock { Text = it.Command, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0), ToolTip = it.Command };
            cmd.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            var loc = new TextBlock { Text = Loc.T(it.LocationKey), FontSize = 11, Margin = new Thickness(0, 2, 0, 0) };
            loc.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            info.Children.Add(cmd);
            info.Children.Add(loc);

            var show = new Button { Style = (Style)FindResource("Btn"), Content = "📂", Padding = new Thickness(10, 6, 10, 6), ToolTip = Loc.T("StartupShow"), Margin = new Thickness(10, 0, 0, 0) };
            show.IsEnabled = !string.IsNullOrEmpty(it.FilePath) && (File.Exists(it.FilePath) || Directory.Exists(it.FilePath));
            show.Click += (s, e) =>
            {
                try { Process.Start("explorer.exe", "/select,\"" + it.FilePath + "\""); } catch { }
            };

            info.Opacity = it.Enabled ? 1 : 0.5;
            cb.Click += (s, e) =>
            {
                bool want = cb.IsChecked == true;
                var err = StartupService.SetEnabled(it, want);
                if (err.Length > 0)
                {
                    cb.IsChecked = !want;   // откат
                    MessageBox.Show(err == "admin" ? Loc.T("StartupNeedAdmin") : err, "BigFiles", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                info.Opacity = it.Enabled ? 1 : 0.5;
                UpdateCount();
            };

            Grid.SetColumn(info, 1);
            Grid.SetColumn(show, 2);
            g.Children.Add(cb);
            g.Children.Add(info);
            g.Children.Add(show);
            card.Child = g;
            list.Children.Add(card);
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Load();
    private void Done_Click(object sender, RoutedEventArgs e) => Close();
}
