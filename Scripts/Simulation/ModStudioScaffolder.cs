using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public enum ModScaffoldKind
{
    Data = 0,
    MapPack = 1,
    Scenario = 2,
    Formable = 3,
    GdScript = 4,
    CSharp = 5,
    RustWorker = 6,
    FSharp = 7
}

public sealed record ModScaffoldRequest(
    string ParentModsDir,
    string ModId,
    string DisplayName,
    string Author,
    ModScaffoldKind Kind);

public sealed record ModScaffoldResult(
    string ModRoot,
    string ManifestPath,
    IReadOnlyList<string> CreatedFiles);

/// <summary>
/// Pure-C# project scaffolder producing complete, validated Deal or Force mod packages on disk.
/// </summary>
public static class ModStudioScaffolder
{
    private static readonly JsonWriterOptions IndentedJson = new() { Indented = true };

    public static ModScaffoldResult Scaffold(ModScaffoldRequest request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.ParentModsDir))
            throw new InvalidDataException("Mods root folder is not configured.");

        var id = ModStudioDocument.NormalizeId(request.ModId);
        if (request.Kind == ModScaffoldKind.MapPack && id.Length > 48)
            id = id[..48].TrimEnd('_');

        var displayName = string.IsNullOrWhiteSpace(request.DisplayName) ? ToTitle(id) : request.DisplayName.Trim();
        var author = string.IsNullOrWhiteSpace(request.Author) ? "Deal or Force Modder" : request.Author.Trim();

        var parentFull = Path.GetFullPath(request.ParentModsDir.Trim());
        ContentWorkbench.RejectLinks(parentFull);
        Directory.CreateDirectory(parentFull);

        var modRoot = ScenarioLibrary.SafePath(parentFull, id);
        ContentWorkbench.RejectLinks(modRoot);
        if (Directory.Exists(modRoot) && Directory.EnumerateFileSystemEntries(modRoot).Any())
            throw new InvalidDataException($"Mod folder '{id}' already exists. Choose a unique mod id.");
        var opening = request.Kind == ModScaffoldKind.Scenario ? ScenarioOpening(id) : null;
        Directory.CreateDirectory(modRoot);

        var created = new List<string>();
        string WriteRel(string relPath, string content)
        {
            var full = ScenarioLibrary.SafePath(modRoot, relPath);
            ContentWorkbench.RejectLinks(full);
            var dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(full, content.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\r', '\n') + "\n",
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            created.Add(full);
            return full;
        }

        var manifest = new JsonObject
        {
            ["id"] = id,
            ["name"] = displayName,
            ["version"] = "1.0.0",
            // The version the mod was made in, as major.minor.*: a later game still loads it, the Mods page notes the gap.
            ["supported_game_version"] = string.Join('.', GameBuildInfo.Version.Split('.').Take(2)) + ".*",
            ["author"] = author,
            ["enabled"] = true,
            ["load_order"] = 150,
            ["dependencies"] = new JsonArray(),
            ["gdscript_entry"] = request.Kind == ModScaffoldKind.GdScript ? "scripts/mod_main.gd" : "",
            ["csharp_assembly"] = ""
        };
        // The manifest names what the build will produce. Before 2 December it named nothing, and a
        // C#, F# or Rust mod made here never ran, built or not.
        var assemblyName = ToPascal(id);
        if (request.Kind is ModScaffoldKind.CSharp or ModScaffoldKind.FSharp)
            manifest["corecode_assembly"] = $"corecode/bin/Debug/net10.0/{assemblyName}.dll";
        if (request.Kind == ModScaffoldKind.RustWorker)
        {
            manifest["worker_executable"] = $"corecode/target/release/{id.Replace('_', '-')}" + (OperatingSystem.IsWindows() ? ".exe" : "");
            manifest["worker_interval_days"] = 7;
            manifest["worker_timeout_ms"] = 500;
        }
        var manifestPath = WriteRel("manifest.json", FormatJson(manifest));

        var enLoc = new JsonObject
        {
            [$"mod.{id}.title"] = displayName,
            [$"mod.{id}.desc"] = $"Custom {request.Kind} mod created by {author}."
        };
        var ruLoc = new JsonObject
        {
            [$"mod.{id}.title"] = displayName,
            [$"mod.{id}.desc"] = $"Пользовательский мод ({request.Kind}) от {author}."
        };

        switch (request.Kind)
        {
            case ModScaffoldKind.Data:
            {
                var decDoc = ModStudioDocument.CreateFromTemplate(ModStudioCategory.Decision, $"{id}_initiative", $"{displayName} Initiative");
                decDoc.SetField("title_ru", $"Инициатива: {displayName}");
                WriteRel($"common/decisions/99_studio_{id}_initiative.json", decDoc.RenderJson());
                decDoc.RenderLocalizationStubs(out var dEn, out var dRu);
                WriteRel($"localization/english/99_studio_{id}_initiative.json", dEn);
                WriteRel($"localization/russian/99_studio_{id}_initiative.json", dRu);

                var evDoc = ModStudioDocument.CreateFromTemplate(ModStudioCategory.Event, $"{id}_debate", $"{displayName}: Policy Debate");
                evDoc.SetField("title_ru", $"{displayName}: Дебаты о курсе");
                WriteRel($"events/99_studio_{id}_debate.json", evDoc.RenderJson());
                evDoc.RenderLocalizationStubs(out var eEn, out var eRu);
                WriteRel($"localization/english/99_studio_{id}_debate.json", eEn);
                WriteRel($"localization/russian/99_studio_{id}_debate.json", eRu);
                break;
            }
            case ModScaffoldKind.MapPack:
            {
                var mapDoc = ModStudioDocument.CreateFromTemplate(ModStudioCategory.MapPack, id, displayName);
                mapDoc.SetField("author", author);
                WriteRel($"maps/{id}/map.json", mapDoc.RenderJson());
                enLoc[$"studio.map.{id}.name"] = displayName;
                ruLoc[$"studio.map.{id}.name"] = displayName;
                enLoc[$"studio.map.{id}.desc"] = $"Custom map pack authored by {author}.";
                ruLoc[$"studio.map.{id}.desc"] = $"Пользовательский пакет карты от {author}.";
                break;
            }
            case ModScaffoldKind.Scenario:
            {
                var nameKey = $"scenario.workshop.{id}.name";
                var briefKey = $"scenario.workshop.{id}.brief";
                var inherits = new JsonObject { ["identities"] = ScenarioHistory.BaseFolder };
                foreach (var group in ScenarioHistorySource.Details) inherits[group] = ScenarioHistory.BaseFolder;
                var scen = new JsonObject
                {
                    ["id"] = id,
                    ["name"] = nameKey,
                    ["description"] = briefKey,
                    ["start_date"] = "2024-01-01",
                    ["player_country"] = "GBR",
                    ["generated_world"] = true,
                    ["history"] = id,
                    ["history_inherits"] = inherits
                };
                foreach (var (path, text) in opening) WriteRel(path, text);
                WriteRel($"scenarios/{id}/scenario.json", FormatJson(scen));
                void Caption(string language, string brief) => WriteRel(ScenarioHistoryDraft.CaptionPath(id, language),
                    ScenarioJsonFields.Set("{\n}\n", new JsonObject { [nameKey] = displayName, [briefKey] = brief }));
                Caption("english", $"Standalone scenario created by {author}.");
                Caption("russian", $"Отдельный сценарий от {author}.");
                break;
            }
            case ModScaffoldKind.Formable:
            {
                var formId = $"{id}_union";
                var formDoc = ModStudioDocument.CreateFromTemplate(ModStudioCategory.FormableNation, formId, displayName);
                formDoc.SetField("title_ru", displayName);
                WriteRel($"common/formable_nations/99_studio_{formId}.json", formDoc.RenderJson());
                formDoc.RenderLocalizationStubs(out var fEn, out var fRu);
                WriteRel($"localization/english/99_studio_{formId}.json", fEn);
                WriteRel($"localization/russian/99_studio_{formId}.json", fRu);
                break;
            }
            case ModScaffoldKind.GdScript:
            {
                WriteRel("scripts/mod_main.gd",
                    "extends RefCounted\n\n" +
                    "func on_load(api) -> void:\n" +
                    $"	api.log(\"[{id}] Mod loaded; map=\" + api.get_map_id())\n\n" +
                    "func on_campaign_created(api) -> void:\n" +
                    "	var tags: PackedStringArray = api.get_all_tags()\n" +
                    $"	api.log(\"[{id}] Active tags: \" + str(tags.size()))\n\n" +
                    "func on_day_advanced(api) -> void:\n" +
                    "	if api.get_day() % 30 == 0:\n" +
                    "		var wars: Array = api.get_wars(\"\")\n" +
                    $"		api.log(\"[{id}] Monthly wars tracked: \" + str(wars.size()))\n");
                break;
            }
            case ModScaffoldKind.CSharp:
            {
                var asm = assemblyName;
                WriteRel($"corecode/{asm}.csproj",
                    "<Project Sdk=\"Microsoft.NET.Sdk\">\n" +
                    "  <PropertyGroup>\n" +
                    "    <TargetFramework>net10.0</TargetFramework>\n" +
                    "    <ImplicitUsings>enable</ImplicitUsings>\n" +
                    "    <Nullable>disable</Nullable>\n" +
                    $"    <AssemblyName>{asm}</AssemblyName>\n" +
                    GameReference(Path.Combine(modRoot, "corecode")) +
                    "</Project>\n");
                WriteRel("corecode/ModEntry.cs",
                    "using DealOrForce.Modding;\nusing DealOrForce.Simulation;\n\n" +
                    $"namespace {asm};\n\n" +
                    "public sealed class ModEntry : IGlobalityMod\n{\n" +
                    "    // Every world: a new game, a loaded save, a joined network game. Register pass replacements here.\n" +
                    $"    public void OnLoad(ModContext context) => context.Log(\"{displayName} C# module loaded\");\n" +
                    "    // A new world only: one-time setup.\n" +
                    "    public void OnCampaignCreated(ModContext context) { }\n" +
                    "    // A loaded save: its setup is in the save already.\n" +
                    "    public void OnCampaignLoaded(ModContext context) { }\n" +
                    "    // Once a day, on the simulation thread.\n" +
                    "    public void OnDayAdvanced(ModContext context) { }\n}\n");
                break;
            }
            case ModScaffoldKind.FSharp:
            {
                var asm = assemblyName;
                WriteRel($"corecode/{asm}.fsproj",
                    "<Project Sdk=\"Microsoft.NET.Sdk\">\n" +
                    "  <PropertyGroup>\n" +
                    "    <TargetFramework>net10.0</TargetFramework>\n" +
                    $"    <AssemblyName>{asm}</AssemblyName>\n" +
                    "    <CopyLocalLockFileAssemblies>true</CopyLocalLockFileAssemblies>\n" +
                    GameReference(Path.Combine(modRoot, "corecode")) +
                    "  <ItemGroup>\n    <Compile Include=\"ModEntry.fs\" />\n  </ItemGroup>\n" +
                    "</Project>\n");
                WriteRel("corecode/ModEntry.fs",
                    $"namespace {asm}\n\nopen DealOrForce.Modding\n\ntype ModEntry() =\n" +
                    $"    interface IGlobalityMod with\n        member _.OnLoad(context) = context.Log(\"{displayName} F# module loaded\")\n" +
                    "        member _.OnCampaignCreated(_) = ()\n        member _.OnCampaignLoaded(_) = ()\n        member _.OnDayAdvanced(_) = ()\n");
                break;
            }
            case ModScaffoldKind.RustWorker:
            {
                var crate = id.Replace('_', '-');
                WriteRel("corecode/Cargo.toml",
                    $"[package]\nname = \"{crate}\"\nversion = \"0.1.0\"\nedition = \"2021\"\n\n" +
                    "[dependencies]\nserde = { version = \"1\", features = [\"derive\"] }\nserde_json = \"1\"\n");
                WriteRel("corecode/src/main.rs",
                    "use std::io::{self, Read};\nuse serde::Deserialize;\n\n" +
                    "#[derive(Deserialize)]\nstruct Request { protocol: u32, event: String, day: u32 }\n\n" +
                    "fn main() -> Result<(), Box<dyn std::error::Error>> {\n" +
                    "    let mut input = String::new();\n" +
                    "    io::stdin().take(2 * 1024 * 1024 + 1).read_to_string(&mut input)?;\n" +
                    "    let req: Request = serde_json::from_str(&input)?;\n" +
                    "    if req.protocol != 1 { return Err(\"unsupported protocol\".into()); }\n" +
                    $"    let out = serde_json::json!({{\"protocol\": 1, \"commands\": [], \"logs\": [format!(\"{id} worker tick {{}} at day {{}}\", req.event, req.day)]}});\n" +
                    "    println!(\"{}\", out);\n    Ok(())\n}\n");
                break;
            }
        }

        WriteRel($"localization/english/00_{id}.json", FormatJson(enLoc));
        WriteRel($"localization/russian/00_{id}.json", FormatJson(ruLoc));
        WriteRel("README.md",
            $"# {displayName}\n\n" +
            $"- **ID:** `{id}`\n- **Kind:** `{request.Kind}`\n- **Author:** {author}\n\n" +
            $"Validate with `Tools/validate-mod.ps1 -ModPath \"{modRoot}\" -Strict` or in the Mod Content Studio.\n" +
            (request.Kind switch
            {
                ModScaffoldKind.CSharp => $"\nBuild the code with the .NET 10 SDK: `dotnet build corecode/{assemblyName}.csproj`. The manifest already names the DLL it makes.\n",
                ModScaffoldKind.FSharp => $"\nBuild the code with the .NET 10 SDK: `dotnet build corecode/{assemblyName}.fsproj`. The manifest already names the DLL it makes.\n",
                ModScaffoldKind.RustWorker => "\nBuild the worker with Rust: `cargo build --release` in `corecode/`. The manifest already names the program it makes. Workers run on a computer only.\n",
                _ => ""
            }));

        return new ModScaffoldResult(modRoot, manifestPath, created);

        static string FormatJson(JsonNode node)
        {
            var buf = new ArrayBufferWriter<byte>(256);
            using (var w = new Utf8JsonWriter(buf, IndentedJson)) node.WriteTo(w);
            return Encoding.UTF8.GetString(buf.WrittenSpan) + "\n";
        }
        // What a compiled mod is built against. Inside the game's source tree: the game project, by a path
        // found on disk (the old fixed "../../../../" was one folder off for a mod in mods/). Anywhere
        // else: the assembly of the game running this studio, which a player can build against with
        // nothing but the .NET SDK. Either way -p:GameAssembly=... names another game, and the game's
        // own files are never copied into the mod.
        static string GameReference(string corecodeFolder)
        {
            var text = new StringBuilder();
            string project = null;
            for (var folder = new DirectoryInfo(corecodeFolder); folder is not null && project is null; folder = folder.Parent)
                if (File.Exists(Path.Combine(folder.FullName, "DealOrForce.csproj"))) project = Path.Combine(folder.FullName, "DealOrForce.csproj");
            var host = typeof(GameBuildInfo).Assembly.Location;
            if (project is null && !string.IsNullOrEmpty(host) && File.Exists(host) &&
                Path.GetFileName(host).Equals("DealOrForce.dll", StringComparison.OrdinalIgnoreCase))
                text.Append("    <!-- The game this mod was made in; for another install: dotnet build -p:GameAssembly=\".../DealOrForce.dll\" -->\n")
                    .Append("    <GameAssembly Condition=\"'$(GameAssembly)' == ''\">").Append(host.Replace('\\', '/')).Append("</GameAssembly>\n");
            text.Append("  </PropertyGroup>\n");
            if (project is not null)
                text.Append("  <ItemGroup Condition=\"'$(GameAssembly)' == ''\">\n")
                    .Append("    <ProjectReference Include=\"").Append(Path.GetRelativePath(corecodeFolder, project).Replace('\\', '/')).Append("\" Private=\"false\" />\n")
                    .Append("  </ItemGroup>\n");
            else
                text.Append("  <Target Name=\"NeedGameAssembly\" BeforeTargets=\"ResolveReferences\" Condition=\"'$(GameAssembly)' == ''\">\n")
                    .Append("    <Error Text=\"Name the game to build against: dotnet build -p:GameAssembly=&quot;.../data_DealOrForce_windows_x86_64/DealOrForce.dll&quot;\" />\n")
                    .Append("  </Target>\n");
            text.Append("  <ItemGroup Condition=\"'$(GameAssembly)' != ''\">\n")
                .Append("    <Reference Include=\"DealOrForce\">\n      <HintPath>$(GameAssembly)</HintPath>\n      <Private>false</Private>\n    </Reference>\n")
                .Append("  </ItemGroup>\n");
            return text.ToString();
        }
        static string ToTitle(string snake) => string.Join(' ',
            snake.Split('_', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => char.ToUpperInvariant(s[0]) + s[1..]));
        static string ToPascal(string snake) => string.Concat(
            snake.Split('_', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => char.ToUpperInvariant(s[0]) + s[1..]));
    }

    // Own the opening records so removing a treaty, war or faction in the editor
    // also removes it in play. Geographic and economic tables stay inherited.
    private static Dictionary<string, string> ScenarioOpening(string id)
    {
        if (File.Exists(ScenarioHistorySource.StockFile(id)))
            throw new InvalidDataException(Loc.Get("scenario.source.exists"));
        var stock = ScenarioHistory.BaseScenarioId;
        var package = ScenarioHistorySource.Package(ScenarioHistorySource.StockFile(stock), stock);
        var files = ScenarioHistorySource.Enumerate(package, ScenarioHistory.BaseFolder, openingOnly: true);
        if (files.Count == 0) throw new InvalidDataException(Loc.Get("scenario.source.missing_stock"));
        return files.ToDictionary(p => ScenarioHistorySource.Relative(id, p.Key), p => File.ReadAllText(p.Value));
    }
}
