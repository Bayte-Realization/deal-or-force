// SPDX-License-Identifier: GPL-3.0-only
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>Presentation only. The representative still holds the office in the simulation.</summary>
internal static class OpeningAuthority
{
    internal static string Name(Campaign world, Nation nation, LeaderProfile ruler)
    {
        if (!OriginalBookmark(world) || !OriginalHolder(nation, ruler)) return null;
        var key = $"ruler.body.{world.ScenarioId}.{nation.Tag}";
        // The English row doubles as the exact authored name. A similar name or a
        // new occupant of the same tag must never inherit an institution's card.
        if (Loc.TextIn(Loc.DefaultLanguage, key) != ruler.Name) return null;
        // An existing translation of the original caption, including a mod's, wins.
        return Loc.GetOr(ruler.Name, Loc.Get(key));
    }

    private static bool OriginalBookmark(Campaign world) =>
        world?.ScenarioId is "1619" or "1854" &&
        world.HistoryFolder == world.ScenarioId && world.IdentityFolder == world.ScenarioId;

    private static bool OriginalHolder(Nation nation, LeaderProfile ruler) =>
        CountryNames.HasOpeningIdentity(nation) && string.IsNullOrWhiteSpace(nation.CustomName) &&
        nation.HeadOfStateSinceDay < 0 && nation.HeadOfStateBirthYear == 0 &&
        ruler.IsHeadOfState && !string.IsNullOrEmpty(ruler.Name) && string.IsNullOrEmpty(ruler.PortraitId) &&
        StandardOffice(ruler.Title);

    private static bool StandardOffice(string title) => title is
        "ruler.early.office.magistrate" or "ruler.early.office.council" or "ruler.early.office.federation" or
        "President" or "Federal President" or "Monarch";

    internal static bool AddCard(BoxContainer parent, Campaign world, Nation nation, LeaderProfile ruler)
    {
        var name = Name(world, nation, ruler);
        if (string.IsNullOrEmpty(name)) return false;
        var column = new VBoxContainer { Name = "OpeningAuthority", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        column.AddThemeConstantOverride("separation", 3);
        parent.AddChild(column);
        AddLine(column, Loc.Get("ruler.body.heading"), 12, MenuChromeTheme.PaperDim);
        AddLine(column, name, 17, MenuChromeTheme.Paper);
        var government = Loc.Get(PoliticsCore.GovernmentOf(nation).Name);
        var ideology = Loc.Get(PoliticsCore.IdeologyOf(nation).Name);
        AddLine(column, government + " · " + ideology, 13, MenuChromeTheme.BrassHi);
        // Keep a documented or appointed deputy. Do not invent a personal
        // biography or present a generated adviser as a historical name.
        if (!string.IsNullOrWhiteSpace(nation.HeadOfGovernmentName) && nation.HeadOfGovernmentName != ruler.Name)
        {
            var deputy = Rulers.HeadOfGovernment(world, nation);
            AddLine(column, Loc.Get(deputy.Title) + Loc.Colon + deputy.DisplayName, 13, MenuChromeTheme.PaperDim);
        }
        return true;
    }

    private static void AddLine(Control parent, string text, int size, Color ink)
    {
        var label = new Label
        {
            Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore
        };
        MenuChromeTheme.StyleExistingLabel(label, size, ink);
        parent.AddChild(label);
    }
}
