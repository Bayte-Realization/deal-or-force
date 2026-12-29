using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// One option on an event card. Its consequence is a <see cref="ScriptedEffects.Effect"/>
/// rather than a closed enum member, so a mod can write an outcome nobody anticipated
/// instead of picking from a fixed shortlist.
/// </summary>
public sealed class CampaignEventOption
{
    public string Title { get; init; } = "Option";
    public string Consequence { get; init; } = "";
    /// <summary>
    /// The event that follows this answer (<c>"next"</c>), for the same country, <see cref="NextDays"/> later;
    /// its own conditions are asked when it comes due. Empty: the story ends here.
    /// </summary>
    public string Next { get; init; } = "";
    /// <summary>Days until <see cref="Next"/> comes (<c>"next_days"</c>); 0 asks it the same day.</summary>
    public int NextDays { get; init; }
    public ScriptedEffects.Effect Effect { get; init; } = new();

    /// <summary>Modifier ids this option attaches to the country, with optional durations.</summary>
    public (string Id, int Days)[] Modifiers { get; init; } = Array.Empty<(string, int)>();

    /// <summary>
    /// A country to declare war on when this option is taken, or zero for the usual case.
    ///
    /// Effects are numbers written against the country the event is for, which covers almost
    /// everything an event wants to do and cannot express "and now fight THEM". A secession
    /// is the case that needs it: the choice the player is being given is precisely whether
    /// to start that war, so the war has to be reachable from the option.
    ///
    /// An id rather than a tag because tags are reused as countries come and go, and an int
    /// on this class is carried by the save without anything being taught about it.
    /// </summary>
    public int DeclareWarOn { get; init; }

    /// <summary>
    /// The region the war <see cref="DeclareWarOn"/> starts is declared over, or -1 for the
    /// target's largest - what a declaration without a goal gets. Declared over a region it is
    /// a reconquest when the region is one the country has lost (LostLands), which is a
    /// justified war rather than an unprovoked one.
    /// </summary>
    public int WarGoalStateMapIndex { get; init; } = -1;

    /// <summary>A region this option strikes off the country's homeland - a claim given up for good - or -1.</summary>
    public int RenouncesClaimOn { get; init; } = -1;

    /// <summary>
    /// The same three, as an event file writes them: a tag to declare war on, and region ids
    /// for the war goal and for a claim given up - "declare_war_on", "war_goal" and
    /// "renounce_claim" in common/events. Resolved when the option is taken, because a file
    /// cannot know the ids a campaign hands out.
    /// </summary>
    public string DeclareWarOnTag { get; init; } = "";
    public string WarGoalRegion { get; init; } = "";
    public string RenouncesClaimRegion { get; init; } = "";
    public int UnionFounderId { get; init; }
    public string UnionFormableId { get; init; } = "";
    public int ShardConsolidateFounderId { get; init; } = -1;
    /// <summary>A union of one people proposed to a player (CultureUnion.Propose): the country that proposed it. -1 is none; nation 0 is valid.</summary>
    public int CultureUnionFounderId { get; init; } = -1;
    /// <summary>A country asking a player to take it under its wing (SubmissionSystem.Request), and by which route.</summary>
    public int SubjectionRequesterId { get; init; } = -1;
    public int SubjectionRoute { get; init; }
    /// <summary>A player's country asked by its overlord to consent to integration (SubjectInteractions): the overlord.</summary>
    public int IntegrationOverlordId { get; init; } = -1;
    /// <summary>A separate peace put to a player (SeparatePeace.Offer): the war, the member that leaves, the terms.</summary>
    public int SeparatePeaceWarId { get; init; } = -1;
    public int SeparatePeaceMemberId { get; init; } = -1;
    public int SeparatePeaceTermsId { get; init; }
    /// <summary>Saved recipient and explicit choice of the secession response. -1 is no response, so nation zero is valid.</summary>
    public int SecessionTargetId { get; init; } = -1;
    public string SecessionChoice { get; init; } = "";
}

public sealed class CampaignEventDefinition
{
    internal BureauRule Bureau { get; set; }
    internal MusterRule Muster { get; set; }
    internal PortCourtRule PortCourt { get; set; }
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public CampaignEventOption[] Options { get; init; } = Array.Empty<CampaignEventOption>();

    /// <summary>Optional gate. An empty trigger matches every nation, which is what a
    /// plain flavour event wants.</summary>
    public ScriptedTrigger Trigger { get; init; } = new();

    /// <summary>Relative selection weight once the trigger passes.</summary>
    public float Weight { get; init; } = 1f;

    /// <summary>The picture its window shows, as <see cref="EventPictures"/> names one; "" defers to that table.</summary>
    public string Picture { get; init; } = "";
    /// <summary>Vertical centre of a covered picture, from the top (0) to the bottom (1).</summary>
    public float PictureFocusY { get; init; } = .5f;

    /// <summary>
    /// A dated event from `common/historical_events`, or null for an ambient event. Dated
    /// events are not dealt from the ambient pool; <see cref="HistoricalTimeline"/> reads
    /// them on their date and applies them to every matching country.
    /// </summary>
    public HistoricalDate? HistoricalDate { get; init; }

    /// <summary>How many days after the date a missed event may still fire. Zero is that day only.</summary>
    public int WindowDays { get; init; } = 30;

    /// <summary>
    /// Zero means once per country. A positive value repeats the event every that many days
    /// from its anchor date, inside the same window - a yearly congress, not a one-shot.
    /// </summary>
    public int RepeatDays { get; init; }

    /// <summary>Deterministic chance in [0,1] once the date and trigger pass; 1 always fires.</summary>
    public float Chance { get; init; } = 1f;

    /// <summary>Effects applied when the event has no options. Options own their own effects.</summary>
    public ScriptedEffects.Effect Effects { get; init; } = new();

    /// <summary>Whether a successful firing writes a line to the world chronicle.</summary>
    public bool Record { get; init; } = true;

    /// <summary>The chronicle kind a firing writes; defaults to the generic historical line.</summary>
    public string ChronicleKind { get; init; } = "historical_event";

    /// <summary>Option an AI picks when a dated event has a choice; the player gets the card.</summary>
    public int AiOption { get; init; }

    /// <summary>Overrides how many days a dated event waits for the player; zero uses the common rule.</summary>
    public int DecisionDays { get; init; }

    public bool Historical => HistoricalDate.HasValue;

    /// <summary>Exact campaign stage. An era card is dealt separately from dated and ambient events.</summary>
    public string Era { get; init; } = "";
    /// <summary>Take AiOption when this holds, otherwise take the first option.</summary>
    public ScriptedTrigger AiWhen { get; init; }
    public AvailabilityRule Available { get; init; }

    /// <summary>Ordered exceptions for a third or further choice, before the usual binary decision.</summary>
    public (int Option, ScriptedTrigger When)[] AiAlternatives { get; init; } =
        Array.Empty<(int, ScriptedTrigger)>();

    internal int AutomaticChoice(Campaign world, Nation country)
    {
        foreach (var (option, when) in AiAlternatives)
            if (when.Matches(world, country)) return option;
        return AiWhen is null || AiWhen.Matches(world, country) ? AiOption : 0;
    }

    internal bool Eligible(Campaign world, Nation country) =>
        Suits(country) && Availability.Verdict(world, country, Available, out _) == AvailabilityVerdict.None &&
        Trigger.Matches(world, country);

    /// <summary>
    /// Who it can happen to: "countries" (the default), "movements" - a movement with no
    /// ground of its own - or "all". A run on the currency means nothing to a movement that
    /// has no currency, and a split in the leadership nothing to a republic.
    /// </summary>
    public string For { get; init; } = "countries";

    public bool Suits(Nation nation) => For switch
    {
        "all" => true,
        "movements" => nation.Landless,
        _ => !nation.Landless
    };
}

public static class EventCatalog
{
    private static readonly List<CampaignEventDefinition> Definitions = new();
    // Keep references to the parsed rows, including removals, in true package
    // order. A scenario preview can change the lower layers while a live mod
    // remains enabled. A full loader rebuild starts with an empty overlay.
    private static readonly List<(string Id, CampaignEventDefinition Definition, bool Removed)> Packages = new();
    private static Dictionary<string, CampaignEventDefinition> _byId = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, CampaignEventDefinition[]> _eraDecks = new(StringComparer.OrdinalIgnoreCase);
    private static CampaignEventDefinition[] _ambient = Array.Empty<CampaignEventDefinition>();
    private static CampaignEventDefinition[] _dated = Array.Empty<CampaignEventDefinition>();

    // Replacing or removing a card in an overlay must change all three views.
    // Keep source order in each deck for deterministic weighted draws.
    private static void IndexDecks()
    {
        _byId = Definitions.ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);
        _ambient = Definitions.Where(d => !d.Historical && d.Era.Length == 0 && d.Weight > 0f).ToArray();
        _dated = Definitions.Where(d => d.Historical).ToArray();
        _eraDecks = Definitions.Where(d => d.Era.Length > 0)
            .GroupBy(d => d.Era, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
    }

    internal static CampaignEventDefinition Find(string id) =>
        id is not null && _byId.TryGetValue(id, out var definition) ? definition : null;

    internal static CampaignEventDefinition[] ForEra(string id) =>
        _eraDecks.TryGetValue(id, out var deck) ? deck : Array.Empty<CampaignEventDefinition>();

    internal static IReadOnlyList<CampaignEventDefinition> Ambient => _ambient;
    internal static IReadOnlyList<CampaignEventDefinition> Dated => _dated;

    private static CampaignEventDefinition[] Defaults() => new[]
    {
        new CampaignEventDefinition
        {
            Id = "industrial_bottlenecks",
            Title = "Industrial bottlenecks",
            Description = "Manufacturers report that ageing plant and congested logistics are holding back output. The cabinet requests a clear priority.",
            Options = new[]
            {
                new CampaignEventOption
                {
                    Title = "Launch a modernisation programme",
                    Consequence = "Reduces incoming revenue during modernisation; raises GDP, productivity and construction capacity.",
                    Effect = ScriptedEffects.From(("gdp_percent", 0.0035f),
                        ("productivity", 0.008f), ("construction_capacity", 0.18f))
                        .WithIncomePenalty(0.08f, 330, "Event 'industrial_bottlenecks'")
                },
                new CampaignEventOption
                {
                    Title = "Industry must adapt privately",
                    Consequence = "Preserves cash; modest stability loss.",
                    Effect = ScriptedEffects.From(("stability", -0.012f))
                }
            }
        },
        new CampaignEventDefinition
        {
            Id = "housing_pressure",
            Title = "Housing pressure in growing cities",
            Description = "Rapid urbanisation is raising rents and worsening living conditions in the largest regional centres.",
            Options = new[]
            {
                new CampaignEventOption
                {
                    Title = "Fund public housing",
                    Consequence = "Commits ongoing budget revenue to housing; improves living standards and reduces radicalism.",
                    Effect = ScriptedEffects.From(("standard_of_living", 0.012f),
                        ("state.standard_of_living", 0.010f), ("state.radicalism", -0.018f))
                        .WithIncomePenalty(0.06f, 270, "Event 'housing_pressure'")
                },
                new CampaignEventOption
                {
                    Title = "Ease planning rules",
                    Consequence = "Cheaper and pro-growth, but less socially stabilising.",
                    Effect = ScriptedEffects.From(("gdp_percent", 0.0015f), ("construction_capacity", 0.08f))
                }
            }
        },
        new CampaignEventDefinition
        {
            Id = "labour_dispute",
            Title = "National labour dispute",
            Description = "A wage dispute is spreading across transport and heavy industry. Production is beginning to slow.",
            Options = new[]
            {
                new CampaignEventOption
                {
                    Title = "Broker a national settlement",
                    Consequence = "Commits ongoing budget revenue to wages; restores stability and living standards.",
                    Effect = ScriptedEffects.From(("stability", 0.018f),
                        ("standard_of_living", 0.006f))
                        .WithIncomePenalty(0.05f, 240, "Event 'labour_dispute'")
                },
                new CampaignEventOption
                {
                    Title = "Order workers back",
                    Consequence = "Preserves cash and output, but raises radicalism.",
                    Effect = ScriptedEffects.From(("stability", -0.020f), ("state.radicalism", 0.025f))
                }
            }
        },

        // Ordinary good news. Every event above can cost a government its standing; none
        // of these can. A flavour pool with nothing but crises in it teaches a player to
        // dread the event popup, which is the opposite of what flavour is for.
        new CampaignEventDefinition
        {
            Id = "national_holiday",
            Title = "A day for celebration",
            Description = "The whole country seems to have taken the day off at once - stalls in every square, music down every street. It happens like this every so often, and nobody ever quite plans it.",
            Weight = 1.4f,
            Options = new[]
            {
                new CampaignEventOption
                {
                    Title = "Open the public purse",
                    Consequence = "A modest cost; the mood is worth it.",
                    Effect = ScriptedEffects.From(("income_share", -0.012f), ("standard_of_living", 0.008f),
                        ("state.radicalism", -0.014f), ("prestige", 2f))
                },
                new CampaignEventOption
                {
                    Title = "Let the streets have their day",
                    Consequence = "Costs nothing at all.",
                    Effect = ScriptedEffects.From(("state.radicalism", -0.006f))
                }
            }
        },
        new CampaignEventDefinition
        {
            Id = "sporting_triumph",
            Title = "A nation watching one screen",
            Description = "For ninety minutes nobody in the country was arguing about anything else. The team has won, and tonight that is the only news that matters.",
            Options = new[]
            {
                new CampaignEventOption
                {
                    Title = "Throw them a parade",
                    Consequence = "A small cost; a real lift in the national mood.",
                    Effect = ScriptedEffects.From(("income_share", -0.015f), ("stability", 0.010f),
                        ("state.radicalism", -0.020f), ("prestige", 6f))
                },
                new CampaignEventOption
                {
                    Title = "Let the win speak for itself",
                    Consequence = "Free, and almost as good.",
                    Effect = ScriptedEffects.From(("stability", 0.004f), ("prestige", 3f))
                }
            }
        },
        new CampaignEventDefinition
        {
            Id = "cultural_export",
            Title = "Everyone is watching us",
            Description = "A film made here, on a budget nobody expected to travel, is filling cinemas on three continents. Diplomats report it is unexpectedly easier to get a meeting this month.",
            Options = new[]
            {
                new CampaignEventOption
                {
                    Title = "Back the industry that made it",
                    Consequence = "Funds cultural backing from ongoing revenue; lasting productivity and prestige.",
                    Effect = ScriptedEffects.From(("productivity", 0.004f),
                        ("literacy", 0.002f), ("prestige", 8f))
                        .WithIncomePenalty(0.04f, 180, "Event 'cultural_export'")
                },
                new CampaignEventOption
                {
                    Title = "Let the moment be its own reward",
                    Consequence = "No cost; a brief lift.",
                    Effect = ScriptedEffects.From(("stability", 0.004f), ("prestige", 3f))
                }
            }
        },
        new CampaignEventDefinition
        {
            Id = "scientific_prize",
            Title = "A prize comes home",
            Description = "A researcher who has spent a career in an underfunded university department has just won the field's highest honour. The interview requests have not stopped since.",
            Options = new[]
            {
                new CampaignEventOption
                {
                    Title = "Fund the department properly at last",
                    Consequence = "Dedicates ongoing revenue to university grants; literacy and productivity rise.",
                    Effect = ScriptedEffects.From(("literacy", 0.004f),
                        ("productivity", 0.006f), ("prestige", 10f))
                        .WithIncomePenalty(0.04f, 240, "Event 'scientific_prize'")
                },
                new CampaignEventOption
                {
                    Title = "A medal and a photograph",
                    Consequence = "Free; a small national lift.",
                    Effect = ScriptedEffects.From(("stability", 0.006f), ("prestige", 4f))
                }
            }
        }
    };

    static EventCatalog() => ResetCatalog();

    public static void ResetCatalog()
    {
        Packages.Clear();
        RefreshScenario();
    }

    internal static void RefreshScenario()
    {
        Definitions.Clear();
        Definitions.AddRange(Defaults());
        foreach (var file in GameDataLoader.DataFiles("events"))
        {
            try { ApplyFile(StructuredData.ReadJson(file), null); }
            catch { /* One unreadable file costs that file, not the whole category. */ }
        }
        foreach (var row in Packages) ApplyEntry(row);
        IndexDecks();
    }

    public static IReadOnlyList<CampaignEventDefinition> All => Definitions;

    /// <summary>
    /// Legacy bridge: the first content format named one of six hard-coded outcomes with
    /// "effect": "InvestIndustry". Those names keep working as presets so older content
    /// does not break, but they are now shorthand for an ordinary scripted effect.
    /// </summary>
    private static ScriptedEffects.Effect LegacyPreset(string name) => name?.Trim().ToLowerInvariant() switch
    {
        "investindustry" => ScriptedEffects.From(("gdp_percent", 0.0035f),
            ("productivity", 0.008f), ("construction_capacity", 0.18f))
            .WithIncomePenalty(0.08f, 330, "Event 'industrial_bottlenecks'"),
        "preservetreasury" => ScriptedEffects.From(("stability", -0.012f)),
        "fundhousing" => ScriptedEffects.From(("standard_of_living", 0.012f),
            ("state.standard_of_living", 0.010f), ("state.radicalism", -0.018f))
            .WithIncomePenalty(0.06f, 270, "Event 'housing_pressure'"),
        "markethousing" => ScriptedEffects.From(("gdp_percent", 0.0015f), ("construction_capacity", 0.08f)),
        "negotiatelabour" => ScriptedEffects.From(("stability", 0.018f),
            ("standard_of_living", 0.006f))
            .WithIncomePenalty(0.05f, 240, "Event 'labour_dispute'"),
        "breakstrike" => ScriptedEffects.From(("stability", -0.020f), ("state.radicalism", 0.025f)),
        _ => null
    };

    /// <summary>
    /// Reads an option's "modifiers" list. Accepts a bare id or an object with its own
    /// duration - "modifiers": ["war_economy"] and
    /// "modifiers": [{ "id": "war_economy", "days": 180 }] both work, because the short
    /// form is what most content wants and the long one should not be the price of entry.
    /// </summary>
    private static (string Id, int Days)[] ParseModifiers(JsonElement option, string context, List<string> errors)
    {
        if (!option.TryGetProperty("modifiers", out var element) || element.ValueKind != JsonValueKind.Array)
            return Array.Empty<(string, int)>();

        var result = new List<(string, int)>();
        foreach (var entry in element.EnumerateArray())
        {
            string id = null;
            var days = 0;

            if (entry.ValueKind == JsonValueKind.String) id = entry.GetString();
            else if (entry.ValueKind == JsonValueKind.Object)
            {
                if (entry.TryGetProperty("id", out var idElement)) id = idElement.GetString();
                if (entry.TryGetProperty("days", out var daysElement) && daysElement.TryGetInt32(out var parsed)) days = parsed;
            }

            if (string.IsNullOrWhiteSpace(id))
            {
                errors?.Add($"{context}: a modifier entry has no id.");
                continue;
            }
            if (ModifierCatalog.Get(id) is null)
                errors?.Add($"{context}: unknown modifier '{id}'.");

            result.Add((id, days));
        }
        return result.ToArray();
    }

    public static bool Load(string json, List<string> errors)
        => LoadLayer(json, errors, false);

    internal static void LoadPackage(string json, List<string> errors)
        => LoadLayer(json, errors, true);

    private static bool LoadLayer(string json, List<string> errors, bool package)
    {
        try { ApplyFile(json, errors, package); }
        finally { IndexDecks(); }
        return true;
    }

    private static void ApplyFile(string json, List<string> errors, bool package = false)
    {
        foreach (var row in ReadEntries(json, errors))
        {
            if (package) Packages.Add(row);
            ApplyEntry(row);
        }
    }

    private static void ApplyEntry((string Id, CampaignEventDefinition Definition, bool Removed) row)
    {
        var index = Definitions.FindIndex(item => string.Equals(item.Id, row.Id, StringComparison.OrdinalIgnoreCase));
        if (row.Removed)
        {
            if (index >= 0) Definitions.RemoveAt(index);
        }
        else if (index >= 0) Definitions[index] = row.Definition;
        else Definitions.Add(row.Definition);
    }

    /// <summary>
    /// The events of one file as the game would load them, with its complaints, registering nothing: the
    /// event editor checks and tries a draft this way while the world reads the catalogue on its own thread.
    /// </summary>
    public static IReadOnlyList<CampaignEventDefinition> Read(string json, List<string> errors) =>
        ReadEntries(json, errors).Where(entry => !entry.Removed).Select(entry => entry.Definition).ToList();

    private static IEnumerable<(string Id, CampaignEventDefinition Definition, bool Removed)> ReadEntries(string json, List<string> errors)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip
        });

        // Apply each row before reading the next one, including removals and repeated ids.
        foreach (var entry in document.RootElement.EnumerateObject())
        {
            var id = entry.Name;
            if (GameDataLoader.IsRemoved(entry.Value, $"events:{id}"))
            {
                yield return (id, null, true);
                continue;
            }

            var card = new EventReader(id, entry.Value, errors).Read();
            if (card is not null) yield return (id, card, false);
        }
    }

    private readonly struct EventReader
    {
        private readonly string _id;
        private readonly string _context;
        private readonly JsonElement _value;
        private readonly List<string> _errors;

        public EventReader(string id, JsonElement value, List<string> errors)
        {
            _id = id;
            _context = $"Event '{id}'";
            _value = value;
            _errors = errors;
        }

        public CampaignEventDefinition Read()
        {
            if (!ReadHeader(out var title, out var description)) return null;
            var options = ReadBody(out var date, out var effects);
            if (options is null) return null;
            if (!ReadAvailability(out var available)) return null;
            if (!ReadEra(options.Length, out var era)) return null;
            if (!ReadAiWhen(era, out var aiWhen)) return null;
            if (!ReadAlternatives(era, options.Length, out var alternatives)) return null;

            var card = new CampaignEventDefinition
            {
                AiAlternatives = alternatives,
                PictureFocusY = ReadFocus(),
                Era = era,
                Available = available,
                AiWhen = aiWhen,
                Id = _id,
                Title = TextValue(title, _id),
                Description = TextValue(description, ""),
                Options = options,
                Trigger = ReadTrigger(),
                Weight = MathF.Max(0f, Number("weight", 1f)),
                Picture = OptionalText(_value, "picture").Trim(),
                For = OptionalText(_value, "for", "countries").Trim().ToLowerInvariant(),
                HistoricalDate = date,
                WindowDays = Integer(_value, "window_days", 30),
                RepeatDays = Integer(_value, "repeat_days"),
                Chance = Math.Clamp(Number("chance", 1f), 0f, 1f),
                Effects = ReadEffects(effects),
                Record = Property(_value, "record").ValueKind != JsonValueKind.False,
                ChronicleKind = OptionalText(_value, "chronicle", "historical_event"),
                AiOption = Integer(_value, "ai_option"),
                DecisionDays = Integer(_value, "decision_days", minimum: 1)
            };
            return Validate(card);
        }

        private bool ReadHeader(out JsonElement title, out JsonElement description)
        {
            description = default;
            if (_value.TryGetProperty("title", out title) && _value.TryGetProperty("description", out description))
                return true;
            return Reject("requires title and description.");
        }

        private CampaignEventOption[] ReadBody(out HistoricalDate? date, out JsonElement effects)
        {
            date = null;
            var optionsElement = Property(_value, "options");
            effects = Property(_value, "effects");
            bool hasEffects = effects.ValueKind != JsonValueKind.Undefined;
            if (optionsElement.ValueKind != JsonValueKind.Array && !hasEffects)
            {
                _errors?.Add($"{_context} needs options or a root effects block.");
                return null;
            }

            date = ReadDate();
            var options = ReadOptions(optionsElement);
            if (options.Length == 0 && !hasEffects)
            {
                _errors?.Add($"{_context} has no usable options or effects.");
                return null;
            }
            return options;
        }

        private HistoricalDate? ReadDate()
        {
            var text = OptionalText(_value, "date");
            if (!string.IsNullOrWhiteSpace(text))
            {
                if (HistoricalDate.TryParse(text, out var date)) return date;
                _errors?.Add($"{_context}: date must be YYYY-MM-DD, or -YYYY-MM-DD for BCE, not '{text}'.");
                return null;
            }

            if (!_value.TryGetProperty("year", out var element) || !element.TryGetInt32(out var year)) return null;
            int month = Math.Min(12, Integer(_value, "month", 1, 1));
            int day = Math.Min(31, Integer(_value, "day", 1, 1));
            if (HistoricalDate.TryCreate(year, month, day, out var created)) return created;
            _errors?.Add($"{_context}: year/month/day is not a civil date.");
            return null;
        }

        private CampaignEventOption[] ReadOptions(JsonElement options)
        {
            int count = options.ValueKind == JsonValueKind.Array ? options.GetArrayLength() : 0;
            if (count == 0) return Array.Empty<CampaignEventOption>();
            var result = new CampaignEventOption[count];
            int index = 0;
            foreach (var option in options.EnumerateArray())
            {
                var effect = ReadOptionEffect(option) ?? new ScriptedEffects.Effect();
                result[index++] = new CampaignEventOption
                {
                    Title = Text(option, "title", "Option"),
                    Consequence = Text(option, "consequence"),
                    Effect = effect,
                    Modifiers = ParseModifiers(option, _context, _errors),
                    DeclareWarOnTag = Text(option, "declare_war_on"),
                    WarGoalRegion = Text(option, "war_goal"),
                    RenouncesClaimRegion = Text(option, "renounce_claim"),
                    Next = OptionalText(option, "next").Trim(),
                    NextDays = Math.Min(3650, Integer(option, "next_days"))
                };
            }
            return result;
        }

        private ScriptedEffects.Effect ReadOptionEffect(JsonElement option)
        {
            if (option.TryGetProperty("effects", out var effects))
                return ScriptedEffects.Parse(effects, _context, _errors);
            var legacy = Property(option, "effect");
            if (legacy.ValueKind == JsonValueKind.Object)
                return ScriptedEffects.Parse(legacy, _context, _errors);
            if (legacy.ValueKind != JsonValueKind.String) return null;
            string name = legacy.GetString();
            var preset = LegacyPreset(name);
            if (preset is null)
                _errors?.Add($"{_context}: unknown legacy effect '{name}'. Prefer an \"effects\" object.");
            return preset;
        }

        private bool ReadAvailability(out AvailabilityRule available)
        {
            available = null;
            if (!_value.TryGetProperty("available", out var gate)) return true;
            available = new AvailabilityRule();
            var issues = new List<string>();
            available.Apply(gate, $"{_context} availability", issues);
            return Accept(issues);
        }

        private bool ReadEra(int count, out string era)
        {
            era = "";
            if (!_value.TryGetProperty("era", out var stage)) return true;
            era = stage.ValueKind == JsonValueKind.String ? stage.GetString()?.Trim() : null;
            if (string.IsNullOrEmpty(era) || !CanUseEra(count))
                return Reject("needs a nonempty era id, options and no date.");
            if (_value.TryGetProperty("ai_option", out var choice) && !TryIndex(choice, count, out _))
                return Reject("has an invalid era ai_option index.");
            return true;
        }

        private bool CanUseEra(int count)
        {
            if (_value.TryGetProperty("date", out _) || _value.TryGetProperty("year", out _)) return false;
            return count > 0;
        }

        private bool ReadAiWhen(string era, out ScriptedTrigger trigger)
        {
            trigger = null;
            if (!_value.TryGetProperty("ai_when", out var when)) return true;
            if (era.Length == 0 || when.ValueKind != JsonValueKind.Object)
                return Reject("needs an era and a trigger object for ai_when.");

            var issues = new List<string>();
            trigger = ScriptedTrigger.Parse(when, $"{_context} ai_when", issues);
            if (trigger.IsEmpty) issues.Add($"{_context} has an empty ai_when condition.");
            return Accept(issues);
        }

        private bool ReadAlternatives(string era, int count, out (int, ScriptedTrigger)[] alternatives)
        {
            alternatives = Array.Empty<(int, ScriptedTrigger)>();
            if (!_value.TryGetProperty("ai_alternatives", out var rules)) return true;
            if (era.Length == 0 || rules.ValueKind != JsonValueKind.Array)
                return Reject("needs an era and a list of ai_alternatives.");

            var issues = new List<string>();
            var parsed = new List<(int, ScriptedTrigger)>();
            foreach (var rule in rules.EnumerateArray())
            {
                if (!TryAlternative(rule, count, out var target, out var condition))
                {
                    issues.Add($"{_context} needs a valid option index and when in each AI alternative.");
                    break;
                }

                var match = ScriptedTrigger.Parse(condition, $"{_context} ai_alternatives", issues);
                if (match.IsEmpty) issues.Add($"{_context} has an empty AI alternative condition.");
                parsed.Add((target, match));
            }
            if (!Accept(issues)) return false;
            alternatives = parsed.ToArray();
            return true;
        }

        private static bool TryAlternative(JsonElement rule, int count, out int index, out JsonElement condition)
        {
            index = -1;
            condition = default;
            if (rule.ValueKind != JsonValueKind.Object) return false;
            if (!TryIndex(Property(rule, "option"), count, out index)) return false;
            condition = Property(rule, "when");
            return condition.ValueKind == JsonValueKind.Object;
        }

        private static bool TryIndex(JsonElement value, int count, out int index)
        {
            index = -1;
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out index)) return false;
            return index >= 0 && index < count;
        }

        private bool Reject(string reason)
        {
            _errors?.Add($"{_context} {reason}");
            return false;
        }

        // Invalid gates exclude the card even when the caller ignores diagnostics.
        private bool Accept(List<string> issues)
        {
            if (issues.Count == 0) return true;
            _errors?.AddRange(issues);
            return false;
        }

        private float ReadFocus()
        {
            if (!_value.TryGetProperty("picture_focus_y", out var focus)) return .5f;
            if (focus.ValueKind == JsonValueKind.Number && focus.TryGetSingle(out var y))
            {
                if (y is >= 0f and <= 1f) return y;
            }
            _errors?.Add($"{_context}: picture_focus_y must be a number from 0 to 1.");
            return .5f;
        }

        private ScriptedTrigger ReadTrigger() => _value.TryGetProperty("trigger", out var trigger)
            ? ScriptedTrigger.Parse(trigger, _context, _errors)
            : new ScriptedTrigger();

        private ScriptedEffects.Effect ReadEffects(JsonElement effects) => effects.ValueKind == JsonValueKind.Undefined
            ? new ScriptedEffects.Effect()
            : ScriptedEffects.Parse(effects, _context, _errors);

        private CampaignEventDefinition Validate(CampaignEventDefinition card)
        {
            if (card.For is not ("countries" or "movements" or "all"))
                _errors?.Add($"{_context}: \"for\" is \"countries\", \"movements\" or \"all\", not \"{card.For}\".");
            if (!HasOutcome(card)) return null;
            if (!PortCourtRule.Read(card, _value, _errors)) return null;
            if (!MusterRule.Read(card, _value, _errors)) return null;
            return BureauRule.Read(card, _value, _errors) ? card : null;
        }

        private bool HasOutcome(CampaignEventDefinition card)
        {
            if (card.Options.Length > 0) return true;
            if (card.Historical && !card.Effects.IsEmpty) return true;
            _errors?.Add(card.Historical
                ? $"{_context}: a dated event needs options or a root effects block."
                : $"{_context}: an ambient event needs options; only a dated event may be effects-only.");
            return false;
        }

        private static JsonElement Property(JsonElement source, string key) =>
            source.TryGetProperty(key, out var field) ? field : default;

        // Some fields reject a wrong JSON type. Others accept only text and otherwise use their default.
        private static string TextValue(JsonElement field, string fallback) => field.GetString() ?? fallback;

        private static string Text(JsonElement source, string key, string fallback = "") =>
            source.TryGetProperty(key, out var field) ? TextValue(field, fallback) : fallback;

        private static string OptionalText(JsonElement source, string key, string fallback = "")
        {
            var field = Property(source, key);
            return field.ValueKind == JsonValueKind.String ? TextValue(field, fallback) : fallback;
        }

        private static int Integer(JsonElement source, string key, int fallback = 0, int minimum = 0) =>
            source.TryGetProperty(key, out var field) && field.TryGetInt32(out var value)
                ? Math.Max(minimum, value) : fallback;

        private float Number(string key, float fallback) =>
            _value.TryGetProperty(key, out var field) && field.TryGetSingle(out var value) ? value : fallback;
    }
}

public sealed class PendingCampaignEvent
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PortCourtCase Court;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MusterCase Muster;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public BureauCase Bureau;
    internal int JournalOwner => Court?.OwnerId ?? NationId;
    public int Id;
    public int NationId;
    // Keep the original decision rule available if control changes after a save.
    // Older saves can still identify an era card from the country's event memory.
    public string EraEventId;
    public string Title = "";
    public string Description = "";
    public int CreatedDay;
    public int ExpiresDay;
    public CampaignEventOption[] Options = Array.Empty<CampaignEventOption>();
}

public static class EventSystem
{
    public static void Tick(Campaign campaign)
    {
        foreach (var _ in TickStages(campaign)) { }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Campaign, List<PendingCampaignEvent>> _pendingScratch = new();

    private static bool HasPendingForNation(List<PendingCampaignEvent> pending, int nationId)
    {
        for (var i = 0; i < pending.Count; i++)
            if (pending[i].NationId == nationId) return true;
        return false;
    }

    /// <summary>The same daily pass, yielded between its three phases so a table full of
    /// questions does not resolve in one frame.</summary>
    public static IEnumerable<int> TickStages(Campaign campaign)
    {
        if (!MechanicFeatures.SystemEnabled(campaign, nameof(EventSystem)))
        {
            LevyHarvest.CancelDisabled(campaign);
            ResearchBureaus.CancelDisabled(campaign);
            yield break;
        }
        // Due chapters reserve the desk before any ordinary draw.
        if (campaign.ScheduledEvents.Count > 0) EventChains.RaiseDue(campaign);

        // A fixed-date bookmark keeps its deck. Only the historical clock opens eras.
        if (campaign.ElapsedDays > 0 && campaign.HistoricalEra is { } era && campaign.FeatureEnabled("events"))
        {
            for (int i = 0; i < campaign.Nations.Count; i++)
            {
                var country = campaign.Nations[i];
                if (!EraSlotToday(campaign, country)) continue;
                DealEraEvent(campaign, country, era.Id);
                yield return 0;
            }
        }
        if (!campaign.ObserverMode && campaign.ElapsedDays > 0)
        {
            var seats = campaign.HumanSeats;
            for (var i = 0; i < seats.Count; i++)
            {
                var id = seats[i];
                yield return 0;
                DealToSeat(campaign, id);
            }
        }

        yield return 0;
        var pending = campaign.PendingEvents;
        if (pending.Count == 0) yield break;

        // Resolving a chain can replace its entry. Take a new snapshot for expiry
        // so today's follow-ups get the same deadline checks as existing offers.
        var snapshot = _pendingScratch.GetOrCreateValue(campaign);
        var watching = campaign.NobodyPlays;
        snapshot.Clear();
        snapshot.AddRange(pending);
        for (var i = 0; i < snapshot.Count; i++)
        {
            var item = snapshot[i];
            if (CloseInvalidCase(campaign, item)) continue;
            var country = campaign.NationById(item.NationId);
            if (!watching && NeedsPlayer(country, item)) continue;
            var choice = PendingEraChoice(country, item);
            if (!watching && choice is null) continue;
            yield return 0;
            Resolve(campaign, item, choice?.AutomaticChoice(campaign, country) ?? ObserverAnswer(campaign, item));
        }
        snapshot.Clear();
        for (var i = 0; i < pending.Count; i++)
            if (pending[i].ExpiresDay <= campaign.ElapsedDays) snapshot.Add(pending[i]);
        for (var i = 0; i < snapshot.Count; i++)
        {
            var item = snapshot[i];
            yield return 0;
            ResolveChoice(campaign, item, 1, expired: true);
        }
        snapshot.Clear();
    }

    private static int DrawInterval(Campaign campaign, Nation country) =>
        country.Landless && campaign.Defines.MovementEventIntervalDays >= 0
            ? campaign.Defines.MovementEventIntervalDays : campaign.Defines.EventIntervalDays;

    private static bool EraSlotToday(Campaign campaign, Nation country)
    {
        int interval = DrawInterval(campaign, country);
        if (interval <= 0) return false;
        // Spread draws across the month without consuming campaign randomness.
        uint slot = unchecked((uint)campaign.Seed + (uint)country.Id * 37u) % (uint)interval;
        return (uint)(campaign.ElapsedDays - 1) % (uint)interval == slot;
    }

    private static void DealToSeat(Campaign campaign, int nationId)
    {
        var nation = campaign.NationById(nationId);
        if (nation is null) return;
        int interval = DrawInterval(campaign, nation);
        if (interval <= 0 || campaign.ElapsedDays % interval != 0) return;
        if (HasPendingForNation(campaign.PendingEvents, nationId)) return;
        var created = Create(campaign, nationId);
        if (created is null) return;
        campaign.PendingEvents.Add(created);
        if (CabinetMayAnswer(nation, created))
            Resolve(campaign, created, ObserverAnswer(campaign, created));
    }

    private static bool CloseInvalidCase(Campaign campaign, PendingCampaignEvent item) =>
        (item.Muster is not null && LevyHarvest.CloseIfInvalid(campaign, item)) ||
        (item.Bureau is not null && ResearchBureaus.CloseIfInvalid(campaign, item)) ||
        (item.Court is not null && PortCourt.CloseIfInvalid(campaign, item));

    private static bool CabinetMayAnswer(Nation country, PendingCampaignEvent item) =>
        Delegation.Holds(country, Delegation.Cabinet) && IsCabinetBusiness(item);

    private static bool NeedsPlayer(Nation country, PendingCampaignEvent item) =>
        country is null || country.IsHuman && !CabinetMayAnswer(country, item);

    // A country's event memory already survives saves. Pick at most one unseen
    // card, using a local stream so adding content does not consume world RNG.
    internal static bool DealEraEvent(Campaign campaign, Nation nation, string era)
    {
        if (string.IsNullOrEmpty(era) || campaign.IsRetired(nation) ||
            HasPendingForNation(campaign.PendingEvents, nation.Id)) return false;
        var deck = EventCatalog.ForEra(era);
        // Only spontaneous stories share the spacing rule. Due chapters have their own deadlines.
        foreach (var card in deck)
            if (RecentDraw(campaign, nation, card)) return false;

        CampaignEventDefinition choice = null;
        float total = 0;
        SimRandom draw = null;
        foreach (var card in deck)
        {
            if (!InTodaysDraw(campaign, nation, card)) continue;
            total += card.Weight;
            draw ??= new SimRandom(unchecked(campaign.Seed + nation.Id * 7919 + campaign.ElapsedDays));
            if (draw.NextFloat() * total < card.Weight) choice = card;
        }
        return choice is not null && RaiseEraChoice(campaign, nation, choice) is not null;
    }

    private static bool RecentDraw(Campaign campaign, Nation nation, CampaignEventDefinition card)
    {
        if (card.Weight <= 0 || LevyHarvest.Local(campaign, card)) return false;
        return nation.EventMemory.TryGetValue(card.Id, out int priorDay) &&
            campaign.ElapsedDays - priorDay < campaign.Defines.EraEventSpacingDays;
    }

    private static bool InTodaysDraw(Campaign campaign, Nation nation, CampaignEventDefinition card)
    {
        if (card.Weight <= 0 || LevyHarvest.Local(campaign, card)) return false;
        if (nation.EventMemory.ContainsKey(card.Id) || !card.Eligible(campaign, nation)) return false;
        // A separate roll for each card can leave the desk empty for this interval.
        return card.Chance >= 1f || HistoricalTimeline.StableRoll(card.Id, nation.Id,
            unchecked(campaign.ElapsedDays + 31 * campaign.Seed)) < card.Chance;
    }

    // A scheduled question carries the identity of its real-world case.
    // Generic console and mod previews must not invent another country's consent.
    private readonly record struct EventCases(ScheduledCampaignEvent Booking, PortCourtCase Hearing)
    {
        public PortCourtCase Court => Hearing ?? Booking?.Court;
        public MusterCase Muster => Booking?.Muster;
        public BureauCase Bureau => Booking?.Bureau;

        public bool Accepts(Campaign campaign, CampaignEventDefinition card)
        {
            if ((card.PortCourt is null) != (Court is null)) return false;
            if ((card.Bureau is null) != (Bureau is null)) return false;
            return LevyHarvest.Local(campaign, card) == (Muster is { Choice: < 0 });
        }

        public bool CanRepeat => Bureau is not null || Court is { Hearing: true };

        public int OrderId(int id)
        {
            if (Court is not null) id = Court.OrderId(id);
            if (Bureau is not null) id = Bureau.OrderId(id);
            // Keep the levy separate from same-day answers and negative hearing IDs.
            return Muster is null ? id : unchecked(0x40000000 | ((id * 397 + Muster.ArmyId) & 0x3fffffff));
        }
    }

    // Both the regular draw and due chapters use the country's own decision rules.
    internal static PendingCampaignEvent RaiseEraChoice(Campaign campaign, Nation nation, CampaignEventDefinition choice,
        ScheduledCampaignEvent booking = null) =>
        OfferEraChoice(campaign, nation, choice, new EventCases(booking, null));

    internal static PendingCampaignEvent RaiseEraChoice(Campaign campaign, Nation nation, CampaignEventDefinition choice,
        PortCourtCase court) => OfferEraChoice(campaign, nation, choice, new EventCases(null, court));

    private static PendingCampaignEvent OfferEraChoice(Campaign campaign, Nation nation, CampaignEventDefinition choice,
        EventCases cases)
    {
        if (campaign.IsRetired(nation)) return null;
        if (!cases.CanRepeat && nation.EventMemory.ContainsKey(choice.Id)) return null;
        var pending = RaiseDefinition(campaign, nation.Id, choice, cases);
        if (pending is null) return null;
        if (pending.Bureau != null) pending.ExpiresDay = pending.Bureau.Deadline;
        else if (choice.DecisionDays > 0) pending.ExpiresDay = campaign.ElapsedDays + choice.DecisionDays;
        if (cases.Booking is { } booking) campaign.DeferredDecisions.Due(campaign, booking, nation, choice, pending);
        if (campaign.ObserverMode || !NeedsPlayer(nation, pending))
            Resolve(campaign, pending, choice.AutomaticChoice(campaign, nation));
        return pending;
    }

    internal static bool IsCabinetBusiness(PendingCampaignEvent item)
    {
        if (item is null || item.Options.Length == 0) return false;
        foreach (var option in item.Options)
            if (ChangesBorders(option) || ChangesGovernment(option)) return false;
        return true;
    }

    private static bool ChangesBorders(CampaignEventOption option) =>
        option.DeclareWarOn != 0 || !string.IsNullOrEmpty(option.DeclareWarOnTag) ||
        option.RenouncesClaimOn >= 0 || !string.IsNullOrEmpty(option.RenouncesClaimRegion) ||
        option.SeparatePeaceWarId >= 0 || option.SecessionTargetId >= 0;

    private static bool ChangesGovernment(CampaignEventOption option) =>
        !string.IsNullOrEmpty(option.UnionFormableId) || option.ShardConsolidateFounderId >= 0 ||
        option.CultureUnionFounderId >= 0 || option.SubjectionRequesterId >= 0 || option.IntegrationOverlordId >= 0;

    internal static CampaignEventDefinition PendingEraChoice(Nation nation, PendingCampaignEvent item)
    {
        if (nation is null) return null;
        // A changed mod must not apply a rule to a different list of answers.
        bool Matches(CampaignEventDefinition card)
        {
            if (card is null || card.Title != item.Title || card.Description != item.Description ||
                card.Options.Length != item.Options.Length) return false;
            for (int i = 0; i < item.Options.Length; i++)
                if (card.Options[i].Title != item.Options[i].Title) return false;
            return true;
        }
        if (!string.IsNullOrEmpty(item.EraEventId))
        {
            var original = EventCatalog.Find(item.EraEventId);
            return Matches(original) && original.Era.Length > 0 ? original : null;
        }
        CampaignEventDefinition found = null;
        foreach (var (id, day) in nation.EventMemory)
        {
            if (day != item.CreatedDay) continue;
            var card = EventCatalog.Find(id);
            if (!Matches(card)) continue;
            if (found is not null || card.Era.Length == 0) return null;
            found = card;
        }
        return found;
    }

    /// <summary>The option observer mode takes: the first, except for a union or a merger, which the
    /// country takes only if it would have as a government nobody plays, and declines otherwise.</summary>
    private static int ObserverAnswer(Campaign campaign, PendingCampaignEvent item)
    {
        var nation = campaign.NationById(item.NationId);
        var decline = Math.Max(0, item.Options.Length - 1);
        foreach (var option in item.Options)
        {
            if (!string.IsNullOrEmpty(option.UnionFormableId))
            {
                var founder = campaign.NationById(option.UnionFounderId);
                return founder is not null && nation is not null &&
                       PeacefulFormation.Willingness(campaign, founder, nation) >= campaign.Defines.UnionAiAcceptance ? 0 : decline;
            }
            if (option.ShardConsolidateFounderId >= 0)
            {
                var founder = campaign.NationById(option.ShardConsolidateFounderId);
                return founder is not null && nation is not null &&
                       Consolidation.ShardWillingness(campaign, founder, nation) >= campaign.Defines.ShardConsolidationAcceptance ? 0 : decline;
            }
            if (option.CultureUnionFounderId >= 0)
            {
                var founder = campaign.NationById(option.CultureUnionFounderId);
                return founder is not null && nation is not null && CultureUnion.Consents(campaign, founder, nation) ? 0 : decline;
            }
            if (option.SubjectionRequesterId >= 0)
            {
                var asker = campaign.NationById(option.SubjectionRequesterId);
                return asker is not null && nation is not null &&
                       SubmissionSystem.AiWouldTake(campaign, nation, asker, (SubmissionRoute)option.SubjectionRoute) ? 0 : decline;
            }
        }
        return 0;
    }

    public static void Resolve(Campaign campaign, PendingCampaignEvent item, int optionIndex) =>
        ResolveChoice(campaign, item, optionIndex, expired: false);

    private static void ResolveChoice(Campaign campaign, PendingCampaignEvent item, int optionIndex, bool expired)
    {
        if (!campaign.PendingEvents.Contains(item) || item.Options.Length == 0) return;
        if (item.Bureau is not null)
        {
            ResearchBureaus.Decide(campaign, item, optionIndex, expired);
            return;
        }
        if (item.Muster is not null && !LevyHarvest.Authorize(campaign, item, ref optionIndex, expired)) return;
        if (item.Court is not null && !PortCourt.Authorize(campaign, item, optionIndex)) return;
        var option = item.Options[M.Clamp(optionIndex, 0, item.Options.Length - 1)];
        var nation = campaign.NationById(item.NationId);
        if (!ResolveSecession(campaign, item, nation, option)) return;
        if (item.ExpiresDay > campaign.ElapsedDays)
            AcceptLiveOffers(campaign, item, nation, option);

        option.Effect.Apply(campaign, nation);
        foreach (var (id, days) in option.Modifiers) ModifierSystem.Grant(campaign, nation, id, days);
        ApplyWarDecision(campaign, nation, option);
        RenounceClaims(campaign, nation, option);
        campaign.PendingEvents.Remove(item);
        campaign.DeferredDecisions.Answered(campaign, item, option, expired);
        var answer = RecordAnswer(campaign, item, nation, option);
        if (!string.IsNullOrEmpty(option.Next) && nation is not null)
            EventChains.ContinueAfter(campaign, nation, option.Next, option.NextDays, item, answer);
        campaign.MarkStrategicChange();
    }

    private static bool ResolveSecession(Campaign campaign, PendingCampaignEvent item, Nation nation, CampaignEventOption option)
    {
        if (option.SecessionTargetId < 0) return true;
        var rebel = campaign.NationById(option.SecessionTargetId);
        if (rebel is not null && campaign.HasOwnedLand(rebel) && Reintegration.IsBreakawayOf(rebel, nation))
            return SecessionResponse.Resolve(campaign, nation, option);
        campaign.PendingEvents.Remove(item);
        campaign.MarkStrategicChange();
        return false;
    }

    private static void AcceptLiveOffers(Campaign campaign, PendingCampaignEvent item, Nation nation, CampaignEventOption option)
    {
        if (!string.IsNullOrEmpty(option.UnionFormableId))
            PeacefulFormation.Accept(campaign, campaign.NationById(option.UnionFounderId), nation,
                FormableNations.Find(option.UnionFormableId));
        if (nation is not null)
        {
            // An offer can outlive a border, a government or a period of peace.
            ResolveUnions(campaign, nation, option);
            ResolveSubmission(campaign, nation, option);
        }
        if (option.SeparatePeaceWarId < 0) return;
        var war = Warfare.WarById(campaign, option.SeparatePeaceWarId);
        if (war is not { Ended: false }) return;
        var member = option.SeparatePeaceMemberId;
        if (item.NationId == member || item.NationId == war.EnemyLeaderOf(member))
            SeparatePeace.Sign(campaign, war, member, (SeparatePeaceTerms)option.SeparatePeaceTermsId);
    }

    private static void ResolveUnions(Campaign campaign, Nation nation, CampaignEventOption option)
    {
        if (option.ShardConsolidateFounderId >= 0 &&
            campaign.NationById(option.ShardConsolidateFounderId) is { } founder &&
            Consolidation.ShardRefusal(campaign, founder, nation, ignoreOfferCooldown: true).Length == 0)
            Consolidation.ExecuteShardConsolidation(campaign, founder, nation);
        if (option.CultureUnionFounderId >= 0 &&
            campaign.NationById(option.CultureUnionFounderId) is { } kin &&
            CultureUnion.Refusal(campaign, kin, nation).Length == 0)
            CultureUnion.Unite(campaign, kin, nation);
    }

    private static void ResolveSubmission(Campaign campaign, Nation nation, CampaignEventOption option)
    {
        if (option.SubjectionRequesterId >= 0 && campaign.NationById(option.SubjectionRequesterId) is { } requester)
            SubmissionSystem.Grant(campaign, nation, requester, (SubmissionRoute)option.SubjectionRoute, out _);
        if (option.IntegrationOverlordId >= 0 && campaign.NationById(option.IntegrationOverlordId) is { } master)
            SubjectInteractions.ConsentToIntegration(campaign, master, nation);
    }

    private static void ApplyWarDecision(Campaign campaign, Nation nation, CampaignEventOption option)
    {
        // Zero is the unset numeric field. A tag still resolves to country zero.
        var target = option.DeclareWarOn != 0 ? campaign.NationById(option.DeclareWarOn) : null;
        if (target is null && !string.IsNullOrWhiteSpace(option.DeclareWarOnTag))
            target = campaign.NationByTag(option.DeclareWarOnTag);
        if (target is null || nation is null || target.Id == nation.Id) return;
        var goal = option.WarGoalStateMapIndex;
        if (goal < 0 && !string.IsNullOrWhiteSpace(option.WarGoalRegion))
            goal = Movements.StateById(campaign, option.WarGoalRegion)?.MapIndex ?? -1;
        CampaignDiplomacy.DeclareWar(campaign, nation.Id, target.Id, goal,
            WarReason(campaign, nation, goal, option.DeclareWarOn));
    }

    private static string WarReason(Campaign campaign, Nation nation, int goal, int declaration)
    {
        if (campaign.States.Find(state => state.MapIndex == goal) is { } home &&
            TerritorialClaims.TitleOf(campaign, nation, home) == TerritorialTitle.Homeland)
            return "reconquest";
        return declaration != 0 && goal < 0 ? "secession" : null;
    }

    private static void RenounceClaims(Campaign campaign, Nation nation, CampaignEventOption option)
    {
        if (nation is null) return;
        if (option.RenouncesClaimOn >= 0) LostLands.Renounce(campaign, nation, option.RenouncesClaimOn);
        if (!string.IsNullOrWhiteSpace(option.RenouncesClaimRegion) &&
            Movements.StateById(campaign, option.RenouncesClaimRegion) is { } given)
            LostLands.Renounce(campaign, nation, given.MapIndex);
    }

    private static ChronicleEntry RecordAnswer(Campaign campaign, PendingCampaignEvent item, Nation nation, CampaignEventOption option)
    {
        if (item.Court is { Hearing: true } hearing)
        {
            PortCourt.Record(campaign, hearing, option.Title);
            return null;
        }
        if (string.IsNullOrEmpty(item.EraEventId) ||
            PendingEraChoice(nation, item) is not { Record: true, ChronicleKind: "era_choice" }) return null;
        // The domestic record keeps the exact question and answer the player saw.
        campaign.Chronicle.Record(campaign, "era_choice", nation.Id, subject: item.Title,
            place: option.Title, isPublic: false);
        return campaign.Chronicle.Entries[^1];
    }

    // Keep the stride odd. Advancing by 2^20 alone revisits the first
    // command after 4096 immediate chapters and can loop on a crowded mod.
    internal static int AdvanceEventId(int id) => unchecked(id + ((1 << 20) + 1));

    /// <summary>
    /// Put this event in front of the country now, whatever its weight: a chain's next chapter, or the event
    /// editor's "try it now". Not added when the country already has one waiting; null then.
    /// </summary>
    public static PendingCampaignEvent RaiseDefinition(Campaign campaign, int nationId, CampaignEventDefinition definition) =>
        RaiseDefinition(campaign, nationId, definition, default);

    private static PendingCampaignEvent RaiseDefinition(Campaign campaign, int nationId, CampaignEventDefinition definition,
        EventCases cases)
    {
        if (campaign is null || definition is null || definition.Options.Length == 0) return null;
        if (!cases.Accepts(campaign, definition)) return null;
        var nation = campaign.NationById(nationId);
        if (nation is null || HasPendingForNation(campaign.PendingEvents, nationId)) return null;
        nation.EventMemory[definition.Id] = campaign.ElapsedDays;
        var id = cases.OrderId(campaign.ElapsedDays * 1000 + nationId);
        while (campaign.PendingEvents.Exists(item => item.Id == id)) id = AdvanceEventId(id);
        var created = new PendingCampaignEvent
        {
            Id = id,
            Court = cases.Court, Muster = cases.Muster, Bureau = cases.Bureau,
            NationId = nationId,
            EraEventId = definition.Era.Length > 0 ? definition.Id : null,
            Title = definition.Title,
            Description = definition.Description,
            CreatedDay = campaign.ElapsedDays,
            ExpiresDay = campaign.ElapsedDays + campaign.Defines.EventExpiryDays,
            Options = definition.Options
        };
        campaign.PendingEvents.Add(created);
        campaign.MarkStrategicChange();
        return created;
    }

    /// <summary>
    /// Raise one now, for whoever asks. The developer console uses it, and so does anything
    /// else that needs an event to exist rather than to wait for one - a test of the event
    /// window being the obvious case.
    /// </summary>
    public static PendingCampaignEvent Raise(Campaign campaign, int nationId)
    {
        if (campaign is null) return null;
        var created = Create(campaign, nationId);
        if (created is not null) campaign.PendingEvents.Add(created);
        return created;
    }

    /// <summary>
    /// Weighted pick among the events whose trigger the nation actually satisfies. The
    /// draw is seeded from campaign state rather than a live RNG call, so replaying the
    /// same seed deals the same card on the same day.
    /// </summary>
    private static PendingCampaignEvent Create(Campaign campaign, int nationId)
    {
        var nation = campaign.NationById(nationId);
        if (nation is null) return null;

        var eligible = EventCatalog.Ambient
            .Where(definition => definition.Eligible(campaign, nation))
            .ToArray();
        if (eligible.Length == 0) return null;

        // What this country has just seen counts against being dealt it again. Not a ban -
        // a country really can have two bad harvests - but a weight that recovers over the
        // memory's length, so a small pool still feels like a varied one and a large pool
        // is nearly a shuffle. A pool of one still deals that one, because the fallback
        // below takes whatever is left when every weight has been discounted to nothing.
        var memory = M.Max(1, campaign.Defines.EventMemoryDays);
        float WeightOf(CampaignEventDefinition definition)
        {
            if (!nation.EventMemory.TryGetValue(definition.Id, out var lastSeen)) return definition.Weight;
            var since = campaign.ElapsedDays - lastSeen;
            if (since >= memory) return definition.Weight;
            return definition.Weight * M.Clamp01(since / (float)memory) * 0.9f + definition.Weight * 0.02f;
        }

        var total = eligible.Sum(WeightOf);
        var stream = new SimRandom(campaign.Seed + nationId * 7919 + campaign.ElapsedDays);
        var roll = stream.NextFloat() * total;

        var chosen = eligible[^1];
        foreach (var definition in eligible)
        {
            roll -= WeightOf(definition);
            if (roll > 0f) continue;
            chosen = definition;
            break;
        }
        nation.EventMemory[chosen.Id] = campaign.ElapsedDays;

        return new PendingCampaignEvent
        {
            Id = campaign.ElapsedDays * 1000 + nationId,
            NationId = nationId,
            Title = chosen.Title,
            Description = chosen.Description,
            CreatedDay = campaign.ElapsedDays,
            ExpiresDay = campaign.ElapsedDays + campaign.Defines.EventExpiryDays,
            Options = chosen.Options
        };
    }
}

public sealed class ResolveCampaignEventCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int EventId { get; init; }
    public int OptionIndex { get; init; }

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var item = campaign.PendingEvents.FirstOrDefault(candidate => candidate.Id == EventId && candidate.NationId == IssuerId);
        if (item is not null) EventSystem.Resolve(campaign, item, OptionIndex);
    }
}
