// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Threading;
using System.Threading.Tasks;
using DealOrForce.Simulation;

internal static class FrameWriteTests
{
    [TestSuite("--frame-write-only", Order = 3688, IncludeInDefaultRun = true,
        Description = "Map installation defers while another reader or writer owns the campaign")]
    public static void Run()
    {
        var gate = new CampaignAccessGate();
        Contend(gate, true);
        Contend(gate, false);
        Check(gate.TryEnterRead() && gate.TryEnterRead(), "nested frame reads");
        Check(gate.TryEnterFrameWrite() && gate.IsWriterHeldByCurrentThread, "sole reader can install topology");
        Check(gate.TryEnterFrameWrite(), "a nested write is counted");
        gate.ExitWrite();
        Check(gate.IsWriterHeldByCurrentThread, "inner write leaves the outer lock intact");
        gate.ExitWrite();
        Check(gate.IsHeldByCurrentThread && !gate.IsWriterActive &&
            !Task.Run(() => TryWrite(gate)).GetAwaiter().GetResult(), "upgrading restores the reservation");
        gate.ExitRead();
        Check(gate.IsHeldByCurrentThread, "second read still held");
        gate.ExitRead();
        Check(!gate.IsHeldByCurrentThread && Task.Run(() => TryWrite(gate)).GetAwaiter().GetResult(), "worker can proceed");
    }

    private static bool TryWrite(CampaignAccessGate gate)
    {
        if (!gate.TryEnterFrameWrite()) return false;
        gate.ExitWrite();
        return true;
    }

    private static void Contend(CampaignAccessGate gate, bool writer)
    {
        using var taken = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var other = Task.Factory.StartNew(() =>
        {
            if (writer) gate.EnterWrite();
            else if (!gate.TryEnterRead()) throw new InvalidOperationException("test reader failed");
            try
            {
                taken.Set();
                if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("a frame waited for the other thread");
            }
            finally
            {
                if (writer) gate.ExitWrite();
                else gate.ExitRead();
            }
        }, TaskCreationOptions.LongRunning);
        try
        {
            Check(taken.Wait(TimeSpan.FromSeconds(5)), "other thread acquired campaign");
            Check(!TryWrite(gate) && !gate.IsHeldByCurrentThread, "frame deferred for " + (writer ? "writer" : "reader"));
            if (writer) Check(gate.HasReaderRequested, "request window at the next worker boundary");
            else
            {
                Check(gate.TryEnterRead() && !TryWrite(gate) && gate.IsHeldByCurrentThread,
                    "a failed shared upgrade preserves its own read");
                gate.ExitRead();
            }
        }
        finally { release.Set(); other.GetAwaiter().GetResult(); }
        Check(TryWrite(gate), "a later frame can finish");
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
        Console.WriteLine("PASS map frame write " + message);
    }
}
