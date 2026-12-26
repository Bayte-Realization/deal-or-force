using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ModStudioDocument
{
    // One map for both directions. The template writers remain responsible for
    // JSON types, optional zero effects and the schema of a newly created file.
    private readonly record struct Binding(string Field, string Key, string Group = null,
        int Option = -1, int Index = -1, string Suffix = null);

    private IEnumerable<Binding> Bindings()
    {
        foreach (var field in Template.Fields)
        {
            var key = field.Key;
            if (key is "id" or "modifier_key" or "modifier_value" || key.EndsWith("_ru", StringComparison.Ordinal))
                continue;
            if (Category == ModStudioCategory.DefinesOverride)
            {
                if (key != "title")
                    yield return new(key, string.Concat(key.Split('_').Select(word => char.ToUpperInvariant(word[0]) + word[1..])));
                continue;
            }
            if (Category == ModStudioCategory.Country && key == "tag") continue;
            yield return key switch
            {
                "title" => new(key, key, Suffix: ".title"),
                "name" => new(key, key, Suffix: ".name"),
                "description" when Category is ModStudioCategory.Disease or ModStudioCategory.Disaster
                    => new(key, "summary", Suffix: ".summary"),
                "description" => new(key, key, Suffix: ".desc"),
                "max_stability" or "min_stability" or "min_prestige" => new(key, key, "trigger"),
                "pp_cost" => new(key, "political_points", "resource_costs"),
                "opt1_label" => new(key, "title", Option: 0, Suffix: ".opt1"),
                "opt2_label" => new(key, "title", Option: 1, Suffix: ".opt2"),
                "opt1_consequence" => new(key, "consequence", Option: 0, Suffix: ".con1"),
                "opt2_consequence" => new(key, "consequence", Option: 1, Suffix: ".con2"),
                "opt1_pp" => new(key, "political_points", "effects", 0),
                _ when key.StartsWith("opt1_", StringComparison.Ordinal) => new(key, key[5..], "effects", 0),
                _ when key.StartsWith("opt2_", StringComparison.Ordinal) => new(key, key[5..], "effects", 1),
                _ when key.StartsWith("effect_", StringComparison.Ordinal) => new(key, key[7..], "effects"),
                "stage_1_days" => new(key, "stage_days", Index: 0),
                "stage_2_days" => new(key, "stage_days", Index: 1),
                "stage_3_days" => new(key, "stage_days", Index: 2),
                "key_good" => new(key, "key_goods", Index: 0),
                "tag" => new(key, "eligible_tags"),
                "allowed_cultures" => new(key, "eligible_cultures"),
                _ => new(key, key)
            };
        }
    }

    private string ModifierGroup => Category switch
    {
        ModStudioCategory.Modifier or ModStudioCategory.StrategicDoctrine or
            ModStudioCategory.Ideology or ModStudioCategory.PolicyLaw => "modifiers",
        ModStudioCategory.Technology => "effects",
        ModStudioCategory.GrandProject => "host_modifiers",
        _ => null
    };

    private static string FirstModifier(JsonObject modifiers) => modifiers.FirstOrDefault(e =>
        !e.Key.StartsWith("//", StringComparison.Ordinal) && e.Value?.GetValueKind() == JsonValueKind.Number).Key;

    private static bool IsList(string key) =>
        key is "eligible_tags" or "required_tags" or "required_regions" or "eligible_cultures" or "requires";

    private sealed class GuidedEditException(string field, string message = "studio.care.edit_json") : Exception(message)
    {
        public string Field { get; } = field;
    }

    private static JsonObject Container(JsonObject body, Binding binding, bool edit = false)
    {
        if (binding.Option >= 0)
        {
            if (body["options"] is not JsonArray options || options.Count <= binding.Option ||
                options[binding.Option] is not JsonObject option)
            {
                if (edit) throw new GuidedEditException(binding.Field, "studio.care.option_missing");
                return null;
            }
            body = option;
        }
        if (binding.Group is null) return body;
        if (!edit) return body[binding.Group] as JsonObject;
        if (!body.ContainsKey(binding.Group)) body[binding.Group] = new JsonObject();
        return body[binding.Group] as JsonObject ?? throw new GuidedEditException(binding.Field);
    }

    private string[] KeysIn(JsonObject parent, Binding binding)
    {
        if (Category == ModStudioCategory.DefinesOverride)
        {
            var names = parent.Select(p => p.Key).Where(k => string.Equals(k.Replace("_", "").Replace("-", ""),
                binding.Key, StringComparison.OrdinalIgnoreCase)).ToArray();
            return names.Length == 0 ? [binding.Key] : names;
        }
        if (binding.Field == "description" && !parent.ContainsKey(binding.Key))
        {
            var other = binding.Key == "summary" ? "description" : "summary";
            if (parent.ContainsKey(other)) return [other];
        }
        var alias = (Category, binding.Key) switch
        {
            (ModStudioCategory.Country, "colour") => "color",
            (ModStudioCategory.Country, "starting_treasury") => "treasury",
            (ModStudioCategory.MapPack, "inherits_base_hydrology") => "inherit_base_hydrology",
            _ => null
        };
        if (alias is null || !parent.ContainsKey(alias)) return [binding.Key];
        return parent.ContainsKey(binding.Key) ? [alias, binding.Key] : [alias];
    }

    private JsonNode ReadValue(JsonObject body, Binding binding)
    {
        var parent = Container(body, binding);
        if (parent is null) return null;
        var value = parent[KeysIn(parent, binding)[0]];
        if (binding.Field == "tag" && value is null) return parent["tag"];
        if (binding.Index < 0) return value;
        return value is JsonArray array && array.Count > binding.Index ? array[binding.Index] : null;
    }

    private static void Rename(JsonObject obj, string from, string to, string field)
    {
        if (from == to) return;
        if (obj.ContainsKey(to)) throw new GuidedEditException(field, "studio.care.duplicate_key");
        var index = obj.IndexOf(from);
        if (index < 0) return;
        var value = obj[from];
        obj.Remove(from);
        obj.Insert(index, to, value);
    }

    private JsonObject BuildRoot()
    {
        if (_invalidRaw is not null) throw new GuidedEditException("JSON", _rawError);
        var template = BuildTemplateRoot();
        if (_source is null) return template;
        var root = _source.Root.DeepClone().AsObject();
        if (Category == ModStudioCategory.Localization)
            return EditLocalization(root, false);

        var body = root;
        if (_source.Entry is string entry)
        {
            body = root[entry]!.AsObject();
            var identity = Category == ModStudioCategory.Country ? "tag" : "id";
            if (Changed(identity)) Rename(root, entry, template.First().Key, identity);
            template = template.First().Value!.AsObject();
        }
        else if (Category == ModStudioCategory.MapPack && Changed("id"))
            root["id"] = GetField("id").Trim();

        foreach (var binding in Bindings())
        {
            if (binding.Suffix is not null && Category != ModStudioCategory.MapPack)
            {
                EditText(body, binding);
                continue;
            }
            if (!Changed(binding.Field)) continue;
            var value = ReadValue(template, binding);
            WriteValue(body, binding, value);
            if (Category == ModStudioCategory.FormableNation && binding.Field == "tag" && body.ContainsKey("tag"))
                WriteValue(body, new("tag", "tag"), template["tag"]);
        }

        if (Category == ModStudioCategory.FormableNation)
        {
            // These pairs are linked by the new-file writer. Keep hand-tuned
            // governance or formation requirements independent if they differ.
            var original = _source.Root[_source.Entry]!.AsObject();
            if (Changed("stability_bonus") && original["governance_gain"] is JsonValue gain &&
                JsonNode.DeepEquals(gain, original["stability_bonus"]))
                WriteValue(body, new("stability_bonus", "governance_gain"), template["governance_gain"]);
            if ((Changed("tag") || Changed("required_regions")) && original["required_tags"] is JsonArray tags &&
                JsonNode.DeepEquals(tags, original["eligible_tags"]))
                WriteValue(body, new("tag", "required_tags"), template["required_tags"]);
        }
        if (Category == ModStudioCategory.PolicyLaw && Changed("scope") && template["modifiers"] is null)
        {
            if (body["modifiers"] is JsonObject modifiers && FirstModifier(modifiers) is not null)
            {
                if (modifiers.Count != 1) throw new GuidedEditException("scope", "studio.care.policy_scope");
                body.Remove("modifiers");
            }
            if (!body.ContainsKey("foreign_trust")) body["foreign_trust"] = template["foreign_trust"]?.DeepClone();
        }
        else if (ModifierGroup is string group && (Changed("modifier_key") || Changed("modifier_value") ||
                 Category == ModStudioCategory.PolicyLaw && Changed("scope") && !body.ContainsKey(group)))
            EditModifier(body, template, group);
        return root;
    }

    private void WriteValue(JsonObject body, Binding binding, JsonNode value)
    {
        var parent = Container(body, binding, edit: true);
        var keys = KeysIn(parent, binding);
        if (Category == ModStudioCategory.DefinesOverride && keys.Length > 1)
            throw new GuidedEditException(binding.Field, "studio.care.duplicate_key");
        foreach (var key in keys)
        {
            var old = parent[key];
            if (binding.Index >= 0)
            {
                if (old is not JsonArray array || array.Count <= binding.Index || array[binding.Index] is not JsonValue)
                    throw new GuidedEditException(binding.Field);
                array[binding.Index] = value?.DeepClone();
                continue;
            }
            if (parent.ContainsKey(key) && (IsList(key)
                    ? old is not JsonArray list || list.Any(item => item?.GetValueKind() != JsonValueKind.String)
                    : old is not JsonValue))
                throw new GuidedEditException(binding.Field);
            if (value is null) parent.Remove(key);
            else parent[key] = value.DeepClone();
        }
    }

    private void EditModifier(JsonObject body, JsonObject template, string group)
    {
        if (template[group] is not JsonObject edited) throw new GuidedEditException("modifier_key");
        if (!body.ContainsKey(group)) body[group] = new JsonObject();
        if (body[group] is not JsonObject modifiers) throw new GuidedEditException("modifier_key");
        var next = edited.First();
        var old = FirstModifier(modifiers);
        if (old is not null) Rename(modifiers, old, next.Key, "modifier_key");
        else if (modifiers.ContainsKey(next.Key)) throw new GuidedEditException("modifier_key");
        if (old is null || Changed("modifier_value"))
            modifiers[next.Key] = next.Value!.DeepClone();
    }

    public bool TryInsertSnippet(ModStudioSnippet snippet, out string error)
    {
        error = "studio.care.snippet_layout";
        if (snippet?.Target is not (ModSnippetTarget.JsonEffect or ModSnippetTarget.JsonTrigger) ||
            Category is not (ModStudioCategory.Event or ModStudioCategory.Decision) || !Validate().Valid)
            return false;
        if (_source?.CommentedJson is not null || _originals.GetValueOrDefault(SuggestedRelativePath())?.Commented == true)
        {
            error = "studio.care.comments";
            return false;
        }

        var root = BuildRoot();
        var key = Changed("id") ? GetField("id").Trim() : _source.Entry;
        if (root[key] is not JsonObject record) return false;
        var block = snippet.Target == ModSnippetTarget.JsonTrigger ? "trigger" : "effects";
        var additions = ParseObject(snippet.Code);
        if (!record.ContainsKey(block)) record[block] = new JsonObject();
        if (record[block] is not JsonObject target || additions.Any(p => target.ContainsKey(p.Key)))
        {
            error = "studio.care.snippet_conflict";
            return false;
        }
        foreach (var (name, value) in additions) target[name] = value?.DeepClone();
        LoadRawOverride(WriteIndentedJson(root));
        error = "";
        return true;
    }
}
