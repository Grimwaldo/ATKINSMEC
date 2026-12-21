using ATKINSMEC;
using System;
using System.Collections.Generic;
using System.Linq;

// ALIGN TERMINALS: which linked item each of this model's items is moved
// onto. The REAL ALIGNMATCH is compiled in. 2026-12-21: the same kind
// only, never more than 2 m apart in height, ranked in 3D.
//
// Rewritten 2026-10-06. The harness before it mirrored the matching and
// was lost when Windows cleaned %TEMP%; what it covered is on record in
// WORKPLAN.md - the grid against brute force on negative coordinates and
// the cell key's uniqueness - and is covered again here, with more.
internal static class Program
{
    private static int _failed;

    private static void Check(string what, bool ok)
    {
        Console.WriteLine((ok ? "  pass  " : "  FAIL  ") + what);

        if (!ok)
            _failed++;
    }

    private static ALIGNMATCH.Point P(long id, double x, double y, double z = 0,
                                      string family = "Diffuser", string type = "600x600")
    {
        return new ALIGNMATCH.Point { Id = id, X = x, Y = y, Z = z, Family = family, Type = type };
    }

    // One of a given kind (the Revit category's number)
    private static ALIGNMATCH.Point K(long id, long kind, double x, double y, double z)
    {
        return new ALIGNMATCH.Point { Id = id, Kind = kind, X = x, Y = y, Z = z };
    }

    private static int Main()
    {
        Console.WriteLine("ALIGN TERMINALS matching harness");
        Console.WriteLine();

        // ---- the cell key ------------------------------------------------
        // Two signed 32 bit indices packed into one long. Negative
        // coordinates are where packing bites: a model's origin is often in
        // the middle of the building.
        {
            bool roundTrips = true;
            long probes = 0;

            for (long cx = -2000; cx < 2000 && roundTrips; cx++)
            {
                for (long cy = -2000; cy < 2000; cy++)
                {
                    long key = ALIGNMATCH.Key(cx, cy);

                    // Unpacked: the high half is cx, the low half cy
                    if ((key >> 32) != cx || (int)(key & 0xFFFFFFFFL) != cy)
                    {
                        roundTrips = false;
                        break;
                    }

                    probes++;
                }
            }

            Check("every cell key across 4000 x 4000 cells, negatives included, unpacks to its own cell ("
                  + probes.ToString("N0") + ")", roundTrips && probes == 16000000);

            Check("the cells either side of zero are different keys",
                ALIGNMATCH.CellKey(-0.5, 0.5, 1) != ALIGNMATCH.CellKey(0.5, 0.5, 1) &&
                ALIGNMATCH.CellKey(0.5, -0.5, 1) != ALIGNMATCH.CellKey(0.5, 0.5, 1) &&
                ALIGNMATCH.CellKey(-0.5, -0.5, 1) != ALIGNMATCH.CellKey(0.5, 0.5, 1));
        }

        // ---- the grid finds what brute force finds -----------------------
        // In four regions - one straddling the origin, one all negative,
        // one far positive, one far negative in x only. Every target within
        // the reach of a probe must come back from the nine cells round it.
        {
            var random = new Random(20261006);

            var regions = new[]
            {
                new[] { -50.0, 50.0, -50.0, 50.0 },
                new[] { -900.0, -700.0, -650.0, -450.0 },
                new[] { 4000.0, 4200.0, 3000.0, 3200.0 },
                new[] { -6000.0, -5800.0, 100.0, 300.0 }
            };

            const double reach = 4.92;    // the add-in's default, 1500 mm in feet

            int probes = 0;
            int missed = 0;

            foreach (double[] r in regions)
            {
                var targets = new List<ALIGNMATCH.Point>();

                for (int i = 0; i < 1500; i++)
                    targets.Add(P(0, r[0] + random.NextDouble() * (r[1] - r[0]),
                                     r[2] + random.NextDouble() * (r[3] - r[2])));

                Dictionary<long, List<int>> grid = ALIGNMATCH.Grid(targets, reach);

                for (int k = 0; k < 1500; k++)
                {
                    var probe = P(k, r[0] + random.NextDouble() * (r[1] - r[0]),
                                     r[2] + random.NextDouble() * (r[3] - r[2]));

                    var fromGrid = new HashSet<int>(
                        ALIGNMATCH.Near(grid, probe.X, probe.Y, reach)
                                  .Where(t => ALIGNMATCH.PlanDistance(probe, targets[t]) <= reach));

                    var brute = new HashSet<int>(
                        Enumerable.Range(0, targets.Count)
                                  .Where(t => ALIGNMATCH.PlanDistance(probe, targets[t]) <= reach));

                    if (!fromGrid.SetEquals(brute))
                        missed++;

                    probes++;
                }
            }

            Check("the grid finds exactly what brute force finds, " + probes.ToString("N0") +
                  " probes in four regions, two of them negative", missed == 0 && probes == 6000);
        }

        // ---- the reach is a plan distance --------------------------------
        {
            var ours = new List<ALIGNMATCH.Point> { P(1, 0, 0, 0) };

            // 1.0 m off in plan and 1.2 m low: 1.56 m away in 3D, but the
            // height is what is being put right, so a 1.5 m reach takes it
            var theirs = new List<ALIGNMATCH.Point> { P(0, 3.28, 0, 3.94) };

            Check("the reach is measured in PLAN - a diffuser 1 m off and 1.2 m higher is within 1.5 m",
                ALIGNMATCH.Match(ours, theirs, 4.92, false, false, 6.56).Count == 1);
        }

        // ---- never across floors ------------------------------------------
        {
            // Typical floors: this model's L3 and L4 terminals sit exactly
            // over each other, and so do the link's. In plan alone all
            // four pairs are equally near, and the tie could send a
            // terminal up a floor.
            const double storey = 10.5;   // 3.2 m
            const double limit = 6.56;    // 2 m

            var l3 = P(7, 0.2, 0.1, 8.0);
            var l4 = P(3, 0.2, 0.1, 8.0 + storey);

            var theirs = new List<ALIGNMATCH.Point>
            {
                P(0, 0, 0, 9.0 + storey),   // L4's, listed first
                P(0, 0, 0, 9.0)             // L3's
            };

            List<ALIGNMATCH.Pair> got = ALIGNMATCH.Match(new[] { l3, l4 }, theirs, 4.92, false, false, limit);

            ALIGNMATCH.Pair three = got.FirstOrDefault(p => p.TerminalId == 7);
            ALIGNMATCH.Pair four = got.FirstOrDefault(p => p.TerminalId == 3);

            Check("typical floors: each terminal goes to the diffuser on its OWN floor, whatever the ids and order",
                three != null && three.Target == 1 && four != null && four.Target == 0);

            // The floor above alone is never taken, however near in plan
            var alone = new List<ALIGNMATCH.Point> { P(0, 0, 0, 9.0 + storey) };

            Check("...and a diffuser a floor up is never matched, even right overhead",
                ALIGNMATCH.Match(new[] { l3 }, alone, 4.92, false, false, limit).Count == 0);

            Check("...nor one a floor down",
                ALIGNMATCH.Match(new[] { l4 }, new[] { P(0, 0, 0, 9.0) }, 4.92, false, false, limit).Count == 0);

            Check("a limit of 0 means no limit (the old behaviour)",
                ALIGNMATCH.Match(new[] { l3 }, alone, 4.92, false, false, 0).Count == 1);
        }

        // ---- stacked wall items: ranked in 3D -------------------------------
        {
            // Two sockets on one wall, one at 300 and one at 1100 straight
            // above it; this model has them at 450 and 1000. The same
            // distance in plan - each must go to the one at its own height.
            var low = P(11, 0.0, 0.33, 1.48, "Socket", "Double");
            var high = P(12, 0.0, 0.33, 3.28, "Socket", "Double");

            var theirs = new List<ALIGNMATCH.Point>
            {
                P(0, 0.0, 0.0, 3.61, "Socket", "Double"),   // 1100
                P(0, 0.0, 0.0, 0.98, "Socket", "Double")    // 300
            };

            List<ALIGNMATCH.Pair> got = ALIGNMATCH.Match(new[] { high, low }, theirs, 4.92, false, false, 6.56);

            Check("stacked sockets: the low one goes to the one at 300, the high one to the one at 1100",
                got.Count == 2 &&
                got.First(p => p.TerminalId == 11).Target == 1 &&
                got.First(p => p.TerminalId == 12).Target == 0);

            // Slightly nearer in plan but 450 mm higher, against one a
            // little further in plan at its own height
            var ours = new List<ALIGNMATCH.Point> { P(1, 0, 0, 0) };
            var two = new List<ALIGNMATCH.Point> { P(0, 0.10, 0, 1.48), P(0, 0.50, 0, 0) };

            ALIGNMATCH.Pair pick = ALIGNMATCH.Match(ours, two, 4.92, false, false, 6.56).FirstOrDefault();

            Check("the one at its own height wins over one a little nearer in plan but 450 mm higher",
                pick != null && pick.Target == 1);

            Check("...and the distance reported is still the PLAN distance",
                pick != null && Math.Abs(pick.Distance - 0.50) < 1e-9 && Math.Abs(pick.Rank - 0.50) < 1e-9);
        }

        // ---- the same kind only ---------------------------------------------
        {
            const long light = -2001120, smoke = -2008085;

            var ours = new List<ALIGNMATCH.Point> { K(1, light, 0, 0, 9.0) };

            var theirs = new List<ALIGNMATCH.Point>
            {
                K(0, smoke, 0.05, 0, 9.0),     // right beside it
                K(0, light, 2.0, 0, 9.0)
            };

            List<ALIGNMATCH.Pair> got = ALIGNMATCH.Match(ours, theirs, 4.92, false, false, 6.56);

            Check("a light goes to the light, never to the smoke detector nearer it",
                got.Count == 1 && got[0].Target == 1);

            Check("...and with no light near, it is left alone rather than given the detector",
                ALIGNMATCH.Match(ours, new[] { theirs[0] }, 4.92, false, false, 6.56).Count == 0);

            // Two kinds in one run: each takes its own, neither steals
            var mixed = new List<ALIGNMATCH.Point> { K(1, light, 0, 0, 9.0), K(2, smoke, 0, 0, 9.0) };

            List<ALIGNMATCH.Pair> both = ALIGNMATCH.Match(mixed, theirs, 4.92, false, false, 6.56);

            Check("a light and a detector in one run each go to their own kind",
                both.Count == 2 &&
                both.First(p => p.TerminalId == 1).Target == 1 &&
                both.First(p => p.TerminalId == 2).Target == 0);
        }

        // ---- nearest first, each target claimed once ---------------------
        {
            // Two terminals near one diffuser: the nearer takes it, and the
            // other goes to its own next-nearest rather than stacking
            var ours = new List<ALIGNMATCH.Point> { P(1, 0, 0), P(2, 1.0, 0) };
            var theirs = new List<ALIGNMATCH.Point> { P(0, 0.8, 0), P(0, 3.0, 0) };

            List<ALIGNMATCH.Pair> got = ALIGNMATCH.Match(ours, theirs, 4.92, false, false);

            ALIGNMATCH.Pair one = got.FirstOrDefault(p => p.TerminalId == 1);
            ALIGNMATCH.Pair two = got.FirstOrDefault(p => p.TerminalId == 2);

            Check("the NEARER terminal takes the diffuser they both want",
                two != null && two.Target == 0);

            Check("...and the other goes to its next-nearest, not onto the same one",
                one != null && one.Target == 1);

            var crowd = new List<ALIGNMATCH.Point>();
            var spots = new List<ALIGNMATCH.Point>();
            var random = new Random(7);

            for (int i = 0; i < 400; i++)
            {
                crowd.Add(P(i, random.NextDouble() * 60 - 30, random.NextDouble() * 60 - 30));
                spots.Add(P(0, random.NextDouble() * 60 - 30, random.NextDouble() * 60 - 30));
            }

            List<ALIGNMATCH.Pair> all = ALIGNMATCH.Match(crowd, spots, 4.92, false, false);

            Check("across 400 terminals no target is claimed twice and no terminal moves twice",
                all.Select(p => p.Target).Distinct().Count() == all.Count &&
                all.Select(p => p.TerminalId).Distinct().Count() == all.Count);

            Check("...and every match is within the reach",
                all.All(p => p.Distance <= 4.92));
        }

        // ---- the reach ---------------------------------------------------
        {
            var ours = new List<ALIGNMATCH.Point> { P(1, 0, 0) };

            Check("a target beyond the reach is not matched",
                ALIGNMATCH.Match(ours, new List<ALIGNMATCH.Point> { P(0, 5.0, 0) }, 4.92, false, false).Count == 0);

            Check("one exactly at the reach is",
                ALIGNMATCH.Match(ours, new List<ALIGNMATCH.Point> { P(0, 3, 4) }, 5.0, false, false).Count == 1);
        }

        // ---- same family, same type --------------------------------------
        {
            var ours = new List<ALIGNMATCH.Point> { P(1, 0, 0, 0, "Diffuser", "600x600") };

            var theirs = new List<ALIGNMATCH.Point>
            {
                P(0, 0.1, 0, 0, "Grille", "600x600"),
                P(0, 0.5, 0, 0, "DIFFUSER", "300x300"),
                P(0, 0.9, 0, 0, "diffuser", "600X600")
            };

            Check("with no restriction the nearest of any family is taken",
                ALIGNMATCH.Match(ours, theirs, 4.92, false, false)[0].Target == 0);

            Check("same family: the nearest diffuser, whatever its type - names compared ignoring case",
                ALIGNMATCH.Match(ours, theirs, 4.92, true, false)[0].Target == 1);

            Check("same type: family AND type must agree",
                ALIGNMATCH.Match(ours, theirs, 4.92, false, true)[0].Target == 2);
        }

        // ---- the same answer every time -----------------------------------
        {
            // Two terminals exactly as far from one target: a tie, settled
            // by terminal id - however the lists arrive
            var a = P(5, -1, 0);
            var b = P(3, 1, 0);
            var target = P(0, 0, 0);

            List<ALIGNMATCH.Pair> first = ALIGNMATCH.Match(new[] { a, b }, new[] { target }, 4.92, false, false);
            List<ALIGNMATCH.Pair> second = ALIGNMATCH.Match(new[] { b, a }, new[] { target }, 4.92, false, false);

            Check("a tie goes to the lower terminal id, whichever order they come in",
                first.Count == 1 && second.Count == 1 &&
                first[0].TerminalId == 3 && second[0].TerminalId == 3);
        }

        // ---- nothing to do --------------------------------------------------
        Check("no terminals, no targets, or nulls - an empty answer, not an error",
            ALIGNMATCH.Match(new List<ALIGNMATCH.Point>(), new List<ALIGNMATCH.Point> { P(0, 0, 0) }, 4.92, false, false).Count == 0 &&
            ALIGNMATCH.Match(new List<ALIGNMATCH.Point> { P(1, 0, 0) }, new List<ALIGNMATCH.Point>(), 4.92, false, false).Count == 0 &&
            ALIGNMATCH.Match(null, null, 4.92, false, false).Count == 0);

        Console.WriteLine();
        Console.WriteLine(_failed == 0
            ? "all checks passed"
            : _failed + " check(s) FAILED");

        return _failed == 0 ? 0 : 1;
    }
}
