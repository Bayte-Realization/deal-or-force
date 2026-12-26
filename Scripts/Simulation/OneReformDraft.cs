using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

internal sealed class OneReformProblem(string message) : Exception(message) { }

/// <summary>A small dated, data-only event that remains editable as an ordinary Studio event.</summary>
internal sealed record OneReformDraft(string Id, string Tag, string English, string Russian, int Grant, int AiOption)
{
    internal const string Opening = "2024-01-01";
    internal static OneReformDraft Starter() => new("night_school", "SRB",
        Phrase("english", "title"), Phrase("russian", "title"), 2, 1);

    internal string EventFile => "events/99_studio_" + Id + ".json";
    internal string TitleKey => "studio.ev." + Id + ".title";
    internal int PoliticalCost => Grant * 2;
    private static readonly JsonSerializerOptions Print = new() { WriteIndented = true };

    internal static string Phrase(string language, string key) =>
        Loc.TextIn(language, "studio.reform.sample." + key)
        ?? throw new OneReformProblem(Loc.Get("studio.reform.unavailable"));

    internal string Outcome(string language, int option)
    {
        if (option == 1) return Phrase(language, "pilot_result");
        return string.Format(CultureInfo.InvariantCulture, Phrase(language, "fund_result_fmt"), Grant, PoliticalCost);
    }

    internal void CheckFields()
    {
        if (string.IsNullOrEmpty(Id) || ModStudioDocument.NormalizeId(Id) != Id || ReservedName(Id))
            throw new OneReformProblem(Loc.Get("studio.reform.id_error"));
        if (string.IsNullOrWhiteSpace(English) || string.IsNullOrWhiteSpace(Russian) ||
            English.Length > 90 || Russian.Length > 90)
            throw new OneReformProblem(Loc.Get("studio.reform.title_error"));
        if (Grant is < 1 or > 3 || AiOption is < 0 or > 1)
            throw new OneReformProblem(Loc.Get("studio.reform.settings_error"));
    }

    // Package names must be portable even when created on a phone.
    private static bool ReservedName(string id) => id is "con" or "prn" or "aux" or "nul" ||
        id.Length == 4 && (id[..3] is "com" or "lpt") && char.IsAsciiDigit(id[3]);

    private void Translate(ModStudioDocument doc, string language, string suffix)
    {
        doc.SetField("description" + suffix, Phrase(language, "description"));
        doc.SetField("opt1_label" + suffix, Phrase(language, "fund"));
        doc.SetField("opt2_label" + suffix, Phrase(language, "pilot"));
        doc.SetField("opt1_consequence" + suffix, Outcome(language, 0));
        doc.SetField("opt2_consequence" + suffix, Outcome(language, 1));
    }

    private ModStudioDocument Template()
    {
        var doc = ModStudioDocument.CreateFromTemplate(ModStudioCategory.Event, Id, English);
        doc.SetField("title_ru", Russian.Trim());
        Translate(doc, "english", "");
        Translate(doc, "russian", "_ru");
        doc.SetField("max_stability", "1");
        doc.SetField("weight", "1");
        doc.SetField("opt1_income_share", (-Grant / 100m).ToString(CultureInfo.InvariantCulture));
        doc.SetField("opt1_stability", "0.01");
        doc.SetField("opt1_pp", (-PoliticalCost).ToString(CultureInfo.InvariantCulture));
        doc.SetField("opt1_prestige", Grant.ToString(CultureInfo.InvariantCulture));
        doc.SetField("opt2_gdp_share", "0");
        doc.SetField("opt2_stability", "0.005");
        doc.SetField("opt2_prestige", "-1");
        return doc;
    }

    internal Dictionary<string, string> Files()
    {
        CheckFields();
        var doc = Template();
        var root = JsonNode.Parse(doc.RenderJson())!.AsObject();
        var body = root[Id]!.AsObject();
        body["date"] = Opening;
        body["window_days"] = 6;
        body["decision_days"] = 21;
        body["ai_option"] = AiOption;
        body["trigger"]!["tags"] = new JsonArray(Tag);
        body["options"]![0]!["effects"]!["state.literacy"] = Grant / 1000m;
        doc.RenderLocalizationStubs(out var en, out var ru);
        var filename = Path.GetFileName(EventFile);
        return new(StringComparer.Ordinal)
        {
            [EventFile] = root.ToJsonString(Print) + "\n",
            ["localization/english/" + filename] = en,
            ["localization/russian/" + filename] = ru
        };
    }

    internal string Manifest() => new JsonObject
    {
        ["id"] = Id,
        ["name"] = English.Trim() + " / " + Russian.Trim(),
        ["version"] = "1.0.0",
        ["supported_game_version"] = string.Join('.', GameBuildInfo.Version.Split('.').Take(2)) + ".*",
        ["enabled"] = false,
        ["load_order"] = 150,
        ["dependencies"] = new JsonArray()
    }.ToJsonString(Print) + "\n";
}
