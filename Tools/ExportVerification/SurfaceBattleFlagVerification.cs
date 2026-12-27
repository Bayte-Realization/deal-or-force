using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifySurfaceBattlesAndNationalFlags(DealOrForceGame game)
    {
        var c = game.VerificationWorld; c.IsPaused = true;
        var russia = c.NationByTag("RUS"); var ukraine = c.NationByTag("UKR");
        var a = c.Armies.Where(a => a.NationId == russia.Id && a.ProvinceId > 0)
            .OrderBy(a => { var p = c.ProvinceMap.CenterOf(a.ProvinceId);
                return Math.Abs(p.Latitude - 49) + Math.Abs(p.Longitude - 40); }).First();
        var battle = new LandBattle { Id = c.Battles.Select(b => b.Id).DefaultIfEmpty(0).Max() + 1,
            AttackerId = russia.Id, DefenderId = ukraine.Id, ProvinceId = a.ProvinceId,
            WarId = c.Wars.First(w => !w.Ended && w.Involves(russia.Id) && w.Involves(ukraine.Id)).Id };
        battle.Attackers.Add(a.Id);
        battle.Rounds.Add(new LandBattle.Round { AttackerOrganisation = .8f, DefenderOrganisation = .6f,
            AttackerDamage = .05f, DefenderDamage = .07f }); c.Battles.Add(battle);
        var geo = c.ProvinceMap.CenterOf(a.ProvinceId); var before = CampaignFingerprint.Of(c);
        foreach (var flat in new[] { true, false })
        {
            game.VerificationSurfaceBattleView(flat, geo.Latitude, geo.Longitude, 5.8f); await Wait(2);
            var state = game.VerificationSurfaceBattleState(battle.Id);
            Check(state.Surface && state.Depth, "battle badge is a non-billboard depth-tested surface quad " + flat);
            Check(state.Visible && state.Hit, "surface battle remains visible and opens through its tilted hit plane " + flat);
            Check(game.VerificationSurfaceBattleInk(battle.Id), "battle badge has visible rendered ink inside the viewport " + flat);
            await Capture(flat ? "battle-attached-flat" : "battle-attached-globe");
        }
        game.VerificationSurfaceBattleView(false, -geo.Latitude, geo.Longitude + 180, 7.4f); await Wait(2);
        var hidden = game.VerificationSurfaceBattleState(battle.Id);
        Check(!hidden.Visible && !hidden.Hit, "backside battle is neither drawn through the globe nor clickable");
        await Capture("battle-hidden-behind-globe");
        Check(CampaignFingerprint.Of(c) == before, "surface battle render, camera rotation and hit queries mutate no campaign state");

        var old = russia.Ideology;
        var national = DealOrForceGame.FlagTextureFor("RUS");
        game.VerificationChangeFlag(russia, "communism");
        Check(DealOrForceGame.FlagTextureFor("RUS") != national && await WaitForCounterArt(() => game.VerificationArmyFlagsMatch("RUS")),
            "existing Russian counters refresh to the same Soviet flag as diplomacy without moving");
        game.VerificationChangeFlag(russia, old);
        Check(await WaitForCounterArt(() => game.VerificationArmyFlagsMatch("RUS")), "the same stationary counters return to the national flag");
        var regional = new Nation { Id = c.Nations.Max(n => n.Id) + 1, MapIndex = 64000, Tag = "UFT",
            Name = "Flag verification region", FoundNameKind = "region", FoundNameId = "flag-proof",
            SecededFromId = russia.Id, Ideology = "nationalism", Government = "provisional_government",
            DeclaredCulture = "russian", Color = "#4f87ac", Gdp = 1, Population = 1000000 };
        c.Nations.Add(regional);
        Check(game.VerificationRegionalFlagChip(regional), "a seceded regional country's actual UI banner, not its generic fallback, is painted into map counters");
        c.Nations.Remove(regional);
    }
}

public partial class DealOrForceGame
{
    internal void VerificationSurfaceBattleView(bool flat, float lat, float lon, float distance)
    { CloseMapSelection(); _globe.SetFlatMap(flat); _globe.FocusOn(lat, lon, distance); }
    internal (bool Surface, bool Depth, bool Visible, bool Hit) VerificationSurfaceBattleState(int id) => _globe.VerificationSurfaceBattleState(id);
    internal void VerificationChangeFlag(Nation nation, string ideology)
    {
        if (_simRunner.IsActive && ReferenceEquals(_simRunner.Campaign, _campaign))
            _simRunner.RunWrite(_ => { nation.Ideology = ideology; });
        else
            nation.Ideology = ideology;
        VerificationRefreshHud();
    }

    internal bool VerificationArmyFlagsMatch(string tag) => _globe.VerificationArmyFlagsMatch(tag, _simRunner.IsActive);
    internal bool VerificationRegionalFlagChip(Nation n) => _globe.VerificationRegionalFlagChip(n);
    internal bool VerificationSurfaceBattleInk(int id) => _globe.VerificationSurfaceBattleInk(id);
}

public sealed partial class GlobePresentation
{
    internal bool VerificationSurfaceBattleInk(int id)
    {
        if (!_battleMarkers.TryGetValue(id, out var marker) ||
            !marker.Visible ||
            !IsInstanceValid(_battleBadgeMultiMeshNode) ||
            _battleBadgeMultiMesh is null ||
            _battleBadgeMultiMesh.VisibleInstanceCount <= 0)
            return false;
        using var ink = BattleBadgeGpu.GlyphAtlas.GetImage();
        var visible = 0;
        for (var y = 0; y < ink.GetHeight(); y++) for (var x = 0; x < ink.GetWidth(); x++)
            if (ink.GetPixel(x, y).R > .1f) visible++;
        var worldPos = _battleRoot.GlobalTransform * marker.LocalPosition;
        var screen = _camera.UnprojectPosition(worldPos);
        GD.Print($"BATTLE_PROOF gpu=1 atlasInk={visible} instances={_battleBadgeMultiMesh.VisibleInstanceCount} screen={screen} width={marker.Width} position={worldPos}");
        return visible > 100 && marker.Width > 0f && new Rect2(Vector2.Zero, Size).HasPoint(screen);
    }
    internal (bool Surface, bool Depth, bool Visible, bool Hit) VerificationSurfaceBattleState(int id)
    {
        if (!_battleMarkers.TryGetValue(id, out var marker) ||
            !IsInstanceValid(_battleBadgeMultiMeshNode) ||
            _battleBadgeMultiMesh is null ||
            _battleBadgeMaterial?.Shader is not { } shader)
            return (false, false, false, false);
        var visible = marker.Visible && _battleRoot.Visible && _battleBadgeMultiMeshNode.IsVisibleInTree() &&
            _battleBadgeMultiMesh.VisibleInstanceCount > 0;
        var worldPos = _battleRoot.GlobalTransform * marker.LocalPosition;
        var hit = TryPickBattle(_camera.UnprojectPosition(worldPos), out var picked) && picked.Id == id;
        var code = shader.Code ?? string.Empty;
        var surface = !code.Contains("billboard", StringComparison.OrdinalIgnoreCase) &&
            (_flatMap || new Basis(marker.LocalRotation).Z.Normalized().Dot(marker.Normal) > .99f);
        var depth = !code.Contains("depth_test_disabled", StringComparison.OrdinalIgnoreCase);
        return (surface, depth, visible, hit);
    }
    internal bool VerificationArmyFlagsMatch(string tag, bool streamed)
    {
        if (!streamed) SyncArmyMarkers();
        var n = _campaign.NationByTag(tag);
        var matches = _armyStacks.Values.Where(m => m.NationId == n.Id).ToArray();
        var id = NationalFlagVisualId(n);
        var match = matches.Length > 0 && id != 0 && matches.All(m => m.FlagVisualId == id &&
            _countersBySnapshot.TryGetValue((n.MapIndex, m.TemplateId ?? "", id), out var card) && card == m.FullPlateTexture);
        if (!match && Engine.GetProcessFrames() % 60 == 0)
            GD.Print($"FLAG_WAIT stream={streamed} expected={id} cached={VerificationFlagId(tag)} cards={matches.Length} matching={matches.Count(m => m.FlagVisualId == id)} idle={VerificationCounterIdle}");
        return match;
    }
    internal bool VerificationRegionalFlagChip(Nation n)
    {
        var texture = DealOrForceGame.FlagTextureFor(n.Tag);
        if (texture is null || ArmyCounterTexture(n, "line_infantry") is null) return false;
        if (!DrawnFlags.TryGetValue(texture, out var chip) && !FlagChipImages.TryGetValue(n.Tag + "#" + texture.GetInstanceId(), out chip)) return false;
        using var expected = texture.GetImage();
        if (expected.IsCompressed()) expected.Decompress(); expected.Convert(Image.Format.Rgba8);
        expected.ClearMipmaps();
        expected.Resize(FlagChipWidth, FlagChipHeight, Image.Interpolation.Trilinear);
        expected.ClearMipmaps();
        return chip.GetWidth() == expected.GetWidth() && chip.GetHeight() == expected.GetHeight() && chip.GetData().SequenceEqual(expected.GetData());
    }
}
