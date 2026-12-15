using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace ATKINSMEC
{
    // SIDEWALL SPRINKLERS (user, 2026-12-15: "how can we manage sidewall
    // sprinklers", then "lets do the sidewall sprinklers proposal"). Agreed
    // before building:
    //
    //   - A ROOM IS SIDEWALL BY CHOICE: the Head column, or a room rule
    //     (SPRINKLERUNCHECK, action Sidewall). Never by its width alone - a
    //     hard ceiling with no room for pipes is not in the model.
    //   - LIMITS (LimitsFor): NFPA 13 standard sidewall spray, by the room's
    //     hazard - light 14 ft along the wall, 14 ft throw (12 ft under a
    //     combustible ceiling), 196 ft2 a head (120 ft2); ordinary only for a
    //     head LISTED for it, 10 ft / 10 ft / 100 ft2 (80 ft2); extra never.
    //     Exact feet, never rounded up. Extended coverage / residential
    //     heads: the datasheet's values, typed per family type (Settings).
    //   - THE WALL (Lay): the room's rectangle (its outline at least 90 % of
    //     it, else no layout - "not a rectangle"); each side, or both of a
    //     pair of opposite sides when the room is deeper than one throw (each
    //     row then covers half), the fewest heads winning. A head stands on a
    //     WALL - never on glass (curtain wall), a room separation line, a
    //     column face or where no wall is - and is slid off doors and
    //     windows. "Other wall" takes the opposite side.
    //   - The heads of a row are spread evenly (end heads half a spacing from
    //     the end walls), then slid; a layout stands only if every gap is
    //     between 1.8 m and the limit, an end head is no further than half
    //     the limit from its end wall (no nearer than 100 mm), and each head's
    //     area - the larger gap beside it (twice its end distance) times the
    //     depth it throws - is within the limit. Opposite rows are staggered
    //     as far as the end-wall distance allows.
    //
    // Revit-free; plain feet, in host XY. Tested in tests\sprinklerruletest.
    public static class SPRINKLERSIDEWALL
    {
        public const double FeetPerMetre = 1 / 0.3048;

        // NFPA 13 standard sidewall spray, in feet and square feet
        public const double LightAlongFt = 14;
        public const double LightThrowFt = 14;
        public const double LightThrowCombustibleFt = 12;
        public const double LightAreaFt2 = 196;
        public const double LightAreaCombustibleFt2 = 120;
        public const double OrdinaryAlongFt = 10;
        public const double OrdinaryThrowFt = 10;
        public const double OrdinaryAreaFt2 = 100;
        public const double OrdinaryAreaCombustibleFt2 = 80;

        // At least 6 ft between heads, at least 4 in from an end wall
        public const double MinSpacingFt = 6;
        public const double MinEndFt = 4.0 / 12;

        // A head keeps this clear of a door's or a window's edge
        public const double OpeningMarginFt = 0.5;

        // An edge within this of a side of the rectangle is on that side;
        // a door or window footprint within OpeningReachFt of it is in it
        public const double SideToleranceFt = 1.0;
        public const double OpeningReachFt = 2.0;

        // The outline's share of its rectangle below which the room is
        // "not a rectangle"
        public const double Rectangular = 0.9;

        // ==================================================
        // Settings: per family type, and the ceiling
        // ==================================================

        public class Settings
        {
            // The datasheet's limits; 0 = NFPA 13 standard sidewall
            public double AlongM;
            public double ThrowM;
            public double AreaM2;

            // Degrees the head's throw is turned from what SPRINKLERPLAN
            // reads (its pipe connector, else its facing) - 0, 90, 180, 270
            public int Turn;

            // The head is listed for ordinary hazard
            public bool Ordinary;

            // The head's point: this far below the ceiling, this far off the
            // wall's finish face
            public double BelowCeilingMm = 100;
            public double OffWallMm = 100;

            public Settings Clone()
            {
                return (Settings)MemberwiseClone();
            }

            public bool Typed
            {
                get { return AlongM > 0 || ThrowM > 0 || AreaM2 > 0; }
            }
        }

        // The family type's settings the window uses now, and whether the
        // ceilings are combustible - set by SPRINKLERForm, read by
        // SPRINKLERPLAN.Calculate (as SPRINKLERRULES.WallClearanceMm is)
        public static Settings Current = new Settings();
        public static bool CombustibleCeiling;

        public class Limits
        {
            public double AlongFt;
            public double ThrowFt;
            public double AreaFt2;
        }

        // The limits for a room of this hazard - null, with why, where a
        // sidewall head may not go
        public static Limits LimitsFor(
            SPRINKLERRULES.Hazard hazard, Settings settings, bool combustible, out string refused)
        {
            refused = string.Empty;
            settings = settings ?? new Settings();

            Limits limits;

            switch (hazard)
            {
                case SPRINKLERRULES.Hazard.Light:
                    limits = new Limits
                    {
                        AlongFt = LightAlongFt,
                        ThrowFt = combustible ? LightThrowCombustibleFt : LightThrowFt,
                        AreaFt2 = combustible ? LightAreaCombustibleFt2 : LightAreaFt2
                    };
                    break;

                case SPRINKLERRULES.Hazard.OrdinaryI:
                case SPRINKLERRULES.Hazard.OrdinaryII:
                    if (!settings.Ordinary)
                    {
                        refused = "ordinary hazard - the head is not listed for it (Sidewall settings...)";
                        return null;
                    }

                    limits = new Limits
                    {
                        AlongFt = OrdinaryAlongFt,
                        ThrowFt = OrdinaryThrowFt,
                        AreaFt2 = combustible ? OrdinaryAreaCombustibleFt2 : OrdinaryAreaFt2
                    };
                    break;

                default:
                    refused = "extra hazard - sidewall heads are not allowed";
                    return null;
            }

            // The datasheet's, where typed
            if (settings.AlongM > 0)
                limits.AlongFt = settings.AlongM * FeetPerMetre;

            if (settings.ThrowM > 0)
                limits.ThrowFt = settings.ThrowM * FeetPerMetre;

            if (settings.AreaM2 > 0)
                limits.AreaFt2 = settings.AreaM2 * FeetPerMetre * FeetPerMetre;

            return limits;
        }

        // ==================================================
        // The room, its walls, and the heads
        // ==================================================

        public struct P
        {
            public double X;
            public double Y;

            public P(double x, double y)
            {
                X = x;
                Y = y;
            }
        }

        // One piece of the room's boundary, in host XY: a wall a head can
        // stand on, or not (What says what it is)
        public class Edge
        {
            public P A;
            public P B;
            public bool Wall;
            public string What = string.Empty;

            // The wall: its placement (link instance) and element, for a
            // head hosted on its face; 0 = not known
            public long Link;
            public long Id;
        }

        public class Head
        {
            // Where it goes (OffWall into the room) and the point of the
            // wall behind it, in host XY
            public P At;
            public P OnWall;

            // Which way it throws, a unit vector into the room
            public P Throw;

            public long Link;
            public long Id;
        }

        public class Result
        {
            public List<Head> Heads = new List<Head>();

            // The largest spacing along the wall a head takes, and the depth
            // it throws
            public double AlongFt;
            public double ThrowFt;

            // Share of the room within a head's reach, and the room's area
            // without its holes
            public double Coverage;
            public double FreeAreaFt2;

            // "the long wall", "both long walls", ...
            public string Where = string.Empty;

            // Heads slid off a door, a window, glass or a gap in the wall
            public int Moved;

            // Why there are no heads, or that the other wall could not
            // take them
            public string Note = string.Empty;
        }

        // ==================================================
        // The layout
        // ==================================================

        // The rectangle the room is laid out on: its axes and extents
        private class Frame
        {
            public double Ux, Uy;
            public double U0, U1, V0, V1;

            public P Local(P p)
            {
                return new P(p.X * Ux + p.Y * Uy, -p.X * Uy + p.Y * Ux);
            }

            public P World(double u, double v)
            {
                return new P(u * Ux - v * Uy, u * Uy + v * Ux);
            }
        }

        // One side of the rectangle: k 0 = bottom (V0), 1 = top (V1),
        // 2 = left (U0), 3 = right (U1). Along runs +u or +v; inward is
        // into the room.
        private class Side
        {
            public int K;
            public double Length;
            public double Depth;

            // Intervals along the side where a head may stand, and the
            // edge behind each wall interval
            public List<double[]> Free = new List<double[]>();
            public List<KeyValuePair<double[], Edge>> Walls = new List<KeyValuePair<double[], Edge>>();
        }

        private class Option
        {
            public Side First;
            public Side Second;          // null: one row
            public bool ShiftFirst;      // which row of a pair is staggered
            public List<double> OnFirst;
            public List<double> OnSecond;
            public int Moved;
            public double Along;
            public double Depth;

            public int Count
            {
                get { return OnFirst.Count + (OnSecond == null ? 0 : OnSecond.Count); }
            }
        }

        public static Result Lay(
            List<P> outer,
            List<List<P>> holes,
            List<Edge> edges,
            List<List<P>> openings,
            Limits limits,
            bool otherWall,
            double offWallFt)
        {
            var result = new Result();

            if (outer == null || outer.Count < 3 || limits == null)
            {
                result.Note = "no usable room boundary";
                return result;
            }

            holes = holes ?? new List<List<P>>();
            edges = edges ?? new List<Edge>();
            openings = openings ?? new List<List<P>>();

            Frame frame = MinAreaFrame(outer);

            double rectArea = (frame.U1 - frame.U0) * (frame.V1 - frame.V0);

            if (rectArea <= 1e-9 || Math.Abs(Area(outer)) / rectArea < Rectangular)
            {
                result.Note = "not a rectangle - set it to pendent or place the heads by hand";
                return result;
            }

            List<P> outerLocal = outer.Select(frame.Local).ToList();
            List<List<P>> holesLocal = holes.Select(h => h.Select(frame.Local).ToList()).ToList();

            var sides = new List<Side>();

            for (int k = 0; k < 4; k++)
                sides.Add(MakeSide(k, frame, edges, openings));

            // Every way of laying it: one side, or both sides of a pair
            var options = new List<Option>();
            string why = string.Empty;

            for (int k = 0; k < 4; k++)
            {
                Side side = sides[k];

                if (side.Depth > limits.ThrowFt + 1e-9)
                    continue;

                Option o = Try(side, null, false, side.Depth, limits, frame, offWallFt, outerLocal, holesLocal, ref why);

                if (o != null)
                    options.Add(o);
            }

            foreach (int[] pair in new[] { new[] { 0, 1 }, new[] { 2, 3 } })
            {
                Side a = sides[pair[0]];
                Side b = sides[pair[1]];

                if (a.Depth / 2 > limits.ThrowFt + 1e-9)
                    continue;

                Option o = Try(a, b, false, a.Depth / 2, limits, frame, offWallFt, outerLocal, holesLocal, ref why);

                if (o != null)
                    options.Add(o);
            }

            if (options.Count == 0)
            {
                double across = Math.Min(sides[0].Depth, sides[2].Depth);

                result.Note = across / 2 > limits.ThrowFt + 1e-9
                    ? string.Format(CultureInfo.InvariantCulture,
                        "too deep - {0:0.00} m across, more than two throws of {1:0.00} m; needs pendents too",
                        across / FeetPerMetre, limits.ThrowFt / FeetPerMetre)
                    : (why.Length > 0 ? why : "no layout fits the limits");

                return result;
            }

            // The fewest heads; then the fewest slid; then one row; then
            // the longer wall
            Option best = options
                .OrderBy(o => o.Count)
                .ThenBy(o => o.Moved)
                .ThenBy(o => o.Second == null ? 0 : 1)
                .ThenByDescending(o => o.First.Length)
                .ThenBy(o => o.First.K)
                .First();

            if (otherWall)
            {
                if (best.Second != null)
                {
                    // Both walls already: the other row takes the stagger
                    string unused = string.Empty;

                    Option swapped = Try(best.First, best.Second, true, best.Depth, limits, frame, offWallFt, outerLocal, holesLocal, ref unused);

                    if (swapped != null)
                        best = swapped;
                }
                else
                {
                    Side opposite = sides[best.First.K ^ 1];
                    string whyNot = string.Empty;

                    Option other = opposite.Depth <= limits.ThrowFt + 1e-9
                        ? Try(opposite, null, false, opposite.Depth, limits, frame, offWallFt, outerLocal, holesLocal, ref whyNot)
                        : null;

                    if (other != null)
                        best = other;
                    else
                        result.Note = "the other wall cannot take them" + (whyNot.Length > 0 ? " (" + whyNot + ")" : string.Empty);
                }
            }

            // The heads
            AddHeads(result, best.First, best.OnFirst, frame, offWallFt);

            if (best.Second != null)
                AddHeads(result, best.Second, best.OnSecond, frame, offWallFt);

            result.Moved = best.Moved;
            result.AlongFt = best.Along;
            result.ThrowFt = best.Depth;

            bool longWall = best.First.Length >= sides[best.First.K < 2 ? 2 : 0].Length - 1e-6;
            bool square = Math.Abs(sides[0].Length - sides[2].Length) < 1e-6;

            result.Where = best.Second != null
                ? (square ? "two opposite walls" : longWall ? "both long walls" : "both short walls")
                : (square ? "one wall" : longWall ? "a long wall" : "a short wall");

            // How much of the room the heads reach: across up to the depth
            // each throws, along half the limit either side of each
            Coverage(result, best, frame, limits, outerLocal, holesLocal);

            return result;
        }

        private static Side MakeSide(int k, Frame f, List<Edge> edges, List<List<P>> openings)
        {
            bool horizontal = k < 2;

            var side = new Side
            {
                K = k,
                Length = horizontal ? f.U1 - f.U0 : f.V1 - f.V0,
                Depth = horizontal ? f.V1 - f.V0 : f.U1 - f.U0
            };

            // Where along the side a point is, and how far off its line
            Func<P, double> along = p => horizontal ? p.X - f.U0 : p.Y - f.V0;
            Func<P, double> off = p => horizontal
                ? Math.Abs(p.Y - (k == 0 ? f.V0 : f.V1))
                : Math.Abs(p.X - (k == 2 ? f.U0 : f.U1));

            var walls = new List<double[]>();
            var blocked = new List<double[]>();

            foreach (Edge edge in edges)
            {
                P a = f.Local(edge.A);
                P b = f.Local(edge.B);

                if (off(a) > SideToleranceFt || off(b) > SideToleranceFt)
                    continue;

                double s0 = Math.Min(along(a), along(b));
                double s1 = Math.Max(along(a), along(b));

                if (s1 - s0 < 1e-6)
                    continue;

                var span = new[] { s0, s1 };

                if (edge.Wall)
                {
                    walls.Add(span);
                    side.Walls.Add(new KeyValuePair<double[], Edge>(span, edge));
                }
                else
                {
                    blocked.Add(span);
                }
            }

            foreach (List<P> opening in openings)
            {
                if (opening == null || opening.Count == 0)
                    continue;

                List<P> local = opening.Select(f.Local).ToList();

                if (local.Min(off) > OpeningReachFt)
                    continue;

                blocked.Add(new[]
                {
                    local.Min(along) - OpeningMarginFt,
                    local.Max(along) + OpeningMarginFt
                });
            }

            side.Free = Subtract(Union(walls), Union(blocked));
            side.Free = Clip(side.Free, MinEndFt, side.Length - MinEndFt);

            return side;
        }

        // n heads on one side, or on both of a pair, from the fewest the
        // limits allow up; the first that stands, else null (why says why)
        private static Option Try(
            Side first, Side second, bool shiftFirst, double depth, Limits limits, Frame frame,
            double offWallFt, List<P> outer, List<List<P>> holes, ref string why)
        {
            double w = first.Length;

            // No wall to stand on: more heads will not find one
            if (first.Free.Count == 0 || (second != null && second.Free.Count == 0))
            {
                why = "no wall free of doors, windows and glass for the heads";
                return null;
            }

            // Why the fewest heads did not stand - said if none does
            string firstProblem = null;

            int n0 = Math.Max(1, Math.Max(
                (int)Math.Ceiling(w / limits.AlongFt - 1e-9),
                (int)Math.Ceiling(w * depth / limits.AreaFt2 - 1e-9)));

            for (int n = n0; n <= n0 + 6; n++)
            {
                double s = w / n;

                if (n > 1 && s < MinSpacingFt - 1e-9)
                {
                    why = firstProblem ?? "the heads would be closer than 1.8 m";
                    return null;
                }

                // A pair's staggered row: moved along by up to a quarter of
                // the spacing, as far as the end-wall distance allows
                double shift = Math.Max(0, Math.Min(s / 4, limits.AlongFt / 2 - s / 2));

                int moved1, moved2 = 0;
                List<double> one = Row(first, n, second != null && shiftFirst ? shift : 0, out moved1);
                List<double> two = second == null ? null : Row(second, n, shiftFirst ? 0 : shift, out moved2);

                string problem = Check(first, one, depth, limits, frame, offWallFt, outer, holes)
                                 ?? (second == null ? null : Check(second, two, depth, limits, frame, offWallFt, outer, holes));

                if (problem != null)
                {
                    firstProblem = firstProblem ?? problem;
                    continue;
                }

                return new Option
                {
                    First = first,
                    Second = second,
                    ShiftFirst = shiftFirst,
                    OnFirst = one,
                    OnSecond = two,
                    Moved = moved1 + moved2,
                    Along = Math.Max(Spacing(first, one), second == null ? 0 : Spacing(second, two)),
                    Depth = depth
                };
            }

            why = firstProblem ?? why;
            return null;
        }

        // n heads spread evenly along a side (moved along by shift), each
        // slid to the nearest place a head may stand
        private static List<double> Row(Side side, int n, double shift, out int moved)
        {
            moved = 0;

            double s = side.Length / n;
            var row = new List<double>();

            for (int i = 0; i < n; i++)
            {
                double p = (i + 0.5) * s + shift;
                double q = Nearest(side.Free, p);

                if (Math.Abs(q - p) > 1e-6)
                    moved++;

                row.Add(q);
            }

            row.Sort();

            return row;
        }

        // Why a row does not stand - null if it does
        private static string Check(
            Side side, List<double> row, double depth, Limits limits, Frame frame,
            double offWallFt, List<P> outer, List<List<P>> holes)
        {
            double w = side.Length;

            for (int i = 0; i < row.Count; i++)
            {
                double left = i == 0 ? 2 * row[0] : row[i] - row[i - 1];
                double right = i == row.Count - 1 ? 2 * (w - row[i]) : row[i + 1] - row[i];

                if (i > 0 && left < MinSpacingFt - 1e-9)
                    return "doors or windows push the heads closer than 1.8 m";

                if (Math.Max(left, right) > limits.AlongFt + 1e-9)
                    return "doors or windows push the heads too far apart";

                if (Math.Max(left, right) * depth > limits.AreaFt2 + 1e-6)
                    return "doors or windows leave a head too much to cover";

                P at = Local(side, row[i], offWallFt, frame);

                if (!Inside(outer, holes, at))
                    return "a head would stand outside the room";
            }

            return null;
        }

        // The largest spacing a head of the row takes
        private static double Spacing(Side side, List<double> row)
        {
            double most = 0;

            for (int i = 0; i < row.Count; i++)
            {
                double left = i == 0 ? 2 * row[0] : row[i] - row[i - 1];
                double right = i == row.Count - 1 ? 2 * (side.Length - row[i]) : row[i + 1] - row[i];

                most = Math.Max(most, Math.Max(left, right));
            }

            return most;
        }

        // A head's point in the rectangle's coordinates: along the side,
        // offWall into the room
        private static P Local(Side side, double s, double offWallFt, Frame f)
        {
            switch (side.K)
            {
                case 0: return new P(f.U0 + s, f.V0 + offWallFt);
                case 1: return new P(f.U0 + s, f.V1 - offWallFt);
                case 2: return new P(f.U0 + offWallFt, f.V0 + s);
                default: return new P(f.U1 - offWallFt, f.V0 + s);
            }
        }

        private static P Inward(int k)
        {
            switch (k)
            {
                case 0: return new P(0, 1);
                case 1: return new P(0, -1);
                case 2: return new P(1, 0);
                default: return new P(-1, 0);
            }
        }

        private static void AddHeads(Result result, Side side, List<double> row, Frame f, double offWallFt)
        {
            P inward = Inward(side.K);
            P throwWorld = f.World(inward.X, inward.Y);

            foreach (double s in row)
            {
                P at = Local(side, s, offWallFt, f);
                P on = Local(side, s, 0, f);

                Edge wall = side.Walls
                    .Where(w => s >= w.Key[0] - 1e-6 && s <= w.Key[1] + 1e-6)
                    .Select(w => w.Value)
                    .FirstOrDefault();

                result.Heads.Add(new Head
                {
                    At = f.World(at.X, at.Y),
                    OnWall = f.World(on.X, on.Y),
                    Throw = throwWorld,
                    Link = wall == null ? 0 : wall.Link,
                    Id = wall == null ? 0 : wall.Id
                });
            }
        }

        private static void Coverage(
            Result result, Option best, Frame f, Limits limits, List<P> outer, List<List<P>> holes)
        {
            const int Samples = 40;

            double du = (f.U1 - f.U0) / Samples;
            double dv = (f.V1 - f.V0) / Samples;

            var rows = new List<KeyValuePair<Side, List<double>>>
            {
                new KeyValuePair<Side, List<double>>(best.First, best.OnFirst)
            };

            if (best.Second != null)
                rows.Add(new KeyValuePair<Side, List<double>>(best.Second, best.OnSecond));

            int inside = 0;
            int covered = 0;

            for (int i = 0; i < Samples; i++)
            {
                for (int j = 0; j < Samples; j++)
                {
                    var p = new P(f.U0 + du * (i + 0.5), f.V0 + dv * (j + 0.5));

                    if (!Inside(outer, holes, p))
                        continue;

                    inside++;

                    if (rows.Any(row => Reaches(row.Key.K, row.Value, p, f, limits)))
                        covered++;
                }
            }

            result.FreeAreaFt2 = inside * du * dv;
            result.Coverage = inside == 0 ? 0 : (double)covered / inside;
        }

        // A head of the row within reach of the point: no deeper into the
        // room than the throw, no further along than half the spacing limit
        private static bool Reaches(int k, List<double> row, P p, Frame f, Limits limits)
        {
            double s = k < 2 ? p.X - f.U0 : p.Y - f.V0;
            double depth = k == 0 ? p.Y - f.V0
                         : k == 1 ? f.V1 - p.Y
                         : k == 2 ? p.X - f.U0
                         : f.U1 - p.X;

            if (depth > limits.ThrowFt + 1e-9)
                return false;

            return row.Any(h => Math.Abs(h - s) <= limits.AlongFt / 2 + 1e-9);
        }

        // ==================================================
        // Geometry
        // ==================================================

        // The smallest rectangle round the outline, on one of its edges'
        // directions
        private static Frame MinAreaFrame(List<P> outer)
        {
            Frame best = null;
            double bestArea = double.MaxValue;

            for (int i = 0; i < outer.Count; i++)
            {
                P a = outer[i];
                P b = outer[(i + 1) % outer.Count];

                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);

                if (len < 1e-6)
                    continue;

                var f = new Frame { Ux = dx / len, Uy = dy / len };

                List<P> local = outer.Select(f.Local).ToList();

                f.U0 = local.Min(p => p.X);
                f.U1 = local.Max(p => p.X);
                f.V0 = local.Min(p => p.Y);
                f.V1 = local.Max(p => p.Y);

                double area = (f.U1 - f.U0) * (f.V1 - f.V0);

                if (area < bestArea - 1e-9)
                {
                    best = f;
                    bestArea = area;
                }
            }

            return best ?? new Frame { Ux = 1, Uy = 0 };
        }

        public static double Area(List<P> ring)
        {
            double sum = 0;

            for (int i = 0; i < ring.Count; i++)
            {
                P a = ring[i];
                P b = ring[(i + 1) % ring.Count];

                sum += a.X * b.Y - b.X * a.Y;
            }

            return sum / 2;
        }

        private static bool Inside(List<P> outer, List<List<P>> holes, P p)
        {
            if (!InRing(outer, p))
                return false;

            return !holes.Any(h => h != null && h.Count >= 3 && InRing(h, p));
        }

        private static bool InRing(List<P> ring, P p)
        {
            bool inside = false;

            for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
            {
                if ((ring[i].Y > p.Y) != (ring[j].Y > p.Y) &&
                    p.X < (ring[j].X - ring[i].X) * (p.Y - ring[i].Y) / (ring[j].Y - ring[i].Y) + ring[i].X)
                    inside = !inside;
            }

            return inside;
        }

        // ==================================================
        // Intervals along a side
        // ==================================================

        private static List<double[]> Union(List<double[]> spans)
        {
            var merged = new List<double[]>();

            foreach (double[] s in spans.Where(s => s[1] > s[0]).OrderBy(s => s[0]))
            {
                if (merged.Count > 0 && s[0] <= merged[merged.Count - 1][1] + 1e-6)
                    merged[merged.Count - 1][1] = Math.Max(merged[merged.Count - 1][1], s[1]);
                else
                    merged.Add(new[] { s[0], s[1] });
            }

            return merged;
        }

        private static List<double[]> Subtract(List<double[]> from, List<double[]> take)
        {
            var left = from.Select(s => new[] { s[0], s[1] }).ToList();

            foreach (double[] t in take)
            {
                var next = new List<double[]>();

                foreach (double[] s in left)
                {
                    if (t[1] <= s[0] || t[0] >= s[1])
                    {
                        next.Add(s);
                        continue;
                    }

                    if (t[0] > s[0])
                        next.Add(new[] { s[0], t[0] });

                    if (t[1] < s[1])
                        next.Add(new[] { t[1], s[1] });
                }

                left = next;
            }

            return left;
        }

        private static List<double[]> Clip(List<double[]> spans, double lo, double hi)
        {
            return spans
                .Select(s => new[] { Math.Max(s[0], lo), Math.Min(s[1], hi) })
                .Where(s => s[1] >= s[0])
                .ToList();
        }

        private static double Nearest(List<double[]> spans, double p)
        {
            double best = p;
            double bestDistance = double.MaxValue;

            foreach (double[] s in spans)
            {
                double q = Math.Max(s[0], Math.Min(s[1], p));
                double d = Math.Abs(q - p);

                if (d < bestDistance)
                {
                    best = q;
                    bestDistance = d;
                }
            }

            return best;
        }

        // ==================================================
        // Kept on this PC, beside the interior keyword
        // (SPRINKLERID.SettingsPath)
        // ==================================================

        // sidewall=<family : type> <tab> along m <tab> throw m <tab> area m2
        // <tab> turn <tab> ordinary 1/0 <tab> below mm <tab> off wall mm
        private const string TypeKey = "sidewall=";
        private const string CeilingKey = "sidecombustible=";
        private const string FamilyKey = "sidefamily=";

        public static Settings Load(string type, string path = null)
        {
            foreach (string line in SPRINKLERID.SettingLines(path))
            {
                if (!line.StartsWith(TypeKey, StringComparison.OrdinalIgnoreCase))
                    continue;

                string[] f = line.Substring(TypeKey.Length).Split('\t');

                if (f.Length < 8 || !string.Equals(f[0].Trim(), (type ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase))
                    continue;

                return new Settings
                {
                    AlongM = Number(f[1], 0),
                    ThrowM = Number(f[2], 0),
                    AreaM2 = Number(f[3], 0),
                    Turn = Quarter((int)Number(f[4], 0)),
                    Ordinary = f[5].Trim() == "1",
                    BelowCeilingMm = Number(f[6], 100),
                    OffWallMm = Number(f[7], 100)
                };
            }

            return new Settings();
        }

        public static bool Save(string type, Settings s, string path = null)
        {
            string name = (type ?? string.Empty).Replace('\t', ' ').Trim();

            string line = TypeKey + name + "\t" +
                          Write(s.AlongM) + "\t" + Write(s.ThrowM) + "\t" + Write(s.AreaM2) + "\t" +
                          Quarter(s.Turn).ToString(CultureInfo.InvariantCulture) + "\t" +
                          (s.Ordinary ? "1" : "0") + "\t" +
                          Write(s.BelowCeilingMm) + "\t" + Write(s.OffWallMm);

            return SPRINKLERID.ReplaceSettings(
                path,
                l => l.StartsWith(TypeKey, StringComparison.OrdinalIgnoreCase) &&
                     string.Equals(l.Substring(TypeKey.Length).Split('\t')[0].Trim(), name, StringComparison.OrdinalIgnoreCase),
                new[] { line });
        }

        public static bool LoadCombustible(string path = null)
        {
            return SPRINKLERID.SettingLines(path)
                .Any(l => l.StartsWith(CeilingKey, StringComparison.OrdinalIgnoreCase) && l.Substring(CeilingKey.Length).Trim() == "1");
        }

        public static bool SaveCombustible(bool combustible, string path = null)
        {
            return SPRINKLERID.ReplaceSettings(
                path,
                l => l.StartsWith(CeilingKey, StringComparison.OrdinalIgnoreCase),
                new[] { CeilingKey + (combustible ? "1" : "0") });
        }

        // The sidewall family type last chosen, "" for none
        public static string LoadFamily(string path = null)
        {
            string line = SPRINKLERID.SettingLines(path)
                .FirstOrDefault(l => l.StartsWith(FamilyKey, StringComparison.OrdinalIgnoreCase));

            return line == null ? string.Empty : line.Substring(FamilyKey.Length).Trim();
        }

        public static bool SaveFamily(string type, string path = null)
        {
            return SPRINKLERID.ReplaceSettings(
                path,
                l => l.StartsWith(FamilyKey, StringComparison.OrdinalIgnoreCase),
                new[] { FamilyKey + (type ?? string.Empty).Trim() });
        }

        // The quarter turn nearest to a number of degrees: 0, 90, 180, 270
        public static int Quarter(int degrees)
        {
            int q = (int)Math.Round(degrees / 90.0) * 90 % 360;
            return q < 0 ? q + 360 : q;
        }

        private static double Number(string text, double fallback)
        {
            double value;

            return double.TryParse((text ?? string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value >= 0
                ? value
                : fallback;
        }

        private static string Write(double value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        // What the window says about a family type's limits
        public static string Say(Settings s, bool combustible)
        {
            s = s ?? new Settings();

            string limits = s.Typed
                ? string.Format(CultureInfo.InvariantCulture, "Datasheet: {0} along, {1} throw, {2}",
                    s.AlongM > 0 ? s.AlongM.ToString("0.0#", CultureInfo.InvariantCulture) + " m" : "NFPA",
                    s.ThrowM > 0 ? s.ThrowM.ToString("0.0#", CultureInfo.InvariantCulture) + " m" : "NFPA",
                    s.AreaM2 > 0 ? s.AreaM2.ToString("0.#", CultureInfo.InvariantCulture) + " m2" : "NFPA area")
                : "NFPA 13 standard sidewall";

            return limits +
                   (s.Ordinary ? ", ordinary hazard too" : string.Empty) +
                   (combustible ? ", combustible ceiling" : string.Empty) +
                   (Quarter(s.Turn) != 0 ? ", turned " + Quarter(s.Turn) + "°" : string.Empty);
        }
    }
}
