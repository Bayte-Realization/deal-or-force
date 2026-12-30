using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>
/// The content folders of the world being played (the manifest's <c>"content"</c> list, step E1-E2: the era add-on
/// <c>scenarios/_eras/modern_history/content/</c> and the scenario's own), laid over the base game's <c>common</c> and <c>events</c>
/// folders in the order the manifest lists them. <see cref="GameDataLoader.DataFiles"/> reads them, so every catalogue
/// that reads <c>common/&lt;folder&gt;</c> - technologies, the sets of eras, the tables of availability - gets
/// the add-on's files after the base game's and before any mod's, a key at a time, later wins.
/// 2024 lists none: <see cref="Folders"/> is empty and nothing here runs. Static like <see cref="ScenarioHistory"/>
/// and set at the same places: when a world is built, and when a save of one is loaded.
/// </summary>
public static class ScenarioContent
{
    private static IReadOnlyList<string> _folders = Array.Empty<string>();
    private static long _revision;
    private static bool _scenarioScripts;
    private static bool _scenarioSubjects;
    private static bool _scenarioGovernments;
    private static bool _scenarioLaws;
    private static bool _scenarioEvents;

    public static IReadOnlyList<string> Folders => _folders;

    public static bool IsActive => _folders.Count != 0;

    /// <summary>
    /// Read these folders from now on; null or empty is the base world. Returns whether the list changed, and when it
    /// did the catalogues that read <c>common</c> through it
    /// are read again at once, so the world's answers do not depend on which door it was entered by (a new game,
    /// a loaded save, a 2024 game after an era one in the same process), with or without mods.
    /// A mod-driven start runs <c>ModLoader.ApplyCampaignData</c> after this and lays its own files over them.
    /// </summary>
    public static bool Use(IEnumerable<string> folders)
    {
        var next = folders is null ? Array.Empty<string>() : folders.Where(f => !string.IsNullOrWhiteSpace(f)).ToArray();
        var revision = next.Length == 0 ? 0 : ScenarioHistory.Revision;
        if (revision == _revision && next.SequenceEqual(_folders, StringComparer.OrdinalIgnoreCase))
        {
            // A saved edit can change the event files without moving the folder.
            RefreshEvents();
            return false;
        }
        _folders = next;
        _revision = revision;
        ReloadCatalogs();
        return true;
    }

    /// <summary>The base world again; returns whether anything was read before.</summary>
    public static bool Clear() => Use(null);

    /// <summary>The catalogues the content folders feed that the data pass of a new game would reset.</summary>
    public static void ReloadCatalogs()
    {
        // The next opening draws commanders before a package reload. Do not
        // carry a previous world's character_names pools across this switch.
        PersonNameCatalog.ResetCatalog();
        TechnologyCatalog.ResetCatalog();
        EraSets.ResetCatalog();
        // The opening roster and a restored party plan must see exactly the
        // same forms of government, even after another scenario was open.
        bool governments = _folders.Any(folder => Directory.Exists(Path.Combine(folder, "common", "governments")));
        if (governments || _scenarioGovernments) GovernmentCatalog.ResetCatalog();
        _scenarioGovernments = governments;
        Availability.ResetCatalog();
        // Effects keep only the grants known at parse time. Rebuild consumers both
        // when entering a declaring layer and when returning to the base world.
        bool now = _folders.Any(folder => ScriptFolders.Any(name =>
            Directory.Exists(Path.Combine(folder, "common", name))));
        bool scriptsChanged = now || _scenarioScripts;
        if (scriptsChanged)
        {
            ScriptLibrary.ResetCatalog();
            ModifierCatalog.ResetCatalog();
            DecisionCatalog.ResetCatalog();
        }
        _scenarioScripts = now;
        // A dependency defined by one bookmark must be available before its
        // diplomacy is read and must not survive the switch back to another.
        bool subjects = _folders.Any(folder => Directory.Exists(Path.Combine(folder, "common", "subjects")));
        if (subjects || _scenarioSubjects) SubjectCatalog.ResetCatalog();
        _scenarioSubjects = subjects;
        bool laws = _folders.Any(folder => Directory.Exists(Path.Combine(folder, "common", "laws")));
        if (laws || _scenarioLaws) PoliticalPolicyCatalog.ResetCatalog();
        _scenarioLaws = laws;
        RefreshEvents(scriptsChanged);
    }

    private static readonly string[] ScriptFolders =
        { "decisions", "modifiers", "scripted_triggers", "scripted_effects", "scripted_modifiers" };

    private static void RefreshEvents(bool scriptsChanged = false)
    {
        var now = _folders.Any(folder => Directory.Exists(Path.Combine(folder, "events")));
        var refresh = scriptsChanged || _scenarioEvents;
        if (now || refresh) EventCatalog.RefreshScenario();
        _scenarioEvents = now;
    }

    /// <summary>
    /// Common catalogues and top-level event files, folder by folder in list order,
    /// file-name order inside each. History has its own resolver (<see cref="ScenarioHistory"/>).
    /// </summary>
    public static IEnumerable<string> Files(string[] relativeFolder)
    {
        if (_folders.Count == 0 || relativeFolder.Length == 0) yield break;
        var events = relativeFolder.Length == 1 && relativeFolder[0].Equals("events", StringComparison.OrdinalIgnoreCase);
        if (!events && (relativeFolder.Length < 2 || !relativeFolder[0].Equals("common", StringComparison.OrdinalIgnoreCase))) yield break;
        foreach (var folder in _folders)
        {
            var directory = Path.Combine(new[] { folder }.Concat(relativeFolder).ToArray());
            if (!Directory.Exists(directory)) continue;
            if (events && !Readable(directory)) continue;
            foreach (var file in StructuredData.Files(directory, SearchOption.TopDirectoryOnly)
                         .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                if (!events || Readable(file)) yield return file;
        }
    }

    private static bool Readable(string path)
    {
        try { ContentWorkbench.RejectLinks(path); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            DiagnosticLogs.Write("errors", "SCENARIO_EVENT_REJECTED events/" + Path.GetFileName(path));
            return false;
        }
    }
}
