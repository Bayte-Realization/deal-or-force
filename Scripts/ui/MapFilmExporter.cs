using System;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Makes the film beside a running campaign. Each frame of the game asks one question - is the
/// worker free? - and if it is, the main thread writes the next frame's words (the fonts are the
/// engine's) and hands the drawing, the packing and the disk to the worker. A few pages of words
/// at a time - a game in the background draws ten frames a second, and the film should not wait
/// for them - and never more than one picture, however long the record is.
///
/// Leaving the campaign gives the film up, as the cancel button does.
/// </summary>
public partial class MapFilmExporter : Node
{
    public enum FilmState { Idle, Preparing, Filming, Finished, Cancelled, Failed }

    /// <summary>How long the game waits for a frame in hand when it is closed, in milliseconds.</summary>
    private const int CloseWaitMs = 4000;

    private readonly MapFilmLettering _lettering = new();
    private MapFilmJob _job;
    private Task<MapFilmJob> _preparing;
    private Task _work;
    private volatile bool _cancelled;

    /// <summary>Frames handed to the worker at once.</summary>
    private const int Batch = 3;

    public FilmState State { get; private set; } = FilmState.Idle;
    public int Done => _job?.Done ?? 0;
    public int Total { get; private set; }
    public string Folder { get; private set; } = "";
    public string AnimationPath { get; private set; } = "";
    public string FramesPath { get; private set; } = "";

    /// <summary>What stopped it, when <see cref="State"/> is Failed.</summary>
    public string Problem { get; private set; } = "";

    public bool Running => State is FilmState.Preparing or FilmState.Filming;

    /// <summary>Raised on the main thread when another frame is on the disk.</summary>
    public event Action Progressed;

    /// <summary>Raised on the main thread when a film ends, whichever way.</summary>
    public event Action Ended;

    public override void _Ready()
    {
        // The film goes on while the tree is paused: a pause menu is no reason to stop.
        ProcessMode = ProcessModeEnum.Always;
        SetProcess(false);
    }

    /// <summary>Starts a film. <paramref name="source"/> was read from the campaign already; the map's pixels never change.</summary>
    public bool Start(MapFilmSource source, ProvinceTopology map, string folder, int width, int height, bool hideFrames)
    {
        if (Running || source is null || map is null || string.IsNullOrWhiteSpace(folder)) return false;
        (State, _cancelled, Problem, Folder, AnimationPath, FramesPath) = (FilmState.Preparing, false, "", folder, "", "");
        Total = source.ShotCount;
        _job = null;
        var style = MapFilmStyle.FromSkin();
        _preparing = Task.Run(() =>
        {
            var script = MapFilmScript.Compose(source) ?? throw new InvalidOperationException("The map record is empty.");
            return new MapFilmJob(script, map, folder, width, height, style, hideFrames);
        });
        SetProcess(true);
        return true;
    }

    /// <summary>Gives the film up once the frame in hand is written.</summary>
    public void Cancel()
    {
        if (Running) _cancelled = true;
    }

    public override void _Process(double delta)
    {
        if (!Running) { SetProcess(false); return; }
        try
        {
            if (State == FilmState.Preparing)
            {
                if (!_preparing.IsCompleted) return;
                _job = _preparing.GetAwaiter().GetResult();
                _preparing = null;
                (Total, AnimationPath, FramesPath) = (_job.ShotCount, _job.AnimationPath, _job.FramesPath);
                State = FilmState.Filming;
            }
            if (_work is not null)
            {
                if (!_work.IsCompleted) return;
                var ended = _work;
                _work = null;
                ended.GetAwaiter().GetResult();
                Progressed?.Invoke();
            }
            if (_cancelled) { _job.Abandon(); End(FilmState.Cancelled); return; }
            if (_job.Complete) { _job.Finish(); End(FilmState.Finished); return; }
            var pages = _job.NextPages(_lettering, Batch);
            var job = _job;
            _work = Task.Run(() =>
            {
                foreach (var page in pages)
                    if (!_cancelled) job.Step(page);
            });
        }
        catch (Exception error)
        {
            // A full disk, a folder that went away: say what it was and leave nothing half done.
            Problem = error.Message;
            GD.PushWarning("[film] " + error);
            try { _job?.Abandon(); }
            catch (Exception more) { GD.PushWarning("[film] " + more.Message); }
            End(FilmState.Failed);
        }
    }

    private void End(FilmState state)
    {
        State = state;
        GD.Print($"[film] {state} frames={Done}/{Total} folder={Folder}");
        SetProcess(false);
        Ended?.Invoke();
    }

    public override void _ExitTree()
    {
        if (!Running) return;
        _cancelled = true;
        try
        {
            if (_preparing is not null && _preparing.Wait(CloseWaitMs)) _job = _preparing.Result;
            if (_work is null || _work.Wait(CloseWaitMs)) _job?.Abandon();
        }
        catch (Exception error) { GD.PushWarning("[film] " + error.Message); }
        State = FilmState.Cancelled;
    }
}
