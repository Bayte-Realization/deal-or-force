using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The director's camera on the screen: the switch, the clock, the hand on the map and the caption.
/// Where to look is decided by <see cref="DirectorCamera"/>, what has happened by
/// <see cref="WorldEventWatch"/>; here they are given the campaign and the globe. Only for an
/// observer, in either shell and either projection, on a computer and on a phone alike.
/// </summary>
public partial class DealOrForceGame
{
    internal const string DirectorSetting = "director_camera";
    private const string DirectorHoldSetting = "director_hold_seconds";
    private const double DirectorReadGap = 0.35;

    private readonly DirectorCamera _director = new();
    private readonly WorldEventWatch _directorWatch = new();
    private ShellDirectorCaptionView _directorCaption;
    private Campaign _directorWorld;
    private bool? _directorChosen;
    private ulong _directorHandSeen;
    private double _directorReadAt;
    private int _directorRulesRevision = -1;

    private bool DirectorWatching => _campaign is not null && (_observerMode || _campaign.ObserverMode);

    /// <summary>The switch is on and there is a watcher to use it.</summary>
    internal bool DirectorCameraOn => (_directorChosen ??= SettingsCatalog.Flag(DirectorSetting)) && DirectorWatching;

    private static double DirectorNow => Time.GetTicksMsec() / 1000.0;

    private void ToggleDirectorCamera()
    {
        if (_campaign is null || _hudLayer is not { Visible: true }) return;
        if (!DirectorWatching) { SetArmyFeedback(Tr("director.observer_only")); return; }
        SetDirectorCamera(!SettingsCatalog.Flag(DirectorSetting));
        PlayStrategicCue("map_focus");
    }

    private void SetDirectorCamera(bool on)
    {
        SettingsCatalog.Store(DirectorSetting, on);
        ApplyDirectorCamera();
    }

    /// <summary>The setting has changed, here or in the settings: start afresh with what the world has now, or let go.</summary>
    private void ApplyDirectorCamera()
    {
        _directorChosen = SettingsCatalog.Flag(DirectorSetting);
        _directorRulesRevision = -1;
        _director.Reset();
        _directorWatch.Reset();
        _directorReadAt = 0.0;
        // Two cameras that move by themselves would pull at each other.
        if (DirectorCameraOn && _globe is { ShowcasePan: true }) { _globe.SetShowcasePan(false); SyncShowcasePanButton(); }
        if (!DirectorCameraOn) _directorCaption?.Hide();
        if (IsNewShellActive) _shell?.MapBar.Refresh();
    }

    /// <summary>Once a frame: where the camera should stand now. Reads no campaign.</summary>
    private void TickDirectorCamera()
    {
        if (!DirectorCameraOn || _globe is null)
        {
            if (_directorCaption is { IsVisible: true }) _directorCaption.Hide();
            return;
        }
        if (!ReferenceEquals(_directorWorld, _campaign))
        {
            _directorWorld = _campaign;
            _director.Reset();
            _directorWatch.Reset();
        }
        SyncDirectorRules();

        var now = DirectorNow;
        if (_globe.HandOnMap) _director.Hands(now);
        else if (_globe.LastHandMsec != _directorHandSeen) _director.Hands(_globe.LastHandMsec / 1000.0);
        _directorHandSeen = _globe.LastHandMsec;

        var blocked = _hudLayer is not { Visible: true } || !_globe.IsMapPresentationReady || _globe.LoadingInputBlocked ||
                      _freeCameraMode || _globe.FreeCamera || _globe.ShowcasePan || IsAnyShellModalOpen();
        var frame = _director.Tick(now, _globe.DirectorViewNow, _globe.IsFlatMap, blocked);
        if (frame.Move) _globe.DirectorFocusOn(frame.View.Latitude, frame.View.Longitude, frame.View.Distance);
        ShowDirectorCaption(frame.Subject);
    }

    /// <summary>The news since the last look. Under the campaign's read lock, where the shell is refreshed.</summary>
    private void ReadDirectorEvents()
    {
        if (!DirectorCameraOn || !ReferenceEquals(_directorWorld, _campaign)) return;
        var now = DirectorNow;
        if (now - _directorReadAt < DirectorReadGap || !_directorWatch.Due(_campaign)) return;
        _directorReadAt = now;
        foreach (var news in _directorWatch.Fresh(_campaign)) _director.Offer(news, now);
    }

    private void SyncDirectorRules()
    {
        if (_directorRulesRevision == AttentionTable.Revision) return;
        _director.Rules = DirectorRules.FromTable(SettingsCatalog.Number(DirectorHoldSetting));
        // Read after the tables are: a first reading of them moves the revision on.
        _directorRulesRevision = AttentionTable.Revision;
    }

    private void ShowDirectorCaption(DirectorEvent subject)
    {
        if (subject is null || _interfaceHidden)
        {
            if (_directorCaption is { IsVisible: true }) _directorCaption.Hide();
            return;
        }
        if (_directorCaption is null)
        {
            if (_shell is null || _hudLayer is null) return;
            _directorCaption = new ShellDirectorCaptionView(_shell.Context);
            _directorCaption.Build(_hudLayer);
        }
        _directorCaption.Show(subject, _shell.CurrentProfile());
    }
}
