using System;
using System.Globalization;
using System.IO;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The film of the map: one small window that says what there is to film, makes it and says
/// where it went. Opened from the chronicle (World Dispatch, Chapters), from the ledger's
/// chronicle tab and from the console (`mapfilm`). Closing the window does not stop the film;
/// opening it again shows how far it is.
/// </summary>
public partial class DealOrForceGame
{
    private static readonly Vector2I[] MapFilmSizes = { new(1280, 720), new(1920, 1080) };

    private Control _mapFilmLayer, _mapFilmReturnFocus;
    private PanelContainer _mapFilmPanel;
    private Label _mapFilmNote;
    private Control _mapFilmSizeRow;
    private readonly Button[] _mapFilmSizeButtons = new Button[MapFilmSizes.Length];
    private ProgressBar _mapFilmProgress;
    private Button _mapFilmStart, _mapFilmCancel, _mapFilmOpenFolder, _mapFilmCopyPath;
    private MapFilmExporter _mapFilm;
    private int _mapFilmSize = -1;
    private string _mapFilmLanguage;

    internal MapFilmExporter MapFilmForVerification => _mapFilm;

    internal bool IsMapFilmOpen => _mapFilmLayer is { Visible: true };

    private void BuildMapFilm()
    {
        var touch = IsTouchPrimaryUi;
        var row = touch ? 48f : 36f;
        _mapFilmLanguage = Loc.Language;
        _mapFilmLayer = FullLayer("MapFilm");
        _mapFilmLayer.Visible = false;
        AddChild(_mapFilmLayer);
        var veil = new ColorRect { Color = Ui.Colour("surface.overlay", .72f), MouseFilter = MouseFilterEnum.Stop };
        veil.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _mapFilmLayer.AddChild(veil);
        var centre = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        centre.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _mapFilmLayer.AddChild(centre);

        _mapFilmPanel = TexturedPanel(centre);
        _mapFilmPanel.Name = "MapFilmPanel";
        var rows = PanelRows(_mapFilmPanel, 22, 16, 12);
        var close = ActionButton("×", CloseMapFilm, touch ? 48 : 38, touch ? 48 : 32);
        close.Name = "MapFilmClose";
        ScreenHeader(rows, "film.title", "film.subtitle", false, close);

        _mapFilmNote = WrappedUltimatumText("", 15);
        _mapFilmNote.Name = "MapFilmNote";
        rows.AddChild(_mapFilmNote);

        var sizes = new HBoxContainer { Name = "MapFilmSizes" };
        sizes.AddThemeConstantOverride("separation", 8);
        rows.AddChild(sizes);
        _mapFilmSizeRow = sizes;
        var caption = Title(Tr("film.size"), 14, Ui.Colour("text.body_soft"));
        caption.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        caption.VerticalAlignment = VerticalAlignment.Center;
        sizes.AddChild(caption);
        for (var index = 0; index < MapFilmSizes.Length; index++)
        {
            var captured = index;
            var size = MapFilmSizes[index];
            var button = ActionButton(MapFilmSizeName(size), () => { _mapFilmSize = captured; RefreshMapFilm(); }, 132, row);
            button.Name = "MapFilmSize" + size.Y.ToString(CultureInfo.InvariantCulture);
            _mapFilmSizeButtons[index] = button;
            sizes.AddChild(button);
        }

        _mapFilmProgress = new ProgressBar { Name = "MapFilmProgress", ShowPercentage = false, CustomMinimumSize = new Vector2(0, 10) };
        _mapFilmProgress.AddThemeStyleboxOverride("background", new StyleBoxFlat { BgColor = Ui.Colour("surface.inset") });
        _mapFilmProgress.AddThemeStyleboxOverride("fill", new StyleBoxFlat { BgColor = Ui.Colour("text.accent") });
        rows.AddChild(_mapFilmProgress);

        var actions = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        actions.AddThemeConstantOverride("separation", 8);
        rows.AddChild(actions);
        _mapFilmCopyPath = ActionButton("film.copy_path", CopyMapFilmPath, 0, row);
        _mapFilmCopyPath.Name = "MapFilmCopyPath";
        actions.AddChild(_mapFilmCopyPath);
        _mapFilmOpenFolder = ActionButton("Open folder", () => Platform.GodotPlatformBridge.TryOpenLocalFolderSafely(_mapFilm?.Folder), 0, row);
        _mapFilmOpenFolder.Name = "MapFilmOpenFolder";
        actions.AddChild(_mapFilmOpenFolder);
        _mapFilmCancel = ActionButton("film.cancel", () => { _mapFilm?.Cancel(); RefreshMapFilm(); }, 0, row);
        _mapFilmCancel.Name = "MapFilmCancel";
        actions.AddChild(_mapFilmCancel);
        _mapFilmStart = ActionButton("film.start", PressMapFilmStart, 0, row, primary: true);
        _mapFilmStart.Name = "MapFilmStart";
        actions.AddChild(_mapFilmStart);
        ApplyAtlasHeading(_mapFilmPanel);
    }

    private static string MapFilmSizeName(Vector2I size) => string.Create(CultureInfo.InvariantCulture, $"{size.X} × {size.Y}");

    internal void OpenMapFilm()
    {
        if (_campaign is null) return;
        // Built once a language: its captions are written when it is built.
        if (_mapFilmLayer is not null && IsInstanceValid(_mapFilmLayer) && _mapFilmLanguage != Loc.Language)
        {
            _mapFilmLayer.QueueFree();
            _mapFilmLayer = null;
        }
        if (_mapFilmLayer is null || !IsInstanceValid(_mapFilmLayer)) BuildMapFilm();
        // A phone makes the smaller film unless told otherwise: the same film, half the work.
        if (_mapFilmSize < 0) _mapFilmSize = _isMobileRuntime ? 0 : 1;
        _mapFilmReturnFocus = GetViewport().GuiGetFocusOwner();
        var view = GetViewportRect().Size;
        _mapFilmPanel.CustomMinimumSize = new Vector2(Mathf.Min(640f, view.X * 0.92f), 0f);
        _mapFilmLayer.Show();
        _mapFilmLayer.MoveToFront();
        if (_globe is not null) _globe.MediaLibraryInputBlocked = true;
        RefreshMapFilm();
        if (!IsTouchPrimaryUi) _mapFilmStart.GrabFocus();
    }

    private void CloseMapFilm()
    {
        if (!IsMapFilmOpen) return;
        _mapFilmLayer.Hide();
        if (_globe is not null) _globe.MediaLibraryInputBlocked = _mediaLibraryLayer is { Visible: true };
        RestoreDecisionFocus(ref _mapFilmReturnFocus);
    }

    private void HandleMapFilmInput(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape }) return;
        CloseMapFilm();
        GetViewport().SetInputAsHandled();
    }

    private void PressMapFilmStart()
    {
        var said = StartMapFilm(_mapFilmSize);
        RefreshMapFilm();
        if (_mapFilm is not { Running: true }) _mapFilmNote.Text = said;
    }

    /// <summary>Reads the campaign and starts the film; says why not when it does not.</summary>
    private string StartMapFilm(int sizeIndex)
    {
        var campaign = _campaign;
        if (campaign is null) return Loc.Get("film.no_world");
        if (_mapFilm is { Running: true }) return MapFilmStatus();
        if (!MapFilmSource.Ready(campaign)) return Loc.Get("film.too_early");
        if (!campaign.TryEnterRead(250, true)) return Loc.Get("film.busy");
        MapFilmSource source;
        try { source = MapFilmSource.Take(campaign); }
        finally { campaign.ExitRead(); }
        if (source is null) return Loc.Get("film.too_early");
        if (_mapFilm is null || !IsInstanceValid(_mapFilm))
        {
            _mapFilm = new MapFilmExporter { Name = "MapFilmExporter" };
            AddChild(_mapFilm);
            _mapFilm.Progressed += RefreshMapFilm;
            _mapFilm.Ended += OnMapFilmEnded;
        }
        var size = MapFilmSizes[Math.Clamp(sizeIndex, 0, MapFilmSizes.Length - 1)];
        var years = campaign.MapTimeline.Years;
        var folder = Path.Combine(GamePaths.Films, string.Create(CultureInfo.InvariantCulture,
            $"{years.First}-{years.Last} {DateTime.Now:yyyy-MM-dd HH-mm-ss}"));
        _mapFilm.Start(source, campaign.ProvinceMap, folder, size.X, size.Y, hideFrames: _isMobileRuntime);
        return MapFilmStatus();
    }

    private void OnMapFilmEnded()
    {
        // The player may be anywhere by now: the window comes back once, with the place it went to.
        if (_mapFilm.State is MapFilmExporter.FilmState.Finished or MapFilmExporter.FilmState.Failed && !IsMapFilmOpen &&
            !IsAnyShellModalOpen()) OpenMapFilm();
        else RefreshMapFilm();
        if (_mapFilm.State == MapFilmExporter.FilmState.Finished) PlayStrategicCue("ui_select");
    }

    private string MapFilmStatus()
    {
        if (_mapFilm is null) return "";
        return _mapFilm.State switch
        {
            MapFilmExporter.FilmState.Preparing => Loc.Get("film.preparing"),
            MapFilmExporter.FilmState.Filming => Loc.Format("film.progress", _mapFilm.Done, _mapFilm.Total),
            MapFilmExporter.FilmState.Finished => Loc.Format("film.done", _mapFilm.Total, _mapFilm.AnimationPath, _mapFilm.FramesPath),
            MapFilmExporter.FilmState.Cancelled => Loc.Get("film.cancelled"),
            MapFilmExporter.FilmState.Failed => Loc.Format("film.failed", _mapFilm.Problem),
            _ => ""
        };
    }

    private string MapFilmOffer()
    {
        if (!MapFilmSource.Ready(_campaign)) return Loc.Get("film.too_early");
        var years = _campaign.MapTimeline.Years;
        return Loc.Format("film.offer", new GameDate(years.First, 1, 1).DisplayYear, new GameDate(years.Last, 1, 1).DisplayYear,
            _campaign.MapTimeline.FrameCount + 1, GamePaths.Films);
    }

    private void RefreshMapFilm()
    {
        if (!IsMapFilmOpen) return;
        var running = _mapFilm is { Running: true };
        var finished = _mapFilm is { State: MapFilmExporter.FilmState.Finished };
        var status = MapFilmStatus();
        _mapFilmNote.Text = status.Length > 0 && (running || finished) ? status
            : status.Length > 0 ? status + "\n" + MapFilmOffer() : MapFilmOffer();
        _mapFilmSizeRow.Visible = !running;
        for (var index = 0; index < _mapFilmSizeButtons.Length; index++)
            StyleButton(_mapFilmSizeButtons[index], index == _mapFilmSize);
        _mapFilmProgress.Visible = running;
        _mapFilmProgress.MaxValue = Math.Max(1, _mapFilm?.Total ?? 1);
        _mapFilmProgress.Value = _mapFilm?.Done ?? 0;
        _mapFilmStart.Visible = !running;
        _mapFilmStart.Disabled = !MapFilmSource.Ready(_campaign);
        _mapFilmCancel.Visible = running;
        _mapFilmCopyPath.Visible = finished;
        _mapFilmOpenFolder.Visible = finished && Platform.PlatformProfile.Current?.IsDesktopFileDialogSupported == true;
    }

    private void CopyMapFilmPath()
    {
        if (_mapFilm is null) return;
        DisplayServer.ClipboardSet(_mapFilm.AnimationPath);
        _mapFilmNote.Text = MapFilmStatus() + "\n" + Loc.Get("film.copied");
    }

    /// <summary>The console's word for it: bare, it reports; with a size, it films; "cancel" stops.</summary>
    private string ConsoleMapFilm(string argument)
    {
        var word = (argument ?? "").Trim().ToLowerInvariant();
        if (_campaign is null) return Loc.Get("film.no_world");
        if (word == "cancel")
        {
            if (_mapFilm is not { Running: true }) return Loc.Get("film.not_running");
            _mapFilm.Cancel();
            return Loc.Get("film.stopping");
        }
        if (word is "720" or "1080") return StartMapFilm(word == "720" ? 0 : 1);
        if (word is "start") return StartMapFilm(_isMobileRuntime ? 0 : 1);
        var status = MapFilmStatus();
        return status.Length > 0 ? status : MapFilmOffer();
    }
}
