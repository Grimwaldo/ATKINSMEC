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

        // ---- a rule's action: uncheck, or sidewall (the sidewall build)
        var sideRules = new List<SPRINKLERUNCHECK.Rule>(defaults)
        {
            new SPRINKLERUNCHECK.Rule { Words = "CORRIDOR", Sidewall = true },
            new SPRINKLERUNCHECK.Rule { Words = "GUEST ROOM", Exact = true, Sidewall = true }
        };

        Check("a sidewall rule does not uncheck: CORRIDOR stays checked",
            SPRINKLERUNCHECK.Checked("CORRIDOR", "B1-001", sideRules));

        Check("a sidewall rule is found as one: CORRIDOR",
            SPRINKLERUNCHECK.RuleFor("LIFT CORRIDOR", "B1-001", sideRules, true)?.Words == "CORRIDOR");

        Check("an uncheck rule is not a sidewall rule: ELEC. ROOM",
            SPRINKLERUNCHECK.RuleFor("ELEC. ROOM", "B1-001", sideRules, true) == null &&
            SPRINKLERUNCHECK.RuleFor("ELEC. ROOM", "B1-001", sideRules) != null);

        Check("an equals sidewall rule wants the name exactly: GUEST ROOM yes, GUEST ROOM 2 no",
            SPRINKLERUNCHECK.RuleFor("Guest Room", "", sideRules, true) != null &&
            SPRINKLERUNCHECK.RuleFor("GUEST ROOM 2", "", sideRules, true) == null);

        List<SPRINKLERUNCHECK.Rule> sideBack = SPRINKLERUNCHECK.Parse(SPRINKLERUNCHECK.Compose(sideRules));

        Check("the action is saved and read back",
            sideBack.Count == sideRules.Count &&
            sideBack.Zip(sideRules, (a, b) => a.Sidewall == b.Sidewall && a.Exact == b.Exact && a.Words == b.Words).All(x => x));

        Check("a file from before the action (four fields) reads as uncheck rules",
            SPRINKLERUNCHECK.Parse("rule\tname\tELEC\t\nrule\tname\tIDF\tequals\n").All(r => !r.Sidewall) &&
            SPRINKLERUNCHECK.Parse("rule\tname\tIDF\tequals\n")[0].Exact);

        Check("said with its action",
            SPRINKLERUNCHECK.Say(sideRules[sideRules.Count - 1]).EndsWith(" - sidewall") &&
            !SPRINKLERUNCHECK.Say(defaults[0]).Contains("sidewall"));

        IdTests();
        SidewallTests();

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

    // ==================================================
    // SPRINKLERSIDEWALL - sidewall heads ("lets do the sidewall sprinklers
    // proposal")
    // ==================================================

    private static double M(double metres)
    {
        return metres / 0.3048;
    }

    private static SPRINKLERSIDEWALL.P Pt(double xm, double ym)
    {
        return new SPRINKLERSIDEWALL.P(M(xm), M(ym));
    }

    // A ring from metre corners, turned by degrees about the origin
    private static List<SPRINKLERSIDEWALL.P> Ring(double turn, params double[] xy)
    {
        double a = turn * Math.PI / 180;
        var ring = new List<SPRINKLERSIDEWALL.P>();

        for (int i = 0; i + 1 < xy.Length; i += 2)
        {
            double x = M(xy[i]), y = M(xy[i + 1]);
            ring.Add(new SPRINKLERSIDEWALL.P(x * Math.Cos(a) - y * Math.Sin(a), x * Math.Sin(a) + y * Math.Cos(a)));
        }

        return ring;
    }

    // Every side of the ring a wall, with an id
    private static List<SPRINKLERSIDEWALL.Edge> Walls(List<SPRINKLERSIDEWALL.P> ring)
    {
        var edges = new List<SPRINKLERSIDEWALL.Edge>();

        for (int i = 0; i < ring.Count; i++)
        {
            edges.Add(new SPRINKLERSIDEWALL.Edge
            {
                A = ring[i],
                B = ring[(i + 1) % ring.Count],
                Wall = true,
                What = "wall",
                Link = 7,
                Id = 100 + i
            });
        }

        return edges;
    }

    // A door's footprint: from x0 to x1 along y = 0, 200 mm thick (metres)
    private static List<SPRINKLERSIDEWALL.P> Door(double x0, double x1, double y)
    {
        return new List<SPRINKLERSIDEWALL.P> { Pt(x0, y - 0.1), Pt(x1, y - 0.1), Pt(x1, y + 0.1), Pt(x0, y + 0.1) };
    }

    private static SPRINKLERSIDEWALL.Result Lay(
        List<SPRINKLERSIDEWALL.P> ring, List<SPRINKLERSIDEWALL.Edge> edges,
        List<List<SPRINKLERSIDEWALL.P>> openings, SPRINKLERSIDEWALL.Limits limits, bool other = false)
    {
        return SPRINKLERSIDEWALL.Lay(ring, null, edges, openings, limits, other, M(0.1));
    }

    private static string Metres(SPRINKLERSIDEWALL.P p)
    {
        return (p.X * 0.3048).ToString("0.00") + "," + (p.Y * 0.3048).ToString("0.00");
    }

    private static void SidewallTests()
    {
        Console.WriteLine();
        Console.WriteLine("SPRINKLERSIDEWALL");

        string refused;
        var standard = new SPRINKLERSIDEWALL.Settings();

        // ---- the limits
        SPRINKLERSIDEWALL.Limits light = SPRINKLERSIDEWALL.LimitsFor(SPRINKLERRULES.Hazard.Light, standard, false, out refused);

        Check("light hazard: 14 ft along the wall, 14 ft throw, 196 ft2 a head - exact, never rounded up",
            light != null && Near(light.AlongFt, 14) && Near(light.ThrowFt, 14) && Near(light.AreaFt2, 196));

        SPRINKLERSIDEWALL.Limits lightCombustible = SPRINKLERSIDEWALL.LimitsFor(SPRINKLERRULES.Hazard.Light, standard, true, out refused);

        Check("... under a combustible ceiling: 12 ft throw, 120 ft2",
            Near(lightCombustible.AlongFt, 14) && Near(lightCombustible.ThrowFt, 12) && Near(lightCombustible.AreaFt2, 120));

        Check("ordinary hazard: refused unless the head is listed for it",
            SPRINKLERSIDEWALL.LimitsFor(SPRINKLERRULES.Hazard.OrdinaryII, standard, false, out refused) == null &&
            refused.Contains("not listed"));

        SPRINKLERSIDEWALL.Limits ordinary = SPRINKLERSIDEWALL.LimitsFor(
            SPRINKLERRULES.Hazard.OrdinaryI, new SPRINKLERSIDEWALL.Settings { Ordinary = true }, true, out refused);

        Check("... listed: 10 ft, 10 ft, 100 ft2 (80 ft2 combustible)",
            ordinary != null && Near(ordinary.AlongFt, 10) && Near(ordinary.ThrowFt, 10) && Near(ordinary.AreaFt2, 80));

        Check("extra hazard: never",
            SPRINKLERSIDEWALL.LimitsFor(SPRINKLERRULES.Hazard.ExtraI, new SPRINKLERSIDEWALL.Settings { Ordinary = true }, false, out refused) == null &&
            refused.Contains("extra"));

        var ec = new SPRINKLERSIDEWALL.Settings { AlongM = 4.9, ThrowM = 7.3, AreaM2 = 35.7 };
        SPRINKLERSIDEWALL.Limits extended = SPRINKLERSIDEWALL.LimitsFor(SPRINKLERRULES.Hazard.Light, ec, false, out refused);

        SPRINKLERSIDEWALL.Limits throwOnly = SPRINKLERSIDEWALL.LimitsFor(
            SPRINKLERRULES.Hazard.Light, new SPRINKLERSIDEWALL.Settings { ThrowM = 7.3 }, false, out refused);

        Check("a datasheet's values replace the standard's, each one typed; the rest stay NFPA's",
            Near(extended.AlongFt, M(4.9)) && Near(extended.ThrowFt, M(7.3)) && Near(extended.AreaFt2, M(1) * M(1) * 35.7) &&
            Near(throwOnly.ThrowFt, M(7.3)) && Near(throwOnly.AlongFt, 14) && Near(throwOnly.AreaFt2, 196));

        // ---- a corridor 2 m x 20 m: one long wall, 5 heads 4 m apart
        List<SPRINKLERSIDEWALL.P> corridor = Ring(0, 0, 0, 20, 0, 20, 2, 0, 2);
        SPRINKLERSIDEWALL.Result r = Lay(corridor, Walls(corridor), null, light);

        Console.WriteLine("        corridor: " + r.Heads.Count + " heads on " + r.Where + ": " + string.Join("  ", r.Heads.Select(h => Metres(h.At))));

        Check("a 2 x 20 m corridor: 5 heads on a long wall, 4 m apart, 2 m from the ends",
            r.Heads.Count == 5 && r.Where == "a long wall" &&
            r.Heads.Select(h => h.At.X * 0.3048).Zip(new[] { 2.0, 6, 10, 14, 18 }, (a, b) => Math.Abs(a - b) < 1e-6).All(x => x) &&
            Math.Abs(r.AlongFt * 0.3048 - 4) < 1e-6 && Math.Abs(r.ThrowFt * 0.3048 - 2) < 1e-6);

        Check("... 100 mm off the wall, throwing across, the wall's ids carried for hosting",
            r.Heads.All(h => Math.Abs(h.At.Y * 0.3048 - 0.1) < 1e-6 && Math.Abs(h.OnWall.Y) < 1e-6 &&
                             Near(h.Throw.X, 0) && Near(h.Throw.Y, 1) && h.Link == 7 && h.Id == 100));

        Check("... the whole corridor in reach, 40 m2 of it",
            r.Coverage > 0.999 && Math.Abs(r.FreeAreaFt2 * 0.3048 * 0.3048 - 40) < 0.5 && r.Note == "");

        SPRINKLERSIDEWALL.Result other = Lay(corridor, Walls(corridor), null, light, true);

        Check("other wall: the same heads on the opposite wall, throwing back",
            other.Heads.Count == 5 && other.Heads.All(h => Math.Abs(h.At.Y * 0.3048 - 1.9) < 1e-6 && Near(h.Throw.Y, -1)));

        // ---- a door where a head would go: the head slides off it
        List<SPRINKLERSIDEWALL.Edge> glassTop = Walls(corridor);
        glassTop[2].Wall = false;
        glassTop[2].What = "glass wall";

        r = Lay(corridor, glassTop, new List<List<SPRINKLERSIDEWALL.P>> { Door(6, 7, 0) }, light);

        Console.WriteLine("        a door 6 - 7 m: " + string.Join("  ", r.Heads.Select(h => Metres(h.At))) + "   moved " + r.Moved);

        Check("a door at 6 - 7 m, glass opposite: the head at 6 m slides 150 mm clear of it (5.85 m), the rest stay",
            r.Heads.Count == 5 && r.Moved == 1 && r.Heads.All(h => Math.Abs(h.At.Y * 0.3048 - 0.1) < 1e-6) &&
            r.Heads.Any(h => Math.Abs(h.At.X * 0.3048 - (6 - 0.1524)) < 1e-6) &&
            !r.Heads.Any(h => h.At.X * 0.3048 > 5.85 && h.At.X * 0.3048 < 7.15));

        r = Lay(corridor, Walls(corridor), new List<List<SPRINKLERSIDEWALL.P>> { Door(5.5, 6.5, 0) }, light);

        Check("a door under a head, a plain wall opposite: the opposite wall, nothing moved",
            r.Heads.Count == 5 && r.Moved == 0 && r.Heads.All(h => Near(h.Throw.Y, -1)));

        r = Lay(corridor, glassTop, new List<List<SPRINKLERSIDEWALL.P>> { Door(5.5, 6.5, 0) }, light);

        Check("... glass opposite: a sixth head rather than a gap over 14 ft",
            r.Heads.Count == 6 && r.Heads.All(h => Near(h.Throw.Y, 1)) &&
            !r.Heads.Any(h => h.At.X * 0.3048 > 5.35 && h.At.X * 0.3048 < 6.65));

        List<SPRINKLERSIDEWALL.Edge> lines = Walls(corridor);
        lines[0].Wall = false;
        lines[0].What = "separation line";
        lines[2].Wall = false;
        lines[2].What = "glass wall";

        r = Lay(corridor, lines, null, light);

        Console.WriteLine("        no wall: " + r.Heads.Count + " heads - " + r.Note);

        Check("no wall to stand on (glass and a separation line): no heads, and why",
            r.Heads.Count == 0 && r.Note.Contains("no wall"));

        // ---- never within 100 mm of the end wall: a 2 x 3 m room, glass
        // but the 2 m south wall, a door 250 mm from its corner to 1.8 m
        // leaves 98 mm of wall beside the corner and 48 mm at the far end
        List<SPRINKLERSIDEWALL.P> nook = Ring(0, 0, 0, 2, 0, 2, 3, 0, 3);
        List<SPRINKLERSIDEWALL.Edge> nookWalls = Walls(nook);

        for (int i = 1; i < 4; i++)
        {
            nookWalls[i].Wall = false;
            nookWalls[i].What = "glass wall";
        }

        r = Lay(nook, nookWalls, new List<List<SPRINKLERSIDEWALL.P>> { Door(0.25, 1.8, 0) }, light);

        Check("a head never stands within 100 mm of the end wall: 98 mm of wall beside a door is no place for one",
            r.Heads.Count == 0 && r.Note.Contains("no wall free"));

        // ---- deeper than one throw: both walls, staggered
        List<SPRINKLERSIDEWALL.P> office = Ring(0, 0, 0, 6, 0, 6, 5, 0, 5);
        r = Lay(office, Walls(office), null, light);

        Console.WriteLine("        6 x 5 m: " + r.Heads.Count + " heads on " + r.Where + ": " + string.Join("  ", r.Heads.Select(h => Metres(h.At))));

        Check("6 x 5 m, deeper than 14 ft: 4 heads on both long walls, each throwing 2.5 m",
            r.Heads.Count == 4 && r.Where == "both long walls" && Math.Abs(r.ThrowFt * 0.3048 - 2.5) < 1e-6 &&
            r.Heads.Count(h => Near(h.Throw.Y, 1)) == 2 && r.Heads.Count(h => Near(h.Throw.Y, -1)) == 2);

        double[] bottom = r.Heads.Where(h => Near(h.Throw.Y, 1)).Select(h => h.At.X * 0.3048).OrderBy(x => x).ToArray();
        double[] top = r.Heads.Where(h => Near(h.Throw.Y, -1)).Select(h => h.At.X * 0.3048).OrderBy(x => x).ToArray();

        Check("... staggered as far as half of 14 ft from the end wall allows (0.63 m)",
            Math.Abs(bottom[0] - 1.5) < 1e-6 && Math.Abs(top[0] - (1.5 + 0.6336)) < 1e-6 && Math.Abs(top[1] - (4.5 + 0.6336)) < 1e-6 &&
            6 - top[1] >= 0.1 && top[0] <= 2.1336 + 1e-9);

        List<SPRINKLERSIDEWALL.P> hall = Ring(0, 0, 0, 10, 0, 10, 10, 0, 10);
        r = Lay(hall, Walls(hall), null, light);

        Check("10 x 10 m: too deep for two throws - no heads, said so",
            r.Heads.Count == 0 && r.Note.StartsWith("too deep"));

        // ---- an extended-coverage head in a hotel room: one head, short wall
        List<SPRINKLERSIDEWALL.P> hotel = Ring(0, 0, 0, 4, 0, 4, 7, 0, 7);
        r = Lay(hotel, Walls(hotel), null, extended);

        Check("a 4 x 7 m hotel room, a 4.9 x 7.3 m head: one head on a short wall, throwing 7 m",
            r.Heads.Count == 1 && r.Where == "a short wall" && Math.Abs(r.ThrowFt * 0.3048 - 7) < 1e-6 &&
            Math.Abs(r.Heads[0].At.X * 0.3048 - 2) < 1e-6 && Near(r.Heads[0].Throw.Y, 1));

        other = Lay(hotel, Walls(hotel), null, extended, true);

        Check("... other wall: the opposite short wall",
            other.Heads.Count == 1 && Near(other.Heads[0].Throw.Y, -1) && Math.Abs(other.Heads[0].At.Y * 0.3048 - 6.9) < 1e-6);

        r = Lay(hotel, Walls(hotel), null, light);

        Check("... the standard head instead (4 m is within its 14 ft throw): 2 heads on a long wall, 3.5 m apart",
            r.Heads.Count == 2 && r.Where == "a long wall" && Math.Abs(r.AlongFt * 0.3048 - 3.5) < 1e-6 &&
            r.Heads.All(h => Near(Math.Abs(h.Throw.X), 1)));

        // ---- not a rectangle, turned rooms
        List<SPRINKLERSIDEWALL.P> ell = Ring(0, 0, 0, 8, 0, 8, 3, 3, 3, 3, 8, 0, 8);
        r = Lay(ell, Walls(ell), null, light);

        Check("an L-shaped room: no heads - not a rectangle",
            r.Heads.Count == 0 && r.Note.StartsWith("not a rectangle"));

        List<SPRINKLERSIDEWALL.P> turned = Ring(30, 0, 0, 20, 0, 20, 2, 0, 2);
        r = Lay(turned, Walls(turned), null, light);

        double c = Math.Cos(Math.PI / 6), sn = Math.Sin(Math.PI / 6);

        Check("the corridor turned 30 degrees: 5 heads along its wall, 100 mm off it, throwing square across",
            r.Heads.Count == 5 &&
            r.Heads.All(h => Math.Abs(Math.Abs(-h.At.X * sn + h.At.Y * c) * 0.3048 - 0.1) < 1e-6 || Math.Abs(Math.Abs(-h.At.X * sn + h.At.Y * c) * 0.3048 - 1.9) < 1e-6) &&
            r.Heads.All(h => Math.Abs(Math.Abs(h.Throw.X * -sn + h.Throw.Y * c) - 1) < 1e-6));

        // ---- per family type, beside the interior keyword
        string dir = Path.Combine(Path.GetTempPath(), "sprinklerruletest-sw-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "ATKINSMEC", "sprinkler_settings.txt");

        try
        {
            SPRINKLERSIDEWALL.Settings none = SPRINKLERSIDEWALL.Load("SW : EC", path);

            Check("no file: the standard head - nothing typed, no turn, 100 / 100 mm",
                !none.Typed && none.Turn == 0 && !none.Ordinary && Near(none.BelowCeilingMm, 100) && Near(none.OffWallMm, 100));

            SPRINKLERID.SaveKeyword("IND", path);

            var typed = new SPRINKLERSIDEWALL.Settings { AlongM = 4.9, ThrowM = 7.3, AreaM2 = 35.7, Turn = 180, Ordinary = true, BelowCeilingMm = 125, OffWallMm = 150 };

            Check("saved per family type ...",
                SPRINKLERSIDEWALL.Save("SW : EC", typed, path) &&
                SPRINKLERSIDEWALL.Save("SW : Standard", new SPRINKLERSIDEWALL.Settings { Turn = 90 }, path) &&
                SPRINKLERSIDEWALL.SaveCombustible(true, path) && SPRINKLERSIDEWALL.SaveFamily("SW : EC", path));

            SPRINKLERSIDEWALL.Settings back = SPRINKLERSIDEWALL.Load("sw : ec", path);

            Check("... and read back as saved, each type its own",
                Near(back.AlongM, 4.9) && Near(back.ThrowM, 7.3) && Near(back.AreaM2, 35.7) && back.Turn == 180 && back.Ordinary &&
                Near(back.BelowCeilingMm, 125) && Near(back.OffWallMm, 150) &&
                SPRINKLERSIDEWALL.Load("SW : Standard", path).Turn == 90 &&
                SPRINKLERSIDEWALL.LoadCombustible(path) && SPRINKLERSIDEWALL.LoadFamily(path) == "SW : EC");

            SPRINKLERSIDEWALL.Save("SW : EC", new SPRINKLERSIDEWALL.Settings(), path);
            SPRINKLERID.SaveKeyword("IND, ID", path);

            Check("a save rewrites only its own line - the keyword and the other type stay, and the reverse",
                !SPRINKLERSIDEWALL.Load("SW : EC", path).Typed && SPRINKLERSIDEWALL.Load("SW : Standard", path).Turn == 90 &&
                SPRINKLERID.LoadKeyword(path) == "IND, ID" && SPRINKLERSIDEWALL.LoadCombustible(path) &&
                File.ReadAllLines(path).Count(l => l.StartsWith("sidewall=")) == 2);

            Check("a turn is a quarter turn: 0, 90, 180, 270",
                SPRINKLERSIDEWALL.Quarter(-90) == 270 && SPRINKLERSIDEWALL.Quarter(360) == 0 && SPRINKLERSIDEWALL.Quarter(100) == 90);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
