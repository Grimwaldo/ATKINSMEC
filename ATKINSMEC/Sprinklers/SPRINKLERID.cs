using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace ATKINSMEC
{
    // INTERIOR (ID) ROOMS INSIDE ARCH ROOMS, AND THE CLEAR HEIGHT - at the
    // user's request (2026-12-15): "use the redundant room method that was
    // used in the autovent to link the ID rooms that are found inside the
    // ARCH rooms, from the ceiling inside ID room or the arch room the
    // addin should determine the clear height from the finishing floor to
    // the ceiling". Asked first, and agreed (all four):
    //
    //   1. ARCH ROOMS PART-COVERED. An ARCH room holding ID rooms drops out
    //      and its ID rooms are listed instead - but where they cover less
    //      than 95 % of it (a corridor or store the ID designer did not
    //      draw as a room), it stays listed, UNCHECKED, with a note: a gap
    //      would otherwise get no heads at all.
    //   2. ID ROOMS IN NO ARCH ROOM are listed only when the ID model itself
    //      is ticked (AUTOVENT drops them).
    //   3. THE FINISHED FLOOR is the top of the floor finish under the room
    //      (ID model first, then ARCH) within 300 mm of the room's floor;
    //      none modelled - the higher of the ID and ARCH room floors.
    //   4. THE CEILING is the real underside of a ceiling AT the room's
    //      point, not its bounding box (an L-shaped false ceiling's box
    //      covers rooms it is not over); ID model first, then ARCH.
    //
    // AUTOVENT's method (VENTAPARTMENTS): ID models are named by keyword
    // (VENTINTERIOR.Named, default "IND, ID") and searched on every floor
    // whether ticked or not; each ID room is asked of every ticked ARCH
    // model at its point and higher up (GetRoomAtPoint), and joins only an
    // ARCH room on the SAME storey of this model (VENTLEVELMAP.StoreyOf).
    //
    // This half decides; SPRINKLERPLAN asks the model. Revit-free - tested
    // in tests\sprinklerruletest. Lengths are feet, Revit's internal unit.
    public static class SPRINKLERID
    {
        public const string DefaultKeyword = "IND, ID";

        // Less than this share of an ARCH room inside ID rooms: the ARCH
        // room stays listed, unchecked
        public const double Covered = 0.95;

        // How far from the room's floor a floor finish may be: 300 mm
        public const double FinishWindow = 0.3 / 0.3048;

        // A ceiling must be this far above the finished floor, and may be
        // this far above the room's top: 150 mm, as before
        public const double CeilingTolerance = 0.5;

        // ==================================================
        // Which models are interior
        // ==================================================

        // An interior model by its name - AUTOVENT's rule, a keyword a WORD
        // of the label ("ID" finds ID-001220, never GRID). NO KEYWORD = NO
        // interior models here (VENTINTERIOR.Named would take every one).
        public static bool IsInterior(string label, string keyword)
        {
            if (Off(keyword))
                return false;

            return VENTINTERIOR.Named(label, keyword);
        }

        // A blank keyword (or only commas) = no interior models: the window
        // lists every room of the ticked models as before
        public static bool Off(string keyword)
        {
            return string.IsNullOrWhiteSpace((keyword ?? string.Empty).Replace(",", " ").Replace(";", " "));
        }

        // ==================================================
        // 1. An ARCH room and the ID rooms inside it
        // ==================================================

        // How much of the ARCH room the ID rooms in it cover, 0..1 - never
        // more than all of it (an ID room may stick out of it)
        public static double Cover(double archArea, IEnumerable<double> idAreas)
        {
            if (archArea <= 0)
                return 1;

            double sum = (idAreas ?? Enumerable.Empty<double>()).Where(a => a > 0).Sum();

            return Math.Min(1, sum / archArea);
        }

        public static bool PartlyCovered(double cover)
        {
            return cover < Covered;
        }

        // ==================================================
        // 3. The finished floor
        // ==================================================

        // The floor height measured from: the room's own floor, or for an
        // ID room inside an ARCH room the HIGHER of the two - an ID model
        // drawn from the slab starts lower than the ARCH FFL
        public static double BaseFloor(double roomFloor, double? archRoomFloor)
        {
            return archRoomFloor.HasValue ? Math.Max(roomFloor, archRoomFloor.Value) : roomFloor;
        }

        // The top of the floor finish under the room: the highest top within
        // FinishWindow of the base, from the ID model's floors first, then the
        // ARCH model's; none - the base. from: "ID floor", "ARCH floor",
        // "room floor".
        public static double FinishedFloor(
            double baseFloor, IEnumerable<double> idTops, IEnumerable<double> archTops, out string from)
        {
            double top;

            if (Highest(baseFloor, idTops, out top))
            {
                from = "ID floor";
                return top;
            }

            if (Highest(baseFloor, archTops, out top))
            {
                from = "ARCH floor";
                return top;
            }

            from = "room floor";
            return baseFloor;
        }

        private static bool Highest(double baseFloor, IEnumerable<double> tops, out double top)
        {
            top = double.NegativeInfinity;

            foreach (double z in tops ?? Enumerable.Empty<double>())
            {
                if (z < baseFloor - FinishWindow - 1e-9 || z > baseFloor + FinishWindow + 1e-9)
                    continue;

                if (z > top)
                    top = z;
            }

            return !double.IsNegativeInfinity(top);
        }

        // ==================================================
        // 4. The ceiling
        // ==================================================

        // The ceiling the heads go under: the LOWEST underside above the
        // finished floor (by more than the tolerance) and not above the
        // room's top (by more than it) - from the ID model's ceilings first,
        // then the ARCH model's. None: NaN. from: "ID ceiling", "ARCH
        // ceiling", "".
        public static double Ceiling(
            double finishedFloor, double roomTop,
            IEnumerable<double> idUndersides, IEnumerable<double> archUndersides, out string from)
        {
            double under;

            if (Lowest(finishedFloor, roomTop, idUndersides, out under))
            {
                from = "ID ceiling";
                return under;
            }

            if (Lowest(finishedFloor, roomTop, archUndersides, out under))
            {
                from = "ARCH ceiling";
                return under;
            }

            from = string.Empty;
            return double.NaN;
        }

        private static bool Lowest(double floor, double top, IEnumerable<double> undersides, out double under)
        {
            under = double.PositiveInfinity;

            foreach (double z in undersides ?? Enumerable.Empty<double>())
            {
                if (z <= floor + CeilingTolerance)
                    continue;

                if (z > top + CeilingTolerance)
                    continue;

                if (z < under)
                    under = z;
            }

            return !double.IsPositiveInfinity(under);
        }

        // ==================================================
        // A ceiling's underside or a floor's top, as faces
        // ==================================================

        // One planar face of a ceiling (facing down) or a floor (facing up),
        // in its own model's coordinates: its outline as XY loops (holes
        // too), and its plane, so the height AT a point is known - a sloped
        // face too. Read once per model (SPRINKLERPLAN), asked per room.
        public class Surface
        {
            public List<List<double[]>> Loops = new List<List<double[]>>();

            // A point on the plane and its normal
            public double OX, OY, OZ;
            public double NX, NY, NZ = 1;

            public double MinX = double.MaxValue, MinY = double.MaxValue;
            public double MaxX = double.MinValue, MaxY = double.MinValue;

            // A ceiling with no planar face read: its box only, as before
            // (UnderZ = the box's bottom), and Covers by the box
            public bool BoxOnly;

            public void Add(List<double[]> loop)
            {
                if (loop == null || loop.Count < 3)
                    return;

                Loops.Add(loop);

                foreach (double[] p in loop)
                {
                    MinX = Math.Min(MinX, p[0]);
                    MaxX = Math.Max(MaxX, p[0]);
                    MinY = Math.Min(MinY, p[1]);
                    MaxY = Math.Max(MaxY, p[1]);
                }
            }

            // Inside the outline, holes out - the even-odd rule over every
            // loop. A box-only surface: inside its box, 30 mm grown, as the
            // bounding-box test was.
            public bool Covers(double x, double y)
            {
                const double Grow = 0.1;

                if (x < MinX - Grow || x > MaxX + Grow || y < MinY - Grow || y > MaxY + Grow)
                    return false;

                if (BoxOnly)
                    return true;

                bool inside = false;

                foreach (List<double[]> loop in Loops)
                {
                    for (int i = 0, j = loop.Count - 1; i < loop.Count; j = i++)
                    {
                        double xi = loop[i][0], yi = loop[i][1];
                        double xj = loop[j][0], yj = loop[j][1];

                        if ((yi > y) != (yj > y) &&
                            x < (xj - xi) * (y - yi) / (yj - yi) + xi)
                            inside = !inside;
                    }
                }

                return inside;
            }

            // The plane's height at (x, y)
            public double ZAt(double x, double y)
            {
                if (BoxOnly || Math.Abs(NZ) < 1e-9)
                    return OZ;

                return OZ - (NX * (x - OX) + NY * (y - OY)) / NZ;
            }
        }

        // The heights of the surfaces over or under (x, y)
        public static List<double> HeightsAt(IEnumerable<Surface> surfaces, double x, double y)
        {
            var heights = new List<double>();

            foreach (Surface s in surfaces ?? Enumerable.Empty<Surface>())
            {
                if (s != null && s.Covers(x, y))
                    heights.Add(s.ZAt(x, y));
            }

            return heights;
        }

        // ==================================================
        // The keyword, kept on this PC
        // ==================================================

        public static string SettingsPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "ATKINSMEC", "sprinkler_settings.txt");
            }
        }

        // interior=<keyword>; no file or no line - the default. An empty
        // keyword is kept: the user switched the pairing off.
        public static string LoadKeyword(string path = null)
        {
            foreach (string raw in SettingLines(path))
            {
                string line = raw.Trim();

                if (line.StartsWith("interior=", StringComparison.OrdinalIgnoreCase))
                    return line.Substring("interior=".Length).Trim();
            }

            return DefaultKeyword;
        }

        public static bool SaveKeyword(string keyword, string path = null)
        {
            return ReplaceSettings(
                path,
                l => l.StartsWith("interior=", StringComparison.OrdinalIgnoreCase),
                new[] { "interior=" + (keyword ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim() });
        }

        // THE FILE'S LINES - shared with SPRINKLERSIDEWALL's sidewall lines,
        // so a save rewrites only its own: none, or unreadable, = no lines
        public static List<string> SettingLines(string path = null)
        {
            try
            {
                path = path ?? SettingsPath;

                if (File.Exists(path))
                    return File.ReadAllLines(path).Select(l => l.TrimEnd('\r')).ToList();
            }
            catch
            {
                // none, then
            }

            return new List<string>();
        }

        // Every line drop() picks taken out, the new ones added, the rest
        // kept as they were
        public static bool ReplaceSettings(string path, Func<string, bool> drop, IEnumerable<string> add)
        {
            try
            {
                path = path ?? SettingsPath;

                List<string> lines = SettingLines(path)
                    .Where(l => !l.StartsWith("#", StringComparison.Ordinal) && l.Trim().Length > 0 && !drop(l.Trim()))
                    .ToList();

                lines.AddRange(add ?? Enumerable.Empty<string>());

                Directory.CreateDirectory(Path.GetDirectoryName(path));

                File.WriteAllText(
                    path,
                    "# ATKINSMEC SPRINKLERS\n" + string.Join("\n", lines) + "\n",
                    new UTF8Encoding(false));

                return true;
            }
            catch
            {
                return false;
            }
        }

        // ==================================================
        // Words for the window
        // ==================================================

        public static string Metres(double feet)
        {
            return (feet * 0.3048).ToString("0.00", CultureInfo.InvariantCulture) + " m";
        }
    }
}
