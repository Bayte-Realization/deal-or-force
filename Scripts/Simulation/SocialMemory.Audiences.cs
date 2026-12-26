// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

public static partial class SocialMemory
{
    private readonly record struct AudienceReview(RelationReviewTable Table, int Interval, bool Habits, bool Images)
    {
        internal NativeSocialPlan Contacts { get; init; }
    }

    private readonly record struct Narrative(Nation Subject, PublicImage Image);
    [ThreadStatic] private static List<Narrative> _uninvolvedScratch;

    private static bool ActiveStory(PublicImage existing, int day, int interval)
    {
        if (!ReviewIntervalPassed(day, existing.LastReviewDay, interval)) return false;
        // Leave inert images to ForgetTheGone instead of refreshing them.
        return !(existing.Status == 0 && MathF.Abs(existing.Esteem) < 0.015f &&
            MathF.Abs(existing.Incident) < 0.01f &&
            (existing.LastIncidentDay < 0 || day - existing.LastIncidentDay > 365));
    }

    private static Nation Unconnected(Campaign c, Nation audience, string key, Dictionary<string, Nation> subjects)
    {
        if (!subjects.TryGetValue(key, out var subject) || subject.Id == audience.Id) return null;
        if (subject.Population <= 0 && subject.Movement is not { Dissolved: false }) return null;
        return CampaignDiplomacy.Peek(c, audience.Id, subject.Id) is null ? subject : null;
    }

    // PublicImages can shrink during review. Capture the candidates in
    // dictionary order before changing even one image.
    private static void ReviewNarratives(Campaign c, Nation audience, in AudienceReview walk)
    {
        var pending = _uninvolvedScratch ??= new();
        var subjects = walk.Table.Subjects;
        var comparer = audience.PublicImages.Comparer;
        var plan = comparer == StringComparer.Ordinal || comparer == EqualityComparer<string>.Default
            ? walk.Contacts : null;
        pending.Clear();
        try
        {
            foreach (var (key, image) in audience.PublicImages)
            {
                if (!ActiveStory(image, c.ElapsedDays, walk.Interval)) continue;
                var subject = plan is null
                    ? Unconnected(c, audience, key, subjects)
                    : plan.Unconnected(c, audience.Id, key, image, subjects);
                if (subject is not null) pending.Add(new(subject, image));
            }
            if (pending.Count != 0) ReviewStories(c, audience, CollectionsMarshal.AsSpan(pending), plan);
        }
        finally { pending.Clear(); }
    }

    private static void ReviewStories(Campaign c, Nation audience, ReadOnlySpan<Narrative> subjects, NativeSocialPlan plan)
    {
        while (!subjects.IsEmpty)
        {
            int count = Math.Min(ImageBatchSize, subjects.Length);
            var page = subjects[..count];
            if (plan is null || count < MinimumImageBatch || !TryStories(c, audience, page, plan))
                foreach (ref readonly var item in page) ReviewForeign(c, audience, item.Subject, null);
            subjects = subjects[count..];
        }
    }

    private static bool TryStories(Campaign c, Nation audience, ReadOnlySpan<Narrative> page, NativeSocialPlan plan)
    {
        const KernelId kernel = KernelId.SocialAudience;
        var scratch = _imageScratch ??= new();
        scratch.Stories ??= new NativeSocialPlan.Story[ImageBatchSize];
        long pack = KernelTelemetry.Begin();
        try
        {
            if (!PackStories(c, audience, page, scratch)) return false;
            int count = scratch.Count;
            if (count < MinimumImageBatch) return false;
            KernelTelemetry.EndPack(kernel, pack);
            long start = KernelTelemetry.Begin();
            if (!plan.ReviewStories(c, audience, scratch.Stories.AsSpan(0, count), scratch.Rows.AsSpan(0, count)))
            {
                KernelTelemetry.RecordFallback(kernel, KernelFallbackReason.NativeError, start, count);
                return false;
            }
            KernelTelemetry.RecordSuccess(kernel, start, count);
            long apply = KernelTelemetry.Begin();
#if DOF_KERNEL_TELEMETRY
            if (CheckSocialPlan) VerifyImages(c, scratch);
#endif
            for (int i = 0; i < count; i++)
            {
                ref readonly var request = ref scratch.Pending[i];
                // A script can use the same object for two different keys.
                // The second would no longer be due in the reference walk.
                if (request.Image.LastReviewDay != c.ElapsedDays)
                    PublishImage(request, scratch.Rows[i], c.ElapsedDays);
            }
            KernelTelemetry.EndApply(kernel, apply);
            return true;
        }
        finally
        {
            Array.Clear(scratch.Pending, 0, scratch.Count);
            scratch.Count = 0;
        }
    }

    private static bool PackStories(Campaign c, Nation audience, ReadOnlySpan<Narrative> subjects, ImageScratch scratch)
    {
        int day = c.ElapsedDays;
        int interval = Math.Max(1, c.Defines.SocialReviewDays);
        // Most stories in a page last ran together four review cycles
        // ago. Use the actual gap, never an assumed interval.
        int first = subjects[0].Image.LastReviewDay;
        var rates = new ImageRates(c.Defines, first < 0 ? 1 : Math.Clamp(day - first, 1, 3650));
        foreach (ref readonly var story in subjects)
        {
            var (subject, image) = story;
            int previous = image.LastReviewDay;
            if (!Due(day, audience.Id + subject.Id, previous, interval)) continue;
            int days = previous < 0 ? 1 : Math.Min(3650, day - previous);
            int i = scratch.Count++;
            if (!scratch.Stories[i].Capture(subject, audience.Id)) return false;
            scratch.Pending[i] = new PendingImage { Audience = audience, Key = NationKey(subject), Image = image };
            scratch.Rows[i] = rates.Read(c.Defines, image, 0f, days);
#if DOF_KERNEL_TELEMETRY
            if (CheckSocialPlan)
                scratch.Pending[i].Target = ComputeForeignTarget(c, audience, subject, null, 0f,
                    PoliticsCore.Affinity(c, audience.Id, subject.Id));
#endif
        }
        return true;
    }
}
