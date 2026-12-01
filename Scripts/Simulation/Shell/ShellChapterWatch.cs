using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation.Shell;

/// <summary>
/// Which chapters of the chronicle the interface has still to announce.
///
/// A chapter is not a chronicle line, so the news rail's own memory - the last sequence it has
/// seen - does not cover it. This remembers the number of the newest chapter instead. By number
/// and not by count: a full book stays the same length when a chapter closes. A world met for
/// the first time announces nothing: the chapters a save came with are read in the book.
/// </summary>
public sealed class ShellChapterWatch
{
    private Campaign _world;
    private int _seen;

    /// <summary>The chapters closed since the last call, oldest first, each as one line of news.</summary>
    public IReadOnlyList<NewsFeed.Line> Fresh(Campaign world)
    {
        if (world is null) return Array.Empty<NewsFeed.Line>();
        var chapters = world.Chronicle.Chapters;
        var newest = chapters.Count > 0 ? chapters[^1].Number : 0;
        if (!ReferenceEquals(_world, world))
        {
            _world = world;
            _seen = newest;
            return Array.Empty<NewsFeed.Line>();
        }
        if (newest == _seen) return Array.Empty<NewsFeed.Line>();
        var seen = _seen;
        _seen = newest;
        var lines = new List<NewsFeed.Line>();
        foreach (var chapter in chapters)
            if (chapter.Number > seen && NewsFeed.ChapterLine(world, chapter) is { } line)
                lines.Add(line);
        return lines;
    }
}
