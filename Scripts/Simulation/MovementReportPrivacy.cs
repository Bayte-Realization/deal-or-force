using System;

namespace DealOrForce.Simulation;

/// <summary>A movement's last notice is also shown in foreign dossiers.</summary>
internal static class MovementReportPrivacy
{
    internal static string Founding(bool exposed, string place, string backer) =>
        exposed ? Loc.Format("Founded in {0}, with {1} behind it.", place, backer) :
            Loc.Get("A new civic organisation has formed around local demands.");

    // Old saves contain the rendered sentence, sometimes in a language other than
    // today's. These are frozen separators from 306_kin_statecraft, never displayed.
    // Avoid loading a dozen full language tables when opening a single dossier.
    private static readonly (string Start, string Middle, string End)[] LegacyFounding =
    {
        ("Founded in ", ", with ", " behind it."),
        ("Основано в регионе «", "», за ним — ", "."),
        ("Fondé dans ", ", avec ", " derrière lui."),
        ("Gegründet in ", ", mit ", " dahinter."),
        ("Fondato in ", ", con ", " alle spalle."),
        ("Fundado em ", ", com ", " por trás."),
        ("Fundado en ", ", con ", " detrás."),
        ("", " bölgesinde, arkasında ", " desteğiyle kuruldu."),
        ("", " में स्थापित, इसके पीछे ", " है."),
        ("喺", "成立，背後撐腰嘅係", "。"),
        ("在", "成立，幕后支持方为", "。"),
        ("成立於", "，背後支持者為", "。")
    };

    internal static string Visible(Campaign campaign, Nation nation, bool ownOrObserver)
    {
        var report = nation?.Movement?.LastReport;
        if (ownOrObserver || string.IsNullOrEmpty(report) || !Movements.HasKinRecord(nation) ||
            MovementCatalog.Of(nation.Movement.Id) is not null) return report;
        foreach (var (start, middle, end) in LegacyFounding)
        {
            if (!report.StartsWith(start, StringComparison.Ordinal) || !report.EndsWith(end, StringComparison.Ordinal)) continue;
            var at = report.IndexOf(middle, start.Length, StringComparison.Ordinal);
            if (at <= start.Length || at + middle.Length >= report.Length - end.Length) continue;
            var place = report[start.Length..at];
            var backer = report[(at + middle.Length)..^end.Length];
            // Only a matching public exposure or the originating country's own
            // private record proves permission. Today's donor may be someone else.
            foreach (var entry in campaign.Chronicle.Entries)
            {
                bool exposed = entry.Kind == "proxy_founded_exposed" && entry.Public;
                bool receipt = entry.Kind == "proxy_founded" && entry.ActorId == campaign.Player?.Id;
                if ((!exposed && !receipt) || entry.Subject != place) continue;
                if (entry.ActorName == backer || campaign.NationById(entry.ActorId)?.DisplayName == backer) return report;
            }
            return Loc.Get("A new civic organisation has formed around local demands.");
        }
        return report;
    }
}
