using System;
using System.IO;
using Godot;

namespace DealOrForce;

/// <summary>Declared package recordings work both loose and inside an imported PCK.
/// A modder does not need the Godot editor just to add an MP3, Ogg or WAV file.</summary>
internal static class AudioAssets
{
    private static string Loose(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        if (!path.StartsWith("res://", StringComparison.Ordinal) && !path.StartsWith("user://", StringComparison.Ordinal))
            return path;
        var globalized = ProjectSettings.GlobalizePath(path);
        if (File.Exists(globalized)) return globalized;
        // Outside the editor, `res://` resolves inside the pack while loose package audio sits under `game/`.
        if (path.StartsWith("res://game/", StringComparison.Ordinal))
        {
            var dataFile = Simulation.GameDataLoader.FindDataFile(path["res://game/".Length..].Split('/', StringSplitOptions.RemoveEmptyEntries));
            if (!string.IsNullOrEmpty(dataFile)) return dataFile;
        }
        return globalized;
    }

    internal static bool Exists(string path) => !string.IsNullOrWhiteSpace(path) &&
        (File.Exists(Loose(path)) || ResourceLoader.Exists(path));

    // Callers already own catalogue path validation and stream lifetime. Prefer the
    // physical package file, so a loose replacement isn't masked by an old import.
    internal static AudioStream Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var loose = Loose(path);
        if (File.Exists(loose)) return Remember(Path.GetExtension(loose).ToLowerInvariant() switch
        {
            ".mp3" => AudioStreamMP3.LoadFromFile(loose),
            ".ogg" => AudioStreamOggVorbis.LoadFromFile(loose),
            ".wav" => AudioStreamWav.LoadFromFile(loose),
            _ => ResourceLoader.Exists(path) ? GD.Load<AudioStream>(path) : null
        }, path, new FileInfo(loose).Length);
        return Remember(ResourceLoader.Exists(path) ? GD.Load<AudioStream>(path) : null, path, -1);
    }

    // Bookkeeping for the memory census (MemoryCensus): which recordings were loaded and how
    // large their files were. Ids, not references, so that nothing here keeps a stream alive.
    private static readonly System.Collections.Generic.List<(ulong Id, string Path, long Bytes)> Loaded = new();
    internal static int LoadedSinceStart { get; private set; }

    private static AudioStream Remember(AudioStream stream, string path, long bytes)
    {
        if (stream is null) return null;
        lock (Loaded)
        {
            LoadedSinceStart++;
            if (Loaded.Count >= 256) Loaded.RemoveAll(entry => !GodotObject.IsInstanceIdValid(entry.Id));
            Loaded.Add((stream.GetInstanceId(), path, bytes));
        }
        return stream;
    }

    /// <summary>The recordings loaded through here that are still in memory. Bytes is the file's size, -1 for an imported one.</summary>
    internal static System.Collections.Generic.List<(AudioStream Stream, string Path, long Bytes)> Alive()
    {
        var alive = new System.Collections.Generic.List<(AudioStream, string, long)>();
        lock (Loaded)
        {
            Loaded.RemoveAll(entry => !GodotObject.IsInstanceIdValid(entry.Id));
            foreach (var entry in Loaded)
                if (GodotObject.InstanceFromId(entry.Id) is AudioStream stream) alive.Add((stream, entry.Path, entry.Bytes));
        }
        return alive;
    }
}
