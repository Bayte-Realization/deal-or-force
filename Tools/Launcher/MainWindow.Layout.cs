using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DealOrForce.Launcher;

public partial class MainWindow
{
    // Keep page width comfortable for reading on a wide display. On small windows the
    // controls retain their useful width while the globe scales down proportionally.
    private void LayoutChanged(object sender, SizeChangedEventArgs e)
    {
        var (w, h) = (e.NewSize.Width, e.NewSize.Height);
        var shortWindow = h < 680;
        var gutter = Math.Round(Math.Clamp((w - 540) / 22, 16, 72));
        var inset = shortWindow ? 12 : Math.Round(Math.Clamp((h - 400) / 16, 20, 52));
        Scene.Margin = new Thickness(gutter, inset, gutter, inset);
        var width = Math.Round(Math.Clamp(w * 0.39 + 154, 520, 766));
        PageColumn.Width = new GridLength(width);
        GameLogo.Height = shortWindow ? 62 : Math.Clamp((h - 350) / 5, 76, 110);
        VersionLabel.FontSize = shortWindow ? 20 : 25;
        Masthead.Margin = new Thickness(0, 0, 0, shortWindow ? 8 : 22);
        LaunchBar.Margin = new Thickness(0, shortWindow ? 10 : 20, 0, 0);
        PlayColumn.Width = new GridLength(Math.Clamp(width * 0.34, 178, 254));
        Play.MinHeight = shortWindow ? 46 : 64;
        DetailsRow.Height = new GridLength(shortWindow ? 66 : 104);
        PageFrame.Padding = shortWindow ? new Thickness(15, 11, 12, 10) : new Thickness(26, 20, 20, 18);
        NewsHeader.Margin = new Thickness(0, 0, 0, shortWindow ? 8 : 15);
        foreach (RadioButton tab in Tabs.Children)
            tab.Padding = new Thickness(width < 680 ? 9 : 13, shortWindow ? 8 : 12, width < 680 ? 9 : 13, shortWindow ? 8 : 12);
        FitTabs();
        if (LanguagePopup.IsOpen) LanguagePopup.IsOpen = false;
        LanguagePanel.Width = Math.Clamp(w - 2 * gutter - width - 8, 220, 265);
        LanguageButton.MaxWidth = Math.Min(235, LanguagePanel.Width);
        LanguageScroller.MaxHeight = Math.Min(482, Math.Max(110, h - 2 * inset - 70));
        LanguageScroller.Tag = LanguageScroller.MaxHeight < 462 ? "compact" : null;
    }

    private void FitTabs()
    {
        // Prefer a single row. Native names and active package counts differ across installs.
        Tabs.Tag = null;
        Tabs.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        if (Tabs.DesiredSize.Width > PageColumn.Width.Value)
            Tabs.Tag = "compact";
    }

    // One static drawing for the night sky and the engraved scale around the existing globe.
    private void DrawChart()
    {
        var ticks = new StreamGeometry();
        using (var path = ticks.Open())
        {
            for (var i = 0; i < 180; i++)
            {
                var (y, x) = Math.SinCos(i * Math.PI / 90);
                var r = i % 15 == 0 ? 780 : i % 5 == 0 ? 772 : 763;
                path.BeginFigure(new Point(800 + x * 754, 800 + y * 754), false, false);
                path.LineTo(new Point(800 + x * r, 800 + y * r), true, false);
            }
        }
        ticks.Freeze();
        Graduations.Data = ticks;
        var stars = new GeometryGroup();
        var seed = new Random(1619);
        for (var i = 0; i < 240; i++)
        {
            var radius = i % 13 == 0 ? 1.15 : 0.65;
            stars.Children.Add(new EllipseGeometry(new Point(seed.Next(1920), seed.Next(1080)), radius, radius));
        }
        stars.Freeze();
        Stars.Data = stars;
    }

    private void PrepareLanguageList()
    {
        LanguageList.ItemsSource = L.Choices();
        LanguagePopup.HorizontalOffset = LanguageButton.ActualWidth - LanguagePanel.Width;
    }

    private void LanguageOpened(object? sender, EventArgs e)
    {
        LanguagePanel.UpdateLayout();
        var selected = LanguageList.Items.OfType<L.LanguageChoice>().FirstOrDefault(row => row.Current);
        FocusLanguage(selected is null ? 0 : LanguageList.Items.IndexOf(selected));
    }

    private bool FocusLanguage(int index)
    {
        if (index < 0 || LanguageList.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement item)
            return false;
        item.BringIntoView();
        return item.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    private void LanguageKeys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            LanguagePopup.IsOpen = false;
            LanguageButton.Focus();
            e.Handled = true;
        }
        else if (e.Key is Key.Home or Key.End or Key.Up or Key.Down)
        {
            int current = LanguageList.Items.IndexOf((Keyboard.FocusedElement as FrameworkElement)?.DataContext);
            e.Handled = FocusLanguage(LauncherNavigation.Destination(current, LanguageList.Items.Count, e.Key));
        }
    }

    private void Navigate(object sender, KeyEventArgs e)
    {
        if (LanguagePopup.IsOpen) return;
        if (e.Key == Key.Down && LanguageButton.IsKeyboardFocused)
        {
            LanguageClick(sender, e);
            e.Handled = true;
        }
        if (e.Key == Key.Tab && (Keyboard.Modifiers & ~ModifierKeys.Shift) == ModifierKeys.Control)
        {
            var pages = Tabs.Children.Cast<RadioButton>().ToArray();
            int current = Array.FindIndex(pages, tab => tab.IsChecked == true);
            var direction = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? Key.Up : Key.Down;
            var next = pages[LauncherNavigation.Destination(current, pages.Length, direction)];
            next.IsChecked = true;
            next.Focus();
            e.Handled = true;
        }
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && ContentView.IsVisible)
        {
            Search.Focus();
            Search.SelectAll();
            e.Handled = true;
        }
    }

    // A real Popup belongs to a second HWND and is excluded from a WPF window snapshot.
    // Reparent the exact same visual for an off-screen capture, without opening another window.
    internal void PreviewLanguageList()
    {
        PrepareLanguageList();
        LanguagePopup.Child = null;
        LanguagePanel.HorizontalAlignment = HorizontalAlignment.Right;
        LanguagePanel.VerticalAlignment = VerticalAlignment.Top;
        LanguagePanel.Margin = new Thickness(0, Scene.Margin.Top + LanguageButton.ActualHeight + 7, Scene.Margin.Right, 0);
        LayoutRoot.Children.Add(LanguagePanel);
        LayoutRoot.UpdateLayout();
    }
}
