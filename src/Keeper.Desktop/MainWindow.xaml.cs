using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Keeper.Desktop.Models;
using Keeper.Desktop.Services;

namespace Keeper.Desktop;

public partial class MainWindow : Window
{
    private readonly LocalDataStore _dataStore = new();
    private readonly ObservableCollection<ActivityEntry> _history = [];
    private KeeperSettings _settings;

    public MainWindow()
    {
        InitializeComponent();

        _settings = _dataStore.LoadSettings();

        foreach (var item in _dataStore.LoadHistory()
                     .Where(IsFileAccessEvent)
                     .OrderByDescending(entry => entry.Timestamp))
        {
            _history.Add(item);
        }

        ActivityGrid.ItemsSource = _history;

        ApplyTheme();
        RefreshDashboard();
        UpdateNavigationState(0);
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var workArea = SystemParameters.WorkArea;
        if (!workArea.IsEmpty && workArea.Width > 0 && workArea.Height > 0)
        {
            MinWidth = Math.Min(980, workArea.Width * 0.82);
            MinHeight = Math.Min(620, workArea.Height * 0.82);
            Width = Math.Min(1280, workArea.Width * 0.90);
            Height = Math.Min(820, workArea.Height * 0.90);
            Left = workArea.Left + (workArea.Width - Width) / 2;
            Top = workArea.Top + (workArea.Height - Height) / 2;
        }

        WindowState = WindowState.Normal;
        MainTabs.SelectedIndex = 0;
        PageTitle.Text = "Dashboard";
        PageSubtitle.Text = "Manage access to your original files.";
        StatusText.Text = "Protection engine inactive";
        UpdateNavigationState(0);
        ApplyResponsiveLayout();
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyResponsiveLayout();
    }

    private void ApplyResponsiveLayout()
    {
        if (WorkspaceGrid is null || SidebarColumn is null || ActualWidth <= 0)
            return;

        if (ActualWidth < 1120)
        {
            SidebarColumn.Width = new GridLength(210);
            WorkspaceGrid.Margin = new Thickness(22, 18, 22, 22);
        }
        else
        {
            SidebarColumn.Width = new GridLength(230);
            WorkspaceGrid.Margin = new Thickness(30, 24, 30, 26);
        }
    }

    private void Navigate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.Tag is null)
            return;

        var index = int.Parse(element.Tag.ToString()!);
        MainTabs.SelectedIndex = index;

        var page = index switch
        {
            0 => ("Dashboard", "Manage access to your original files."),
            1 => ("File passwords", "Password access for files in their original format."),
            2 => ("Activity", "A local record of file-access events."),
            _ => ("Settings", "Adjust KEEPER for this computer.")
        };

        PageTitle.Text = page.Item1;
        PageSubtitle.Text = page.Item2;
        UpdateNavigationState(index);
    }

    private void UpdateNavigationState(int selectedIndex)
    {
        DashboardNav.Style = (Style)FindResource(selectedIndex == 0 ? "NavigationButtonActive" : "NavigationButton");
        FilePasswordsNav.Style = (Style)FindResource(selectedIndex == 1 ? "NavigationButtonActive" : "NavigationButton");
        ActivityNav.Style = (Style)FindResource(selectedIndex == 2 ? "NavigationButtonActive" : "NavigationButton");
        SettingsNav.Style = (Style)FindResource(selectedIndex == 3 ? "NavigationButtonActive" : "NavigationButton");
    }

    private void ToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        _settings.IsDarkTheme = !_settings.IsDarkTheme;
        ApplyTheme();
        _dataStore.SaveSettings(_settings);
        SetStatus(_settings.IsDarkTheme ? "Dark theme enabled." : "Light theme enabled.");
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(
                this,
                "Clear the local file-access history?",
                "KEEPER",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        _history.Clear();
        _dataStore.SaveHistory(_history);
        RefreshDashboard();
        SetStatus("Activity history cleared.");
    }

    private void RefreshDashboard()
    {
        var latestEventByFile = _history
            .GroupBy(entry => entry.FileName, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(entry => entry.Timestamp).First());

        var lockedFiles = latestEventByFile.Count(entry =>
            entry.Operation == "Lock file" && entry.Status == "Completed");

        ProtectedFilesCountText.Text = lockedFiles.ToString();
        AccessEventsCountText.Text = _history.Count.ToString();
        ActivityEmptyState.Visibility = _history.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var latest = _history.OrderByDescending(entry => entry.Timestamp).FirstOrDefault();
        LatestActivityText.Text = latest is null
            ? "No file-access events yet"
            : $"{latest.Operation} / {latest.FileName}";

        LatestActivityDetailsText.Text = latest is null
            ? "File access events will appear here after the protection engine is available."
            : $"{latest.TimestampText}  /  {latest.Status}";
    }

    private static bool IsFileAccessEvent(ActivityEntry entry)
    {
        return entry.Operation is "Lock file" or "Unlock file" or "Access granted" or "Access denied";
    }

    private void ApplyTheme()
    {
        if (_settings.IsDarkTheme)
        {
            SetBrush("AppBackground", "#070D0C");
            SetBrush("PanelBackground", "#0A1411");
            SetBrush("CardBackground", "#0E1B16");
            SetBrush("CardRaised", "#14271E");
            SetBrush("InputBackground", "#08120E");
            SetBrush("TextPrimary", "#E8F5EC");
            SetBrush("TextMuted", "#8EA99A");
            SetBrush("AccentBrush", "#55F59A");
            SetBrush("AccentStrongBrush", "#22D878");
            SetBrush("AccentSoftBrush", "#153B29");
            SetBrush("LineBrush", "#234333");
            SetBrush("SuccessBrush", "#55F59A");
            SetBrush("WarningBrush", "#F3C66B");
            SetColor("HeroStartColor", "#0B1C13");
            SetColor("HeroEndColor", "#123523");
            ThemeButton.Content = "Switch to light theme";
        }
        else
        {
            SetBrush("AppBackground", "#F3F6FA");
            SetBrush("PanelBackground", "#EAF0F6");
            SetBrush("CardBackground", "#FFFFFF");
            SetBrush("CardRaised", "#F2F6FA");
            SetBrush("InputBackground", "#F7F9FC");
            SetBrush("TextPrimary", "#17263A");
            SetBrush("TextMuted", "#65768B");
            SetBrush("AccentBrush", "#168F7D");
            SetBrush("AccentStrongBrush", "#0C7969");
            SetBrush("AccentSoftBrush", "#DDF2EC");
            SetBrush("LineBrush", "#D8E1EB");
            SetBrush("SuccessBrush", "#168B65");
            SetBrush("WarningBrush", "#A96A1F");
            SetColor("HeroStartColor", "#E5EFF1");
            SetColor("HeroEndColor", "#D8E8F0");
            ThemeButton.Content = "Switch to dark theme";
        }
    }

    private static void SetBrush(string key, string color)
    {
        var parsedColor = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(color);
        var brush = new System.Windows.Media.SolidColorBrush(parsedColor);
        brush.Freeze();
        Application.Current.Resources[key] = brush;
    }

    private static void SetColor(string key, string color)
    {
        Application.Current.Resources[key] =
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(color);
    }

    private void SetStatus(string message)
    {
        StatusText.Text = message;
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _dataStore.SaveSettings(_settings);
        _dataStore.SaveHistory(_history);
    }
}