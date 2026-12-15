using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace ATKINSMEC
{
    // THE ROOMS SPRINKLERS LISTS AND THE CLEAR HEIGHT OF EACH (user,
    // 2026-12-15) - ARCH rooms, and the interior (ID) rooms standing inside
    // them, by AUTOVENT's redundant-room method; SPRINKLERID has the
    // decisions (Revit-free) and the four points agreed with the user.
    //
    //   - PLACEMENTS: the ticked ones not named interior are ARCH. Interior
    //     ones (SPRINKLERID.IsInterior) are searched whether ticked or not
    //     while an ARCH model is ticked - an ID model is placed once per
    //     floor, and nobody should have to tick forty rows.
    //   - PAIRING (Pair): each ID room is asked of every ARCH placement at
    //     AUTOVENT's points (VENTAPARTMENTS.PointsOf: its point and box
    //     middle 150 mm up, then 1.0 m and 1.5 m up) and joins the first
    //     ARCH room that stands on the SAME storey of this model
    //     (VENTLEVELMAP.StoreyOf on RVTLINKSELECTION.HostElevationOf).
    //   - LISTED: an ARCH room with ID rooms inside drops out, unless they
    //     cover less than 95 % of it - then it stays, unchecked. Its ID
    //     rooms are listed under ITS floor name (the Floors list is the ARCH
    //     model's; an ID model's own level names say nothing about the
    //     floor it is placed on). An ID room in no ARCH room is listed only
    //     when its model is ticked.
    //   - HEIGHTS (Heights): the finished floor and the ceiling at the
    //     room's point, from the faces of the ID models' floors / ceilings
    //     first, then the ARCH models' - read once per linked MODEL (link
    //     type) in its own coordinates and asked through each placement's
    //     transform.
    //
    // EVERY LISTING WRITES ITSELF DOWN: %AppData%\ATKINSMEC\
    // ATKINSMEC_sprinklers_log.txt - what was paired with what, what was
    // left out and why, and every room's floor and ceiling.
    public static class SPRINKLERROOMS
    {
        public class Placement
        {
            public long Id;
            public RevitLinkInstance Link;
            public Document Doc;
            public Transform ToHost;
            public Transform Into;
            public string Label = string.Empty;
            public bool Interior;
            public bool Ticked;
            public long TypeId;
        }

        public class Found
        {
            public Placement Where;
            public Room Room;
            public string Key = string.Empty;
            public string Name = string.Empty;
            public string Number = string.Empty;
            public string OwnLevel = string.Empty;
            public double AreaM2;

            // This model's coordinates (feet): the bottom and top of its box,
            // and its point - where it was placed, else its box middle
            public double Floor;
            public double Top;
            public XYZ Point;

            // The storey of this model its floor is on (pairing only)
            public int Storey = VENTLEVELMAP.Below;

            // An ID room: the ARCH room it stands in. An ARCH room: its ID rooms.
            public Found Container;
            public List<Found> Inside = new List<Found>();

            public string Says
            {
                get { return (Number + " " + Name).Trim(); }
            }
        }

        public class Listed
        {
            public Found Room;
            public string LevelName = string.Empty;

            // An ARCH room its ID rooms only partly cover: listed unchecked
            public bool StartUnchecked;
            public double IdCover = double.NaN;

            public double FinishedFloor;
            public string FloorFrom = string.Empty;

            // NaN: no ceiling found
            public double CeilingZ = double.NaN;
            public string CeilingFrom = string.Empty;
            public long CeilingLinkId;
        }

        public class Result
        {
            public List<Listed> Rooms = new List<Listed>();

            // The interior models searched, as "name (n placements)"
            public List<string> InteriorModels = new List<string>();

            public int Replaced;        // ARCH rooms replaced by their ID rooms
            public int PartlyCovered;   // ARCH rooms kept, unchecked
            public int Paired;          // ID rooms listed inside an ARCH room
            public int OtherStorey;     // ID rooms inside ARCH rooms only on other storeys
            public int Outside;         // ID rooms inside no ARCH room
        }

        public const string LogName = "ATKINSMEC_sprinklers_log.txt";

        public static Result Gather(
            Document hostDoc,
            IEnumerable<long> linkIds,
            HashSet<string> levels,
            string keyword)
        {
            var result = new Result();
            var log = new StringBuilder();

            log.Append("ATKINSMEC SPRINKLERS - rooms listed, ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append('\n');
            log.Append("Interior (ID) models named: \"").Append(keyword ?? string.Empty).Append("\"\n");

            try
            {
                Gather(hostDoc, linkIds, levels, keyword, result, log);
            }
            finally
            {
                try
                {
                    File.WriteAllText(LOGS.PathOf(LogName), log.ToString(), new UTF8Encoding(false));
                }
                catch
                {
                    // a log that cannot be written stops nothing
                }
            }

            return result;
        }

        private static void Gather(
            Document hostDoc,
            IEnumerable<long> linkIds,
            HashSet<string> levels,
            string keyword,
            Result result,
            StringBuilder log)
        {
            var ticked = new HashSet<long>(linkIds ?? Enumerable.Empty<long>());
            Dictionary<long, string> labels = RVTLINKSELECTION.LinkLabels(hostDoc);

            var placements = new List<Placement>();

            foreach (RevitLinkInstance link in new FilteredElementCollector(hostDoc)
                         .OfClass(typeof(RevitLinkInstance))
                         .Cast<RevitLinkInstance>()
                         .OrderBy(l => l.Id.ToValue()))
            {
                Document doc = link.GetLinkDocument();

                if (doc == null)
                    continue;

                long id = link.Id.ToValue();

                string label;

                if (!labels.TryGetValue(id, out label) || string.IsNullOrEmpty(label))
                    label = doc.Title;

                Transform toHost = link.GetTransform();

                placements.Add(new Placement
                {
                    Id = id,
                    Link = link,
                    Doc = doc,
                    ToHost = toHost,
                    Into = toHost.Inverse,
                    Label = label,
                    Interior = SPRINKLERID.IsInterior(label, keyword),
                    Ticked = ticked.Contains(id),
                    TypeId = link.GetTypeId().ToValue()
                });
            }

            List<Placement> arch = placements.Where(p => p.Ticked && !p.Interior).ToList();
            List<Placement> interior = placements.Where(p => p.Interior && (p.Ticked || arch.Count > 0)).ToList();

            result.InteriorModels = interior
                .GroupBy(p => SPRINKLERUNCHECK.ModelOf(p.Label), StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.Key + (g.Count() > 1 ? " (" + g.Count() + " placements)" : string.Empty))
                .ToList();

            log.Append("ARCH (ticked): ").Append(arch.Count == 0 ? "none" : string.Join(", ", arch.Select(p => p.Label + " [" + p.Id + "]"))).Append('\n');
            log.Append("Interior searched: ").Append(result.InteriorModels.Count == 0 ? "none" : string.Join(", ", result.InteriorModels)).Append('\n');

            // The storeys of THIS model, for the same-storey rule - only
            // needed when there is something to pair
            List<VENTLEVELMAP.Storey> storeys = arch.Count > 0 && interior.Count > 0
                ? RVTLINKSELECTION.GetHostLevels(hostDoc)
                : new List<VENTLEVELMAP.Storey>();

            bool pairing = arch.Count > 0 && interior.Count > 0;

            // ---- the rooms
            var archRooms = new List<Found>();
            var byKey = new Dictionary<string, Found>();

            foreach (Placement p in arch)
            {
                foreach (Room room in RoomsOf(p.Doc))
                {
                    Found f = Read(p, room, pairing ? storeys : null);

                    if (f == null)
                        continue;

                    archRooms.Add(f);
                    byKey[f.Key] = f;
                }
            }

            var idRooms = new List<Found>();

            foreach (Placement p in interior)
            {
                foreach (Room room in RoomsOf(p.Doc))
                {
                    Found f = Read(p, room, pairing ? storeys : null);

                    if (f != null)
                        idRooms.Add(f);
                }
            }

            // ---- which ARCH room each ID room stands in
            if (pairing)
            {
                log.Append('\n').Append("PAIRING - ").Append(idRooms.Count).Append(" ID room(s) asked of ").Append(arch.Count).Append(" ARCH placement(s)\n");

                foreach (Found idRoom in idRooms)
                    Pair(idRoom, arch, byKey, storeys, result, log);

                log.Append(result.OtherStorey).Append(" ID room(s) stood inside an ARCH room only on ANOTHER storey - not paired.\n");
                log.Append(result.Outside).Append(" ID room(s) stood inside no ARCH room - listed only if their model is ticked.\n");
            }

            // ---- what is listed
            Func<string, bool> onFloor = name =>
                levels == null || levels.Count == 0 || levels.Contains((name ?? string.Empty).Trim());

            log.Append('\n').Append("ARCH ROOMS WITH ID ROOMS INSIDE\n");

            foreach (Found a in archRooms)
            {
                if (!onFloor(a.OwnLevel))
                    continue;

                if (a.Inside.Count == 0)
                {
                    result.Rooms.Add(new Listed { Room = a, LevelName = a.OwnLevel });
                    continue;
                }

                double cover = SPRINKLERID.Cover(a.AreaM2, a.Inside.Select(i => i.AreaM2));

                bool partly = SPRINKLERID.PartlyCovered(cover);

                log.Append("   ").Append(a.OwnLevel).Append("  ").Append(a.Says)
                   .Append("  ").Append(a.AreaM2.ToString("0.0", CultureInfo.InvariantCulture)).Append(" m2 - ")
                   .Append(a.Inside.Count).Append(" ID room(s), ")
                   .Append(cover.ToString("P0", CultureInfo.InvariantCulture)).Append(" covered: ")
                   .Append(partly ? "KEPT, unchecked" : "replaced by its ID rooms").Append('\n');

                if (partly)
                {
                    result.PartlyCovered++;
                    result.Rooms.Add(new Listed { Room = a, LevelName = a.OwnLevel, StartUnchecked = true, IdCover = cover });
                }
                else
                {
                    result.Replaced++;
                }
            }

            foreach (Found i in idRooms)
            {
                if (i.Container != null)
                {
                    if (!onFloor(i.Container.OwnLevel))
                        continue;

                    result.Paired++;
                    result.Rooms.Add(new Listed { Room = i, LevelName = i.Container.OwnLevel });
                }
                else if (i.Where.Ticked && onFloor(i.OwnLevel))
                {
                    result.Rooms.Add(new Listed { Room = i, LevelName = i.OwnLevel });
                }
            }

            // ---- the finished floor and the ceiling of each
            log.Append('\n').Append("ROOMS LISTED - ").Append(result.Rooms.Count).Append('\n');

            var faces = new Dictionary<string, List<SPRINKLERID.Surface>>();

            foreach (Listed listed in result.Rooms)
            {
                Heights(listed, interior, arch, faces);

                Found r = listed.Room;

                log.Append("   ").Append(listed.LevelName).Append("  ").Append(r.Says)
                   .Append(r.Container != null ? "  in " + r.Container.Says : string.Empty)
                   .Append(r.Where.Interior ? "  (ID)" : string.Empty)
                   .Append(listed.StartUnchecked ? "  UNCHECKED - partly covered" : string.Empty)
                   .Append(" - floor ").Append(listed.FloorFrom)
                   .Append(", ceiling ").Append(double.IsNaN(listed.CeilingZ)
                       ? "none found"
                       : listed.CeilingFrom + " " + SPRINKLERID.Metres(listed.CeilingZ - listed.FinishedFloor) + " clear")
                   .Append('\n');
            }
        }

        private static IEnumerable<Room> RoomsOf(Document doc)
        {
            return new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_Rooms)
                .WhereElementIsNotElementType()
                .Cast<Room>()
                .Where(r => r.Area > 0);
        }

        private static Found Read(Placement p, Room room, List<VENTLEVELMAP.Storey> storeys)
        {
            BoundingBoxXYZ box = room.get_BoundingBox(null);

            if (box == null)
                return null;

            XYZ a = p.ToHost.OfPoint(box.Min);
            XYZ b = p.ToHost.OfPoint(box.Max);

            Parameter name = room.get_Parameter(BuiltInParameter.ROOM_NAME);
            Element level = p.Doc.GetElement(room.LevelId);

            var location = room.Location as LocationPoint;

            var found = new Found
            {
                Where = p,
                Room = room,
                Key = p.Id + ":" + room.Id.ToValue(),
                Name = name == null ? string.Empty : name.AsString() ?? string.Empty,
                Number = room.Number ?? string.Empty,
                OwnLevel = level == null ? string.Empty : level.Name ?? string.Empty,
                AreaM2 = SPRINKLERLAYOUT.SquareFeetToSquareMetres(room.Area),
                Floor = Math.Min(a.Z, b.Z),
                Top = Math.Max(a.Z, b.Z),
                Point = location != null
                    ? p.ToHost.OfPoint(location.Point)
                    : new XYZ((a.X + b.X) / 2, (a.Y + b.Y) / 2, Math.Min(a.Z, b.Z))
            };

            if (storeys != null && storeys.Count > 0)
            {
                try
                {
                    found.Storey = VENTLEVELMAP.StoreyOf(storeys, RVTLINKSELECTION.HostElevationOf(p.Link, p.Doc, room));
                }
                catch
                {
                    found.Storey = VENTLEVELMAP.Below;
                }
            }

            return found;
        }

        // THE ARCH ROOM AN ID ROOM STANDS IN: AUTOVENT's points and its
        // same-storey rule (VENTAPARTMENTS.ApartmentOf + Map.Settle)
        private static void Pair(
            Found idRoom, List<Placement> arch, Dictionary<string, Found> byKey,
            List<VENTLEVELMAP.Storey> storeys, Result result, StringBuilder log)
        {
            bool elsewhere = false;

            if (idRoom.Storey >= 0 || storeys.Count == 0)
            {
                List<XYZ> points;

                try
                {
                    points = VENTAPARTMENTS.PointsOf(idRoom.Room)
                        .Select(pt => idRoom.Where.ToHost.OfPoint(pt))
                        .ToList();
                }
                catch
                {
                    points = new List<XYZ>();
                }

                foreach (Placement a in arch)
                {
                    foreach (XYZ point in points)
                    {
                        Room at;

                        try
                        {
                            at = a.Doc.GetRoomAtPoint(a.Into.OfPoint(point));
                        }
                        catch
                        {
                            at = null;
                        }

                        if (at == null || at.Area <= 0)
                            continue;

                        Found container;

                        if (!byKey.TryGetValue(a.Id + ":" + at.Id.ToValue(), out container))
                            continue;

                        if (storeys.Count > 0 && container.Storey != idRoom.Storey)
                        {
                            elsewhere = true;
                            continue;
                        }

                        idRoom.Container = container;
                        container.Inside.Add(idRoom);
                        return;
                    }
                }
            }

            if (elsewhere)
                result.OtherStorey++;
            else
                result.Outside++;

            log.Append("   not paired: ").Append(idRoom.Where.Label).Append("  ").Append(idRoom.Says)
               .Append(idRoom.Storey >= 0 ? string.Empty : idRoom.Storey == VENTLEVELMAP.Above ? "  (over the top level)" : "  (below every level)")
               .Append(elsewhere ? " - inside an ARCH room on another storey" : " - inside no ARCH room").Append('\n');
        }

        // THE FINISHED FLOOR AND THE CEILING AT THE ROOM'S POINT - the ID
        // models' faces first, then the ARCH models' (SPRINKLERID)
        private static void Heights(
            Listed listed, List<Placement> interior, List<Placement> arch,
            Dictionary<string, List<SPRINKLERID.Surface>> faces)
        {
            Found r = listed.Room;
            XYZ point = r.Point;

            double baseFloor = SPRINKLERID.BaseFloor(r.Floor, r.Container == null ? (double?)null : r.Container.Floor);

            List<KeyValuePair<long, double>> idTops = At(interior, point, faces, false);
            List<KeyValuePair<long, double>> archTops = At(arch, point, faces, false);

            string from;

            listed.FinishedFloor = SPRINKLERID.FinishedFloor(
                baseFloor, idTops.Select(t => t.Value), archTops.Select(t => t.Value), out from);

            listed.FloorFrom = from;

            double top = r.Container == null ? r.Top : Math.Max(r.Top, r.Container.Top);

            List<KeyValuePair<long, double>> idUnders = At(interior, point, faces, true);
            List<KeyValuePair<long, double>> archUnders = At(arch, point, faces, true);

            listed.CeilingZ = SPRINKLERID.Ceiling(
                listed.FinishedFloor, top, idUnders.Select(t => t.Value), archUnders.Select(t => t.Value), out from);

            listed.CeilingFrom = from;

            if (!double.IsNaN(listed.CeilingZ))
            {
                // Which placement it came from - the heads are hosted on it
                foreach (KeyValuePair<long, double> under in idUnders.Concat(archUnders))
                {
                    if (Math.Abs(under.Value - listed.CeilingZ) < 1e-6)
                    {
                        listed.CeilingLinkId = under.Key;
                        break;
                    }
                }
            }
        }

        // Each placement's ceiling undersides (down) or floor tops at the
        // point, in this model's Z - placement id, height
        private static List<KeyValuePair<long, double>> At(
            List<Placement> placements, XYZ point, Dictionary<string, List<SPRINKLERID.Surface>> faces, bool down)
        {
            var heights = new List<KeyValuePair<long, double>>();

            if (point == null)
                return heights;

            foreach (Placement p in placements)
            {
                List<SPRINKLERID.Surface> surfaces = SurfacesOf(p, faces, down);

                if (surfaces.Count == 0)
                    continue;

                XYZ local = p.Into.OfPoint(point);

                foreach (double z in SPRINKLERID.HeightsAt(surfaces, local.X, local.Y))
                    heights.Add(new KeyValuePair<long, double>(p.Id, p.ToHost.OfPoint(new XYZ(local.X, local.Y, z)).Z));
            }

            return heights;
        }

        // A MODEL'S CEILING UNDERSIDES OR FLOOR TOPS, read once per linked
        // model (its link type) in its own coordinates
        private static List<SPRINKLERID.Surface> SurfacesOf(
            Placement p, Dictionary<string, List<SPRINKLERID.Surface>> faces, bool down)
        {
            string key = p.TypeId + (down ? ":ceilings" : ":floors");

            List<SPRINKLERID.Surface> surfaces;

            if (faces.TryGetValue(key, out surfaces))
                return surfaces;

            surfaces = new List<SPRINKLERID.Surface>();

            try
            {
                ReadFaces(p.Doc, down ? BuiltInCategory.OST_Ceilings : BuiltInCategory.OST_Floors, down, surfaces);
            }
            catch
            {
                // what was read stands
            }

            faces[key] = surfaces;

            return surfaces;
        }

        // Every planar face of the category's elements facing down (a
        // ceiling's underside) or up (a floor's top). A ceiling with no such
        // face read keeps its bounding box, as the old test had it.
        private static void ReadFaces(Document doc, BuiltInCategory category, bool down, List<SPRINKLERID.Surface> surfaces)
        {
            var options = new Options
            {
                ComputeReferences = false,
                IncludeNonVisibleObjects = false,
                DetailLevel = ViewDetailLevel.Fine
            };

            foreach (Element element in new FilteredElementCollector(doc)
                         .OfCategory(category)
                         .WhereElementIsNotElementType())
            {
                int before = surfaces.Count;

                try
                {
                    GeometryElement geometry = element.get_Geometry(options);

                    if (geometry != null)
                        AddFaces(geometry, down, surfaces);
                }
                catch
                {
                    // the box below, for a ceiling
                }

                if (surfaces.Count > before || !down)
                    continue;

                BoundingBoxXYZ box = element.get_BoundingBox(null);

                if (box == null)
                    continue;

                var s = new SPRINKLERID.Surface
                {
                    BoxOnly = true,
                    OZ = box.Min.Z,
                    MinX = box.Min.X,
                    MinY = box.Min.Y,
                    MaxX = box.Max.X,
                    MaxY = box.Max.Y
                };

                surfaces.Add(s);
            }
        }

        private static void AddFaces(GeometryElement geometry, bool down, List<SPRINKLERID.Surface> surfaces)
        {
            foreach (GeometryObject item in geometry)
            {
                var instance = item as GeometryInstance;

                if (instance != null)
                {
                    GeometryElement inner = instance.GetInstanceGeometry();

                    if (inner != null)
                        AddFaces(inner, down, surfaces);

                    continue;
                }

                var solid = item as Solid;

                if (solid == null || solid.Faces.Size == 0)
                    continue;

                foreach (Face face in solid.Faces)
                {
                    var planar = face as PlanarFace;

                    if (planar == null)
                        continue;

                    XYZ normal = planar.FaceNormal;

                    if (down ? normal.Z > -0.9 : normal.Z < 0.9)
                        continue;

                    var s = new SPRINKLERID.Surface
                    {
                        OX = planar.Origin.X,
                        OY = planar.Origin.Y,
                        OZ = planar.Origin.Z,
                        NX = normal.X,
                        NY = normal.Y,
                        NZ = normal.Z
                    };

                    foreach (CurveLoop loop in planar.GetEdgesAsCurveLoops())
                    {
                        var points = new List<double[]>();

                        foreach (Curve curve in loop)
                        {
                            IList<XYZ> along = curve.Tessellate();

                            // Each curve's last point is the next one's first
                            for (int i = 0; i < along.Count - 1; i++)
                                points.Add(new[] { along[i].X, along[i].Y });
                        }

                        s.Add(points);
                    }

                    if (s.Loops.Count > 0)
                        surfaces.Add(s);
                }
            }
        }
    }
}
