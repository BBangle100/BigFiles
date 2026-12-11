using System.Windows;
using BigFiles.Services;

namespace BigFiles;

public partial class ToolsWindow : Window
{
    public ToolsWindow()
    {
        InitializeComponent();
        SourceInitialized += (s, e) => ThemeService.ApplyTitleBar(this);
    }

    private void Game_Click(object sender, RoutedEventArgs e) => new GameModeWindow { Owner = this }.ShowDialog();

    private void Ram_Click(object sender, RoutedEventArgs e) => new RamWindow { Owner = this }.ShowDialog();

    private void Startup_Click(object sender, RoutedEventArgs e) => new StartupWindow { Owner = this }.ShowDialog();

    private void Monitor_Click(object sender, RoutedEventArgs e) => new MonitorWindow { Owner = this }.ShowDialog();

    private void Dup_Click(object sender, RoutedEventArgs e) => new DuplicatesWindow { Owner = this }.ShowDialog();

    private void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = Loc.T("UnPickFilter"), CheckFileExists = true };
        if (d.ShowDialog(this) == true) new UninstallWindow(d.FileName) { Owner = this }.ShowDialog();
    }

    private void Done_Click(object sender, RoutedEventArgs e) => Close();
}
