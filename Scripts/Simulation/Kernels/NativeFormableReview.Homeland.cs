// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation.Kernels;

internal sealed partial class NativeFormableReview
{
    private nint _homeland;
    private ulong[] _visited = Array.Empty<ulong>();

    // Only the founder can count here. Any definition with possible treaty
    // partners or several components needs the full participation rules.
    private static bool DirectClaim(FormableNation definition) =>
        !string.IsNullOrEmpty(definition.Restores) &&
        definition.RequiredTags is { Length: 1 } && definition.RequiredTags[0] == definition.Restores &&
        definition.RequiredProvinces is { Length: 0 } && definition.RequiredRegions is { Length: 0 } &&
        !definition.PeacefulAccession && !definition.SubjectIntegration;

    internal bool CanCheckHomeland => _homeland != 0;

    /// <summary>Reject an insufficient claim. Positive and unsupported claims
    /// still go through the ordinary legal assessment and founding command.</summary>
    internal unsafe bool InsufficientControl(Campaign campaign, Nation founder, FormableNation definition)
    {
        if (_homeland == 0 || !DirectClaim(definition)) return false;
        var map = campaign.ProvinceMap;
        var occupation = campaign.ProvinceController;
        if (map is null || occupation is null || campaign.NationByMapIndex(founder.MapIndex) != founder) return false;
        var ground = FormableRestorations.Authored(campaign, definition.Restores);
        int length = map.ProvinceCount + 1;
        if (ground.Length == 0 || map.WaterByProvince.Length < length || map.ProvinceToNation.Length < length)
            return false;

        var timer = KernelTelemetry.Begin();
        int words = (length - 1) / 64 + 1;
        if (_visited.Length < words) _visited = new ulong[words];
        float share = definition.RequiredShare is > 0f and <= 1f
            ? definition.RequiredShare : campaign.Defines.FormableRestorationShare;
        var check = (delegate* unmanaged[Cdecl]<ushort*, byte*, int, ushort*, int, int*, int, ulong*, int, int, float, int>)_homeland;
        KernelTelemetry.EndPack(Kernel, timer);
        timer = KernelTelemetry.Begin();
        int status;
        fixed (ushort* owners = map.ProvinceToNation, controllers = occupation)
        fixed (bool* water = map.WaterByProvince)
        fixed (int* provinces = ground)
        fixed (ulong* mask = _visited)
            status = check(owners, (byte*)water, length, controllers, occupation.Length,
                provinces, ground.Length, mask, words, founder.MapIndex, share);
        if ((uint)status > 1)
        {
            KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.InvalidArgs, timer, 1);
            return false;
        }
        KernelTelemetry.RecordSuccess(Kernel, timer, 1);
        return status == 0;
    }
}
