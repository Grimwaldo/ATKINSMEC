using ATKINSMEC;
using System;
using System.Collections.Generic;
using System.Linq;

// SHEET QA, Grids tab, "Linked models' grids showing": which of a linked
// model's worksets may be closed to hide its grids, and how the row and
// the question say it. The REAL QAGRIDHIDE is compiled in; the reading
// and the reload (QAGRIDHIDEFIX) need Revit.
internal static class Program
{
    private static int _failed;

    private static void Check(string what, bool ok)
    {
        Console.WriteLine((ok ? "  pass  " : "  FAIL  ") + what);

        if (!ok)
            _failed++;
    }

    private static QAGRIDHIDE.Workset W(long id, string name, bool open, int grids,
                                        params (string key, string label, int count)[] others)
    {
        var workset = new QAGRIDHIDE.Workset { Id = id, Name = name, Open = open, Grids = grids };

        foreach (var other in others)
        {
            for (int i = 0; i < other.count; i++)
                workset.Add(other.key, other.label);
        }

        return workset;
    }

    private static readonly (string, string, int) Levels18 = ("OST_Levels", "Levels", 18);
    private static readonly (string, string, int) Scope2 = ("OST_VolumeOfInterest", "Scope Boxes", 2);
    private static readonly (string, string, int) Walls = ("OST_Walls", "Walls", 300);
    private static readonly (string, string, int) Doors = ("OST_Doors", "Doors", 120);

    private static int Main()
    {
        Console.WriteLine("SHEET QA linked grids harness");
        Console.WriteLine();

        // ---- the usual architect's model --------------------------------
        // Grids and levels on Shared Levels and Grids, the building on
        // Workset1, the furniture closed by hand
        {
            var sharedLevels = W(1, "Shared Levels and Grids", true, 24, Levels18, Scope2);
            var building = W(2, "Workset1", true, 0, Walls, Doors);
            var furniture = W(3, "Furniture", false, 0);

            QAGRIDHIDE.Plan plan = QAGRIDHIDE.Decide(true, 24, new[] { sharedLevels, building, furniture });

            Check("usual model: grids can be hidden", plan.Verdict == QAGRIDHIDE.Verdict.Hide);
            Check("usual model: only Shared Levels and Grids closes",
                  plan.ToClose.Count == 1 && plan.ToClose[0] == sharedLevels);
            Check("usual model: Workset1 opened again, Furniture left closed",
                  plan.KeepOpen.SequenceEqual(new long[] { 2 }));
            Check("usual model: 24 grids showing", plan.GridsShowing == 24);
            Check("usual model: says its levels go too", QAGRIDHIDE.HasLevels(plan));

            string value = QAGRIDHIDE.Value(plan);
            Check("usual model: value lists grids, then levels, then scope boxes (" + value + ")",
                  value == "24 grids, 18 levels, 2 scope boxes");

            string problem = QAGRIDHIDE.Problem(plan);
            Check("usual model: problem names the workset (" + problem + ")",
                  problem == "grids show (workset 'Shared Levels and Grids' open)");
        }

        // ---- already hidden ---------------------------------------------
        {
            // Revit may not hand over a closed workset's grids at all...
            var sharedLevels = W(1, "Shared Levels and Grids", false, 0);
            var building = W(2, "Workset1", true, 0, Walls);

            QAGRIDHIDE.Plan plan = QAGRIDHIDE.Decide(true, 0, new[] { sharedLevels, building });
            Check("closed and nothing loaded: hidden", plan.Verdict == QAGRIDHIDE.Verdict.Hidden);

            // ...or it may: grids on a closed workset still show nowhere
            sharedLevels.Grids = 24;
            plan = QAGRIDHIDE.Decide(true, 24, new[] { sharedLevels, building });
            Check("closed with grids still listed: hidden", plan.Verdict == QAGRIDHIDE.Verdict.Hidden);
            Check("hidden: no problem text", QAGRIDHIDE.Problem(plan) == string.Empty);
        }

        {
            QAGRIDHIDE.Plan plan = QAGRIDHIDE.Decide(true, 0, new[] { W(1, "Workset1", true, 0, Walls) });
            Check("a link with no grids: nothing to do", plan.Verdict == QAGRIDHIDE.Verdict.Hidden);
        }

        // ---- never closed: the building would go too ---------------------
        {
            var everything = W(1, "Workset1", true, 30, Walls, Doors, Levels18);
            var furniture = W(2, "Furniture", true, 0, ("OST_Furniture", "Furniture", 40));

            QAGRIDHIDE.Plan plan = QAGRIDHIDE.Decide(true, 30, new[] { everything, furniture });

            Check("grids beside walls: refused", plan.Verdict == QAGRIDHIDE.Verdict.Blocked);

            string value = QAGRIDHIDE.Value(plan);
            Check("grids beside walls: says what would go, biggest first (" + value + ")",
                  value == "30 grids; also 420 other elements (Walls 300, Doors 120)");
            Check("grids beside walls: the problem says it is not closed",
                  QAGRIDHIDE.Problem(plan).EndsWith("also holds the building, not closed"));
        }

        {
            // Two worksets hold grids: one clean, one with the building -
            // all or nothing, since half the grids would still show
            var clean = W(1, "Shared Levels and Grids", true, 20, Levels18);
            var dirty = W(2, "Workset1", true, 4, Walls);
            var other = W(3, "Interiors", true, 0, Doors);

            QAGRIDHIDE.Plan plan = QAGRIDHIDE.Decide(true, 24, new[] { clean, dirty, other });
            Check("one clean, one with walls: refused", plan.Verdict == QAGRIDHIDE.Verdict.Blocked);
        }

        {
            // More than three kinds of element: the list ends with "..."
            var crowded = W(1, "Workset1", true, 5, Walls, Doors,
                            ("OST_Windows", "Windows", 80), ("OST_Floors", "Floors", 10));
            var other = W(2, "Links", true, 0);

            string value = QAGRIDHIDE.Value(QAGRIDHIDE.Decide(true, 5, new[] { crowded, other }));
            Check("four kinds of element: three named, then ... (" + value + ")",
                  value == "5 grids; also 510 other elements (Walls 300, Doors 120, Windows 80, ...)");
        }

        {
            // A category with no BuiltInCategory name (a number) is part
            // of the building: the safe side
            var odd = W(1, "Shared Levels and Grids", true, 10, ("-2000999", "Something", 1));
            var building = W(2, "Workset1", true, 0, Walls);

            QAGRIDHIDE.Plan plan = QAGRIDHIDE.Decide(true, 10, new[] { odd, building });
            Check("an unknown category blocks the close", plan.Verdict == QAGRIDHIDE.Verdict.Blocked);
        }

        {
            // The grids' workset is the only one open: closing it leaves
            // the link empty (and WorksetConfiguration ignores "close all")
            var sharedLevels = W(1, "Shared Levels and Grids", true, 12, Levels18);
            var building = W(2, "Workset1", false, 0);

            QAGRIDHIDE.Plan plan = QAGRIDHIDE.Decide(true, 12, new[] { sharedLevels, building });
            Check("only workset open: refused", plan.Verdict == QAGRIDHIDE.Verdict.Blocked);
            Check("only workset open: says so",
                  QAGRIDHIDE.Problem(plan).Contains("only one open"));
            Check("only workset open: the value lists what is on it (" + QAGRIDHIDE.Value(plan) + ")",
                  QAGRIDHIDE.Value(plan) == "12 grids, 18 levels");
        }

        // ---- grids no close can reach ------------------------------------
        {
            QAGRIDHIDE.Plan plan = QAGRIDHIDE.Decide(false, 10, new List<QAGRIDHIDE.Workset>());
            Check("not workshared: cannot be closed", plan.Verdict == QAGRIDHIDE.Verdict.CannotClose);
            Check("not workshared: 10 grids showing", plan.GridsShowing == 10);
            Check("not workshared: says to hide per view",
                  QAGRIDHIDE.Problem(plan).Contains("V/G > Revit Links"));
            Check("not workshared: value is the count only", QAGRIDHIDE.Value(plan) == "10 grids");
        }

        {
            // 4 of 24 grids on no user workset: closing the rest would
            // leave 4 showing - refused rather than half done
            var sharedLevels = W(1, "Shared Levels and Grids", true, 20, Levels18);
            var building = W(2, "Workset1", true, 0, Walls);

            QAGRIDHIDE.Plan plan = QAGRIDHIDE.Decide(true, 24, new[] { sharedLevels, building });
            Check("grids elsewhere: cannot be closed", plan.Verdict == QAGRIDHIDE.Verdict.CannotClose);
            Check("grids elsewhere: 4 counted", plan.GridsElsewhere == 4 && plan.GridsShowing == 24);
        }

        // ---- two clean worksets, and what goes with them ----------------
        {
            var levels = W(1, "Levels", true, 0, Levels18);
            var gridsA = W(2, "Grids A", true, 10, ("OST_CLines", "Reference Planes", 3));
            var gridsB = W(3, "Grids B", true, 6, ("OST_GridChains", "Multi-Segment Grid", 1));
            var building = W(4, "Workset1", true, 0, Walls);

            gridsA.InItsViews = 7;

            QAGRIDHIDE.Plan plan = QAGRIDHIDE.Decide(true, 16, new[] { levels, gridsA, gridsB, building });

            Check("two grid worksets: both close", plan.Verdict == QAGRIDHIDE.Verdict.Hide &&
                                                  plan.ToClose.Count == 2);
            Check("two grid worksets: Levels and Workset1 stay open",
                  plan.KeepOpen.SequenceEqual(new long[] { 1, 4 }));
            Check("levels on their own workset: not said to go", !QAGRIDHIDE.HasLevels(plan));

            string value = QAGRIDHIDE.Value(plan);
            Check("view-specific elements do not block, and are named (" + value + ")",
                  value == "16 grids, 1 multi-segment grid, 3 reference planes, 7 drawn in its own views");
            Check("both worksets named in the problem",
                  QAGRIDHIDE.Problem(plan) == "grids show (workset 'Grids A', 'Grids B' open)");
        }

        // ---- what may go with the grids ---------------------------------
        Check("levels are a companion", QAGRIDHIDE.Companion("OST_Levels"));
        Check("scope boxes are a companion", QAGRIDHIDE.Companion("OST_VolumeOfInterest"));
        Check("section marks are a companion", QAGRIDHIDE.Companion("OST_Viewers"));
        Check("walls are not", !QAGRIDHIDE.Companion("OST_Walls"));
        Check("rooms are not", !QAGRIDHIDE.Companion("OST_Rooms"));
        Check("nothing is not", !QAGRIDHIDE.Companion(null));

        // ---- a category Revit gave no name ------------------------------
        {
            var workset = W(1, "x", true, 0);
            workset.Add("OST_VolumeOfInterest", null);
            Check("no name: the enum name without OST_", workset.NameOf("OST_VolumeOfInterest") == "VolumeOfInterest");
        }

        Console.WriteLine();
        Console.WriteLine(_failed == 0 ? "All checks passed." : _failed + " check(s) FAILED.");

        return _failed == 0 ? 0 : 1;
    }
}
