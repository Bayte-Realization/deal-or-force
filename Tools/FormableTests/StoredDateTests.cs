using System;
using DealOrForce.Simulation;

/// <summary>
/// A save keeps its game date in no language ("3 August 2026"); the save lists and the main menu's continue
/// line show it in the player's. On 6 December 2026 a Russian phone read "Наблюдатель · Мир · 3 августа 2026 ·
/// 3 August 2026": the autosave's name carried the Russian date and the line added the stored one.
/// </summary>
public static class StoredDateTests
{
    static int _passed;

    static void Check(bool ok, string text)
    {
        if (!ok) throw new Exception("FAIL stored date: " + text);
        _passed++;
        Console.WriteLine("PASS stored date: " + text);
    }

    [TestSuite("--stored-date-only", Order = 2914, IncludeInDefaultRun = true,
        Description = "A save's stored date in the player's language; the continue line names it once")]
    public static void Run()
    {
        _passed = 0;
        var language = Loc.Language;
        try
        {
            Loc.Language = "english";
            Both("english");
            Loc.Language = "russian";
            Both("russian");
            Russian();
        }
        finally { Loc.Language = language; }
        Console.WriteLine("stored date: " + _passed + " checks");
    }

    [TestSuite("--localized-dates-only", IncludeInDefaultRun = false,
        Description = "Gregorian display, old save captions and custom calendars across the shipped languages")]
    public static void Localized()
    {
        var language = Loc.Language;
        try
        {
            Locale("english", "3 August 2026");
            Locale("russian", "3 августа 2026");
            Locale("german", "3. August 2026");
            Locale("spanish", "3 de agosto de 2026");
            Locale("portuguese", "3 de agosto de 2026");
            Locale("italian", "3 agosto 2026");
            Locale("turkish", "3 Ağustos 2026");
            Locale("hindi", "3 अगस्त 2026");
            Locale("cantonese", "2026年8月3日");
            Locale("chinese_simplified", "2026年8月3日");
            Locale("chinese_traditional", "2026年8月3日");
            CheckCalendarOverrides();
            Locale("french", "3 août 2026");
            Check(new GameDate(2026, 8, 1).Display() == "1er août 2026" &&
                GameDate.DisplayStored("1 August 2026") == "1er août 2026", "French first day");
        }
        finally { Loc.Language = language; }
    }

    private static void Locale(string language, string expected)
    {
        Loc.Language = language;
        var date = new GameDate(2026, 8, 3);
        Check(date.Display() == expected && GameDate.DisplayStored("3 August 2026") == expected,
            language + " live and stored dates agree");
        Check(date.Display(true) == expected + ", 00:00", language + " midnight");
        date.Hour = 6;
        Check(date.Display() == expected + ", 06:00", language + " subdaily date");
        var old = $"3 {Loc.Get("August")} 2026, 06:00";
        Check(date.HeaderDate() == old && date.ToString() == "3 August 2026", language + " original header");
        var bce = new GameDate(-299, 8, 3);
        Check(bce.Display() == GameDate.DisplayStored("3 August 300 BCE"), language + " stored BCE date");
        OldTitles(old, expected + ", 06:00");
    }

    private static void OldTitles(string old, string current)
    {
        var save = new SaveMetadata
        {
            Slot = "campaign_20261227_214702_327", NationName = "Testland", NationTag = "TST",
            DisplayName = "Testland · " + old, GameDate = "3 August 2026", GameHour = 6, AutomaticTitle = false
        };
        var literal = save.DisplayName;
        SaveMetadata.PrepareArchive(new[] { save });
        Check(save.ContinueLine() == literal && !save.RefreshOnOverwrite, Loc.Language + " personal title stays literal");
        save.AutomaticTitle = null;
        SaveMetadata.PrepareArchive(new[] { save });
        Check(save.RefreshOnOverwrite && save.ContinueLine() == "Testland · " + current && save.DisplayName == literal,
            Loc.Language + " translated legacy title appears once without rewriting it");
    }

    private static void CheckCalendarOverrides()
    {
        var bce = new GameDate(-299, 8, 3);
        Check(bce.Display() == Loc.Format("{0} BCE", 300) + "8月3日", "one localized year suffix");
        var date = new GameDate(2026, 8, 3);
        var mod = new CalendarProfile { CalendarId = "local", YearOffset = 10, DateFormat = "{year}/{month}/{day}" };
        Check(date.Display(mod) == "2036/8月/3", "mod template takes precedence");
        mod.DateFormat = "";
        Check(date.Display(mod) == "3 8月 2036", "custom profile without template keeps its own date order");
        Check(mod.FormatDate(date, localized: false) == "3 August 2036", "invariant custom dates stay unchanged");
    }

    static void Both(string language)
    {
        var dates = new[]
        {
            new GameDate(2026, 8, 3), new GameDate(2024, 1, 1), new GameDate(2024, 5, 13),
            new GameDate(1914, 12, 31), new GameDate(-299, 3, 15),
        };
        foreach (var date in dates)
        {
            var stored = date.ToString();
            var shown = GameDate.DisplayStored(stored);
            Check(shown == date.Display(), $"{language}: \"{stored}\" is shown as the date's own display (\"{shown}\")");
        }
        Check(GameDate.DisplayStored("") == "", $"{language}: an empty date stays empty");
        Check(GameDate.DisplayStored(null) == "", $"{language}: a missing date is empty");
        foreach (var odd in new[] { "Year 7 of the Republic", "3 Augusto 2026", "x August 2026", "3 August", "3 August 2026 AD" })
            Check(GameDate.DisplayStored(odd) == odd, $"{language}: \"{odd}\" is not a stored date and comes back as it was");
    }

    static void Russian()
    {
        Check(GameDate.DisplayStored("3 August 2026") == "3 августа 2026", "russian: the month is translated, the day and year stay");

        var autosave = new SaveMetadata
        {
            DisplayName = "Наблюдатель · Мир · 3 августа 2026",
            NationName = "Наблюдатель",
            GameDate = "3 August 2026",
        };
        Check(autosave.ContinueLine() == "Наблюдатель · Мир · 3 августа 2026",
            $"russian: a Russian autosave names its date once (\"{autosave.ContinueLine()}\")");

        var older = new SaveMetadata
        {
            DisplayName = "Observer · World · 1 April 2024",
            NationName = "Observer",
            GameDate = "1 April 2024",
        };
        Check(older.ContinueLine() == "Observer · World · 1 April 2024",
            $"russian: a save named in English is not given its date a second time (\"{older.ContinueLine()}\")");

        var named = new SaveMetadata { DisplayName = "Моя кампания", NationName = "Южная Корея", GameDate = "13 May 2024" };
        Check(named.ContinueLine() == "Моя кампания · Южная Корея · 13 мая 2024",
            $"russian: a name without country and date gets both, the date in Russian (\"{named.ContinueLine()}\")");

        var slotOnly = new SaveMetadata { Slot = "", NationName = "Южная Корея", GameDate = "13 May 2024" };
        Check(slotOnly.ContinueLine() == "Южная Корея · 13 мая 2024",
            $"russian: a save with no name is called by its country (\"{slotOnly.ContinueLine()}\")");
        Check(new SaveMetadata { Slot = "q1", GameDate = "1 January 2024" }.DisplayDate == "1 января 2024",
            "russian: the save lists' date is in Russian");
    }
}
