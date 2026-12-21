using System;
using System.Collections.Generic;
using System.Linq;

namespace ATKINSMEC
{
    // WHICH LINKED ITEM EACH OF THIS MODEL'S ITEMS GOES TO - the
    // Revit-free half of ALIGNTERMINALS.Plan, so the matching is tested
    // as it is rather than as a copy (tests\aligntest). Moved out of
    // ALIGNTERMINALS unchanged on 2026-10-06, after the copy that tested
    // it was lost to Windows cleaning %TEMP%.
    //
    //   - THE SAME KIND ONLY (2026-12-21, lights, sockets, fire alarm
    //     devices and sprinklers joined the air terminals): a light goes
    //     to a light, never to the smoke detector beside it. Kind = the
    //     Revit category.
    //   - THE REACH IS A PLAN DISTANCE: the height is the thing being put
    //     right, so a terminal 1 m off in plan and 1.2 m low is still
    //     within a 1.5 m reach.
    //   - NEVER MORE THAN maxHeight APART IN HEIGHT (2 m in the add-in).
    //     Measured in plan alone, a terminal on a typical floor was
    //     exactly as near the diffuser straight above it on the next
    //     floor, and the tie could send it up a storey.
    //   - RANKED BY THE 3D DISTANCE: a socket at 300 and another at 1100
    //     straight above it are the same distance away in plan; each must
    //     go to the one at its own height. (The cost: two candidates a
    //     few hundred mm apart in plan at different heights, with this
    //     model's height wrong, can rank the other way - rare, and the
    //     table shows every move before Align.)
    //   - NEAREST FIRST, and each linked item CLAIMED ONCE - otherwise
    //     two terminals can be dragged onto one diffuser and stack.
    //   - BUCKETED by the search radius, so each terminal looks at the
    //     nine cells round it rather than every candidate in the job.
    //
    // Coordinates and the distance are in one unit (Revit's feet in the
    // add-in); nothing here cares which.
    public static class ALIGNMATCH
    {
        public class Point
        {
            public long Id;              // this model's terminals; unused on targets
            public double X, Y, Z;
            public long Kind;            // the Revit category: only the same kind is matched
            public string Family = string.Empty;
            public string Type = string.Empty;
        }

        public class Pair
        {
            public long TerminalId;
            public int Target;           // index into the targets given
            public double Distance;      // in plan
            public double Rank;          // in 3D - what decides who goes where
        }

        public static List<Pair> Match(
            IList<Point> terminals,
            IList<Point> targets,
            double maxDistance,
            bool sameFamily,
            bool sameType,
            double maxHeight = 0)        // <= 0: no limit
        {
            var matched = new List<Pair>();

            if (terminals == null || targets == null)
                return matched;

            Dictionary<long, List<int>> grid = Grid(targets, maxDistance);

            var pairs = new List<Pair>();

            foreach (Point terminal in terminals)
            {
                if (terminal == null)
                    continue;

                foreach (int t in Near(grid, terminal.X, terminal.Y, maxDistance))
                {
                    Point target = targets[t];

                    if (!Allowed(terminal, target, sameFamily, sameType))
                        continue;

                    double rise = Math.Abs(terminal.Z - target.Z);

                    if (maxHeight > 0 && rise > maxHeight)
                        continue;

                    double distance = PlanDistance(terminal, target);

                    if (distance > maxDistance)
                        continue;

                    pairs.Add(new Pair
                    {
                        TerminalId = terminal.Id,
                        Target = t,
                        Distance = distance,
                        Rank = Math.Sqrt(distance * distance + rise * rise)
                    });
                }
            }

            // Nearest (in 3D) first. A TIE is settled by terminal, then
            // target, so two runs on one model cannot disagree - the plain
            // sort this replaced left ties in whatever order it liked.
            pairs.Sort((a, b) =>
            {
                int by = a.Rank.CompareTo(b.Rank);

                if (by != 0)
                    return by;

                by = a.TerminalId.CompareTo(b.TerminalId);

                return by != 0 ? by : a.Target.CompareTo(b.Target);
            });

            var used = new HashSet<long>();
            var taken = new HashSet<int>();

            foreach (Pair pair in pairs)
            {
                if (used.Contains(pair.TerminalId) || taken.Contains(pair.Target))
                    continue;

                used.Add(pair.TerminalId);
                taken.Add(pair.Target);

                matched.Add(pair);
            }

            return matched;
        }

        // Two signed 32 bit cell indices packed into one key. NEGATIVE
        // coordinates are where this would bite - a model's origin is
        // often in the middle of the building.
        public static long CellKey(double x, double y, double cell)
        {
            if (cell <= 0)
                cell = 1;

            return Key((long)Math.Floor(x / cell), (long)Math.Floor(y / cell));
        }

        public static long Key(long cx, long cy)
        {
            return (cx << 32) ^ (cy & 0xFFFFFFFFL);
        }

        public static Dictionary<long, List<int>> Grid(IList<Point> targets, double cell)
        {
            var grid = new Dictionary<long, List<int>>();

            if (cell <= 0)
                cell = 1;

            for (int i = 0; i < targets.Count; i++)
            {
                if (targets[i] == null)
                    continue;

                long key = CellKey(targets[i].X, targets[i].Y, cell);

                List<int> bucket;

                if (!grid.TryGetValue(key, out bucket))
                {
                    bucket = new List<int>();
                    grid[key] = bucket;
                }

                bucket.Add(i);
            }

            return grid;
        }

        // The targets in the nine cells round a point - every one within a
        // cell's width of it, and some further, which the caller measures
        public static IEnumerable<int> Near(
            Dictionary<long, List<int>> grid, double x, double y, double cell)
        {
            if (cell <= 0)
                cell = 1;

            long cx = (long)Math.Floor(x / cell);
            long cy = (long)Math.Floor(y / cell);

            for (long dx = -1; dx <= 1; dx++)
            {
                for (long dy = -1; dy <= 1; dy++)
                {
                    List<int> bucket;

                    if (!grid.TryGetValue(Key(cx + dx, cy + dy), out bucket))
                        continue;

                    foreach (int i in bucket)
                        yield return i;
                }
            }
        }

        // The same kind always; restricted further to the same family, or
        // the same family and type
        public static bool Allowed(Point terminal, Point target, bool sameFamily, bool sameType)
        {
            if (terminal.Kind != target.Kind)
                return false;

            if (sameType)
                return Same(terminal.Family, target.Family) && Same(terminal.Type, target.Type);

            if (sameFamily)
                return Same(terminal.Family, target.Family);

            return true;
        }

        public static double PlanDistance(Point a, Point b)
        {
            double dx = a.X - b.X;
            double dy = a.Y - b.Y;

            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static bool Same(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }
}
