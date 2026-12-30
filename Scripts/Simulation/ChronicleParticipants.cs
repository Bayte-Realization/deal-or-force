// SPDX-License-Identifier: GPL-3.0-only
namespace DealOrForce.Simulation;

/// <summary>Bind historical record shapes without changing a saved entry or its kind.</summary>
internal static class ChronicleParticipants
{
    internal static string Bind(ChronicleEntry entry, string key, string target, ref string subject)
    {
        if (entry.Kind == "reintegration" && string.IsNullOrWhiteSpace(entry.Subject))
        {
            // Factions records the reabsorbed participant as the target and puts
            // its display name in Place. Older or authored subjects take priority.
            subject = string.IsNullOrWhiteSpace(target) ? CountryNames.Recorded(entry.Place) : target;
        }

        return SelectTemplate(entry, key, target);
    }

    private static string SelectTemplate(ChronicleEntry entry, string key, string target) =>
        entry.Kind switch
        {
            "organization_founded" when SingleFounder(entry, target) =>
                Without(key, 1, "chronicle.organization_founded_single"),
            "joint_exercises" when string.IsNullOrWhiteSpace(entry.Subject) =>
                Without(key, 2, "chronicle.joint_exercises_only"),
            "era_choice" when entry.Public && string.IsNullOrWhiteSpace(entry.Place) =>
                Without(key, 3, "chronicle.era_choice_notice"),
            _ => key
        };

    // A mod's template can already omit the missing participant or option.
    private static string Without(string key, int slot, string fallback) =>
        Loc.Placeholders(Loc.Get(key)).Contains(slot) && Loc.Has(fallback) ? fallback : key;

    private static bool SingleFounder(ChronicleEntry entry, string target) =>
        entry.TargetId < 0 && string.IsNullOrWhiteSpace(entry.TargetName) && string.IsNullOrWhiteSpace(target);
}
