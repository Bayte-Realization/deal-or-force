using System;

namespace DealOrForce;

/// <summary>
/// How many of its pixels the map is drawn with while the camera moves.
///
/// At rest always all of them. In motion all of them too, until the machine drops its frames for the
/// length of a glance; then a step fewer, and the next gesture starts where this one had to go. A
/// moving picture hides a small difference and shows the stutter. Not a large one: at half the pixels
/// each way the owner saw the map smear under his finger, so it stops well above that. And fewer pixels
/// are kept only if they bought time: a frame that is slow because the world is thinking stays slow, and
/// then there is nothing to pay with a blurred map for.
/// </summary>
public sealed class MotionRenderScale
{
    private static readonly float[] Steps = { 1f, 0.85f, 0.75f, 0.65f };

    /// <summary>The fewest pixels each way, as a share of the screen's own.</summary>
    public const float Floor = 0.65f;

    /// <summary>How long the camera must stand before it counts as resting.</summary>
    public const double HoldSeconds = 0.15;

    // The thirty-a-second target with a fifth to spare: a 30 FPS limit is not slowness.
    private const double SlowFrameSeconds = 0.040;
    private const int SlowFramesToStep = 4;
    // Frames that pay for the canvas being made again say nothing about the new size.
    private const int FramesToSkip = 2;
    private const double FirstTryUpSeconds = 3.0;
    private const double LongestTryUpSeconds = 120.0;
    // The fewest pixels are judged by this many frames, and must take this much off a frame to be kept.
    private const int FramesToJudge = 12;
    private const double WorthKeeping = 0.92;
    private const double FirstLeaveAloneSeconds = 20.0;
    private const double LongestLeaveAloneSeconds = 160.0;
    // Longer than this is a save or a treaty, not the card.
    private const double LongestJudgedFrame = 0.25;

    private int _step;
    private int _slowFrames;
    private int _skip;
    private double _sinceMoved = double.MaxValue;
    private double _heldFor;
    private double _tryUpAfter = FirstTryUpSeconds;
    private bool _stepUpNext;
    private bool _trying;
    private double _fullFrame;
    private double _fewerSum;
    private int _fewerFrames;
    private bool _kept;
    private double _leaveAlone;
    private double _leaveAloneNext = FirstLeaveAloneSeconds;

    /// <summary>The share the map rests at: a step that is no smaller than this would change nothing.</summary>
    public float Rest { get; set; } = 1f;

    /// <summary>Whether the camera moves now, or did a moment ago.</summary>
    public bool Moving { get; private set; }

    /// <summary>The largest share of the screen's pixels, each way, this frame may be drawn with.</summary>
    public float Cap => Moving ? Steps[_step] : 1f;

    public void Frame(bool cameraMoved, double frameSeconds)
    {
        if (!double.IsFinite(frameSeconds) || frameSeconds <= 0.0) return;
        _sinceMoved = cameraMoved ? 0.0 : Math.Min(_sinceMoved + frameSeconds, 1e6);
        var moving = _sinceMoved < HoldSeconds;
        if (moving && !Moving)
        {
            _slowFrames = 0;
            _skip = FramesToSkip;
            if (_stepUpNext && _step > 0) { _step--; _trying = true; }
            _stepUpNext = false;
        }
        Moving = moving;
        if (!moving) return;
        if (_skip > 0) { _skip--; return; }
        _leaveAlone = Math.Max(0.0, _leaveAlone - frameSeconds);
        if (!Worth(Math.Min(frameSeconds, LongestJudgedFrame))) return;

        if (frameSeconds > SlowFrameSeconds)
        {
            _slowFrames++;
            _heldFor = 0.0;
            if (_slowFrames < SlowFramesToStep || _step >= Steps.Length - 1 || _leaveAlone > 0.0) return;
            do _step++; while (_step < Steps.Length - 1 && Steps[_step] > Rest - 0.02f);
            _slowFrames = 0;
            _skip = FramesToSkip;
            if (_trying) _tryUpAfter = Math.Min(LongestTryUpSeconds, _tryUpAfter * 2.0);
            _trying = false;
            return;
        }
        _slowFrames = Math.Max(0, _slowFrames - 1);
        _heldFor += frameSeconds;
        if (_heldFor < _tryUpAfter || _step == 0) return;
        _heldFor = 0.0;
        _trying = false;
        _stepUpNext = true;
    }

    /// <summary>
    /// Whether the fewest pixels are worth having. Frames with all of them are remembered as they go by;
    /// the first frames with the fewest are held against those, once. False when they were given back.
    /// </summary>
    private bool Worth(double frameSeconds)
    {
        if (_step == 0)
        {
            _fullFrame = _fullFrame <= 0.0 ? frameSeconds : _fullFrame + (frameSeconds - _fullFrame) * 0.2;
            _fewerSum = 0.0;
            _fewerFrames = 0;
            _kept = false;
            return true;
        }
        if (_step < Steps.Length - 1 || _kept || _fullFrame <= 0.0) return true;
        _fewerSum += frameSeconds;
        if (++_fewerFrames < FramesToJudge) return true;
        _kept = _fewerSum / _fewerFrames <= _fullFrame * WorthKeeping;
        if (_kept)
        {
            _leaveAloneNext = FirstLeaveAloneSeconds;
            return true;
        }
        _step = 0;
        _slowFrames = 0;
        _skip = FramesToSkip;
        _heldFor = 0.0;
        _stepUpNext = false;
        _trying = false;
        _leaveAlone = _leaveAloneNext;
        _leaveAloneNext = Math.Min(LongestLeaveAloneSeconds, _leaveAloneNext * 2.0);
        return false;
    }
}
