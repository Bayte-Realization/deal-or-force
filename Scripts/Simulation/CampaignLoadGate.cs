// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Threading.Tasks;

namespace DealOrForce.Simulation;

/// <summary>One attempt. A worker finishes its own read before the caller
/// checks cancellation. An attached world stays private through the covered draw.</summary>
internal sealed class CampaignLoadGate
{
    private Campaign _pending;
    private TaskCompletionSource<bool> _stopWaiting;
    internal bool CancelRequested { get; private set; }
    internal bool Installing => _pending is not null;
    private bool _finished;

    internal bool Cancel()
    {
        if (_finished || Installing || CancelRequested) return false;
        CancelRequested = true;
        _stopWaiting?.TrySetResult(true);
        return true;
    }

    // A previous save owns its snapshot. Leaving this wait never cancels
    // that write. Once reading starts we must instead drain the worker.
    internal Task WaitForWriter(Task writer)
    {
        Checkpoint();
        if (writer.IsCompleted) return Task.CompletedTask;
        _stopWaiting ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
        return Task.WhenAny(writer, _stopWaiting.Task);
    }

    internal void Checkpoint()
    {
        if (CancelRequested) throw new OperationCanceledException();
    }

    // Suspending the application also stops map presentation. Give the
    // renderer the usual time to make progress after it can draw again.
    internal static bool MapStalled(ulong now, ulong progressAt, ulong resumedAt)
    {
        var since = Math.Max(progressAt, resumedAt);
        return now > since && now - since > 120_000;
    }

    internal void BeginInstall(Campaign next, ScenarioCatalogScope catalogs)
    {
        Checkpoint();
        if (_finished || Installing) throw new InvalidOperationException();
        _pending = next ?? throw new ArgumentNullException(nameof(next));
        catalogs.Commit();
    }

    internal void Presented(Campaign current)
    {
        Checkpoint();
        if (_finished || !Installing || !ReferenceEquals(current, _pending))
            throw new InvalidOperationException(Loc.Get("loading.world_changed"));
        _finished = true;
        _pending = null;
    }

    // Both the target and the currently bound world matter. A queued save
    // for the previous campaign must never land in the replacement's slot.
    internal static bool CanWrite(Campaign requested, Campaign current, CampaignLoadGate load) =>
        requested is not null && ReferenceEquals(requested, current) && !ReferenceEquals(requested, load?._pending);
}
