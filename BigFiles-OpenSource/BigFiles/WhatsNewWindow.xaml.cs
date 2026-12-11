using System.Windows;
using System.Windows.Controls;
using BigFiles.Services;

namespace BigFiles;

public partial class WhatsNewWindow : Window
{
    private static readonly (string icon, string title, string text)[] Items =
    {
        ("📊", "WN_11T", "WN_11"),
        ("🎮", "WN_12T", "WN_12"),
        ("💬", "WN_13T", "WN_13"),
        ("✨", "WN_14T", "WN_14"),
        ("🗑", "WN_10T", "WN_10"),
        ("📈", "WN_7T", "WN_7"),
        ("🧬", "WN_8T", "WN_8"),
        ("🖥", "WN_3T", "WN_3"),
        ("🔔", "WN_4T", "WN_4"),
        ("🚀", "WN_5T", "WN_5"),
        ("🛡", "WN_6T", "WN_6"),
        ("🧹", "WN_2T", "WN_2"),
        ("🌐", "WN_1T", "WN_1"),
        ("🔄", "WN_9T", "WN_9"),
    };

    public WhatsNewWindow()
    {
        InitializeComponent();
        SourceInitialized += (s, e) => ThemeService.ApplyTitleBar(this);
        txtHead.Text = Loc.F("WNTitle", AppInfo.Version);

        foreach (var (icon, title, text) in Items)
        {
            var card = new Border { Style = (Style)FindResource("Card") };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            g.Children.Add(new TextBlock { Text = icon, FontSize = 26, VerticalAlignment = VerticalAlignment.Center });

            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new TextBlock { Text = Loc.T(title), FontWeight = FontWeights.SemiBold, FontSize = 14 });
            var d = new TextBlock { Text = Loc.T(text), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            d.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            sp.Children.Add(d);
            Grid.SetColumn(sp, 1);
            g.Children.Add(sp);

            card.Child = g;
            list.Children.Add(card);
        }
    }

    private void Done_Click(object sender, RoutedEventArgs e) => Close();
}
