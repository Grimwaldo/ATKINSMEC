using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Structure;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ATKINSMEC
{
    // Collects the rooms of the selected linked model, works out a
    // sprinkler layout for each, and places the family instances.
    public class SPRINKLERPLAN
    {
        public class RoomPlan
        {
            public string LevelName { get; set; }
            public string RoomName { get; set; }
            public string RoomNumber { get; set; }
            public double AreaM2 { get; set; }

            public SPRINKLERRULES.Hazard Hazard { get; set; }

            // False when the name matched no keyword and the default
            // hazard was applied
            public bool HazardRecognised { get; set; }

            public double CeilingHeightM { get; set; }
            public bool CeilingFound { get; set; }

            public int SprinklerCount { get; set; }
            public double SpacingXM { get; set; }
            public double SpacingYM { get; set; }
            public double CoveragePerSprinklerM2 { get; set; }
            public double Coverage { get; set; }

            // Area the layout actually had to work with, after holes and
            // wall obstacles were removed. Far below AreaM2 means the
            // obstacles are eating into the room.
            public double FreeAreaM2 { get; set; }

            public int WallObstacles { get; set; }

            public string Note { get; set; }

            // Placement points in host coordinates, Z already set
            public List<XYZ> Points { get; set; }

            public string Key { get; set; }

            // WHERE THE CLEAR HEIGHT CAME FROM (SPRINKLERID): "ID ceiling" /
            // "ARCH ceiling" / "" (none - the fallback), and "ID floor" /
            // "ARCH floor" / "room floor"; the placement the ceiling is in,
            // for hosting the heads on it
            public string CeilingFrom { get; set; }
            public string FloorFrom { get; set; }
            public long CeilingLinkId { get; set; }

            // AN INTERIOR (ID) ROOM, and the ARCH room it stands in
            // ("number name"), if any; GroupNumber sorts it under that room
            public bool Interior { get; set; }
            public string Inside { get; set; }
            public string GroupNumber { get; set; }

            // An ARCH room its ID rooms cover only partly (IdCover, 0..1;
            // NaN for every other room): listed, but unchecked
            public bool StartUnchecked { get; set; }
            public double IdCover { get; set; } = double.NaN;

            // Captured once so hazard changes need no Revit API access
            public SPRINKLERLAYOUT.RoomShape Shape { get; set; }

            // SIDEWALL HEADS (SPRINKLERSIDEWALL; user, 2026-12-15): the
            // room's head - the Head column or a room rule - and, captured
            // with the shape, the walls round it and the doors and windows
            // in them, so the layout is arithmetic too. SideHeads match
            // Points one for one.
            public bool Sidewall { get; set; }
            public bool OtherWall { get; set; }
            public List<SPRINKLERSIDEWALL.Edge> Edges { get; set; }
            public List<List<SPRINKLERSIDEWALL.P>> Openings { get; set; }
            public List<SPRINKLERSIDEWALL.Head> SideHeads { get; set; }

            public double CeilingZ { get; set; }

            // Room extents in host coordinates, for the Show button
            public XYZ BoxMin { get; set; }
            public XYZ BoxMax { get; set; }
        }

        // How a family wants to be placed
        public enum Hosting
        {
            // Decide from the family's own placement type
            Automatic,

            // Point placement on a level, no host
            NonHosted,

            // On the underside face of the ceiling above the point,
            // whether the ceiling is in this model or in a link
            CeilingFace
        }

        public static bool NeedsHost(FamilySymbol symbol)
        {
            if (symbol == null || symbol.Family == null)
                return false;

            return symbol.Family.FamilyPlacementType ==
                   FamilyPlacementType.OneLevelBasedHosted;
        }

        public static bool CanHost(FamilySymbol symbol)
        {
            if (symbol == null || symbol.Family == null)
                return false;

            FamilyPlacementType placement =
                symbol.Family.FamilyPlacementType;

            return placement == FamilyPlacementType.OneLevelBasedHosted
                || placement == FamilyPlacementType.WorkPlaneBased;
        }

        public static string PlacementDescription(FamilySymbol symbol)
        {
            if (symbol == null || symbol.Family == null)
                return "unknown";

            switch (symbol.Family.FamilyPlacementType)
            {
                case FamilyPlacementType.OneLevelBasedHosted:
                    return "face hosted - needs a ceiling";
                case FamilyPlacementType.WorkPlaneBased:
                    return "work plane based - can host or stand alone";
                case FamilyPlacementType.OneLevelBased:
                    return "level based - no host";
                default:
                    return symbol.Family.FamilyPlacementType.ToString();
            }
        }

        // ==================================================
        // Gathering and calculating
        // ==================================================

        // THE ROOMS LISTED, each with its layout: which rooms, and their
        // finished floor and ceiling, are SPRINKLERROOMS.Gather's - ARCH
        // rooms and the interior (ID) rooms inside them (user, 2026-12-15).
        // found: what the gathering did, for the window's status line.
        public static List<RoomPlan> BuildPlans(
            Document hostDoc,
            IEnumerable<long> linkIds,
            HashSet<string> levels,
            double fallbackCeilingM,
            string interiorKeyword,
            out SPRINKLERROOMS.Result found)
        {
            var plans = new List<RoomPlan>();

            found = SPRINKLERROOMS.Gather(hostDoc, linkIds, levels, interiorKeyword);

            // Each placement's walls, read once and only if a room needs them
            var wallsOf = new Dictionary<long, List<WallRect>>();

            Func<SPRINKLERROOMS.Placement, List<WallRect>> walls = p =>
            {
                List<WallRect> read;

                if (!wallsOf.TryGetValue(p.Id, out read))
                {
                    read = CollectWalls(p.Doc, p.ToHost);
                    wallsOf[p.Id] = read;
                }

                return read;
            };

            // Each placement's doors and windows, for sidewall heads
            var openingsOf = new Dictionary<long, List<OpeningBox>>();

            Func<SPRINKLERROOMS.Placement, List<OpeningBox>> openings = p =>
            {
                List<OpeningBox> read;

                if (!openingsOf.TryGetValue(p.Id, out read))
                {
                    read = CollectOpenings(p.Doc, p.ToHost);
                    openingsOf[p.Id] = read;
                }

                return read;
            };

            foreach (SPRINKLERROOMS.Listed listed in found.Rooms)
            {
                SPRINKLERROOMS.Found r = listed.Room;
                Room room = r.Room;
                Transform linkToHost = r.Where.ToHost;

                bool recognised;

                SPRINKLERRULES.Hazard hazard =
                    SPRINKLERRULES.Guess(r.Name, out recognised);

                // Height is only used to sit the sprinklers at the
                // ceiling; the layout itself is a plan problem. CLEAR
                // HEIGHT = the ceiling's underside less the FINISHED floor
                // (SPRINKLERID); no ceiling - the fallback over that floor.
                bool fromCeiling = !double.IsNaN(listed.CeilingZ);

                double ceilingZ = fromCeiling
                    ? listed.CeilingZ
                    : listed.FinishedFloor + SPRINKLERLAYOUT.MetresToFeet(fallbackCeilingM);

                var plan = new RoomPlan
                {
                    LevelName = listed.LevelName,
                    RoomName = r.Name,
                    RoomNumber = r.Number,
                    AreaM2 = r.AreaM2,
                    Hazard = hazard,
                    HazardRecognised = recognised,
                    Key = r.Key,
                    Points = new List<XYZ>(),
                    Note = string.Empty,
                    CeilingFound = fromCeiling,
                    CeilingZ = ceilingZ,
                    CeilingHeightM = SPRINKLERLAYOUT.FeetToMetres(ceilingZ - listed.FinishedFloor),
                    CeilingFrom = listed.CeilingFrom,
                    FloorFrom = listed.FloorFrom,
                    CeilingLinkId = listed.CeilingLinkId,
                    Interior = r.Where.Interior,
                    Inside = r.Container == null ? string.Empty : r.Container.Says,
                    GroupNumber = r.Container == null ? r.Number : r.Container.Number,
                    StartUnchecked = listed.StartUnchecked,
                    IdCover = listed.IdCover
                };

                BoundingBoxXYZ bbox = room.get_BoundingBox(null);

                double floorZ = r.Floor;

                plan.Shape = SPRINKLERLAYOUT.ExtractShape(room, linkToHost);

                // Re-extract with the nearby walls as obstacles, so a
                // head can never end up inside one - only walls that
                // stand in this room's storey (SPRINKLERLAYOUT.
                // StandsInRoom), not the floors above and below. An ID
                // room's walls are its own model's AND the ARCH model's
                // it stands in.
                List<WallRect> candidates = r.Container == null
                    ? walls(r.Where)
                    : walls(r.Where).Concat(walls(r.Container.Where)).ToList();

                List<List<UV>> nearby = WallsNear(
                    candidates, plan.Shape, bbox != null, floorZ, ceilingZ);

                plan.WallObstacles = nearby.Count;

                plan.Shape = SPRINKLERLAYOUT.ExtractShape(
                    room,
                    linkToHost,
                    nearby);

                // For a sidewall layout, whenever the room is set to one:
                // the walls round it, and the doors and windows near them on
                // its storey - its own model's and, for an ID room, the ARCH
                // model's it stands in (an ID model seldom has the doors)
                plan.Edges = EdgesOf(room, r.Where);

                IEnumerable<OpeningBox> near = r.Container == null
                    ? openings(r.Where)
                    : openings(r.Where).Concat(openings(r.Container.Where));

                plan.Openings = OpeningsNear(near, plan.Shape, floorZ, ceilingZ);

                if (bbox != null)
                {
                    XYZ a = linkToHost.OfPoint(bbox.Min);
                    XYZ b = linkToHost.OfPoint(bbox.Max);

                    plan.BoxMin = new XYZ(
                        Math.Min(a.X, b.X),
                        Math.Min(a.Y, b.Y),
                        Math.Min(a.Z, b.Z));

                    plan.BoxMax = new XYZ(
                        Math.Max(a.X, b.X),
                        Math.Max(a.Y, b.Y),
                        Math.Max(a.Z, b.Z));
                }

                Calculate(plan);

                plans.Add(plan);
            }

            // By floor, then an ARCH room with the ID rooms inside it
            // (the ARCH room first), then by number
            plans = plans
                .OrderBy(p => p.LevelName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(p => p.GroupNumber, StringComparer.OrdinalIgnoreCase)
                .ThenBy(p => p.Interior)
                .ThenBy(p => p.RoomNumber, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return plans;
        }

        // Recalculated whenever the user changes a room's hazard. Works
        // only on the captured shape, so it is safe to call from the
        // form without a Revit API context.
        public static void Calculate(RoomPlan plan)
        {
            if (plan.Sidewall)
            {
                CalculateSidewall(plan);
                return;
            }

            plan.SideHeads = null;

            SPRINKLERRULES.HazardRule rule =
                SPRINKLERRULES.RuleFor(plan.Hazard);

            SPRINKLERLAYOUT.Result layout =
                SPRINKLERLAYOUT.Layout(plan.Shape, rule);

            plan.Points = layout.Points
                .Select(p => new XYZ(p.X, p.Y, plan.CeilingZ))
                .ToList();

            plan.SprinklerCount = plan.Points.Count;
            plan.SpacingXM = SPRINKLERLAYOUT.FeetToMetres(layout.SpacingXFt);
            plan.SpacingYM = SPRINKLERLAYOUT.FeetToMetres(layout.SpacingYFt);
            plan.CoveragePerSprinklerM2 = layout.CoveragePerSprinklerM2;
            plan.Coverage = layout.Coverage;
            plan.FreeAreaM2 = layout.FreeAreaM2;

            var notes = new List<string>();

            if (!string.IsNullOrEmpty(layout.Note))
                notes.Add(layout.Note);

            if (layout.Relocated > 0)
                notes.Add(layout.Relocated + " pulled into the room");

            if (layout.WallAdjusted > 0)
                notes.Add(layout.WallAdjusted + " set off the wall");

            if (layout.Added > 0)
                notes.Add(layout.Added + " added to close gaps");

            if (layout.Dropped > 0)
                notes.Add(layout.Dropped + " dropped, too close to a wall");

            if (!plan.CeilingFound)
                notes.Add("no ceiling found");

            if (!double.IsNaN(plan.IdCover))
                notes.Add("ID rooms cover " + Math.Round(plan.IdCover * 100) + "% of it");

            plan.Note = string.Join("; ", notes);
        }

        // A SIDEWALL ROOM: its heads along a wall (SPRINKLERSIDEWALL.Lay), at
        // the settings' distance below the ceiling. No layout - no heads,
        // and the note says why.
        private static void CalculateSidewall(RoomPlan plan)
        {
            SPRINKLERSIDEWALL.Settings settings = SPRINKLERSIDEWALL.Current ?? new SPRINKLERSIDEWALL.Settings();

            string refused;

            SPRINKLERSIDEWALL.Limits limits = SPRINKLERSIDEWALL.LimitsFor(
                plan.Hazard, settings, SPRINKLERSIDEWALL.CombustibleCeiling, out refused);

            SPRINKLERSIDEWALL.Result layout = limits == null
                ? new SPRINKLERSIDEWALL.Result { Note = refused }
                : SPRINKLERSIDEWALL.Lay(
                    Points(plan.Shape == null ? null : plan.Shape.Outer),
                    plan.Shape == null || plan.Shape.Holes == null
                        ? null
                        : plan.Shape.Holes.Select(Points).ToList(),
                    plan.Edges,
                    plan.Openings,
                    limits,
                    plan.OtherWall,
                    SPRINKLERLAYOUT.MetresToFeet(settings.OffWallMm / 1000.0));

            double z = plan.CeilingZ - SPRINKLERLAYOUT.MetresToFeet(settings.BelowCeilingMm / 1000.0);

            plan.SideHeads = layout.Heads;
            plan.Points = layout.Heads.Select(h => new XYZ(h.At.X, h.At.Y, z)).ToList();
            plan.SprinklerCount = plan.Points.Count;
            plan.SpacingXM = SPRINKLERLAYOUT.FeetToMetres(layout.AlongFt);
            plan.SpacingYM = SPRINKLERLAYOUT.FeetToMetres(layout.ThrowFt);
            plan.Coverage = layout.Coverage;

            // No layout: the free area stays the pendent layout's
            if (layout.FreeAreaFt2 > 0)
                plan.FreeAreaM2 = SPRINKLERLAYOUT.SquareFeetToSquareMetres(layout.FreeAreaFt2);

            plan.CoveragePerSprinklerM2 = plan.SprinklerCount > 0
                ? plan.FreeAreaM2 / plan.SprinklerCount
                : 0;

            var notes = new List<string>();

            if (layout.Heads.Count > 0)
                notes.Add("sidewall on " + layout.Where);

            if (layout.Moved > 0)
                notes.Add(layout.Moved + " slid off a door or window");

            if (!string.IsNullOrEmpty(layout.Note))
                notes.Add("sidewall: " + layout.Note);

            if (!plan.CeilingFound)
                notes.Add("no ceiling found");

            if (!double.IsNaN(plan.IdCover))
                notes.Add("ID rooms cover " + Math.Round(plan.IdCover * 100) + "% of it");

            plan.Note = string.Join("; ", notes);
        }

        private static List<SPRINKLERSIDEWALL.P> Points(List<UV> ring)
        {
            return ring == null
                ? null
                : ring.Select(p => new SPRINKLERSIDEWALL.P(p.U, p.V)).ToList();
        }

        // Finds the room again so a hazard change can be recalculated
        public static Room FindRoom(
            Document hostDoc,
            string key,
            out Transform linkToHost)
        {
            linkToHost = Transform.Identity;

            string[] parts = key.Split(':');

            if (parts.Length != 2)
                return null;

            long linkId;
            long roomId;

            if (!long.TryParse(parts[0], out linkId) ||
                !long.TryParse(parts[1], out roomId))
                return null;

            RevitLinkInstance link =
                hostDoc.GetElement(REVITCOMPAT.NewId(linkId))
                as RevitLinkInstance;

            if (link == null)
                return null;

            Document linkDoc = link.GetLinkDocument();

            if (linkDoc == null)
                return null;

            linkToHost = link.GetTransform();

            return linkDoc.GetElement(REVITCOMPAT.NewId(roomId)) as Room;
        }

        // ==================================================
        // Walls, used as obstacles the sprinklers must clear
        // ==================================================

        private class WallRect
        {
            public List<UV> Poly { get; set; }
            public double MinX { get; set; }
            public double MaxX { get; set; }
            public double MinY { get; set; }
            public double MaxY { get; set; }

            // Its height range in this model, when it could be read
            public bool HasHeight { get; set; }
            public double MinZ { get; set; }
            public double MaxZ { get; set; }
        }

        private static List<WallRect> CollectWalls(
            Document linkDoc,
            Transform toHost)
        {
            var rects = new List<WallRect>();

            var walls =
                new FilteredElementCollector(linkDoc)
                .OfCategory(BuiltInCategory.OST_Walls)
                .WhereElementIsNotElementType()
                .OfClass(typeof(Wall))
                .Cast<Wall>();

            foreach (Wall wall in walls)
            {
                LocationCurve location = wall.Location as LocationCurve;

                if (location == null || location.Curve == null)
                    continue;

                double half;

                try
                {
                    half = wall.Width / 2.0;
                }
                catch
                {
                    continue;
                }

                if (half <= 0)
                    continue;

                // HOW HIGH IT STANDS, in this model: every corner of its
                // box through the link's transform, so a rotated link
                // still gives the right range
                bool hasHeight = false;
                double minZ = 0;
                double maxZ = 0;

                try
                {
                    BoundingBoxXYZ box = wall.get_BoundingBox(null);

                    if (box != null)
                    {
                        minZ = double.MaxValue;
                        maxZ = double.MinValue;

                        foreach (double x in new[] { box.Min.X, box.Max.X })
                        foreach (double y in new[] { box.Min.Y, box.Max.Y })
                        foreach (double z in new[] { box.Min.Z, box.Max.Z })
                        {
                            double hz = toHost.OfPoint(new XYZ(x, y, z)).Z;

                            minZ = Math.Min(minZ, hz);
                            maxZ = Math.Max(maxZ, hz);
                        }

                        hasHeight = true;
                    }
                }
                catch
                {
                    // Unreadable: counted wherever it stands in plan, as
                    // every wall used to be
                }

                // Curved walls become a run of straight pieces
                IList<XYZ> points = location.Curve.Tessellate();

                for (int i = 0; i < points.Count - 1; i++)
                {
                    XYZ a = toHost.OfPoint(points[i]);
                    XYZ b = toHost.OfPoint(points[i + 1]);

                    double dx = b.X - a.X;
                    double dy = b.Y - a.Y;
                    double length = Math.Sqrt(dx * dx + dy * dy);

                    if (length < 1e-6)
                        continue;

                    // Perpendicular, scaled to half the wall thickness
                    double px = -dy / length * half;
                    double py = dx / length * half;

                    var poly = new List<UV>
                    {
                        new UV(a.X + px, a.Y + py),
                        new UV(b.X + px, b.Y + py),
                        new UV(b.X - px, b.Y - py),
                        new UV(a.X - px, a.Y - py)
                    };

                    rects.Add(new WallRect
                    {
                        Poly = poly,
                        MinX = poly.Min(q => q.U),
                        MaxX = poly.Max(q => q.U),
                        MinY = poly.Min(q => q.V),
                        MaxY = poly.Max(q => q.V),
                        HasHeight = hasHeight,
                        MinZ = minZ,
                        MaxZ = maxZ
                    });
                }
            }

            return rects;
        }

        // Only the walls that actually reach this room are worth testing
        private static List<List<UV>> WallsNear(
            List<WallRect> walls,
            SPRINKLERLAYOUT.RoomShape shape,
            bool roomHasHeight,
            double floorZ,
            double ceilingZ)
        {
            var result = new List<List<UV>>();

            if (walls.Count == 0 || shape == null)
                return result;

            double minX;
            double minY;
            double maxX;
            double maxY;

            SPRINKLERLAYOUT.ShapeBounds(shape, out minX, out minY, out maxX, out maxY);

            if (minX > maxX)
                return result;

            const double margin = 1.0;

            foreach (WallRect wall in walls)
            {
                if (wall.MaxX < minX - margin ||
                    wall.MinX > maxX + margin ||
                    wall.MaxY < minY - margin ||
                    wall.MinY > maxY + margin)
                    continue;

                // On another storey: not in this room, whatever its plan
                if (roomHasHeight && wall.HasHeight &&
                    !SPRINKLERLAYOUT.StandsInRoom(wall.MinZ, wall.MaxZ, floorZ, ceilingZ))
                    continue;

                result.Add(wall.Poly);
            }

            return result;
        }

        // ==================================================
        // A room's walls and the doors and windows in them, for a
        // sidewall layout (SPRINKLERSIDEWALL)
        // ==================================================

        // The room's boundary, piece by piece, in this model's XY: a WALL a
        // head can stand on, or what it is instead - glass (a curtain wall),
        // a room separation line, a column. The finish faces, as the
        // outline (SPRINKLERLAYOUT.GetPolygon).
        private static List<SPRINKLERSIDEWALL.Edge> EdgesOf(Room room, SPRINKLERROOMS.Placement where)
        {
            var edges = new List<SPRINKLERSIDEWALL.Edge>();

            IList<IList<BoundarySegment>> loops;

            try
            {
                loops = room.GetBoundarySegments(new SpatialElementBoundaryOptions
                {
                    SpatialElementBoundaryLocation = SpatialElementBoundaryLocation.Finish
                });
            }
            catch
            {
                return edges;
            }

            if (loops == null)
                return edges;

            foreach (IList<BoundarySegment> loop in loops)
            {
                foreach (BoundarySegment segment in loop)
                {
                    Curve curve = segment.GetCurve();

                    if (curve == null)
                        continue;

                    Element element = segment.ElementId == ElementId.InvalidElementId
                        ? null
                        : where.Doc.GetElement(segment.ElementId);

                    string what;
                    bool wall = Standable(element, segment, out what);
                    long id = element is Wall ? element.Id.ToValue() : 0;

                    IList<XYZ> points = curve.Tessellate();

                    for (int i = 0; i < points.Count - 1; i++)
                    {
                        XYZ a = where.ToHost.OfPoint(points[i]);
                        XYZ b = where.ToHost.OfPoint(points[i + 1]);

                        edges.Add(new SPRINKLERSIDEWALL.Edge
                        {
                            A = new SPRINKLERSIDEWALL.P(a.X, a.Y),
                            B = new SPRINKLERSIDEWALL.P(b.X, b.Y),
                            Wall = wall,
                            What = what,
                            Link = where.Id,
                            Id = id
                        });
                    }
                }
            }

            return edges;
        }

        // A wall a sidewall head can stand on - not glass, not a line
        private static bool Standable(Element element, BoundarySegment segment, out string what)
        {
            if (element == null)
            {
                // A wall of a model linked into the link: a wall, though
                // not one to host a head on from here
                bool nested = segment.LinkElementId != ElementId.InvalidElementId;

                what = nested ? "wall (nested link)" : "nothing";
                return nested;
            }

            // A wall of a model linked into the link: the segment names the
            // link instance, LinkElementId the wall in it - a wall, though
            // not one to host a head on from here
            var nestedLink = element as RevitLinkInstance;

            if (nestedLink != null)
            {
                Element inner = null;

                try
                {
                    Document nestedDoc = nestedLink.GetLinkDocument();

                    if (nestedDoc != null && segment.LinkElementId != ElementId.InvalidElementId)
                        inner = nestedDoc.GetElement(segment.LinkElementId);
                }
                catch
                {
                    inner = null;
                }

                var innerWall = inner as Wall;

                if (innerWall != null && innerWall.WallType != null && innerWall.WallType.Kind == WallKind.Curtain)
                {
                    what = "glass wall (nested link)";
                    return false;
                }

                bool isWall = inner == null || innerWall != null;

                what = isWall ? "wall (nested link)" : (inner.Category == null ? "unknown" : inner.Category.Name) + " (nested link)";
                return isWall;
            }

            var wall = element as Wall;

            if (wall != null)
            {
                if (wall.WallType != null && wall.WallType.Kind == WallKind.Curtain)
                {
                    what = "glass wall";
                    return false;
                }

                what = "wall";
                return true;
            }

            if (element.Category != null &&
                element.Category.Id.ToValue() == (long)(int)BuiltInCategory.OST_RoomSeparationLines)
            {
                what = "separation line";
                return false;
            }

            what = element.Category == null ? "unknown" : element.Category.Name;
            return false;
        }

        // A door or a window: its footprint's corners in this model's XY,
        // and its height range
        private class OpeningBox
        {
            public List<SPRINKLERSIDEWALL.P> Corners;
            public double MinX, MinY, MaxX, MaxY;
            public double Z0, Z1;
        }

        private static List<OpeningBox> CollectOpenings(Document doc, Transform toHost)
        {
            var list = new List<OpeningBox>();

            try
            {
                var categories = new ElementMulticategoryFilter(new List<BuiltInCategory>
                {
                    BuiltInCategory.OST_Doors,
                    BuiltInCategory.OST_Windows
                });

                foreach (Element element in new FilteredElementCollector(doc)
                             .WherePasses(categories)
                             .WhereElementIsNotElementType())
                {
                    BoundingBoxXYZ box = element.get_BoundingBox(null);

                    if (box == null)
                        continue;

                    var corners = new List<XYZ>
                    {
                        new XYZ(box.Min.X, box.Min.Y, box.Min.Z),
                        new XYZ(box.Max.X, box.Min.Y, box.Min.Z),
                        new XYZ(box.Max.X, box.Max.Y, box.Min.Z),
                        new XYZ(box.Min.X, box.Max.Y, box.Min.Z)
                    }.Select(toHost.OfPoint).ToList();

                    double top = toHost.OfPoint(box.Max).Z;

                    list.Add(new OpeningBox
                    {
                        Corners = corners.Select(c => new SPRINKLERSIDEWALL.P(c.X, c.Y)).ToList(),
                        MinX = corners.Min(c => c.X),
                        MinY = corners.Min(c => c.Y),
                        MaxX = corners.Max(c => c.X),
                        MaxY = corners.Max(c => c.Y),
                        Z0 = Math.Min(corners[0].Z, top),
                        Z1 = Math.Max(corners[0].Z, top)
                    });
                }
            }
            catch
            {
                // what was read stands
            }

            return list;
        }

        // The doors and windows by the room and on its storey - between its
        // floor and its ceiling - so a door on the floor above is not one
        private static List<List<SPRINKLERSIDEWALL.P>> OpeningsNear(
            IEnumerable<OpeningBox> openings, SPRINKLERLAYOUT.RoomShape shape, double floorZ, double ceilingZ)
        {
            var near = new List<List<SPRINKLERSIDEWALL.P>>();

            if (shape == null || shape.Outer == null || shape.Outer.Count == 0)
                return near;

            double reach = SPRINKLERSIDEWALL.OpeningReachFt;

            double minX = shape.Outer.Min(p => p.U) - reach;
            double minY = shape.Outer.Min(p => p.V) - reach;
            double maxX = shape.Outer.Max(p => p.U) + reach;
            double maxY = shape.Outer.Max(p => p.V) + reach;

            foreach (OpeningBox o in openings)
            {
                if (o.MaxX < minX || o.MinX > maxX || o.MaxY < minY || o.MinY > maxY)
                    continue;

                if (o.Z1 <= floorZ + 0.1 || o.Z0 >= ceilingZ)
                    continue;

                near.Add(o.Corners);
            }

            return near;
        }

        // ==================================================
        // Placing
        // ==================================================

        // Pendent rooms' heads with symbol (hosting as asked); SIDEWALL
        // rooms' with sideSymbol - on the wall's face where the family must
        // be hosted, else free and turned to throw into the room
        // (TurnToThrow; sideTurn = the family type's correction, degrees).
        public static int Place(
            Document hostDoc,
            IEnumerable<RoomPlan> plans,
            FamilySymbol symbol,
            Hosting hosting,
            IEnumerable<long> linkIds,
            FamilySymbol sideSymbol,
            int sideTurn,
            out int failed,
            out int hosted,
            out string note)
        {
            failed = 0;
            hosted = 0;
            int placed = 0;

            note = string.Empty;

            List<RoomPlan> pendent = plans
                .Where(p => !p.Sidewall && p.Points != null && p.Points.Count > 0)
                .ToList();

            List<RoomPlan> sidewall = plans
                .Where(p => p.Sidewall && p.SideHeads != null && p.SideHeads.Count > 0)
                .ToList();

            if (symbol == null)
                pendent.Clear();

            if (sideSymbol == null)
                sidewall.Clear();

            bool wantHost =
                pendent.Count > 0 &&
                (hosting == Hosting.CeilingFace ||
                 (hosting == Hosting.Automatic && NeedsHost(symbol)));

            bool mustHost = NeedsHost(symbol);

            // Each level with its height IN THE MODEL, lowest first - the
            // same coordinates the sprinkler points are in. Never
            // Level.Elevation: see LevelUnder. Corrected on the model's own
            // rooms and spaces (RVTLINKSELECTION.LevelError), the way
            // AUTOVENT's storeys are.
            double levelError = RVTLINKSELECTION.LevelError(hostDoc);

            List<KeyValuePair<Level, double>> levels =
                new FilteredElementCollector(hostDoc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .Select(l => new KeyValuePair<Level, double>(
                    l, RVTLINKSELECTION.InternalZ(l) + levelError))
                .OrderBy(l => l.Value)
                .ToList();

            // The ticked links, and the placements the rooms' ceilings were
            // found in - an ID model's, ticked or not (SPRINKLERROOMS)
            List<long> faceLinks = (linkIds ?? Enumerable.Empty<long>())
                .Concat(pendent.Select(p => p.CeilingLinkId).Where(id => id != 0))
                .Distinct()
                .ToList();

            List<CeilingFace> faces = wantHost
                ? CollectCeilingFaces(hostDoc, faceLinks)
                : new List<CeilingFace>();

            var notes = new List<string>();

            if (wantHost && faces.Count == 0)
            {
                notes.Add(mustHost
                    ? "No ceiling faces were found, and the pendent family must be hosted."
                    : "No ceiling faces were found, so the pendent heads were placed unhosted.");

                if (mustHost)
                {
                    failed += pendent.Sum(p => p.Points.Count);
                    pendent.Clear();
                }
            }

            int onWall = 0;
            int unturned = 0;

            using (Transaction t = new Transaction(hostDoc, "Place sprinklers"))
            {
                t.Start();

                foreach (FamilySymbol s in new[] { pendent.Count > 0 ? symbol : null, sidewall.Count > 0 ? sideSymbol : null })
                {
                    if (s != null && !s.IsActive)
                    {
                        s.Activate();
                        hostDoc.Regenerate();
                    }
                }

                foreach (RoomPlan plan in pendent)
                {
                    foreach (XYZ point in plan.Points)
                    {
                        FamilyInstance instance = null;

                        if (wantHost && faces.Count > 0)
                        {
                            instance = PlaceOnFace(hostDoc, point, symbol, faces);

                            if (instance != null)
                            {
                                hosted++;
                                placed++;
                                continue;
                            }

                            // A family that must be hosted cannot fall back
                            if (mustHost)
                            {
                                failed++;
                                continue;
                            }
                        }

                        instance = PlaceFree(hostDoc, point, symbol, levels);

                        if (instance != null)
                            placed++;
                        else
                            failed++;
                    }
                }

                // SIDEWALL: hosted on the wall's face, or free and turned -
                // turned after one regeneration, when every head can say
                // which way it throws
                bool sideHosted = NeedsHost(sideSymbol);
                var toTurn = new List<KeyValuePair<FamilyInstance, XYZ>>();

                foreach (RoomPlan plan in sidewall)
                {
                    for (int i = 0; i < plan.SideHeads.Count && i < plan.Points.Count; i++)
                    {
                        SPRINKLERSIDEWALL.Head head = plan.SideHeads[i];
                        XYZ point = plan.Points[i];
                        XYZ throwTo = new XYZ(head.Throw.X, head.Throw.Y, 0);

                        FamilyInstance instance = sideHosted
                            ? PlaceOnWall(hostDoc, head, point.Z, sideSymbol, throwTo)
                            : PlaceFree(hostDoc, point, sideSymbol, levels);

                        if (instance == null)
                        {
                            failed++;
                            continue;
                        }

                        placed++;

                        if (sideHosted)
                            onWall++;
                        else
                            toTurn.Add(new KeyValuePair<FamilyInstance, XYZ>(instance, throwTo));
                    }
                }

                if (toTurn.Count > 0)
                {
                    hostDoc.Regenerate();

                    foreach (KeyValuePair<FamilyInstance, XYZ> head in toTurn)
                    {
                        if (!TurnToThrow(hostDoc, head.Key, head.Value, sideTurn))
                            unturned++;
                    }
                }

                t.Commit();
            }

            if (wantHost && faces.Count > 0 && !mustHost)
            {
                int free = pendent.Sum(p => p.Points.Count) - hosted;

                if (free > 0)
                    notes.Add(free + " pendent head(s) found no ceiling face and were placed unhosted.");
            }

            if (onWall > 0)
                notes.Add(onWall + " sidewall head(s) hosted on the wall face.");

            if (unturned > 0)
                notes.Add(unturned + " sidewall head(s) could not be turned - the family does not say which way it throws.");

            note = string.Join(Environment.NewLine, notes);

            return placed;
        }

        // A head with no host, at the point, on the level under it
        private static FamilyInstance PlaceFree(
            Document hostDoc, XYZ point, FamilySymbol symbol, List<KeyValuePair<Level, double>> levels)
        {
            try
            {
                Level level = LevelUnder(levels, point.Z);

                return level == null
                    ? hostDoc.Create.NewFamilyInstance(point, symbol, StructuralType.NonStructural)
                    : hostDoc.Create.NewFamilyInstance(point, symbol, level, StructuralType.NonStructural);
            }
            catch
            {
                return null;
            }
        }

        // A FACE-BASED SIDEWALL HEAD on the room's side of its wall: the side
        // face nearest the head (the wall's finish face is 100 mm behind it),
        // at the head's height, the family's X along the wall
        private static FamilyInstance PlaceOnWall(
            Document hostDoc, SPRINKLERSIDEWALL.Head head, double z, FamilySymbol symbol, XYZ throwTo)
        {
            try
            {
                if (head.Link == 0 || head.Id == 0)
                    return null;

                var link = hostDoc.GetElement(REVITCOMPAT.NewId(head.Link)) as RevitLinkInstance;
                Document doc = link == null ? null : link.GetLinkDocument();

                if (doc == null)
                    return null;

                var wall = doc.GetElement(REVITCOMPAT.NewId(head.Id)) as Wall;

                if (wall == null)
                    return null;

                Transform toHost = link.GetTransform();
                XYZ local = toHost.Inverse.OfPoint(new XYZ(head.OnWall.X, head.OnWall.Y, z));

                Reference best = null;
                XYZ bestPoint = null;
                double bestDistance = double.MaxValue;

                foreach (ShellLayerType shell in new[] { ShellLayerType.Interior, ShellLayerType.Exterior })
                {
                    foreach (Reference side in HostObjectUtils.GetSideFaces(wall, shell))
                    {
                        var face = wall.GetGeometryObjectFromReference(side) as Face;
                        IntersectionResult hit = face == null ? null : face.Project(local);

                        if (hit != null && hit.Distance < bestDistance)
                        {
                            best = side;
                            bestPoint = hit.XYZPoint;
                            bestDistance = hit.Distance;
                        }
                    }
                }

                if (best == null)
                    return null;

                return hostDoc.Create.NewFamilyInstance(
                    best.CreateLinkReference(link),
                    toHost.OfPoint(bestPoint),
                    new XYZ(-throwTo.Y, throwTo.X, 0),
                    symbol);
            }
            catch
            {
                return null;
            }
        }

        // TURNS A FREE SIDEWALL HEAD to throw the way wanted: which way it
        // throws now (ThrowOf), corrected by the family type's turn, is
        // swung round onto it about the head's own point. False: the head
        // does not say which way it throws.
        private static bool TurnToThrow(Document doc, FamilyInstance instance, XYZ wanted, int turnDegrees)
        {
            try
            {
                XYZ now = ThrowOf(instance);
                var location = instance.Location as LocationPoint;

                if (now == null || location == null)
                    return false;

                double t = turnDegrees * Math.PI / 180;

                now = new XYZ(
                    now.X * Math.Cos(t) - now.Y * Math.Sin(t),
                    now.X * Math.Sin(t) + now.Y * Math.Cos(t),
                    0);

                double angle = Math.Atan2(
                    now.X * wanted.Y - now.Y * wanted.X,
                    now.X * wanted.X + now.Y * wanted.Y);

                if (Math.Abs(angle) > 1e-6)
                {
                    ElementTransformUtils.RotateElement(
                        doc,
                        instance.Id,
                        Line.CreateBound(location.Point, location.Point + XYZ.BasisZ),
                        angle);
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        // Which way a head throws, flat: AWAY FROM ITS PIPE CONNECTOR where
        // that lies flat (a horizontal sidewall's inlet points at the wall),
        // else the family's facing, else its hand
        private static XYZ ThrowOf(FamilyInstance instance)
        {
            try
            {
                MEPModel mep = instance.MEPModel;
                ConnectorSet connectors = mep == null || mep.ConnectorManager == null
                    ? null
                    : mep.ConnectorManager.Connectors;

                if (connectors != null)
                {
                    foreach (Connector connector in connectors)
                    {
                        if (connector.Domain != Domain.DomainPiping)
                            continue;

                        XYZ z = connector.CoordinateSystem.BasisZ;

                        if (Math.Abs(z.Z) < 0.7)
                            return new XYZ(-z.X, -z.Y, 0).Normalize();
                    }
                }
            }
            catch
            {
                // the facing, then
            }

            foreach (XYZ direction in new[] { instance.FacingOrientation, instance.HandOrientation })
            {
                if (direction == null)
                    continue;

                var flat = new XYZ(direction.X, direction.Y, 0);

                if (flat.GetLength() > 1e-6)
                    return flat.Normalize();
            }

            return null;
        }

        // ==================================================
        // Ceiling faces, from this model and from the links
        // ==================================================

        private class CeilingFace
        {
            public Reference Reference { get; set; }
            public double MinX { get; set; }
            public double MaxX { get; set; }
            public double MinY { get; set; }
            public double MaxY { get; set; }
            public double Z { get; set; }
        }

        private static List<CeilingFace> CollectCeilingFaces(
            Document hostDoc,
            IEnumerable<long> linkIds)
        {
            var faces = new List<CeilingFace>();

            // Ceilings modelled in the MEP file itself
            AddFaces(hostDoc, null, Transform.Identity, faces);

            if (linkIds == null)
                return faces;

            foreach (long linkId in linkIds)
            {
                RevitLinkInstance link =
                    hostDoc.GetElement(REVITCOMPAT.NewId(linkId))
                    as RevitLinkInstance;

                if (link == null)
                    continue;

                Document linkDoc = link.GetLinkDocument();

                if (linkDoc == null)
                    continue;

                AddFaces(linkDoc, link, link.GetTransform(), faces);
            }

            return faces;
        }

        private static void AddFaces(
            Document doc,
            RevitLinkInstance link,
            Transform toHost,
            List<CeilingFace> faces)
        {
            var options = new Options
            {
                ComputeReferences = true,
                IncludeNonVisibleObjects = false,
                DetailLevel = ViewDetailLevel.Fine
            };

            var ceilings =
                new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_Ceilings)
                .WhereElementIsNotElementType();

            foreach (Element ceiling in ceilings)
            {
                GeometryElement geometry = ceiling.get_Geometry(options);

                if (geometry == null)
                    continue;

                foreach (GeometryObject item in geometry)
                {
                    Solid solid = item as Solid;

                    if (solid == null)
                        continue;

                    foreach (Face face in solid.Faces)
                    {
                        PlanarFace planar = face as PlanarFace;

                        if (planar == null)
                            continue;

                        // Only the underside of the ceiling
                        XYZ normal = toHost.OfVector(planar.FaceNormal);

                        if (normal.Z > -0.9)
                            continue;

                        if (planar.Reference == null)
                            continue;

                        Reference reference = link == null
                            ? planar.Reference
                            : planar.Reference.CreateLinkReference(link);

                        if (reference == null)
                            continue;

                        BoundingBoxUV bounds = planar.GetBoundingBox();

                        if (bounds == null)
                            continue;

                        XYZ a = toHost.OfPoint(planar.Evaluate(bounds.Min));
                        XYZ b = toHost.OfPoint(planar.Evaluate(bounds.Max));

                        faces.Add(new CeilingFace
                        {
                            Reference = reference,
                            MinX = Math.Min(a.X, b.X),
                            MaxX = Math.Max(a.X, b.X),
                            MinY = Math.Min(a.Y, b.Y),
                            MaxY = Math.Max(a.Y, b.Y),
                            Z = toHost.OfPoint(
                                planar.Evaluate(bounds.Min)).Z
                        });
                    }
                }
            }
        }

        private static FamilyInstance PlaceOnFace(
            Document hostDoc,
            XYZ point,
            FamilySymbol symbol,
            List<CeilingFace> faces)
        {
            // The face whose elevation is closest to the point we planned
            CeilingFace best = null;
            double bestDelta = double.MaxValue;

            foreach (CeilingFace face in faces)
            {
                if (point.X < face.MinX - 0.1 ||
                    point.X > face.MaxX + 0.1 ||
                    point.Y < face.MinY - 0.1 ||
                    point.Y > face.MaxY + 0.1)
                    continue;

                double delta = Math.Abs(face.Z - point.Z);

                if (delta < bestDelta)
                {
                    bestDelta = delta;
                    best = face;
                }
            }

            if (best == null)
                return null;

            try
            {
                return hostDoc.Create.NewFamilyInstance(
                    best.Reference,
                    new XYZ(point.X, point.Y, best.Z),
                    XYZ.BasisX,
                    symbol);
            }
            catch
            {
                return null;
            }
        }

        // THE LEVEL OF THE FLOOR UNDER THE SPRINKLER: the highest level at
        // or below it. The placement keeps the point exactly where it is
        // ("the physical location where the instance is to be placed"),
        // so the level is only the sprinkler's reference level and
        // offset - but that is what schedules, views and tags by level
        // go on. Below every level, the lowest one.
        //
        // It was NearestLevel, and that was wrong twice:
        //
        // - IT COMPARED Level.Elevation WITH A POINT. A point is in the
        //   model's internal coordinates; Level.Elevation is measured
        //   from the project base point or the SURVEY POINT, as the level
        //   type says - see RVTLINKSELECTION.InternalZ, which AUTOVENT
        //   needed for the same reason (its rooms landed a level up).
        // - "NEAREST" IS USUALLY THE LEVEL ABOVE. A ceiling at 2.7 m in a
        //   4 m storey is 1.3 m from the slab over it and 2.7 m from its
        //   floor, so nearly every head was tied to the floor above with
        //   a negative offset. Revit itself gives a sprinkler placed in a
        //   plan view that plan's level - the floor below. On a model
        //   typed to the survey point the first fault happened to undo
        //   the second, which is why fixing one alone would have moved
        //   those models' heads onto the level above.
        private static Level LevelUnder(
            List<KeyValuePair<Level, double>> levels, double z)
        {
            if (levels.Count == 0)
                return null;

            // A head sitting exactly on a level counts as on it
            const double Tolerance = 1e-6;

            Level under = levels[0].Key;

            foreach (KeyValuePair<Level, double> level in levels)
            {
                if (level.Value > z + Tolerance)
                    break;

                under = level.Key;
            }

            return under;
        }

        public static List<FamilySymbol> GetSprinklerSymbols(Document hostDoc)
        {
            return new FilteredElementCollector(hostDoc)
                .OfCategory(BuiltInCategory.OST_Sprinklers)
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .OrderBy(s => s.FamilyName)
                .ThenBy(s => s.Name)
                .ToList();
        }
    }
}
