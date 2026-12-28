// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using DealOrForce.Simulation.Kernels;
using Belief = DealOrForce.Simulation.Kernels.NativeSocialPlan.Belief;

namespace DealOrForce.Simulation;

public static partial class SocialMemory
{
    // Keep references on the managed side. A worker owns this scratch only
    // for a synchronous stage and releases all references before it yields.
    private const int ImageBatchSize = 512;
    private const int MinimumImageBatch = 32;

    private struct PendingImage
    {
        internal Nation Audience;
        internal string Key;
        internal PublicImage Image;
        internal float Target;
        internal int Window;
    }

    private sealed class ImageScratch
    {
        internal readonly Belief[] Rows = new Belief[ImageBatchSize];
        internal readonly PendingImage[] Pending = new PendingImage[ImageBatchSize];
        internal NativeSocialPlan.Story[] Stories;
        internal int Count;
    }

    [ThreadStatic] private static ImageScratch _imageScratch;

    private readonly struct ImageRates(Defines rules, int days)
    {
        internal readonly int Days = days;
        internal readonly float Decay = MathF.Exp(-days / MathF.Max(1f, rules.SocialIncidentDecayDays));
        internal readonly float Memory = PublicImage.Step(days, rules.SocialEntrenchmentDays);
        internal readonly float Response = PublicImage.Step(days, rules.SocialResponseDays);

        internal Belief Read(Defines policy, PublicImage image, float target, int elapsed)
        {
            var rates = elapsed == Days ? this : new ImageRates(policy, elapsed);
            var row = new Belief
            {
                Target = target, Decay = rates.Decay, Memory = rates.Memory,
                Response = rates.Response, Days = elapsed, LastIncident = -1
            };
            if (image is null) return row;
            row.Esteem = image.Esteem;
            row.Incident = image.Incident;
            row.Familiarity = image.Familiarity;
            row.Entrenchment = image.Entrenchment;
            if (image.Entrenchment != 0f)
                row.Response = PublicImage.Step(elapsed, policy.SocialResponseDays * (1f + image.Entrenchment));
            row.Consistent = image.ConsistentDays;
            row.Status = image.Status;
            row.LastIncident = image.LastIncidentDay;
            return row;
        }
    }

    private readonly struct ImageWalk(Campaign campaign, NativeSocialPlan plan, int interval)
    {
        internal readonly NativeSocialPlan Plan = plan;
        internal readonly int Day = campaign.ElapsedDays, Interval = interval;
        internal readonly Defines Rules = campaign.Defines;
        internal readonly ImageRates Rates = new(campaign.Defines, Math.Min(3650, interval));
    }

    private static void ReviewImageBatch(Campaign c, NativeSocialPlan plan, int from, int to, int interval)
    {
        var buffer = _imageScratch ??= new();
        var walk = new ImageWalk(c, plan, interval);
        var pack = KernelTelemetry.Begin();
        try
        {
            for (int i = from; i < to; i++)
            {
                var visits = plan.VisitsAt(i);
                var audience = plan.AudienceAt(i);
                if (buffer.Count + visits.Length > ImageBatchSize)
                {
                    FlushImages(c, plan, buffer, pack);
                    pack = KernelTelemetry.Begin();
                }
                var comparer = audience.PublicImages.Comparer;
                var saved = buffer.Count;
                if (visits.Length <= ImageBatchSize &&
                    (comparer == StringComparer.Ordinal || comparer == EqualityComparer<string>.Default) &&
                    PackImages(walk, audience, visits, buffer)) continue;
                // A custom comparer or a new tag can merge subjects. Keep
                // the window-by-window managed semantics for this audience.
                Array.Clear(buffer.Pending, saved, buffer.Count - saved);
                buffer.Count = saved;
                FlushImages(c, plan, buffer, pack);
                ReviewVisits(c, plan, audience, visits, interval);
                pack = KernelTelemetry.Begin();
            }
            FlushImages(c, plan, buffer, pack);
        }
        finally
        {
            if (buffer.Count != 0)
            {
                Array.Clear(buffer.Pending, 0, buffer.Count);
                buffer.Count = 0;
            }
        }
    }

    private static bool PackImages(in ImageWalk walk, Nation audience,
        ReadOnlySpan<NativeSocialPlan.Visit> visits, ImageScratch buffer)
    {
        // A short list fits the direct walk. For a busy campaign, finish
        // probing a long list before chasing the scattered image objects.
        if (visits.Length >= MinimumImageBatch && walk.Plan.Count > ImageBatchSize)
            return PackLongList(walk, audience, visits, buffer);

        foreach (ref readonly var visit in visits)
        {
            var subject = walk.Plan.SubjectAt(visit.Subject);
            var key = NationKey(subject);
            if (!ReferenceEquals(key, walk.Plan.KeyAt(visit.Subject))) return false;
            if (audience.PublicImages.TryGetValue(key, out var image) && image is null) return false;
            AppendImage(walk, audience, subject.Id, key, image, visit, buffer);
        }
        return true;
    }

    private static bool PackLongList(in ImageWalk walk, Nation audience,
        ReadOnlySpan<NativeSocialPlan.Visit> visits, ImageScratch buffer)
    {
        int start = buffer.Count;
        // Reserve the entire range so a failed lookup or an exception releases
        // every reference through the caller's existing rollback and finally.
        buffer.Count += visits.Length;
        for (int i = 0; i < visits.Length; i++)
        {
            var id = visits[i].Subject;
            var subject = walk.Plan.SubjectAt(id);
            var key = walk.Plan.KeyAt(id);
            if (subject.Id != id || !ReferenceEquals(key, NationKey(subject))) return false;
            if (audience.PublicImages.TryGetValue(key, out var image) && image is null) return false;
            buffer.Pending[start + i].Image = image;
        }
        // Each visit produces at most one row. Compacting forward cannot
        // overwrite an unread lookup, including when several keys alias.
        buffer.Count = start;
        try
        {
            for (int i = 0; i < visits.Length; i++)
            {
                ref readonly var visit = ref visits[i];
                var image = buffer.Pending[start + i].Image;
                AppendImage(walk, audience, visit.Subject, walk.Plan.KeyAt(visit.Subject), image, visit, buffer);
            }
        }
        finally
        {
            int unused = start + visits.Length - buffer.Count;
            if (unused > 0) Array.Clear(buffer.Pending, buffer.Count, unused);
        }
        return true;
    }

    private static void AppendImage(in ImageWalk walk, Nation audience, int id, string key,
        PublicImage image, in NativeSocialPlan.Visit visit, ImageScratch buffer)
    {
        var previous = image?.LastReviewDay ?? -1;
        if (!Due(walk.Day, audience.Id + id, previous, walk.Interval)) return;
        if (image is null && MathF.Abs(visit.Target) < 0.02f) return;
        int days = previous < 0 ? 1 : Math.Min(3650, walk.Day - previous);
        var slot = buffer.Count++;
        buffer.Pending[slot] = new PendingImage
        {
            Audience = audience, Key = key, Image = image, Target = visit.Target, Window = visit.Window
        };
        buffer.Rows[slot] = walk.Rates.Read(walk.Rules, image, visit.Target, days);
    }

    private static void FlushImages(Campaign c, NativeSocialPlan plan, ImageScratch buffer, long pack)
    {
        var count = buffer.Count;
        if (count == 0) return;
        const KernelId id = KernelId.SocialPlan;
        KernelTelemetry.EndPack(id, pack);
        int day = c.ElapsedDays;
        var started = KernelTelemetry.Begin();
        var success = count >= MinimumImageBatch && plan.TryReviewImages(buffer.Rows.AsSpan(0, count),
            day, c.Defines.SocialLabelMinimumDays);
        if (success) KernelTelemetry.RecordSuccess(id, started, count);
        else KernelTelemetry.RecordFallback(id, count < MinimumImageBatch
            ? KernelFallbackReason.ThresholdSkipped : KernelFallbackReason.NativeError, started, count);
        var apply = KernelTelemetry.Begin();
#if DOF_KERNEL_TELEMETRY
        if (success && CheckSocialPlan) VerifyImages(c, buffer);
#endif
        ApplyImages(c, buffer, success);
        Array.Clear(buffer.Pending, 0, count);
        buffer.Count = 0;
        KernelTelemetry.EndApply(id, apply);
    }

    private static void ApplyImages(Campaign c, ImageScratch buffer, bool success)
    {
        int day = c.ElapsedDays;
        for (int i = 0; i < buffer.Count; i++)
        {
            ref readonly var request = ref buffer.Pending[i];
            var image = request.Image;
            // Distinct keys can still point at one instance in a scripted
            // world. Only a second visit in its original window can prune it.
            if (image is not null && image.LastReviewDay == day)
            {
                ApplyShared(c, buffer.Pending.AsSpan(0, i), request);
                continue;
            }
            if (!success)
            {
                ApplyForeignReview(c, request.Audience, request.Key, image, request.Target);
                continue;
            }
            PublishImage(request, buffer.Rows[i], day);
        }
    }

    private static void ApplyShared(Campaign c, ReadOnlySpan<PendingImage> previous, in PendingImage request)
    {
        foreach (ref readonly var first in previous)
        {
            if (first.Image != request.Image) continue;
            if (first.Audience == request.Audience && first.Window == request.Window)
                ApplyForeignReview(c, request.Audience, request.Key, request.Image, request.Target);
            break;
        }
    }

    private static void PublishImage(in PendingImage request, in Belief result, int day)
    {
        var image = request.Image ?? Image(request.Audience, request.Key, true);
        image.Esteem = result.Esteem;
        image.Incident = result.Incident;
        image.Familiarity = result.Familiarity;
        image.Entrenchment = result.Entrenchment;
        image.Target = result.Target;
        image.ConsistentDays = result.Consistent;
        image.Status = result.Status;
        image.LastReviewDay = day;
        if (result.Forget != 0) request.Audience.PublicImages.Remove(request.Key);
    }

#if DOF_KERNEL_TELEMETRY
    internal static long VerifiedSocialImages;

    private static void VerifyImages(Campaign c, ImageScratch buffer)
    {
        var oracle = new PublicImage();
        var empty = new PublicImage();
        for (int i = 0; i < buffer.Count; i++)
        {
            ref readonly var pending = ref buffer.Pending[i];
            var source = pending.Image ?? empty;
            oracle.Esteem = source.Esteem;
            oracle.Incident = source.Incident;
            oracle.Familiarity = source.Familiarity;
            oracle.Entrenchment = source.Entrenchment;
            oracle.ConsistentDays = source.ConsistentDays;
            oracle.Status = source.Status;
            oracle.LastReviewDay = source.LastReviewDay;
            oracle.LastIncidentDay = source.LastIncidentDay;
            oracle.Review(c.ElapsedDays, pending.Target, c.Defines);
            ref readonly var result = ref buffer.Rows[i];
            if (!ExactImage(result, oracle) ||
                (result.Forget != 0) != ShouldForget(c.ElapsedDays, oracle, pending.Target))
                throw new InvalidOperationException($"Day {c.ElapsedDays}, image {pending.Audience.Id} / {pending.Key} differs.");
        }
        System.Threading.Interlocked.Add(ref VerifiedSocialImages, buffer.Count);
    }

    private static bool ExactImage(in Belief result, PublicImage oracle)
    {
        static int Bits(float value) => BitConverter.SingleToInt32Bits(value);
        if (result.Consistent != oracle.ConsistentDays || result.Status != oracle.Status) return false;
        if (Bits(result.Esteem) != Bits(oracle.Esteem) || Bits(result.Incident) != Bits(oracle.Incident)) return false;
        if (Bits(result.Familiarity) != Bits(oracle.Familiarity) || Bits(result.Target) != Bits(oracle.Target)) return false;
        return Bits(result.Entrenchment) == Bits(oracle.Entrenchment);
    }
#endif
}
