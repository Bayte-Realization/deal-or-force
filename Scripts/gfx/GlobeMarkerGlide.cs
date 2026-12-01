using System.Collections.Generic;
using Godot;

namespace DealOrForce;

/// <summary>
/// Fleets and long-range formations between one look at the world and the next.
///
/// Where they are is read from the world, and at the top speed the world is read a few times a second: set straight
/// down where they were read, they stood still and leapt. A marker now sails from where it is drawn to where it was
/// last read, in about the time until the next reading, and is never more than one reading behind. A leap too long
/// to be a voyage - a fleet based elsewhere, another projection, a loaded world - is still a leap.
/// </summary>
public sealed partial class GlobePresentation
{
    private sealed class MarkerGlide
    {
        public Vector3 From, To;
        public float Gone, Span;
        public bool Moving;
    }

    /// <summary>Further than this in one reading is not sailing (the globe's radius is <see cref="GlobeRadius"/>).</summary>
    private const float GlideLeap = GlobeRadius * 0.30f;

    private readonly Dictionary<ulong, MarkerGlide> _markerGlides = new();
    private readonly List<(Node3D Node, MarkerGlide Glide)> _markersGliding = new();
    private float _fleetReadSeconds = 0.25f;
    private float _supportReadSeconds = 0.35f;
    private ulong _fleetReadMsec;

    /// <summary>How long the world is usually left alone between two readings of the fleets.</summary>
    private void NoteFleetReading()
    {
        var now = Time.GetTicksMsec();
        if (_fleetReadMsec > 0 && now > _fleetReadMsec && now - _fleetReadMsec < 2000)
            _fleetReadSeconds = Mathf.Lerp(_fleetReadSeconds, Mathf.Clamp((now - _fleetReadMsec) / 1000f, 0.03f, 1.2f), 0.35f);
        _fleetReadMsec = now;
    }

    /// <summary>Sends a marker to where the world says it is. On the flat map, where places move with the camera, it is put there.</summary>
    private void SendMarker(Node3D node, Vector3 target, float seconds)
    {
        var id = node.GetInstanceId();
        if (!_markerGlides.TryGetValue(id, out var glide))
        {
            _markerGlides[id] = glide = new MarkerGlide();
            node.Position = target;
            glide.To = target;
            return;
        }
        var paused = CurrentRenderSnapshot() is { Version: > 0, IsPaused: true };
        if (_flatMap || paused || node.Position.DistanceSquaredTo(target) > GlideLeap * GlideLeap)
        {
            if (node.Position != target) node.Position = target;
            glide.To = target;
            glide.Moving = false;
            return;
        }
        if (glide.To == target && (glide.Moving || node.Position == target)) return;
        glide.From = node.Position;
        glide.To = target;
        glide.Gone = 0f;
        glide.Span = Mathf.Max(0.03f, seconds * 1.08f);
        if (!glide.Moving) _markersGliding.Add((node, glide));
        glide.Moving = true;
    }

    /// <summary>One frame of every voyage under way; costs nothing when none is.</summary>
    private void SailMarkers(float delta)
    {
        for (var index = _markersGliding.Count - 1; index >= 0; index--)
        {
            var (node, glide) = _markersGliding[index];
            if (!glide.Moving || !IsInstanceValid(node)) { glide.Moving = false; _markersGliding.RemoveAt(index); continue; }
            glide.Gone += delta;
            var share = Mathf.Clamp(glide.Gone / glide.Span, 0f, 1f);
            // Over the sphere, not through it.
            var point = glide.From.Lerp(glide.To, share).Normalized() * Mathf.Lerp(glide.From.Length(), glide.To.Length(), share);
            node.Position = point;
            if (!_flatMap) OrientSurfaceCounter(node, point.Normalized());
            if (share < 1f) continue;
            glide.Moving = false;
            _markersGliding.RemoveAt(index);
        }
        // Markers come and go with their fleets; the table is let go when it has outgrown them.
        if (_markerGlides.Count > 4096) _markerGlides.Clear();
    }
}
