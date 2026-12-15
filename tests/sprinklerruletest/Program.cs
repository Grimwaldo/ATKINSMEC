using ATKINSMEC;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// SPRINKLERS - rooms listed unchecked by rules (user, 2026-12-15: "make a
// rule window like the autovent to uncheck the elec. rooms and IDF rooms
// automatically from the list"), and the linked MODELS listed rather than
// their placements ("also make it list the links models itself not the
// link instances"). SPRINKLERUNCHECK is Revit-free; the window itself
// (SPRINKLERUNCHECKDIALOG, WPF) is not run here.
internal static class Program
{
    private static int _failed;

    private static void Check(string what, bool ok)
    {
        Console.WriteLine((ok ? "  pass  " : "  FAIL  ") + what);

        if (!ok)
            _failed++;
    }

    private static SPRINKLERUNCHECK.Rule R(string words, bool exact = false, bool number = false) =>
        new SPRINKLERUNCHECK.Rule { Words = words, Exact = exact, Number = number };

    private static int Main()
    {
        Console.WriteLine();
        Console.WriteLine("SPRINKLERS - rooms to uncheck, and links by model");
        Console.WriteLine();

        List<SPRINKLERUNCHECK.Rule> defaults = SPRINKLERUNCHECK.Defaults();

        // ---- the built-in rules: electrical and IDF rooms
        foreach (string name in new[]
                 {
                     "ELEC. ROOM", "ELECTRICAL ROOM", "ELEC RM", "LV ELECTRICAL ROOM", "Elec Room",
                     "MAIN ELEC.RM", "IDF", "IDF ROOM", "IDF-01", "B1 IDF", "IDF01"
                 })
        {
            Check("unchecked by default: " + name, !SPRINKLERUNCHECK.Checked(name, "B1-001", defaults));
        }

        foreach (string name in new[]
                 {
                     "ELEVATOR LOBBY", "SELECT ROOM", "OFFICE", "MIDFLOOR STORE", "CORRIDOR", "", null
                 })
        {
            Check("checked by default: " + (name ?? "(no name)"), SPRINKLERUNCHECK.Checked(name, "B1-001", defaults));
        }

        Check("the default rules look at names, not numbers: number IDF-01 on an office stays checked",
            SPRINKLERUNCHECK.Checked("OFFICE", "IDF-01", defaults));

        // ---- contains / equals, as AUTOVENT's occupancy rules
        Check("a short word must BE a word: \"LV\" does not find LIVING",
            SPRINKLERUNCHECK.Checked("LIVING", "", new[] { R("LV") }) &&
            !SPRINKLERUNCHECK.Checked("LV ROOM", "", new[] { R("LV") }));

        Check("every word of a rule: \"LV ROOM\" fits LV PANEL ROOM, not LV PANEL",
            !SPRINKLERUNCHECK.Checked("LV PANEL ROOM", "", new[] { R("LV ROOM") }) &&
            SPRINKLERUNCHECK.Checked("LV PANEL", "", new[] { R("LV ROOM") }));

        Check("equals: \"ELEC\" = ELEC. but not ELEC ROOM or ELECTRICAL",
            !SPRINKLERUNCHECK.Checked("ELEC.", "", new[] { R("ELEC", true) }) &&
            SPRINKLERUNCHECK.Checked("ELEC ROOM", "", new[] { R("ELEC", true) }) &&
            SPRINKLERUNCHECK.Checked("ELECTRICAL", "", new[] { R("ELEC", true) }));

        Check("a number rule looks at the number only",
            !SPRINKLERUNCHECK.Checked("STORE", "B1-IDF-02", new[] { R("IDF", number: true) }) &&
            SPRINKLERUNCHECK.Checked("IDF ROOM", "B1-002", new[] { R("IDF", number: true) }));

        Check("a rule of no words fits nothing",
            SPRINKLERUNCHECK.Checked("ELEC ROOM", "", new[] { R(""), R(" . ") }));

        Check("no rules: every room checked",
            SPRINKLERUNCHECK.Checked("ELEC ROOM", "", new SPRINKLERUNCHECK.Rule[0]) &&
            SPRINKLERUNCHECK.Checked("ELEC ROOM", "", null));

        // ---- which rule the window names
        var named = new[] { R("ROOM"), R("ELEC ROOM"), R("ELEC. ROOM", true) };

        Check("an equals rule is named first",
            SPRINKLERUNCHECK.RuleFor("ELEC. ROOM", "", named) == named[2]);

        Check("else the one saying the most",
            SPRINKLERUNCHECK.RuleFor("MAIN ELEC ROOM", "", named) == named[1]);

        Check("Say: name contains \"ELEC\" / number equals \"IDF\"",
            SPRINKLERUNCHECK.Say(R("ELEC")) == "name contains \"ELEC\"" &&
            SPRINKLERUNCHECK.Say(R(" IDF ", true, true)) == "number equals \"IDF\"");

        // ---- rules changed with rooms listed
        Check("a rule newly fitting unchecks",
            !SPRINKLERUNCHECK.After(true, false, true));

        Check("a rule no longer fitting checks again",
            SPRINKLERUNCHECK.After(false, true, false));

        Check("still fitting: a room checked back by hand stays checked",
            SPRINKLERUNCHECK.After(true, true, true) && !SPRINKLERUNCHECK.After(false, true, true));

        Check("never fitting: the tick stands",
            SPRINKLERUNCHECK.After(true, false, false) && !SPRINKLERUNCHECK.After(false, false, false));

        // ---- the file on this PC
        var saved = new List<SPRINKLERUNCHECK.Rule>
        {
            R("ELEC"), R("IDF ROOM", true), R("TEL\tCOM", false, true), R("  ")
        };

        List<SPRINKLERUNCHECK.Rule> back = SPRINKLERUNCHECK.Parse(SPRINKLERUNCHECK.Compose(saved));

        Check("saved and read back: three rules (the blank one left out)", back.Count == 3);

        Check("each as it was - field, match, words (a tab made a space)",
            back.Count == 3 &&
            !back[0].Number && !back[0].Exact && back[0].Words == "ELEC" &&
            !back[1].Number && back[1].Exact && back[1].Words == "IDF ROOM" &&
            back[2].Number && !back[2].Exact && back[2].Words == "TEL COM");

        string dir = Path.Combine(Path.GetTempPath(), "sprinklerruletest-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "sub", "sprinkler_uncheck.txt");

        try
        {
            Check("no file: the built-in rules",
                SPRINKLERUNCHECK.Load(path).Select(r => r.Words).SequenceEqual(new[] { "ELEC", "IDF" }));

            Check("saved (the folder made)", SPRINKLERUNCHECK.Save(saved, path) && File.Exists(path));

            Check("loaded as saved", SPRINKLERUNCHECK.Load(path).Count == 3);

            Check("every rule removed and saved: NONE, not the built-in ones",
                SPRINKLERUNCHECK.Save(new List<SPRINKLERUNCHECK.Rule>(), path) &&
                SPRINKLERUNCHECK.Load(path).Count == 0);

            SPRINKLERUNCHECK.Forget(path);

            Check("Reset to defaults: the file goes, the built-in rules again",
                !File.Exists(path) && SPRINKLERUNCHECK.Load(path).Count == 2);

            Check("a CRLF file reads too",
                SPRINKLERUNCHECK.Parse("# x\r\nrule\tname\tELEC\t\r\nrule\tnumber\tIDF\tequals\r\n")
                    .Select(r => r.Words + (r.Number ? "#" : "") + (r.Exact ? "=" : ""))
                    .SequenceEqual(new[] { "ELEC", "IDF#=" }));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }

        // ---- the linked models, not their placements
        Check("ModelOf: the title before \" : \"",
            SPRINKLERUNCHECK.ModelOf("ARC-000020.rvt : 2 : Tower B") == "ARC-000020.rvt" &&
            SPRINKLERUNCHECK.ModelOf("ARC-000010") == "ARC-000010" &&
            SPRINKLERUNCHECK.ModelOf(null) == "");

        List<SPRINKLERUNCHECK.LinkModel> models = SPRINKLERUNCHECK.Models(new[]
        {
            new KeyValuePair<long, string>(30, "STR-000300"),
            new KeyValuePair<long, string>(21, "ARC-000020 : 2 : Tower B"),
            new KeyValuePair<long, string>(10, "arc-000010"),
            new KeyValuePair<long, string>(20, "ARC-000020 : 1 : Tower A"),
            new KeyValuePair<long, string>(41, "IND-001220 : TIER 36"),
            new KeyValuePair<long, string>(40, "IND-001220 : TIER 35"),
            new KeyValuePair<long, string>(42, "IND-001220 : TIER 37"),
            new KeyValuePair<long, string>(20, "ARC-000020 : 1 : Tower A")
        });

        Console.WriteLine(string.Join(Environment.NewLine, models.Select(m => "        " + m + "   " + string.Join(",", m.Ids))));

        Check("one row a model, by name",
            models.Select(m => m.Name).SequenceEqual(new[] { "arc-000010", "ARC-000020", "IND-001220", "STR-000300" }));

        Check("each with every placement, in the order given, once",
            models[1].Ids.SequenceEqual(new long[] { 21, 20 }) &&
            models[2].Ids.SequenceEqual(new long[] { 41, 40, 42 }) &&
            models[0].Ids.SequenceEqual(new long[] { 10 }));

        Check("a model placed more than once says so; once, just its name",
            models[2].ToString() == "IND-001220   (placed 3 times)" && models[3].ToString() == "STR-000300");

        Check("no links: no models", SPRINKLERUNCHECK.Models(null).Count == 0);

        Console.WriteLine();
        Console.WriteLine(_failed == 0 ? "All checks passed." : _failed + " check(s) FAILED.");

        return _failed == 0 ? 0 : 1;
    }
}
