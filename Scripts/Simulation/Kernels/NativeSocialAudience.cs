// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

public static partial class NativeKernelsLoader
{
    internal static bool EnableSocialAudience { get; set; } =
        ReadEnvFlag("DOF_NATIVE_SOCIAL_AUDIENCE", true);

    internal static bool TrySocialAudience(out nint stories)
    {
        stories = 0;
        return EnableSocialAudience && EnableSocialPlan && EnableSocialImages &&
            TryOptionalExport(CapSocialPlan, "dof_social_narratives_v1", out stories);
    }
}

internal sealed partial class NativeSocialPlan
{
    private int _slots;
    private nint _stories;

    // Reuse the subject walk already needed by every reputation review.
    // The full diplomatic graph is much larger than the day's live stories.
    internal bool BeginNarratives(Campaign c)
    {
        _slots = c.Nations.Count;
        if (_slots is < 64 or > 1048576 || c.ElapsedDays < 0) return false;
        if ((long)c.Relations.Count + c.DormantRelations.Count < 8192) return false;
        if (!NativeKernelsLoader.TrySocialAudience(out _stories)) return false;
        ReserveCountries(_slots, true, true);
        return true;
    }

    internal bool ObserveSubject(int index, Nation nation, string key)
    {
        if (nation.Id != index) return false;
        _keys[index] = key;
        _audiences[index] = nation;
        _alive[index] = nation.Population > 0 || nation.Movement is { Dissolved: false };
        return true;
    }

    // A cached index is only a hint. Tags and assignments can change as a
    // movement retires, and an editor may reuse an image under a new key.
    internal Nation Unconnected(Campaign c, int audience, string key, PublicImage image,
        Dictionary<string, Nation> subjects)
    {
        int id = image.SubjectSlot;
        if ((uint)id >= (uint)_slots || _keys[id] != key)
        {
            if (!subjects.TryGetValue(key, out var subject)) return null;
            image.SubjectSlot = id = subject.Id;
        }
        if (!_alive[id] || id == audience) return null;
        return CampaignDiplomacy.Peek(c, audience, id) is null ? _audiences[id] : null;
    }

    private static bool Project(Nation nation, out Country country)
    {
        var ideology = PoliticsCore.IdeologyOf(nation);
        if (ideology is null) { country = default; return false; }
        country = new Country { Economy = ideology.Economic, Authority = ideology.Authority,
            Living = nation.StandardOfLiving, Notoriety = nation.Notoriety };
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Story
    {
        private Country _subject;
        private uint _flags;

        internal bool Capture(Nation subject, int audience)
        {
            _flags = MovementFlags(subject.Movement, audience);
            return Project(subject, out _subject);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Narratives
    {
        public Story* Subjects;
        public Belief* Beliefs;
        public Country Audience;
        public int Count, Day, Minimum;
        public float Weight;
    }

    internal unsafe bool ReviewStories(Campaign c, Nation audience, ReadOnlySpan<Story> subjects, Span<Belief> images)
    {
        if (_stories == 0 || subjects.IsEmpty || images.Length != subjects.Length) return false;
        if (!Project(audience, out var country)) return false;
        var call = (delegate* unmanaged[Cdecl]<Narratives*, int>)_stories;
        fixed (Story* stories = subjects)
        fixed (Belief* beliefs = images)
        {
            var frame = new Narratives
            {
                Subjects = stories, Beliefs = beliefs, Audience = country, Count = subjects.Length,
                Day = c.ElapsedDays, Minimum = c.Defines.SocialLabelMinimumDays, Weight = c.Defines.IdeologyOpinionWeight
            };
            return call(&frame) == subjects.Length;
        }
    }
}
