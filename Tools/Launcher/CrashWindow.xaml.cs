// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DealOrForce.Simulation;

namespace DealOrForce.Launcher;

internal enum CrashAction { Close, Launcher, SafeMap }

public partial class CrashWindow : Window
{
    private readonly GameExit _exit;
    private readonly LaunchSession? _session;
    private readonly CultureInfo _culture;
    private CrashAction _action;
    private string? _logDirectory;

    private CrashWindow(GameExit exit, LaunchSession? session, bool allowRetry)
    {
        _exit = exit;
        _session = session;
        InitializeComponent();
        L.Dress(this);
        Translate();
        _culture = DisplayCulture();
        Version.Text = L.T("Local report") + "   ·   " + GameBuildInfo.VersionLabel;
        ClosedAt.Text = exit.EndedUtc.ToLocalTime().ToString("G", _culture);
        ExitCode.Text = exit.CodeText;
        SavePath.Text = SaveLocation(session);
        Cause.Text = L.T("You can review the logs on this computer.");
        LastRecord.Text = L.T("Checking this session…");
        if (!allowRetry)
        {
            Retry.Visibility = RetryNote.Visibility = Visibility.Collapsed;
            Grid.SetColumnSpan(Back, 2);
        }
        if (session != null) Loaded += ReadEvidence;
    }

    private void Translate()
    {
        Headline.Text = L.T("The game closed unexpectedly");
        TimeCaption.Text = L.T("Closed at");
        CodeCaption.Text = L.T("Exit code");
        LatestCaption.Text = L.T("Last diagnostic record");
        LogsCaption.Text = L.T("Open log folder");
        SavesCaption.Text = L.T("Open save folder");
        PrivacyNote.Text = L.T("Nothing is sent. No save is loaded automatically.");
        RetryNote.Text = L.T("The lighter map applies to one launch only. Your settings stay the same.");
        BackCaption.Text = L.T("Back to launcher");
        RetryCaption.Text = L.T("Restart with lighter map");
    }

    private static CultureInfo DisplayCulture()
    {
        try { return CultureInfo.GetCultureInfo(L.Current.Culture); }
        catch (CultureNotFoundException) { return CultureInfo.CurrentCulture; }
    }

    private static string SaveLocation(LaunchSession? session)
    {
        var tail = Path.Combine(GameFolders.PublisherFolder, GameFolders.GameFolder, GameFolders.SavesFolder);
        if (session?.Sandbox != null) return Path.Combine("TestProfile", "Documents", tail);
        var normal = Path.Combine(GameFolders.PublisherFolder, GameFolders.GameFolder);
        if (session != null && !session.Profile.EndsWith(Path.DirectorySeparatorChar + normal, StringComparison.OrdinalIgnoreCase))
            return Path.Combine(L.T("Active profile"), GameFolders.SavesFolder);
        return Path.Combine(L.T("Documents"), tail);
    }

    internal static CrashAction Ask(GameExit exit, LaunchSession? session, Window? owner, bool allowRetry)
    {
        if (!exit.Unexpected) return CrashAction.Close;
        var dialog = new CrashWindow(exit, session, allowRetry);
        if (session == null)
        {
            dialog.Describe(null);
            dialog.Logs.IsEnabled = dialog.Saves.IsEnabled = false;
            dialog.SavePath.Visibility = Visibility.Collapsed;
        }
        if (owner != null)
        {
            if (owner.WindowState == WindowState.Minimized) owner.WindowState = WindowState.Normal;
            dialog.Owner = owner;
            dialog.ShowInTaskbar = false;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        var area = SystemParameters.WorkArea;
        dialog.Width = Math.Min(dialog.Width, area.Width);
        dialog.Height = Math.Min(dialog.Height, area.Height);
        dialog.ShowDialog();
        return dialog._action;
    }

    internal static CrashWindow Preview(bool memory)
    {
        var ended = new DateTime(2026, 12, 29, 18, 19, 34, DateTimeKind.Local).ToUniversalTime();
        var exit = new GameExit(17, ended.AddMinutes(-11), ended, unchecked((int)0xE0434352));
        var window = new CrashWindow(exit, null, allowRetry: true);
        window.Describe(new(ended.AddSeconds(-1), 42, RecordKind.Fatal) { MemoryFault = memory });
        return window;
    }

    private async void ReadEvidence(object sender, RoutedEventArgs e)
    {
        Loaded -= ReadEvidence;
        var logs = Path.Combine(_session!.Profile, GameFolders.LogsFolder);
        _logDirectory = logs;
        CrashEvidence? evidence = null;
        try
        {
            evidence = await Task.Run(() => CrashLog.Read(_exit, logs)).WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception) { /* A missing or unreachable log cannot prevent returning to the launcher. */ }
        if (!IsLoaded) return;
        if (evidence?.Instance == true)
            _logDirectory = Path.Combine(logs, "instance-" + _exit.ProcessId.ToString(CultureInfo.InvariantCulture));
        Describe(evidence);
    }

    private void Describe(CrashEvidence? evidence)
    {
        if (evidence == null)
        {
            LastRecord.Text = L.T("No matching record was found for this launch.");
            return;
        }
        if (evidence.MemoryFault)
            Cause.Text = L.T("The game ran out of memory. You can close other apps before trying again.");
        var kind = evidence.Kind switch
        {
            RecordKind.Fatal => L.T("Fatal error"),
            RecordKind.Envelope => L.T("Diagnostic report"),
            _ => L.T("Error")
        };
        LastRecord.Text = evidence.TimeUtc.ToLocalTime().ToString("T", _culture) + "   ·   " + kind;
        if (evidence.Day is { } day)
            LastRecord.Text += "   ·   " + L.T("Campaign day") + " " + day.ToString("N0", _culture);
    }

    private void OpenLogs(object sender, RoutedEventArgs e) => Open(_logDirectory);
    private void OpenSaves(object sender, RoutedEventArgs e) =>
        Open(_session == null ? null : Path.Combine(_session.Profile, GameFolders.SavesFolder));

    private async void Open(string? directory)
    {
        if (directory == null) return; // A synthetic preview has no real folders.
        FolderIssue.Visibility = Visibility.Collapsed;
        try
        {
            if (await Task.Run(() => Directory.Exists(directory)).WaitAsync(TimeSpan.FromSeconds(2)))
            {
                if (IsLoaded)
                    Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
                        { UseShellExecute = false, ArgumentList = { directory } })?.Dispose();
                return;
            }
        }
        catch (Exception) { /* Keep paths and OS messages off this screen. */ }
        FolderIssue.Text = L.T("This folder is unavailable.");
        FolderIssue.Visibility = Visibility.Visible;
    }

    private void GoBack(object sender, RoutedEventArgs e) { _action = CrashAction.Launcher; Close(); }
    private void TryAgain(object sender, RoutedEventArgs e)
    {
        if (Retry.Visibility != Visibility.Visible) return;
        _action = CrashAction.SafeMap;
        Close();
    }
    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; Close(); }
    }
}
