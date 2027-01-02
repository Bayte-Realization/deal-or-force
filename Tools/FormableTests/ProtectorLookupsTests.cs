using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using DealOrForce.Simulation;

static class ProtectorLookupsTests
{
    [TestSuite("--protector-lookups-only", Order = 2601,
        Description = "Shelter lookup order, stale index rebuilds and cache-neutral previews.")]
    public static void Run()
    {
        CheckTreatyFlags();
        CheckRelationDetails();
        var c = new Campaign(73, new Defines { IntelEstimateError = 0, AiEconomicWeight = 1 });
        Nation Add(string tag, int gdp) => c.AddNation(new Nation
            { Tag = tag, Name = tag, MapIndex = c.Nations.Count + 11, Population = 1_000_000, Gdp = gdp });
        var later = Add("END", 200);
        var rival = Add("RIV", 50);
        var target = Add("ASK", 10);
        var strong = Add("BIG", 100);
        var weak = Add("SML", 5);

        var index = c.Caches.Protectors;
        // Observe cache publication without warming the index from the test itself.
        var field = typeof(ProtectorIndex).GetField("_snapshot", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new Exception("Missing protector snapshot");
        var preview = new List<int>();
        void Preview(params int[] expected)
        {
            var before = field.GetValue(index);
            index.FillProtectorIdsReadOnly(c, target.Id, preview);
            if (!ReferenceEquals(before, field.GetValue(index)) || !preview.SequenceEqual(expected))
                throw new Exception("Protector preview changed its index or returned the wrong ordered IDs");
        }

        // Deliberately duplicate a row and include a missing country. The ally with
        // a guarantee is still one edge per row. Insertion order differs from ID order.
        c.Relations[1] = new DiplomaticRelation { A = target.Id, B = 90000, GuaranteeByB = true };
        var first = new DiplomaticRelation { A = target.Id, B = weak.Id, Stance = DiplomaticStance.Allied, GuaranteeByB = true };
        c.Relations[2] = first;
        c.Relations[3] = first;
        var decisive = new DiplomaticRelation { A = target.Id, B = strong.Id };
        c.Relations[4] = decisive;
        c.Relations[5] = new DiplomaticRelation { A = later.Id, B = target.Id, GuaranteeByA = true };
        Preview(90000, weak.Id, weak.Id, later.Id);
        var old = index.ProtectorsOf(c, target.Id);
        var oldSnapshot = field.GetValue(index);
        decisive.GuaranteeByB = true;
        Preview(90000, weak.Id, weak.Id, strong.Id, later.Id);

        if (AiStatecraft.AskForShelter(c, target, rival) || weak.AssessedDay != c.ElapsedDays ||
            strong.AssessedDay != c.ElapsedDays || later.AssessedDay != -1)
            throw new Exception("AI must stop assessing patrons at the first adequate guarantee");
        if (ReferenceEquals(oldSnapshot, field.GetValue(index)) || old.Length != 4 || old[3].ProtectorId != later.Id)
            throw new Exception("AI must publish a fresh index without mutating earlier readers");
        Preview(90000, weak.Id, weak.Id, strong.Id, later.Id);
        decisive.GuaranteeByB = false;
        first.Stance = DiplomaticStance.Neutral;
        first.GuaranteeByB = false;
        Preview(90000, later.Id);
        var current = index.ProtectorsOf(c, target.Id);
        if (current.Length != 2 || current[0].ProtectorId != 90000 || current[1].ProtectorId != later.Id)
            throw new Exception("Revoked guarantees or alliances remained in the rebuilt index");
        Console.WriteLine("PASS protector lookups");
    }

    static (int Treaty, int Protection, int Alliance, int Access) Versions() =>
        (DiplomaticRelation.TreatyMutationVersion, DiplomaticRelation.ProtectorMutationVersion,
         DiplomaticRelation.AllianceStanceVersion, DiplomaticRelation.RouteAccessMutationVersion);

    static void CheckEqual<T>(T actual, T expected, string detail) where T : IEquatable<T>
    {
        if (!actual.Equals(expected)) throw new Exception($"{detail}: expected {expected}, got {actual}");
    }

    static void CheckTreatyFlags()
    {
        var c = new Campaign(74);
        var pair = CampaignDiplomacy.Get(c, 0, 1);
        var before = Versions();
        pair.TradeAgreement = pair.NonAggressionPact = true;
        pair.GuaranteeByA = pair.GuaranteeByB = true;
        pair.Stance = DiplomaticStance.Allied;
        pair.Stance = DiplomaticStance.AtWar;
        CheckEqual(Versions(), (before.Treaty + 6, before.Protection + 4, before.Alliance + 2, before.Access + 1),
            "Treaty and hostility revisions");

        foreach (var stance in Enum.GetValues<DiplomaticStance>())
        {
            pair.Stance = stance;
            for (int mask = 0; mask < 16; mask++)
                CheckCombination(pair, stance, mask);
        }

        pair.Stance = DiplomaticStance.Friendly;
        before = Versions();
        var draft = DiplomaticRelation.AllianceDraft(c, 0, 1);
        CheckEqual(Versions(), before, "Alliance draft revisions");
        CheckRow(draft, DiplomaticStance.Allied, 15);
        draft.GuaranteeByA = draft.GuaranteeByB = false;
        CheckRow(draft, DiplomaticStance.Allied, 3);
        CheckRow(pair, DiplomaticStance.Friendly, 15);
    }

    static void SetAgreements(DiplomaticRelation pair, int mask)
    {
        pair.TradeAgreement = (mask & 1) != 0;
        pair.NonAggressionPact = (mask & 2) != 0;
        pair.GuaranteeByA = (mask & 4) != 0;
        pair.GuaranteeByB = (mask & 8) != 0;
    }

    static void CheckCombination(DiplomaticRelation pair, DiplomaticStance stance, int mask)
    {
        SetAgreements(pair, mask);
        CheckRow(pair, stance, mask);
        var before = Versions();
        pair.Stance = stance;
        SetAgreements(pair, mask);
        CheckEqual(Versions(), before, "Repeated treaty assignment");
        var json = JsonSerializer.SerializeToUtf8Bytes(pair);
        CheckRow(JsonSerializer.Deserialize<DiplomaticRelation>(json), stance, mask);
    }

    static void CheckRow(DiplomaticRelation pair, DiplomaticStance stance, int mask)
    {
        var expected = (stance, (mask & 1) != 0, (mask & 2) != 0, (mask & 4) != 0, (mask & 8) != 0);
        var actual = (pair.Stance, pair.TradeAgreement, pair.NonAggressionPact, pair.GuaranteeByA, pair.GuaranteeByB);
        CheckEqual(actual, expected, "Public treaty fields");
        var allied = stance == DiplomaticStance.Allied;
        var membership = (allied || mask != 0, allied || (mask & 12) != 0);
        CheckEqual((pair.HasSignedTreaty, pair.HasProtection), membership, $"Treaty membership for {expected}");
    }

    static void CheckRelationDetails()
    {
        var fields = typeof(DiplomaticRelation.Details).GetFields(BindingFlags.Instance | BindingFlags.Public);
        CheckEqual(fields.Length, 68, "Deferred relation properties");
        var campaign = new Campaign(754);
        var pair = CampaignDiplomacy.Get(campaign, 0, 1);
        var options = new JsonSerializerOptions { IncludeFields = true };
        CheckEmptyDetails(pair, fields, options);
        PopulateDetails(pair, fields);
        CheckDetailsJson(pair, fields, options);

        var snapshot = (DiplomaticRelation)SaveSnapshotCloner.CloneObject(pair, new(ReferenceEqualityComparer.Instance));
        CheckIndependentDetails(pair, snapshot, options);
        CheckIndependentDetails(pair, DiplomaticRelation.AllianceDraft(campaign, 0, 1), options);
    }

    static PropertyInfo DetailProperty(FieldInfo field) =>
        typeof(DiplomaticRelation).GetProperty(field.Name, field.FieldType)
            ?? throw new Exception($"Missing public relation property {field.Name} of type {field.FieldType}");

    static void CheckEmptyDetails(DiplomaticRelation pair, FieldInfo[] fields, JsonSerializerOptions options)
    {
        var defaults = new DiplomaticRelation.Details();
        foreach (var field in fields)
        {
            var property = DetailProperty(field);
            var initial = field.GetValue(defaults);
            CheckEqual(Equals(property.GetValue(pair), initial), true, $"Initial value of {field.Name}");
            CheckEqual(pair._details is null, true, $"Reading {field.Name} allocated details");
            property.SetValue(pair, initial);
            CheckEqual(pair._details is null, true, $"Writing the default of {field.Name} allocated details");
        }
        var json = JsonSerializer.SerializeToUtf8Bytes(pair, options);
        CheckEqual(pair._details is null, true, "Saving defaults allocated details");
        var restored = JsonSerializer.Deserialize<DiplomaticRelation>(json, options);
        CheckEqual(restored._details is null, true, "Loading defaults allocated details");
    }

    static void PopulateDetails(DiplomaticRelation pair, FieldInfo[] fields)
    {
        var samples = new Dictionary<Type, Func<int, object>>
        {
            [typeof(int)] = n => n,
            [typeof(float)] = n => n + .25f,
            [typeof(bool)] = _ => true,
            [typeof(string)] = n => $"detail-{n}",
            [typeof(AgreementKind)] = _ => AgreementKind.NonAggressionPact,
            [typeof(ContractSchedule)] = n => new ContractSchedule { NextDay = n, Plan = LoanPlan.GraceMonth },
            [typeof(TradeTerms)] = n => new TradeTerms { SignedDay = n, GoodsA = ["grain"], GoodsB = ["oil"] }
        };
        int ordinal = 0;
        foreach (var field in fields)
        {
            var sample = samples[field.FieldType](++ordinal);
            DetailProperty(field).SetValue(pair, sample);
            CheckEqual(Equals(field.GetValue(pair._details), sample), true, $"Backing value of {field.Name}");
        }
    }

    static void CheckDetailsJson(DiplomaticRelation pair, FieldInfo[] fields, JsonSerializerOptions options)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(pair, options);
        using var document = JsonDocument.Parse(json);
        var restored = JsonSerializer.Deserialize<DiplomaticRelation>(json, options);
        foreach (var field in fields)
        {
            var expected = JsonSerializer.Serialize(field.GetValue(pair._details), field.FieldType, options);
            CheckEqual(document.RootElement.GetProperty(field.Name).GetRawText(), expected, $"JSON value of {field.Name}");
            var actual = DetailProperty(field).GetValue(restored);
            CheckEqual(JsonSerializer.Serialize(actual, field.FieldType, options), expected, $"Restored {field.Name}");
        }
    }

    static void CheckIndependentDetails(DiplomaticRelation source, DiplomaticRelation copy, JsonSerializerOptions options)
    {
        var expected = JsonSerializer.Serialize(source._details, options);
        CheckEqual(JsonSerializer.Serialize(copy._details, options), expected, "Cloned relation details");
        CheckEqual(ReferenceEquals(source._details, copy._details), false, "Shared relation details");
        copy.Schedule.NextDay++;
        copy.Trade.SignedDay++;
        copy.Trade.GoodsA[0] = copy.Trade.GoodsB[0] = "changed";
        copy.AgreementOfferedTrade.SignedDay++;
        copy.AgreementOfferedTrade.GoodsA[0] = copy.AgreementOfferedTrade.GoodsB[0] = "changed";
        CheckEqual(JsonSerializer.Serialize(source._details, options), expected, "Editing a copy changed the live deal");
    }
}
