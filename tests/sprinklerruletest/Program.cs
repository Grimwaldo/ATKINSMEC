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
// (SPRINKLERUNCHECKDIALOG, WPF) is not run here. Then SPRINKLERID: the ID
// rooms inside ARCH rooms and the clear height from the floor finish to
// the ceiling's underside ("use the redundant room method that was used in
// the autovent ..."); the Revit side (SPRINKLERROOMS) is not run here.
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

        IdTests();

        Console.WriteLine();
        Console.WriteLine(_failed == 0 ? "All checks passed." : _failed + " check(s) FAILED.");

        return _failed == 0 ? 0 : 1;
    }

    // ==================================================
    // SPRINKLERID - ID rooms inside ARCH rooms, the clear height
    // ==================================================

    private static double Mm(double mm)
    {
        return mm / 304.8;
    }

    private static bool Near(double a, double b)
    {
        return Math.Abs(a - b) < 1e-6;
    }

    private static SPRINKLERID.Surface Flat(double z, params double[][] loops)
    {
        var s = new SPRINKLERID.Surface { OZ = z, NZ = 1 };

        foreach (double[] loop in loops)
        {
            var points = new List<double[]>();

            for (int i = 0; i + 1 < loop.Length; i += 2)
                points.Add(new[] { loop[i], loop[i + 1] });

            s.Add(points);
        }

        return s;
    }

    private static void IdTests()
    {
        Console.WriteLine();
        Console.WriteLine("SPRINKLERID");

        // ---- which models are interior: AUTOVENT's keyword rule
        string kw = SPRINKLERID.DefaultKeyword;

        Check("\"IND, ID\": IND-001220 and SID-3DM-ID-001220 are interior models",
            SPRINKLERID.IsInterior("IND-001220 : TIER 35", kw) &&
            SPRINKLERID.IsInterior("SID-3DM-ID-001220.rvt", kw));

        Check("... never ARC-GRID or INDOOR (a short word must BE a word, a long one start one)",
            !SPRINKLERID.IsInterior("ARC-GRID-000020", kw) &&
            !SPRINKLERID.IsInterior("ARC-SIDE-000020", kw) &&
            !SPRINKLERID.IsInterior("ARC-000020", kw));

        Check("a blank keyword (or only commas): no interior models at all",
            !SPRINKLERID.IsInterior("IND-001220", "") &&
            !SPRINKLERID.IsInterior("IND-001220", " , ; ") &&
            !SPRINKLERID.IsInterior("IND-001220", null) &&
            SPRINKLERID.Off(" , ") && !SPRINKLERID.Off("ID"));

        // ---- how much of an ARCH room its ID rooms cover
        double cover = SPRINKLERID.Cover(100, new double[] { 40, 30, 20 });

        Check("90 of 100 m2 covered: 90 %, partly covered - the ARCH room stays, unchecked",
            Near(cover, 0.9) && SPRINKLERID.PartlyCovered(cover));

        Check("96 of 100 m2: covered - the ID rooms replace it",
            !SPRINKLERID.PartlyCovered(SPRINKLERID.Cover(100, new double[] { 60, 36 })));

        Check("95 % exactly is covered; 94.9 % is not",
            !SPRINKLERID.PartlyCovered(SPRINKLERID.Cover(100, new double[] { 95 })) &&
            SPRINKLERID.PartlyCovered(SPRINKLERID.Cover(100, new double[] { 94.9 })));

        Check("ID rooms over the ARCH room's area: 100 %, never more; an ARCH room of no area: covered",
            Near(SPRINKLERID.Cover(50, new double[] { 30, 30 }), 1) &&
            Near(SPRINKLERID.Cover(0, new double[] { 5 }), 1));

        // ---- the finished floor
        double slab = 100;

        Check("base floor: an ID room's own, or the ARCH room's if HIGHER",
            Near(SPRINKLERID.BaseFloor(slab, slab + Mm(50)), slab + Mm(50)) &&
            Near(SPRINKLERID.BaseFloor(slab + Mm(50), slab), slab + Mm(50)) &&
            Near(SPRINKLERID.BaseFloor(slab, null), slab));

        string from;

        double ffl = SPRINKLERID.FinishedFloor(
            slab,
            new[] { slab + Mm(75), slab - Mm(250) },
            new[] { slab + Mm(120) },
            out from);

        Check("the ID model's floor finish first - the highest top within 300 mm (75 mm)",
            Near(ffl, slab + Mm(75)) && from == "ID floor");

        ffl = SPRINKLERID.FinishedFloor(slab, new[] { slab + Mm(400) }, new[] { slab + Mm(120), slab }, out from);

        Check("an ID top 400 mm up is not this floor's; the ARCH model's finish then (120 mm)",
            Near(ffl, slab + Mm(120)) && from == "ARCH floor");

        ffl = SPRINKLERID.FinishedFloor(slab, new double[0], new[] { slab + 13 }, out from);

        Check("no finish under the room: the room's floor",
            Near(ffl, slab) && from == "room floor");

        // ---- the ceiling
        double floor = slab + Mm(75);
        double top = slab + Mm(3500);

        double ceiling = SPRINKLERID.Ceiling(
            floor, top,
            new[] { floor + Mm(2700), floor + Mm(2400) },
            new[] { floor + Mm(2200) },
            out from);

        Check("the ID model's ceiling first, its LOWEST underside (2.40 m clear, the ARCH 2.20 m not looked at)",
            Near(ceiling - floor, Mm(2400)) && from == "ID ceiling");

        ceiling = SPRINKLERID.Ceiling(
            floor, top,
            new[] { floor + Mm(100), top + Mm(3000) },
            new[] { floor + Mm(2600) },
            out from);

        Check("an ID ceiling under the floor finish's tolerance or over the room is not its: the ARCH one",
            Near(ceiling - floor, Mm(2600)) && from == "ARCH ceiling");

        ceiling = SPRINKLERID.Ceiling(floor, top, null, new double[0], out from);

        Check("none: NaN (the fallback height)", double.IsNaN(ceiling) && from == "");

        // ---- a ceiling's underside AT the room's point, not its box
        // An L: 10 x 4 along the bottom, 4 x 10 up the left
        SPRINKLERID.Surface ell = Flat(9,
            new double[] { 0, 0, 10, 0, 10, 4, 4, 4, 4, 10, 0, 10 });

        Check("an L-shaped ceiling covers its arms, not the corner its box takes in",
            ell.Covers(8, 2) && ell.Covers(2, 8) && !ell.Covers(8, 8));

        // A ceiling with an opening: 10 x 10, a 4 x 4 hole in the middle
        SPRINKLERID.Surface holed = Flat(9,
            new double[] { 0, 0, 10, 0, 10, 10, 0, 10 },
            new double[] { 3, 3, 7, 3, 7, 7, 3, 7 });

        Check("a ceiling with a hole: not over the hole",
            holed.Covers(1, 1) && !holed.Covers(5, 5));

        Check("outside the outline: not covered",
            !holed.Covers(11, 5) && !holed.Covers(-1, -1));

        // A sloped underside: 9 ft at x = 0, rising 1 in 10 along x
        // (normal (-0.1, 0, 1) un-normalised is fine for the plane)
        var sloped = Flat(9, new double[] { 0, 0, 10, 0, 10, 10, 0, 10 });
        sloped.NX = -0.1;
        sloped.NY = 0;
        sloped.NZ = 1;

        Check("a sloped ceiling: its height where the room is (9.5 ft at x = 5)",
            Near(sloped.ZAt(5, 3), 9.5) && Near(sloped.ZAt(0, 3), 9));

        var box = new SPRINKLERID.Surface { BoxOnly = true, OZ = 8, MinX = 0, MinY = 0, MaxX = 10, MaxY = 10 };

        Check("a ceiling read only as a box: covers its box (grown 30 mm), its bottom",
            box.Covers(10.05, 5) && !box.Covers(10.2, 5) && Near(box.ZAt(3, 3), 8));

        List<double> heights = SPRINKLERID.HeightsAt(new[] { ell, holed, sloped }, 8, 2);

        Check("HeightsAt: every surface over the point, each at its own height",
            heights.Count == 3 && heights.Contains(9) && heights.Any(h => Near(h, 9.8)));

        Check("HeightsAt: in the L's corner AND the hole, only the slope; in the corner alone, the holed one",
            SPRINKLERID.HeightsAt(new[] { ell, holed, sloped }, 5, 5).Count == 1 &&
            SPRINKLERID.HeightsAt(new[] { ell, holed }, 5, 5).Count == 0 &&
            SPRINKLERID.HeightsAt(new[] { ell, holed }, 8, 8).Count == 1);

        // ---- the keyword, kept on this PC
        string dir = Path.Combine(Path.GetTempPath(), "sprinklerruletest-id-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "ATKINSMEC", "sprinkler_settings.txt");

        try
        {
            Check("no file: \"IND, ID\"", SPRINKLERID.LoadKeyword(path) == "IND, ID");

            Check("saved and read back", SPRINKLERID.SaveKeyword(" IND, FFE ", path) &&
                                         SPRINKLERID.LoadKeyword(path) == "IND, FFE");

            Check("a blank keyword is kept - switched off, not the default again",
                SPRINKLERID.SaveKeyword("", path) && SPRINKLERID.LoadKeyword(path) == "");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
