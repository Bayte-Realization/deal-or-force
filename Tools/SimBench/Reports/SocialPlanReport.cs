// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Tools;

internal static class SocialPlanReport
{
    [SimBenchReport("--social-plan-check", SimBenchPhase.PostOpening, Order = 9411,
        Description = "Compare both directed reputation targets and the complete audience schedule against managed code.")]
    public static int Run(SimBenchContext ctx)
    {
        var prior = NativeKernelsLoader.EnableSocialPlan;
        var verify = SocialMemory.CheckSocialPlan;
        var before = SocialMemory.VerifiedSocialPairs;
        try
        {
            var campaign = ctx.Campaign;
            NativeKernelsLoader.EnableSocialPlan = true;
            SocialMemory.CheckSocialPlan = true;
            campaign.IsPaused = false;
            for (int i = 0; i < Math.Max(14, ctx.Days); i++)
                if (!SimulationReportProgress.TickDay(campaign, out var problem))
                    throw new InvalidOperationException(problem);
            var compared = SocialMemory.VerifiedSocialPairs - before;
            if (compared == 0)
                throw new InvalidOperationException("No native reputation reviews. Check the DLL, active countries and reputation rules.");
            Console.WriteLine($"SOCIAL_EQUAL day={campaign.ElapsedDays} pairs={compared} targets={compared * 2} rng={campaign.Random.State}");
            return 0;
        }
        finally
        {
            NativeKernelsLoader.EnableSocialPlan = prior;
            SocialMemory.CheckSocialPlan = verify;
        }
    }
}
