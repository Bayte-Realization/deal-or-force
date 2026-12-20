namespace DealOrForce.Platform;

/// <summary>
/// A campaign can leave its managed scene and texture wrappers alive until the next
/// full collection. Give the menu a few frames to finish the scene switch, then ask
/// for one background collection. Never carry the request into a new campaign.
/// </summary>
internal sealed class AndroidMenuMemory
{
    private const ulong DelayMs = 400;
    private readonly int _generationAtExit;
    private readonly ulong _readyAt;

    internal AndroidMenuMemory(int generationAtExit, ulong readyAt)
    {
        _generationAtExit = generationAtExit;
        _readyAt = readyAt;
    }

    internal bool Pending { get; private set; } = true;

    internal bool TryConsume(bool idle, int collections, ulong now)
    {
        if (!Pending) return false;
        if (!idle || collections != _generationAtExit)
        {
            Pending = false;
            return false;
        }
        if (now < _readyAt || now - _readyAt < DelayMs) return false;
        Pending = false;
        return true;
    }
}
