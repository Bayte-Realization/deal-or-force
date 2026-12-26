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
        internal int Count;
    }

    [ThreadStatic] private static ImageScratch _imageScratch;

    private readonly struct ImageRates(Defines rules, int days)
    {
        internal readonly int Days = days;
        internal readonly float Decay = MathF.Exp(-days / MathF.Max(1f, rules.SocialIncidentDecayDays));
        internal readonly float Memory = PublicImage.Step(days, rules.SocialEntrenchmentDays);
        internal readonly float Response = PublicImage.Step(days, rules.SocialResponseDays);
    }

    private static void ReviewImageBatch(Campaign c, NativeSocialPlan plan, int from, int to, int interval)
    {
        var buffer = _imageScratch ??= new();
        var rates = new ImageRates(c.Defines, Math.Min(3650, interval));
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
                    PackImages(c, plan, audience, visits, buffer, rates, interval)) continue;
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

    private static bool PackImages(Campaign c, NativeSocialPlan plan, Nation audience,
        ReadOnlySpan<NativeSocialPlan.Visit> visits, ImageScratch buffer, in ImageRates common, int interval)
    {
        var day = c.ElapsedDays;
        var rules = c.Defines;
        foreach (ref readonly var visit in visits)
        {
            var subject = plan.SubjectAt(visit.Subject);
            var key = NationKey(subject);
            if (!ReferenceEquals(key, plan.KeyAt(visit.Subject))) return false;
            if (audience.PublicImages.TryGetValue(key, out var image) && image is null) return false;
            var previous = image?.LastReviewDay ?? -1;
            if (!Due(day, audience.Id + subject.Id, previous, interval) ||
                image is null && MathF.Abs(visit.Target) < 0.02f) continue;
            int days = previous < 0 ? 1 : Math.Min(3650, day - previous);
            var rates = days == common.Days ? common : new ImageRates(rules, days);
            float entrenched = image?.Entrenchment ?? 0f;
            var slot = buffer.Count++;
            buffer.Pending[slot] = new PendingImage
            {
                Audience = audience, Key = key, Image = image, Target = visit.Target, Window = visit.Window
            };
            buffer.Rows[slot] = new Belief
            {
                Esteem = image?.Esteem ?? 0f, Incident = image?.Incident ?? 0f,
                Familiarity = image?.Familiarity ?? 0f, Entrenchment = entrenched, Target = visit.Target,
                Decay = rates.Decay, Memory = rates.Memory,
                Response = entrenched == 0f ? rates.Response :
                    PublicImage.Step(days, rules.SocialResponseDays * (1f + entrenched)),
                Consistent = image?.ConsistentDays ?? 0, Status = image?.Status ?? 0,
                Days = days, LastIncident = image?.LastIncidentDay ?? -1
            };
        }
        return true;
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
        for (int i = 0; i < count; i++)
        {
            ref readonly var request = ref buffer.Pending[i];
            var image = request.Image;
            // Distinct keys can still point at one instance in a scripted
            // world. Only a second visit in its original window can prune it.
            if (image is not null && image.LastReviewDay == day)
            {
                for (int previous = 0; previous < i; previous++)
                {
                    ref readonly var first = ref buffer.Pending[previous];
                    if (first.Image != image) continue;
                    if (first.Audience == request.Audience && first.Window == request.Window)
                        ApplyForeignReview(c, request.Audience, request.Key, image, request.Target);
                    break;
                }
                continue;
            }
            if (!success)
            {
                ApplyForeignReview(c, request.Audience, request.Key, image, request.Target);
                continue;
            }
            ref readonly var result = ref buffer.Rows[i];
            image ??= Image(request.Audience, request.Key, true);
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
        Array.Clear(buffer.Pending, 0, count);
        buffer.Count = 0;
        KernelTelemetry.EndApply(id, apply);
    }

#if DOF_KERNEL_TELEMETRY
    internal static long VerifiedSocialImages;

    private static void VerifyImages(Campaign c, ImageScratch buffer)
    {
        static int Bits(float value) => BitConverter.SingleToInt32Bits(value);
        var oracle = new PublicImage();
        for (int i = 0; i < buffer.Count; i++)
        {
            ref readonly var pending = ref buffer.Pending[i];
            var source = pending.Image;
            oracle.Esteem = source?.Esteem ?? 0f;
            oracle.Incident = source?.Incident ?? 0f;
            oracle.Familiarity = source?.Familiarity ?? 0f;
            oracle.Entrenchment = source?.Entrenchment ?? 0f;
            oracle.ConsistentDays = source?.ConsistentDays ?? 0;
            oracle.Status = source?.Status ?? 0;
            oracle.LastReviewDay = source?.LastReviewDay ?? -1;
            oracle.LastIncidentDay = source?.LastIncidentDay ?? -1;
            oracle.Review(c.ElapsedDays, pending.Target, c.Defines);
            ref readonly var result = ref buffer.Rows[i];
            if (Bits(result.Esteem) != Bits(oracle.Esteem) || Bits(result.Incident) != Bits(oracle.Incident) ||
                Bits(result.Familiarity) != Bits(oracle.Familiarity) ||
                Bits(result.Entrenchment) != Bits(oracle.Entrenchment) || Bits(result.Target) != Bits(oracle.Target) ||
                result.Consistent != oracle.ConsistentDays || result.Status != oracle.Status ||
                (result.Forget != 0) != ShouldForget(c.ElapsedDays, oracle, pending.Target))
                throw new InvalidOperationException($"Day {c.ElapsedDays}, image {pending.Audience.Id} / {pending.Key} differs.");
        }
        System.Threading.Interlocked.Add(ref VerifiedSocialImages, buffer.Count);
    }
#endif
}
