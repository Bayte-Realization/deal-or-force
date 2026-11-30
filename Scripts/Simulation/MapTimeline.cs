using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>
    /// How often the political map is written into the campaign's map timeline, in years
    /// (MapTimeline). Zero or less: it is not kept.
    /// </summary>
    public int MapTimelineYears { get; set; } = 1;
}

public sealed partial class Campaign
{
    /// <summary>Who owned which province, year by year (MapTimeline). Saved; never read by the simulation.</summary>
    public readonly MapTimeline MapTimeline = new();
}

/// <summary>One province that changed owner between two frames, and its new owner's map index (0: nobody).</summary>
public readonly record struct MapTimelineChange(int Province, ushort Owner);

/// <summary>One frame of the timeline: the day and year it was taken, and what changed since the frame before.</summary>
public sealed record MapTimelineFrame(int Day, int Year, IReadOnlyList<MapTimelineChange> Changes);

/// <summary>
/// The political map through the years, kept small enough to carry for a thousand of them.
///
/// It is what a "the map over three hundred years" film is cut from, and it has to be recorded
/// while the years pass: the chronicle forgets, and a save holds one day. So the first frame is
/// the whole map - every province's owner - and every later frame is only the provinces whose
/// owner differs from the frame before: each one the distance from the previous changed province
/// and the new owner, both written as short numbers. A year in which no border moved costs four
/// bytes. Ownership and not control: an occupation is not a border until a peace makes it one.
///
/// Like the chapters beside it (ChronicleChapters) it reads the world and writes only to itself:
/// nothing in the simulation asks it anything, it is not in the fingerprint, and it does not
/// know who is playing.
/// </summary>
public sealed class MapTimeline
{
    private const byte Version = 1;

    private readonly object _gate = new();
    private ushort[] _base;
    private ushort[] _last;
    private int _baseDay, _baseYear, _lastDay, _lastYear;
    private byte[] _frames = Array.Empty<byte>();
    private int _length, _frameCount;
    private long _changes;

    /// <summary>Whether a first map has been taken.</summary>
    public bool Started { get { lock (_gate) return _base is not null; } }

    /// <summary>Frames after the first map.</summary>
    public int FrameCount { get { lock (_gate) return _frameCount; } }

    /// <summary>Province changes written in all the frames together.</summary>
    public long Changes { get { lock (_gate) return _changes; } }

    /// <summary>Provinces the timeline was begun with, or 0.</summary>
    public int ProvinceCount { get { lock (_gate) return _base is null ? 0 : _base.Length - 1; } }

    /// <summary>The year of the first map and of the newest frame.</summary>
    public (int First, int Last) Years { get { lock (_gate) return (_baseYear, _lastYear); } }

    /// <summary>Bytes the frames take, without the first map.</summary>
    public int FrameBytes { get { lock (_gate) return _length; } }

    /// <summary>
    /// What the timeline holds in memory: the first map and the newest one at two bytes a
    /// province, and the frames' buffer as it is allocated.
    /// </summary>
    public long MemoryBytes
    {
        get { lock (_gate) return (_base?.Length ?? 0) * 2L + (_last?.Length ?? 0) * 2L + _frames.Length; }
    }

    /// <summary>Once a day, at the end of it; on all but one day a year it is two comparisons.</summary>
    internal static void Tick(Campaign c)
    {
        if (c?.ProvinceMap is not { } map) return;
        var every = c.Defines?.MapTimelineYears ?? 0;
        if (every <= 0) return;
        c.MapTimeline.Step(map.ProvinceToNation, map.ProvinceCount, c.ElapsedDays, c.Date.Year, every);
    }

    /// <summary>
    /// Take the first map, or a frame once <paramref name="every"/> years have passed since the
    /// last. A map with another number of provinces than the timeline was begun with is another
    /// map: the timeline begins again from it.
    /// </summary>
    internal void Step(ushort[] owners, int provinces, int day, int year, int every = 1)
    {
        if (owners is null || provinces <= 0 || owners.Length <= provinces) return;
        lock (_gate)
        {
            if (_base is null || _base.Length != provinces + 1)
            {
                _base = new ushort[provinces + 1];
                Array.Copy(owners, _base, provinces + 1);
                _base[0] = 0;
                _last = (ushort[])_base.Clone();
                _baseDay = _lastDay = day;
                _baseYear = _lastYear = year;
                _frames = Array.Empty<byte>();
                _length = _frameCount = 0;
                _changes = 0;
                return;
            }
            if (year - _lastYear < Math.Max(1, every)) return;
            var changed = 0;
            for (var province = 1; province <= provinces; province++)
                if (owners[province] != _last[province]) changed++;
            Write((uint)Math.Max(0, day - _lastDay));
            Write((uint)Math.Max(0, year - _lastYear));
            Write((uint)changed);
            var previous = 0;
            for (var province = 1; province <= provinces && changed > 0; province++)
            {
                if (owners[province] == _last[province]) continue;
                Write((uint)(province - previous));
                Write(owners[province]);
                _last[province] = owners[province];
                previous = province;
                changed--;
                _changes++;
            }
            _lastDay = Math.Max(_lastDay, day);
            _lastYear = year;
            _frameCount++;
        }
    }

    /// <summary>The first map: the owner of each province, by province id (index 0 unused). A copy.</summary>
    public ushort[] FirstMap()
    {
        lock (_gate) return _base is null ? Array.Empty<ushort>() : (ushort[])_base.Clone();
    }

    /// <summary>Every frame after the first map, oldest first.</summary>
    public IReadOnlyList<MapTimelineFrame> Frames()
    {
        lock (_gate)
        {
            var frames = new List<MapTimelineFrame>(_frameCount);
            if (_base is null) return frames;
            int at = 0, day = _baseDay, year = _baseYear;
            for (var frame = 0; frame < _frameCount; frame++)
            {
                day += (int)Read(_frames, ref at);
                year += (int)Read(_frames, ref at);
                var count = (int)Read(_frames, ref at);
                var changes = new MapTimelineChange[count];
                var province = 0;
                for (var index = 0; index < count; index++)
                {
                    province += (int)Read(_frames, ref at);
                    changes[index] = new MapTimelineChange(province, (ushort)Read(_frames, ref at));
                }
                frames.Add(new MapTimelineFrame(day, year, changes));
            }
            return frames;
        }
    }

    /// <summary>
    /// The map as it stood after <paramref name="frame"/> frames (0: the first map), by province
    /// id. What a film draws: begin here and apply each later frame's changes in turn.
    /// </summary>
    public ushort[] MapAfter(int frame)
    {
        var map = FirstMap();
        if (map.Length == 0) return map;
        var frames = Frames();
        for (var index = 0; index < frame && index < frames.Count; index++)
            foreach (var change in frames[index].Changes)
                if ((uint)change.Province < (uint)map.Length) map[change.Province] = change.Owner;
        return map;
    }

    /// <summary>
    /// The timeline as a save holds it, or null when there is none: a version, the first map in
    /// runs of one owner, and the frames as they are kept.
    /// </summary>
    internal byte[] Export()
    {
        lock (_gate)
        {
            if (_base is null) return null;
            var head = new List<byte>(_base.Length / 4 + 32) { Version };
            Write(head, (uint)(_base.Length - 1));
            Write(head, Zigzag(_baseDay));
            Write(head, Zigzag(_baseYear));
            for (var province = 1; province < _base.Length;)
            {
                var run = 1;
                while (province + run < _base.Length && _base[province + run] == _base[province]) run++;
                Write(head, _base[province]);
                Write(head, (uint)run);
                province += run;
            }
            Write(head, (uint)_frameCount);
            Write(head, (uint)_length);
            var blob = new byte[head.Count + _length];
            head.CopyTo(blob);
            Array.Copy(_frames, 0, blob, head.Count, _length);
            return blob;
        }
    }

    /// <summary>
    /// A save's timeline back in place. A save without one, or with one this build cannot read,
    /// leaves the timeline empty: the next day begins it from the map as it is found.
    /// </summary>
    internal void Restore(byte[] blob)
    {
        lock (_gate)
        {
            _base = _last = null;
            _frames = Array.Empty<byte>();
            _length = _frameCount = 0;
            _changes = 0;
            _baseDay = _baseYear = _lastDay = _lastYear = 0;
            if (blob is not { Length: > 4 } || blob[0] != Version) return;
            try
            {
                var at = 1;
                var provinces = (int)Read(blob, ref at);
                if (provinces <= 0 || provinces > ushort.MaxValue) return;
                var baseDay = Unzigzag(Read(blob, ref at));
                var baseYear = Unzigzag(Read(blob, ref at));
                var first = new ushort[provinces + 1];
                for (var province = 1; province <= provinces;)
                {
                    var owner = (ushort)Read(blob, ref at);
                    var run = (int)Read(blob, ref at);
                    if (run <= 0 || province + run > provinces + 1) return;
                    Array.Fill(first, owner, province, run);
                    province += run;
                }
                var frameCount = (int)Read(blob, ref at);
                var length = (int)Read(blob, ref at);
                if (frameCount < 0 || length < 0 || at + length != blob.Length) return;
                var frames = new byte[length];
                Array.Copy(blob, at, frames, 0, length);

                // The newest map is the first with every frame applied; the same walk proves the frames whole.
                var last = (ushort[])first.Clone();
                int read = 0, day = baseDay, year = baseYear;
                long changes = 0;
                for (var frame = 0; frame < frameCount; frame++)
                {
                    day += (int)Read(frames, ref read);
                    year += (int)Read(frames, ref read);
                    var count = (int)Read(frames, ref read);
                    var province = 0;
                    for (var index = 0; index < count; index++)
                    {
                        province += (int)Read(frames, ref read);
                        var owner = (ushort)Read(frames, ref read);
                        if (province <= 0 || province > provinces) return;
                        last[province] = owner;
                        changes++;
                    }
                }
                if (read != length) return;
                _base = first;
                _last = last;
                _baseDay = baseDay;
                _baseYear = baseYear;
                _lastDay = day;
                _lastYear = year;
                _frames = frames;
                _length = length;
                _frameCount = frameCount;
                _changes = changes;
            }
            catch (IndexOutOfRangeException)
            {
                // A blob cut short reads past its end: the same as no timeline.
            }
        }
    }

    private void Write(uint value)
    {
        if (_length + 5 > _frames.Length) Array.Resize(ref _frames, Math.Max(64, _frames.Length * 2));
        while (value >= 0x80)
        {
            _frames[_length++] = (byte)(value | 0x80);
            value >>= 7;
        }
        _frames[_length++] = (byte)value;
    }

    private static void Write(List<byte> into, uint value)
    {
        while (value >= 0x80)
        {
            into.Add((byte)(value | 0x80));
            value >>= 7;
        }
        into.Add((byte)value);
    }

    private static uint Read(byte[] from, ref int at)
    {
        uint value = 0;
        for (var shift = 0; shift < 35; shift += 7)
        {
            var part = from[at++];
            value |= (uint)(part & 0x7F) << shift;
            if (part < 0x80) return value;
        }
        throw new IndexOutOfRangeException();
    }

    private static uint Zigzag(int value) => (uint)((value << 1) ^ (value >> 31));

    private static int Unzigzag(uint value) => (int)(value >> 1) ^ -(int)(value & 1);
}
