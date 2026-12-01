using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;

namespace DealOrForce.Simulation;

/// <summary>
/// The film being made: one frame after another into a folder of numbered pictures and one
/// animated file beside it.
///
/// Two pictures are in memory at any time - the frame being drawn and the one the animation
/// compares it with - whether the film has thirty frames or a thousand. The words of a frame are
/// written by whoever holds the lettering (the engine's, on its main thread); everything else is
/// arithmetic and file writing and belongs on a worker. Frames go in order and one at a time.
///
/// Nothing in the folder is half a film: the animation carries another name until its last byte
/// is written, and a film that is given up takes back every file it made.
/// </summary>
public sealed class MapFilmJob : IDisposable
{
    public const string AnimationName = "map_film.gif";
    public const string FramesFolder = "frames";
    private const string Unfinished = ".part";

    private readonly MapFilmScript _script;
    private readonly MapFilmLayout _layout;
    private readonly MapFilmStyle _style;
    private readonly MapFilmPainter _painter;
    private readonly ushort[] _owners;
    private readonly byte[] _picture;
    private readonly GifFilm _animation;
    private readonly List<string> _written = new();
    private readonly string _unfinishedPath;
    private bool _closed;

    /// <summary>The folder the film is written into.</summary>
    public string Folder { get; }

    public string FramesPath => Path.Combine(Folder, FramesFolder);
    public string AnimationPath => Path.Combine(Folder, AnimationName);
    public int ShotCount => _script.Shots.Count;

    /// <summary>Frames already on the disk.</summary>
    public int Done { get; private set; }

    public bool Complete => Done >= ShotCount;

    /// <summary>
    /// Opens the folder and settles the map's pixels. Slow for a world map - belongs on a worker.
    /// <paramref name="hideFrames"/>: keep the numbered pictures out of a phone's gallery.
    /// </summary>
    public MapFilmJob(MapFilmScript script, ProvinceTopology map, string folder, int width, int height, MapFilmStyle style = null,
        bool hideFrames = false)
    {
        _script = script ?? throw new ArgumentNullException(nameof(script));
        ArgumentNullException.ThrowIfNull(map);
        _style = style ?? MapFilmStyle.FromSkin();
        _layout = new MapFilmLayout(width, height);
        _painter = new MapFilmPainter(_layout, _style, map, script.Colours);
        _owners = (ushort[])script.FirstMap.Clone();
        _picture = new byte[_painter.PictureBytes];
        Folder = folder;
        Directory.CreateDirectory(FramesPath);
        if (hideFrames)
        {
            // A phone's gallery would show every frame as a photograph. Not being able to say so is no reason to stop.
            try
            {
                var note = Path.Combine(FramesPath, ".nomedia");
                File.WriteAllBytes(note, Array.Empty<byte>());
                _written.Add(note);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        _unfinishedPath = AnimationPath + Unfinished;
        _animation = new GifFilm(new BufferedStream(File.Create(_unfinishedPath), 1 << 16), _layout.Width, _layout.Height);
        _written.Add(_unfinishedPath);
    }

    /// <summary>
    /// The words of the next frames, up to <paramref name="most"/> of them. On the thread the
    /// lettering works on, and not while a frame is being drawn.
    /// </summary>
    public MapFilmPage[] NextPages(IMapFilmLettering lettering, int most = 1)
    {
        var pages = new MapFilmPage[Math.Clamp(ShotCount - Done, 0, Math.Max(1, most))];
        for (var page = 0; page < pages.Length; page++) pages[page] = _layout.Page(_script.Shots[Done + page], lettering, _style);
        return pages;
    }

    /// <summary>Draws and writes the next frame. On a worker, never two at once.</summary>
    public void Step(MapFilmPage page)
    {
        if (_closed || Complete) return;
        var index = Done;
        if (index > 0)
            foreach (var change in _script.Frames[index - 1].Changes)
                if ((uint)change.Province < (uint)_owners.Length) _owners[change.Province] = change.Owner;
        _painter.Paint(_owners, page, _picture);
        var path = Path.Combine(FramesPath, FrameName(index));
        _written.Add(path);
        DataMapPng.SaveRgb(path, _layout.Width, _layout.Height, _picture, CompressionLevel.Fastest);
        _animation.Add(_picture, _script.Shots[index].HoldCs);
        Done = index + 1;
    }

    public static string FrameName(int index) => "frame_" + (index + 1).ToString("D4", CultureInfo.InvariantCulture) + ".png";

    /// <summary>Closes a whole film: the animation gets its end and its name.</summary>
    public void Finish()
    {
        if (_closed) return;
        _closed = true;
        _animation.Finish();
        _animation.Dispose();
        File.Move(_unfinishedPath, AnimationPath, true);
    }

    /// <summary>Gives the film up and takes back what it wrote. A folder somebody put something else into stays.</summary>
    public void Abandon()
    {
        if (_closed) return;
        _closed = true;
        _animation.Dispose();
        foreach (var path in _written)
            try { File.Delete(path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        foreach (var folder in new[] { FramesPath, Folder })
            try { if (Directory.Exists(folder) && Directory.GetFileSystemEntries(folder).Length == 0) Directory.Delete(folder); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        if (!_closed) Abandon();
    }
}
