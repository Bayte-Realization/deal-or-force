using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyDiplomacyLayout(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        world.ConfigureSinglePlayer(world.NationByTag("KAZ").Id);
        world.IsPaused = true;
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language; game.Call("RefreshLocalisedText");
            foreach (var size in new[] { new Vector2I(1920,1080), new Vector2I(1280,720) })
            {
                GetTree().Root.Size = size;
                game.VerificationOpenDiplomacy("JPN");
                await Wait(.25);
                var rows = game.FindChild("DiplomacyListRows", true, false).GetChildren().OfType<Button>().Where(b => b.Visible).ToArray();
                var fits = rows.Length > 0;
                var identitiesReadable = fits;
                foreach (var row in rows)
                {
                    var name = row.FindChild("DiplomacyCountryName", true, false) as Label;
                    var identity = row.FindChild("DiplomacyCountryIdentity", true, false) as Label;
                    if (name is null || identity is null) { fits = false; break; }
                    var bottom = row.GetGlobalRect().End.Y;
                    var aligned = identity.GetGlobalRect().End.Y <= bottom - 1 &&
                        name.GetGlobalRect().End.Y <= identity.GetGlobalRect().Position.Y + .5f;
                    if (!aligned)
                        GD.Print($"DIPLOMACY_ROW {language} {size.X} {name.Text} row={row.GetGlobalRect()} name={name.GetGlobalRect()} identity={identity.GetGlobalRect()}" +
                            $" min={row.CustomMinimumSize.Y}/{name.CustomMinimumSize.Y}/{identity.CustomMinimumSize.Y} lines={name.GetLineCount()}/{identity.GetLineCount()}");
                    fits &= aligned;
                    var needed = identity.GetLineHeight() * Math.Max(1, identity.GetLineCount()) +
                        identity.GetThemeConstant("line_spacing") * Math.Max(0, identity.GetLineCount() - 1);
                    identitiesReadable &= identity.AutowrapMode != TextServer.AutowrapMode.Off &&
                        identity.MaxLinesVisible == -1 && identity.Size.Y + 1 >= needed &&
                        identity.TooltipText.Length > 0;
                }
                Check(fits, "diplomacy country names AND identity lines fit their rows " + language + " " + size.X);
                Check(identitiesReadable, "diplomacy demographics wrap without hiding faith or culture " + language + " " + size.X);
                var materials = game.FindChildren("AtlasMaterial", "", true, false);
                Check(materials.Count > 0 && materials.All(n => n is Node2D && n is not Control),
                    "panel decoration never participates in content layout " + language + " " + size.X);
                var before = CampaignFingerprint.Of(world);
                game.Call("ForceDiplomacyRefresh");
                await Wait(.1);
                Check(CampaignFingerprint.Of(world) == before, "diplomacy layout inspection changes no world state");
                await Capture("diplomacy-layout-" + language + "-" + size.X);
                game.Call("CloseDiplomacyScreen");
            }
        }
        VerifyDiplomacyStanding(world);
        GetTree().Root.Size = new(1920,1080);
        Loc.Language = "english"; game.Call("RefreshLocalisedText");
    }

    // Compare the dossier pass against the original independent reads, outside
    // the timed menu tour. Exercise both ends of each pair in country-list order.
    private void VerifyDiplomacyStanding(Campaign world)
    {
        if (!world.TryEnterRead(500, true))
        {
            Check(false, "diplomacy standing obtains a stable campaign read");
            return;
        }
        try
        {
            var before = CampaignFingerprint.Of(world);
            var active = world.Relations.Count;
            var dormant = world.DormantRelations.Count;
            var hottest = Escalation.Hottest(world, 25f).ToArray();
            foreach (var n in world.Nations)
            {
                var actual = new DealOrForceGame.DiplomacyTies(world, n);
                var others = world.Nations.Where(o => o.Id != n.Id && o.Population > 0).ToArray();
                DiplomaticRelation Tie(Nation other) => CampaignDiplomacy.Peek(world, n.Id, other.Id);
                if (actual.Others.SequenceEqual(others) &&
                    actual.Standoffs.SequenceEqual(hottest.Where(r => r.A == n.Id || r.B == n.Id).Take(4)) &&
                    actual.DefendedBy.SequenceEqual(others.Where(o => Tie(o)?.GuaranteedBy(o.Id) == true)) &&
                    actual.Defends.SequenceEqual(others.Where(o => Tie(o)?.GuaranteedBy(n.Id) == true)) &&
                    actual.EmbargoedBy.SequenceEqual(others.Where(o => Tie(o)?.EmbargoBy(o.Id) == true)) &&
                    actual.Embargoes.SequenceEqual(others.Where(o => Tie(o)?.EmbargoBy(n.Id) == true)) &&
                    actual.Unfinished.SequenceEqual(others.Where(o => OpinionSystem.Has(Tie(o), "unfinished_war_claim"))) &&
                    actual.Unfinished.SequenceEqual(others.Where(o => OpinionSystem.Has(
                        CampaignDiplomacy.Peek(world, o.Id, n.Id), "unfinished_war_claim")))) continue;
                Check(false, "diplomacy standing matches the reference rows for " + n.Tag);
                return;
            }
            Check(world.Nations.Count > 0 && active == world.Relations.Count && dormant == world.DormantRelations.Count &&
                CampaignFingerprint.Of(world) == before,
                $"diplomacy standing matches all {world.Nations.Count} reference lists and preserves the world");
        }
        finally { world.ExitRead(); }
    }
}

public partial class DealOrForceGame
{
    internal void VerificationOpenDiplomacy(string tag)
    {
        _selectedNation = _campaign.NationByTag(tag);
        _diplomacyPageKey = "";
        OpenDiplomacyScreen();
    }
}
