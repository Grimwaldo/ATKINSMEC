using System;
using System.Collections.Generic;
using System.Globalization;

namespace ATKINSMEC
{
    // THE 3D WINDOW'S MODEL (user, 2026-12-21: "a UI interface that shows
    // the equipments or pipe accessories selected that are about to be
    // changed in a 3d viewer (not a revit 3d view) and the user can select
    // the pipe accessory or the equipment and select from the list that is
    // attached next to the 3d viewer in the same window the family type";
    // then "each item gets its own type yes").
    //
    // Revit-free AND WPF-free, so tests/equiptest checks it on any
    // machine: the shapes, the picked items and their types, what the
    // plan colours, and the camera's arithmetic. EQUIPVIEW draws it;
    // EQUIPGEOMETRY reads it from the model.

    // One element's triangles, in model coordinates (feet)
    public class EQUIPMESH
    {
        public long Id;

        public string Name = string.Empty;

        // x, y, z, x, y, z ...
        public List<double> Points = new List<double>();

        // Three point indices a triangle
        public List<int> Triangles = new List<int>();

        public int PointCount
        {
            get { return Points.Count / 3; }
        }

        public int TriangleCount
        {
            get { return Triangles.Count / 3; }
        }

        public bool Empty
        {
            get { return Triangles.Count == 0; }
        }

        public int Point(double x, double y, double z)
        {
            Points.Add(x);
            Points.Add(y);
            Points.Add(z);

            return PointCount - 1;
        }

        public void Triangle(int a, int b, int c)
        {
            Triangles.Add(a);
            Triangles.Add(b);
            Triangles.Add(c);
        }

        // min x, y, z, max x, y, z; null when empty
        public double[] Bounds()
        {
            if (Points.Count < 3)
                return null;

            var box = new[]
            {
                double.MaxValue, double.MaxValue, double.MaxValue,
                double.MinValue, double.MinValue, double.MinValue
            };

            for (int i = 0; i + 2 < Points.Count; i += 3)
            {
                for (int k = 0; k < 3; k++)
                {
                    box[k] = Math.Min(box[k], Points[i + k]);
                    box[k + 3] = Math.Max(box[k + 3], Points[i + k]);
                }
            }

            return box;
        }

        public static double[] Union(double[] a, double[] b)
        {
            if (a == null)
                return b == null ? null : (double[])b.Clone();

            if (b == null)
                return (double[])a.Clone();

            return new[]
            {
                Math.Min(a[0], b[0]), Math.Min(a[1], b[1]), Math.Min(a[2], b[2]),
                Math.Max(a[3], b[3]), Math.Max(a[4], b[4]), Math.Max(a[5], b[5])
            };
        }
    }

    // What a piece is in the plan, and so its colour
    public enum EQUIPROLE
    {
        // Drawn for where things are: grey
        Around = 0,

        // Picked, to change type
        Picked,

        // Follows the new size: a pipe, a duct, a fitting
        Resized,

        // Another accessory met on the way that goes to its own family's
        // type of the size
        Swapped,

        // Where the resize stops
        Stop,

        // Picked, but its line will NOT be changed (said why)
        Refused
    }

    // One picked unit or accessory
    public class EQUIPITEM
    {
        public long Id;

        public string Name = string.Empty;

        public long FamilyId;

        public string Family = string.Empty;

        // The type it has now
        public long TypeId;

        public string TypeName = string.Empty;

        // The type chosen for it in the window; 0 = left as it is
        public long Chosen;

        public bool Changing
        {
            get { return Chosen != 0 && Chosen != TypeId; }
        }
    }

    // One type it can be changed to
    public class EQUIPCHOICE
    {
        public long Id;

        public long FamilyId;

        public string Family = string.Empty;

        public string Name = string.Empty;

        // "300 mm" for a pipe accessory, empty for equipment
        public string Size = string.Empty;

        public string Label(bool withFamily)
        {
            return withFamily && Family.Length > 0 ? Family + " : " + Name : Name;
        }
    }

    // What the choices made so far would do: worked out by the command
    // (reads only) each time a type is chosen
    public class EQUIPPREVIEW
    {
        // One line: "3 accessories, 12 pipes and 4 fittings to 300 mm"
        public string Headline = string.Empty;

        // A line per stretch of pipework or per unit: where it stops,
        // what is not changed and why
        public List<string> Lines = new List<string>();

        // Every element the plan colours; anything else drawn is grey
        public Dictionary<long, EQUIPROLE> Roles = new Dictionary<long, EQUIPROLE>();

        // Shapes of elements the plan reaches that were not drawn yet
        public List<EQUIPMESH> More = new List<EQUIPMESH>();

        // Something would change: OK may be pressed
        public bool CanRun;

        // Reading failed: said in red, nothing changes
        public string Trouble = string.Empty;

        public void Set(long id, EQUIPROLE role)
        {
            EQUIPROLE had;

            // A picked or refused item keeps that look over anything a walk
            // says of it; a stop never hides a change
            if (Roles.TryGetValue(id, out had) && Rank(had) >= Rank(role))
                return;

            Roles[id] = role;
        }

        private static int Rank(EQUIPROLE role)
        {
            switch (role)
            {
                case EQUIPROLE.Refused:
                    return 5;
                case EQUIPROLE.Picked:
                    return 4;
                case EQUIPROLE.Swapped:
                    return 3;
                case EQUIPROLE.Resized:
                    return 2;
                case EQUIPROLE.Stop:
                    return 1;
                default:
                    return 0;
            }
        }
    }

    // Picking types for the picked items: each item its own type, of its
    // own family only
    public static class EQUIPCHOOSE
    {
        // The types the selected items can take: every family among them,
        // family by family. Empty selection = none.
        public static List<EQUIPCHOICE> Offered(
            IEnumerable<EQUIPITEM> selected, IEnumerable<EQUIPCHOICE> all)
        {
            var families = new HashSet<long>();

            if (selected != null)
            {
                foreach (EQUIPITEM item in selected)
                    families.Add(item.FamilyId);
            }

            var offered = new List<EQUIPCHOICE>();

            if (all == null)
                return offered;

            foreach (EQUIPCHOICE choice in all)
            {
                if (families.Contains(choice.FamilyId))
                    offered.Add(choice);
            }

            offered.Sort(delegate (EQUIPCHOICE a, EQUIPCHOICE b)
            {
                int byFamily = string.Compare(a.Family, b.Family, StringComparison.OrdinalIgnoreCase);

                if (byFamily != 0)
                    return byFamily;

                // Sizes in size order where there are sizes: 250 before 1000
                int bySize = SizeOf(a).CompareTo(SizeOf(b));

                return bySize != 0
                    ? bySize
                    : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            return offered;
        }

        // The choice goes to every selected item OF ITS FAMILY; null puts
        // them all back as they are. How many items it changed.
        public static int Apply(IEnumerable<EQUIPITEM> selected, EQUIPCHOICE choice)
        {
            int changed = 0;

            if (selected == null)
                return 0;

            foreach (EQUIPITEM item in selected)
            {
                long now;

                if (choice == null)
                    now = 0;
                else if (choice.FamilyId == item.FamilyId)
                    now = choice.Id == item.TypeId ? 0 : choice.Id;
                else
                    continue;

                if (item.Chosen != now)
                {
                    item.Chosen = now;
                    changed++;
                }
            }

            return changed;
        }

        // The type the selected items are going to, when it is one type for
        // all of them: 0 = all left as they are, -1 = a mixture or nothing
        // selected
        public static long Common(IEnumerable<EQUIPITEM> selected)
        {
            long common = -1;
            bool first = true;

            if (selected == null)
                return -1;

            foreach (EQUIPITEM item in selected)
            {
                long now = item.Changing ? item.Chosen : 0;

                if (first)
                {
                    common = now;
                    first = false;
                }
                else if (common != now)
                    return -1;
            }

            return common;
        }

        // Every item to change, and its new type
        public static Dictionary<long, long> Wanted(IEnumerable<EQUIPITEM> items)
        {
            var wanted = new Dictionary<long, long>();

            if (items == null)
                return wanted;

            foreach (EQUIPITEM item in items)
            {
                if (item.Changing)
                    wanted[item.Id] = item.Chosen;
            }

            return wanted;
        }

        // "CW-10  ->  CW-12" or "CW-10" for the item list
        public static string TypeLine(EQUIPITEM item, IEnumerable<EQUIPCHOICE> all)
        {
            if (item == null)
                return string.Empty;

            if (!item.Changing)
                return item.TypeName;

            EQUIPCHOICE choice = Find(all, item.Chosen);

            return item.TypeName + "  \u2192  " + (choice == null ? "?" : choice.Name);
        }

        public static EQUIPCHOICE Find(IEnumerable<EQUIPCHOICE> all, long id)
        {
            if (all == null)
                return null;

            foreach (EQUIPCHOICE choice in all)
            {
                if (choice.Id == id)
                    return choice;
            }

            return null;
        }

        // The number in "300 mm"; a type with no size goes last
        private static double SizeOf(EQUIPCHOICE choice)
        {
            if (choice == null || string.IsNullOrEmpty(choice.Size))
                return double.MaxValue;

            string text = choice.Size.Trim();

            int space = text.IndexOf(' ');

            if (space > 0)
                text = text.Substring(0, space);

            double size;

            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out size)
                ? size
                : double.MaxValue;
        }
    }

    // Shapes built rather than read: pipes and ducts are drawn from their
    // line and size (fast, and their Coarse geometry is a single line)
    public static class EQUIPSHAPES
    {
        // A cylinder from a to b. Its sides share points, so it shades
        // round; its two ends have their own, so they shade flat. An end
        // joined to something is left OPEN (second render: a pipe's end
        // disc lies exactly on the fitting's face, and seen through, the
        // two blended into a pale disc with spokes).
        public static void Cylinder(EQUIPMESH mesh, double[] a, double[] b, double radius, int sides,
            bool capA = true, bool capB = true)
        {
            double[] axis = Minus(b, a);

            if (Length(axis) < 1e-9 || radius <= 0)
                return;

            sides = Math.Max(3, sides);

            double[] u, v;

            Across(axis, out u, out v);

            var bottom = new int[sides];
            var top = new int[sides];

            for (int i = 0; i < sides; i++)
            {
                double angle = 2 * Math.PI * i / sides;

                double c = Math.Cos(angle) * radius;
                double s = Math.Sin(angle) * radius;

                bottom[i] = mesh.Point(a[0] + u[0] * c + v[0] * s, a[1] + u[1] * c + v[1] * s, a[2] + u[2] * c + v[2] * s);
                top[i] = mesh.Point(b[0] + u[0] * c + v[0] * s, b[1] + u[1] * c + v[1] * s, b[2] + u[2] * c + v[2] * s);
            }

            for (int i = 0; i < sides; i++)
            {
                int j = (i + 1) % sides;

                mesh.Triangle(bottom[i], bottom[j], top[j]);
                mesh.Triangle(bottom[i], top[j], top[i]);
            }

            if (capA)
                Cap(mesh, a, u, v, radius, sides, true);

            if (capB)
                Cap(mesh, b, u, v, radius, sides, false);
        }

        private static void Cap(EQUIPMESH mesh, double[] at, double[] u, double[] v, double radius, int sides, bool flip)
        {
            int centre = mesh.Point(at[0], at[1], at[2]);

            var rim = new int[sides];

            for (int i = 0; i < sides; i++)
            {
                double angle = 2 * Math.PI * i / sides;

                double c = Math.Cos(angle) * radius;
                double s = Math.Sin(angle) * radius;

                rim[i] = mesh.Point(at[0] + u[0] * c + v[0] * s, at[1] + u[1] * c + v[1] * s, at[2] + u[2] * c + v[2] * s);
            }

            for (int i = 0; i < sides; i++)
            {
                int j = (i + 1) % sides;

                if (flip)
                    mesh.Triangle(centre, rim[j], rim[i]);
                else
                    mesh.Triangle(centre, rim[i], rim[j]);
            }
        }

        // A box on the line a to b, width along "across", height square to
        // both: a rectangular duct. Each face has its own points, so it
        // shades flat. An end joined to something is left open, as a
        // cylinder's.
        public static void Along(EQUIPMESH mesh, double[] a, double[] b, double[] across, double width, double height,
            bool capA = true, bool capB = true)
        {
            double[] axis = Minus(b, a);

            if (Length(axis) < 1e-9 || width <= 0 || height <= 0)
                return;

            double[] w = across == null ? null : Unit(across);

            // Square to the axis; when it is not given, or lies along the
            // axis, the width is level
            if (w != null)
                w = Unit(Minus(w, Scale(Unit(axis), Dot(w, Unit(axis)))));

            if (w == null || Length(w) < 1e-6)
            {
                double[] u, v;

                Across(axis, out u, out v);

                w = u;
            }

            double[] h = Unit(Cross(Unit(axis), w));

            double[] hw = Scale(w, width / 2);
            double[] hh = Scale(h, height / 2);

            var corners = new double[8][];

            for (int end = 0; end < 2; end++)
            {
                double[] o = end == 0 ? a : b;

                corners[end * 4 + 0] = Plus(Plus(o, Scale(hw, -1)), Scale(hh, -1));
                corners[end * 4 + 1] = Plus(Plus(o, hw), Scale(hh, -1));
                corners[end * 4 + 2] = Plus(Plus(o, hw), hh);
                corners[end * 4 + 3] = Plus(Plus(o, Scale(hw, -1)), hh);
            }

            Hexahedron(mesh, corners, capA, capB);
        }

        // An axis-aligned box: what an element with no shape to read is
        // drawn as
        public static void Box(EQUIPMESH mesh, double[] min, double[] max)
        {
            var corners = new double[8][];

            corners[0] = new[] { min[0], min[1], min[2] };
            corners[1] = new[] { max[0], min[1], min[2] };
            corners[2] = new[] { max[0], max[1], min[2] };
            corners[3] = new[] { min[0], max[1], min[2] };
            corners[4] = new[] { min[0], min[1], max[2] };
            corners[5] = new[] { max[0], min[1], max[2] };
            corners[6] = new[] { max[0], max[1], max[2] };
            corners[7] = new[] { min[0], max[1], max[2] };

            Hexahedron(mesh, corners);
        }

        // Six faces of four corners: 0-3 one end, 4-7 the other, same order
        // c[0..3] round one end, c[4..7] round the other
        private static void Hexahedron(EQUIPMESH mesh, double[][] c, bool endA = true, bool endB = true)
        {
            if (endA)
                Quad(mesh, c[0], c[3], c[2], c[1]);

            if (endB)
                Quad(mesh, c[4], c[5], c[6], c[7]);

            Quad(mesh, c[0], c[1], c[5], c[4]);
            Quad(mesh, c[1], c[2], c[6], c[5]);
            Quad(mesh, c[2], c[3], c[7], c[6]);
            Quad(mesh, c[3], c[0], c[4], c[7]);
        }

        private static void Quad(EQUIPMESH mesh, double[] a, double[] b, double[] c, double[] d)
        {
            int ia = mesh.Point(a[0], a[1], a[2]);
            int ib = mesh.Point(b[0], b[1], b[2]);
            int ic = mesh.Point(c[0], c[1], c[2]);
            int id = mesh.Point(d[0], d[1], d[2]);

            mesh.Triangle(ia, ib, ic);
            mesh.Triangle(ia, ic, id);
        }

        // Two unit vectors square to the axis and to each other; u is level
        // unless the axis is upright
        public static void Across(double[] axis, out double[] u, out double[] v)
        {
            double[] n = Unit(axis);

            double[] up = Math.Abs(n[2]) > 0.99 ? new double[] { 1, 0, 0 } : new double[] { 0, 0, 1 };

            u = Unit(Cross(up, n));
            v = Unit(Cross(n, u));
        }

        public static double[] Minus(double[] a, double[] b)
        {
            return new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };
        }

        public static double[] Plus(double[] a, double[] b)
        {
            return new[] { a[0] + b[0], a[1] + b[1], a[2] + b[2] };
        }

        public static double[] Scale(double[] a, double k)
        {
            return new[] { a[0] * k, a[1] * k, a[2] * k };
        }

        public static double Dot(double[] a, double[] b)
        {
            return a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        }

        public static double[] Cross(double[] a, double[] b)
        {
            return new[]
            {
                a[1] * b[2] - a[2] * b[1],
                a[2] * b[0] - a[0] * b[2],
                a[0] * b[1] - a[1] * b[0]
            };
        }

        public static double Length(double[] a)
        {
            return Math.Sqrt(Dot(a, a));
        }

        public static double[] Unit(double[] a)
        {
            double length = Length(a);

            return length < 1e-12 ? new double[] { 0, 0, 0 } : Scale(a, 1 / length);
        }
    }

    // The viewer's camera: it orbits a point. Model coordinates, Z up.
    //
    // Revit's way with the mouse (user's habit): the wheel zooms where the
    // cursor is, the wheel held down pans, Shift + wheel held down orbits.
    // A left drag orbits too and the right button pans, for a laptop pad.
    public class EQUIPCAMERA
    {
        // What it looks at and orbits
        public double[] Target = { 0, 0, 0 };

        // From the target, feet
        public double Distance = 50;

        // Degrees. Yaw = which way it looks, round from +X; pitch = how far
        // down it looks.
        public double Yaw = 45;
        public double Pitch = 30;

        // Degrees, ACROSS the view - WPF's PerspectiveCamera.FieldOfView is
        // the horizontal one
        public double FieldOfView = 45;

        public const double Nearest = 0.3;

        public const double DegreesPerPixel = 0.4;

        // The way it looks, a unit vector
        public double[] Look()
        {
            double yaw = Yaw * Math.PI / 180;
            double pitch = Pitch * Math.PI / 180;

            return new[]
            {
                Math.Cos(pitch) * Math.Cos(yaw),
                Math.Cos(pitch) * Math.Sin(yaw),
                -Math.Sin(pitch)
            };
        }

        public double[] Position()
        {
            return EQUIPSHAPES.Minus(Target, EQUIPSHAPES.Scale(Look(), Distance));
        }

        // Screen right, in the model
        public double[] Right()
        {
            double yaw = Yaw * Math.PI / 180;

            return new[] { Math.Sin(yaw), -Math.Cos(yaw), 0 };
        }

        // Screen up, in the model
        public double[] Up()
        {
            return EQUIPSHAPES.Unit(EQUIPSHAPES.Cross(Right(), Look()));
        }

        // The half-angle up and down, for a view this wide to this high
        public double HalfHeightAngle(double aspect)
        {
            double halfWidth = FieldOfView * Math.PI / 360;

            if (aspect <= 0)
                aspect = 1;

            return Math.Atan(Math.Tan(halfWidth) / aspect);
        }

        // All of it in view, looking the way it looks now, as tight as its
        // eight corners allow (a sphere round the box left a third of the
        // view empty), with a little room round the edge
        public void Fit(double[] bounds, double aspect)
        {
            if (bounds == null)
                return;

            Target = new[]
            {
                (bounds[0] + bounds[3]) / 2,
                (bounds[1] + bounds[4]) / 2,
                (bounds[2] + bounds[5]) / 2
            };

            double across = Math.Tan(FieldOfView * Math.PI / 360);
            double upDown = Math.Tan(HalfHeightAngle(aspect));

            double[] right = Right();
            double[] up = Up();
            double[] look = Look();

            double distance = 1.0;

            for (int corner = 0; corner < 8; corner++)
            {
                double[] p =
                {
                    ((corner & 1) == 0 ? bounds[0] : bounds[3]) - Target[0],
                    ((corner & 2) == 0 ? bounds[1] : bounds[4]) - Target[1],
                    ((corner & 4) == 0 ? bounds[2] : bounds[5]) - Target[2]
                };

                double x = Math.Abs(EQUIPSHAPES.Dot(p, right));
                double y = Math.Abs(EQUIPSHAPES.Dot(p, up));
                double z = EQUIPSHAPES.Dot(p, look);

                // In view when |x| <= (distance + z) tan(across) and the
                // same up and down
                distance = Math.Max(distance, x / across - z);
                distance = Math.Max(distance, y / upDown - z);
            }

            Distance = distance * Margin;
        }

        // Room round the edge of a fit
        public const double Margin = 1.08;

        // Every point in view, as tight as the POINTS allow (second render:
        // the eight corners of a long header's box, seen from a corner, stand
        // well clear of the pipes, and the model filled 65 % of the view).
        // Points are x, y, z after one another. The target moves to the
        // middle of what the screen shows, worked out twice: in perspective
        // the near end looks bigger.
        public void Fit(IList<double> points, double aspect)
        {
            if (points == null || points.Count < 3)
                return;

            double[] right = Right();
            double[] up = Up();
            double[] look = Look();

            double across = Math.Tan(FieldOfView * Math.PI / 360);
            double upDown = Math.Tan(HalfHeightAngle(aspect));

            // First guess: the middle of their box
            var low = new[] { double.MaxValue, double.MaxValue, double.MaxValue };
            var high = new[] { double.MinValue, double.MinValue, double.MinValue };

            for (int i = 0; i + 2 < points.Count; i += 3)
            {
                for (int k = 0; k < 3; k++)
                {
                    low[k] = Math.Min(low[k], points[i + k]);
                    high[k] = Math.Max(high[k], points[i + k]);
                }
            }

            Target = new[] { (low[0] + high[0]) / 2, (low[1] + high[1]) / 2, (low[2] + high[2]) / 2 };

            double distance = Reach(points, right, up, look, across, upDown);

            for (int pass = 0; pass < 2; pass++)
            {
                // Where they fall on screen from there, -1..1 at the edges
                double left = double.MaxValue, rightMost = double.MinValue;
                double bottom = double.MaxValue, top = double.MinValue;

                for (int i = 0; i + 2 < points.Count; i += 3)
                {
                    double[] p = { points[i] - Target[0], points[i + 1] - Target[1], points[i + 2] - Target[2] };

                    double depth = distance + EQUIPSHAPES.Dot(p, look);

                    if (depth <= 1e-9)
                        continue;

                    double sx = EQUIPSHAPES.Dot(p, right) / (depth * across);
                    double sy = EQUIPSHAPES.Dot(p, up) / (depth * upDown);

                    left = Math.Min(left, sx);
                    rightMost = Math.Max(rightMost, sx);
                    bottom = Math.Min(bottom, sy);
                    top = Math.Max(top, sy);
                }

                if (left > rightMost)
                    break;

                // Slide the target (at its own depth) to the middle of that
                double shiftX = (left + rightMost) / 2 * distance * across;
                double shiftY = (bottom + top) / 2 * distance * upDown;

                Target = EQUIPSHAPES.Plus(Target,
                    EQUIPSHAPES.Plus(EQUIPSHAPES.Scale(right, shiftX), EQUIPSHAPES.Scale(up, shiftY)));

                distance = Reach(points, right, up, look, across, upDown);
            }

            Distance = distance * Margin;
        }

        // How far back the camera must stand for every point to be in view
        private double Reach(IList<double> points, double[] right, double[] up, double[] look,
            double across, double upDown)
        {
            double distance = 1.0;

            for (int i = 0; i + 2 < points.Count; i += 3)
            {
                double[] p = { points[i] - Target[0], points[i + 1] - Target[1], points[i + 2] - Target[2] };

                double x = Math.Abs(EQUIPSHAPES.Dot(p, right));
                double y = Math.Abs(EQUIPSHAPES.Dot(p, up));
                double z = EQUIPSHAPES.Dot(p, look);

                distance = Math.Max(distance, x / across - z);
                distance = Math.Max(distance, y / upDown - z);
            }

            return distance;
        }

        // Where a model point lands on screen, -1..1 across and up (0, 0 =
        // the middle); false when it is behind the camera
        public bool Project(double[] point, double aspect, out double x, out double y)
        {
            double[] p = EQUIPSHAPES.Minus(point, Position());

            double depth = EQUIPSHAPES.Dot(p, Look());

            x = y = 0;

            if (depth <= 0)
                return false;

            x = EQUIPSHAPES.Dot(p, Right()) / (depth * Math.Tan(FieldOfView * Math.PI / 360));
            y = EQUIPSHAPES.Dot(p, Up()) / (depth * Math.Tan(HalfHeightAngle(aspect)));

            return true;
        }

        public void Orbit(double dx, double dy)
        {
            Yaw -= dx * DegreesPerPixel;
            Pitch += dy * DegreesPerPixel;

            Yaw = ((Yaw % 360) + 360) % 360;
            Pitch = Math.Max(-89, Math.Min(89, Pitch));
        }

        // Dragged dx, dy pixels in a view this many pixels high and wide:
        // what is under the cursor stays under it (at the target's depth)
        public void Pan(double dx, double dy, double width, double height)
        {
            if (height <= 0)
                return;

            double half = HalfHeightAngle(width / height);

            double perPixel = 2 * Distance * Math.Tan(half) / height;

            Target = EQUIPSHAPES.Plus(Target, EQUIPSHAPES.Scale(Right(), -dx * perPixel));
            Target = EQUIPSHAPES.Plus(Target, EQUIPSHAPES.Scale(Up(), dy * perPixel));
        }

        // Wheel notches, + = in. Towards the point under the cursor when
        // there is one, so it stays where it is on screen.
        public void Zoom(double notches, double[] toward)
        {
            double factor = Math.Pow(0.85, notches);

            double distance = Math.Max(Nearest, Distance * factor);

            factor = distance / Distance;

            if (toward != null)
                Target = EQUIPSHAPES.Plus(toward, EQUIPSHAPES.Scale(EQUIPSHAPES.Minus(Target, toward), factor));

            Distance = distance;
        }

        public void Top()
        {
            Pitch = 89;
            Yaw = 90;
        }

        public void Corner()
        {
            Pitch = 30;
            Yaw = 45;
        }
    }
}
