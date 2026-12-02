using System;
using System.IO;
using System.Text.Json;
using DealOrForce.Simulation;

static class ArmyCommandLocalizationTests
{
    public static void Run()
    {
        var previous = Loc.Language;
        Loc.ResetCatalog();
        try
        {
            Loc.Language = "russian";
            var count = 0;
            foreach (var file in new[] { "140_army_commands.json", "147_battle_orders.json" })
            {
                using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(GameDataLoader.DataFolder(),
                    "localization", "russian", file)));
                foreach (var entry in document.RootElement.EnumerateObject())
                {
                    if (string.IsNullOrWhiteSpace(Loc.TextIn("russian", entry.Name)) || Loc.Get(entry.Name) == entry.Name)
                        throw new Exception("Army translation missing or overridden: " + entry.Name);
                    if (!Loc.Placeholders(entry.Name).SetEquals(Loc.Placeholders(entry.Value.GetString())))
                        throw new Exception("Army translation placeholders differ: " + entry.Name);
                    if (string.IsNullOrWhiteSpace(Loc.TextIn("english", entry.Name)))
                        throw new Exception("Army source key missing from English index: " + entry.Name);
                    count++;
                }
            }
            Console.WriteLine($"PASS army localization: {count} commands, tabs and help texts resolve in Russian");

            // Army groups are named by the game in English and saved that way ("KOR Army 1", "Army
            // Group 2"); the bar under the map showed "KOR Army 1" to a Russian player on 2 Dec 2026.
            var opening = ArmyGroupNames.Display("KOR Army 12");
            var made = ArmyGroupNames.Display(new ArmyGroup { Name = "Army Group 3" });
            if (opening != "12-я армия KOR" || made != "Группа армий 3")
                throw new Exception($"Army group names are not read in Russian: '{opening}', '{made}'");
            if (ArmyGroupNames.Display("Северный фронт") != "Северный фронт" || ArmyGroupNames.Display("Korean Army 1") != "Korean Army 1")
                throw new Exception("A name the player typed is changed by the army group name reader");
            Console.WriteLine("PASS army localization: the game's own army group names read in Russian, a typed name as typed");

            Loc.Language = "english";
            if (Loc.Get("ORDERS") != "ORDERS" || Loc.Get("Eraser") != "Eraser")
                throw new Exception("English fallback changed");
            if (ArmyGroupNames.Display("KOR Army 12") != "KOR Army 12" || ArmyGroupNames.Display("Army Group 3") != "Army Group 3")
                throw new Exception("English army group names changed");
            Console.WriteLine("PASS army localization: English fallback preserved");
        }
        finally { Loc.Language = previous; }
    }
}
