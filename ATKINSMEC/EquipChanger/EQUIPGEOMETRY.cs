using Autodesk.Revit.DB;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ATKINSMEC
{
    // The shapes for the 3D window (EQUIPVIEW): each element as triangles
    // in model coordinates, and what stands round the picked items.
    //
    // PIPES AND DUCTS ARE BUILT, not read: a cylinder or a box on their
    // line at their size. Fast, and at Coarse detail Revit's own geometry
    // for them is a single line. Everything else is its real geometry at
    // MEDIUM detail (Coarse is often symbolic lines in MEP families),
    // faces triangulated as coarsely as Revit will, through any nested
    // instance; with nothing solid in it, its bounding box.
    public static class EQUIPGEOMETRY
    {
        // How far round each picked item to draw what is there: about 2 m
        public const double Margin = 6.5;

        // Most elements drawn round the picked ones, nearest first
        public const int MostAround = 1500;

        // An element with more triangles than this is drawn as its box
        public const int MostTriangles = 40000;

        // What is drawn round the picked items
        private static readonly BuiltInCategory[] Kinds =
        {
            BuiltInCategory.OST_PipeCurves,
            BuiltInCategory.OST_PipeFitting,
            BuiltInCategory.OST_PipeAccessory,
            BuiltInCategory.OST_FlexPipeCurves,
            BuiltInCategory.OST_DuctCurves,
            BuiltInCategory.OST_DuctFitting,
            BuiltInCategory.OST_DuctAccessory,
            BuiltInCategory.OST_FlexDuctCurves,
            BuiltInCategory.OST_DuctTerminal,
            BuiltInCategory.OST_MechanicalEquipment,
            BuiltInCategory.OST_PlumbingFixtures,
            BuiltInCategory.OST_Sprinklers
        };

        // The picked items' shapes, then what is round them
        public static List<EQUIPMESH> Scene(Document doc, IList<long> picked)
        {
            var meshes = new List<EQUIPMESH>();

            var done = new HashSet<long>();

            foreach (long id in picked)
            {
                if (done.Add(id))
                    Keep(meshes, Of(doc.GetElement(REVITCOMPAT.NewId(id))));
            }

            foreach (long id in Around(doc, picked))
            {
                if (done.Add(id))
                    Keep(meshes, Of(doc.GetElement(REVITCOMPAT.NewId(id))));
            }

            return meshes;
        }

        // Shapes for the ids not drawn yet
        public static List<EQUIPMESH> More(Document doc, IEnumerable<long> ids, ICollection<long> drawn)
        {
            var meshes = new List<EQUIPMESH>();

            foreach (long id in ids)
            {
                if (drawn.Contains(id))
                    continue;

                drawn.Add(id);

                Keep(meshes, Of(doc.GetElement(REVITCOMPAT.NewId(id))));
            }

            return meshes;
        }

        private static void Keep(List<EQUIPMESH> meshes, EQUIPMESH mesh)
        {
            if (mesh != null && !mesh.Empty)
                meshes.Add(mesh);
        }

        // ==================================================
        // What stands round the picked items
        // ==================================================

        public static List<long> Around(Document doc, IList<long> picked)
        {
            var found = new Dictionary<long, double>();

            var mine = new HashSet<long>(picked);

            var centres = new List<XYZ>();

            var kinds = new ElementMulticategoryFilter(Kinds.ToList());

            foreach (long id in picked)
            {
                Element element = doc.GetElement(REVITCOMPAT.NewId(id));

                BoundingBoxXYZ box = element == null ? null : element.get_BoundingBox(null);

                if (box == null)
                    continue;

                XYZ grow = new XYZ(Margin, Margin, Margin);

                var outline = new Outline(box.Min - grow, box.Max + grow);

                centres.Add((box.Min + box.Max) / 2);

                try
                {
                    var collector = new FilteredElementCollector(doc)
                        .WhereElementIsNotElementType()
                        .WherePasses(kinds)
                        .WherePasses(new BoundingBoxIntersectsFilter(outline));

                    foreach (Element near in collector)
                    {
                        long nearId = near.Id.ToValue();

                        if (mine.Contains(nearId) || found.ContainsKey(nearId))
                            continue;

                        found[nearId] = 0;
                    }
                }
                catch
                {
                }
            }

            // Nearest first, when there are too many
            if (found.Count <= MostAround)
                return found.Keys.ToList();

            var distance = new Dictionary<long, double>();

            foreach (long id in found.Keys)
            {
                Element element = doc.GetElement(REVITCOMPAT.NewId(id));

                BoundingBoxXYZ box = element == null ? null : element.get_BoundingBox(null);

                if (box == null)
                {
                    distance[id] = double.MaxValue;

                    continue;
                }

                XYZ middle = (box.Min + box.Max) / 2;

                distance[id] = centres.Count == 0 ? 0 : centres.Min(c => c.DistanceTo(middle));
            }

            return distance.OrderBy(p => p.Value).Take(MostAround).Select(p => p.Key).ToList();
        }

        // ==================================================
        // One element
        // ==================================================

        public static EQUIPMESH Of(Element element)
        {
            if (element == null)
                return null;

            var mesh = new EQUIPMESH
            {
                Id = element.Id.ToValue(),
                Name = NameOf(element)
            };

            try
            {
                if (Built(element, mesh))
                    return mesh;
            }
            catch
            {
                mesh.Points.Clear();
                mesh.Triangles.Clear();
            }

            foreach (ViewDetailLevel detail in new[] { ViewDetailLevel.Medium, ViewDetailLevel.Fine, ViewDetailLevel.Coarse })
            {
                try
                {
                    var options = new Options
                    {
                        DetailLevel = detail,
                        ComputeReferences = false,
                        IncludeNonVisibleObjects = false
                    };

                    Read(element.get_Geometry(options), mesh, 0);
                }
                catch
                {
                    mesh.Points.Clear();
                    mesh.Triangles.Clear();
                }

                if (mesh.TriangleCount > MostTriangles)
                {
                    mesh.Points.Clear();
                    mesh.Triangles.Clear();

                    break;
                }

                if (!mesh.Empty)
                    return mesh;
            }

            // Nothing solid in it, or too much: its box
            try
            {
                BoundingBoxXYZ box = element.get_BoundingBox(null);

                if (box != null)
                    EQUIPSHAPES.Box(mesh, V(box.Min), V(box.Max));
            }
            catch
            {
            }

            return mesh;
        }

        // A pipe or a duct on a straight line: built from its size
        private static bool Built(Element element, EQUIPMESH mesh)
        {
            var curve = element as MEPCurve;

            if (curve == null || element is Autodesk.Revit.DB.Plumbing.FlexPipe || element is Autodesk.Revit.DB.Mechanical.FlexDuct)
                return false;

            var location = element.Location as LocationCurve;

            var line = location == null ? null : location.Curve as Line;

            if (line == null)
                return false;

            double[] a = V(line.GetEndPoint(0));
            double[] b = V(line.GetEndPoint(1));

            double diameter = Number(element, BuiltInParameter.RBS_PIPE_OUTER_DIAMETER);

            if (diameter <= 0)
                diameter = Number(element, BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);

            if (diameter <= 0)
                diameter = Number(element, BuiltInParameter.RBS_CURVE_DIAMETER_PARAM);

            bool capA = !Joined(curve, line.GetEndPoint(0));
            bool capB = !Joined(curve, line.GetEndPoint(1));

            if (diameter > 0)
            {
                EQUIPSHAPES.Cylinder(mesh, a, b, diameter / 2, 14, capA, capB);

                return !mesh.Empty;
            }

            double width = Number(element, BuiltInParameter.RBS_CURVE_WIDTH_PARAM);
            double height = Number(element, BuiltInParameter.RBS_CURVE_HEIGHT_PARAM);

            if (width <= 0 || height <= 0)
                return false;

            EQUIPSHAPES.Along(mesh, a, b, WidthWay(curve), width, height, capA, capB);

            return !mesh.Empty;
        }

        // Whether the end connector at this end is joined to something: a
        // joined end is drawn open, its disc would lie on the fitting's face
        private static bool Joined(MEPCurve curve, XYZ end)
        {
            try
            {
                foreach (Connector connector in curve.ConnectorManager.Connectors)
                {
                    if (connector.ConnectorType == ConnectorType.End &&
                        connector.Origin.DistanceTo(end) < 0.01)
                        return connector.IsConnected;
                }
            }
            catch
            {
            }

            return false;
        }

        // Which way a rectangular duct's width lies: its end connector's own
        // X axis
        private static double[] WidthWay(MEPCurve curve)
        {
            try
            {
                foreach (Connector connector in curve.ConnectorManager.Connectors)
                {
                    if (connector.ConnectorType == ConnectorType.End)
                        return V(connector.CoordinateSystem.BasisX);
                }
            }
            catch
            {
            }

            return null;
        }

        private static void Read(GeometryElement geometry, EQUIPMESH mesh, int depth)
        {
            if (geometry == null || depth > 6)
                return;

            foreach (GeometryObject piece in geometry)
            {
                var solid = piece as Solid;

                if (solid != null)
                {
                    if (solid.Faces == null || solid.Faces.Size == 0)
                        continue;

                    foreach (Face face in solid.Faces)
                    {
                        Mesh triangles;

                        try
                        {
                            triangles = face.Triangulate(0.0);
                        }
                        catch
                        {
                            continue;
                        }

                        Add(triangles, mesh);
                    }

                    continue;
                }

                var triangulated = piece as Mesh;

                if (triangulated != null)
                {
                    Add(triangulated, mesh);

                    continue;
                }

                var instance = piece as GeometryInstance;

                if (instance != null)
                    Read(instance.GetInstanceGeometry(), mesh, depth + 1);

                if (mesh.TriangleCount > MostTriangles)
                    return;
            }
        }

        private static void Add(Mesh triangles, EQUIPMESH mesh)
        {
            if (triangles == null || triangles.NumTriangles == 0)
                return;

            // Its own points, so faces shade on their own
            int start = mesh.PointCount;

            foreach (XYZ point in triangles.Vertices)
                mesh.Point(point.X, point.Y, point.Z);

            for (int i = 0; i < triangles.NumTriangles; i++)
            {
                MeshTriangle triangle = triangles.get_Triangle(i);

                mesh.Triangle(
                    start + (int)triangle.get_Index(0),
                    start + (int)triangle.get_Index(1),
                    start + (int)triangle.get_Index(2));
            }
        }

        // ==================================================

        // What the cursor shows over it: "Pipes 345678 - 250 mm"
        private static string NameOf(Element element)
        {
            string name = EQUIPPIPEREAD.Label(element);

            double diameter = Number(element, BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);

            if (diameter <= 0)
                diameter = Number(element, BuiltInParameter.RBS_CURVE_DIAMETER_PARAM);

            if (diameter > 0)
                return name + " - " + Mm(diameter) + " mm";

            double width = Number(element, BuiltInParameter.RBS_CURVE_WIDTH_PARAM);
            double height = Number(element, BuiltInParameter.RBS_CURVE_HEIGHT_PARAM);

            if (width > 0 && height > 0)
                return name + " - " + Mm(width) + " x " + Mm(height) + " mm";

            var instance = element as FamilyInstance;

            if (instance != null && instance.Symbol != null)
                return name + " - " + instance.Symbol.Name;

            return name;
        }

        private static string Mm(double feet)
        {
            return Math.Round(feet * 304.8).ToString(CultureInfo.InvariantCulture);
        }

        private static double Number(Element element, BuiltInParameter which)
        {
            try
            {
                Parameter parameter = element.get_Parameter(which);

                return parameter != null && parameter.HasValue && parameter.StorageType == StorageType.Double
                    ? parameter.AsDouble()
                    : 0;
            }
            catch
            {
                return 0;
            }
        }

        private static double[] V(XYZ point)
        {
            return new[] { point.X, point.Y, point.Z };
        }
    }
}
