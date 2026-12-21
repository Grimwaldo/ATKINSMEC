using Autodesk.Revit.DB;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ATKINSMEC
{
    // Moves things in this model onto their counterparts in a linked
    // model - the architect's / interior designer's plans are the
    // authority for where a diffuser, a light, a socket or a detector
    // sits, and for how high.
    //
    // Air terminals at first; since 2026-12-21 (user: "should also work
    // for lighting fixtures and fire protection elements such as
    // electrical fixtures, ... also for wall mounted electrical
    // fixtures") lights, lighting devices, electrical fixtures, fire alarm
    // devices, sprinklers and fire protection too - each matched ONLY to
    // its own kind (ALIGNMATCH).
    //
    // The matching is ALIGNMATCH (Revit-free, tested): reach in PLAN,
    // never more than MaxHeightMm apart in height, ranked in 3D.
    public class ALIGNTERMINALS
    {
        // What can be aligned, in the order the window lists them. Every
        // one of these categories exists in Revit 2022 to 2027.
        public class Kind
        {
            public BuiltInCategory Category;
            public string Label;    // the window's list
            public string Name;     // the table's Kind column

            public long Id
            {
                get { return (long)Category; }
            }
        }

        public static readonly List<Kind> Kinds = new List<Kind>
        {
            new Kind { Category = BuiltInCategory.OST_DuctTerminal, Label = "Air terminals", Name = "Air terminal" },
            new Kind { Category = BuiltInCategory.OST_LightingFixtures, Label = "Lighting fixtures", Name = "Lighting fixture" },
            new Kind { Category = BuiltInCategory.OST_LightingDevices, Label = "Lighting devices (switches)", Name = "Lighting device" },
            new Kind { Category = BuiltInCategory.OST_ElectricalFixtures, Label = "Electrical fixtures (sockets)", Name = "Electrical fixture" },
            new Kind { Category = BuiltInCategory.OST_FireAlarmDevices, Label = "Fire alarm devices", Name = "Fire alarm device" },
            new Kind { Category = BuiltInCategory.OST_Sprinklers, Label = "Sprinklers", Name = "Sprinkler" },
            new Kind { Category = BuiltInCategory.OST_FireProtection, Label = "Fire protection", Name = "Fire protection" }
        };

        public static Kind KindOf(long category)
        {
            return Kinds.FirstOrDefault(k => k.Id == category);
        }

        public class Options
        {
            // How far a terminal may be from its architectural
            // counterpart, IN PLAN, and still be considered the same one
            public double MaxDistanceMm = 1500;

            // Never matched further apart in height than this - keeps a
            // match on its own floor (typical floors stack exactly).
            // 0 or less: no limit
            public double MaxHeightMm = 2000;

            public bool MatchElevation = true;

            // Restrict a match to terminals that are the same family, or
            // the same family and type
            public bool SameFamily;
            public bool SameType;

            public List<long> LinkIds = new List<long>();

            // The kinds (categories) to align; empty means none
            public HashSet<long> Kinds = new HashSet<long>();

            // Restricts the work to these elements. Empty means every one
            // of the ticked kinds in the model.
            public HashSet<long> OnlyTerminals = new HashSet<long>();
        }

        public class Match
        {
            public long TerminalId { get; set; }
            public string TerminalName { get; set; }
            public string KindName { get; set; }
            public string LinkName { get; set; }
            public string TargetName { get; set; }

            // Where it is, and where it will be: the linked one's point,
            // or as near it as its host lets it go (along its wall, across
            // its ceiling)
            public XYZ From { get; set; }
            public XYZ To { get; set; }

            public double PlanDistanceMm { get; set; }
            public double RiseMm { get; set; }

            // What "Turn to match" turns it by, in plan, to face the way
            // the linked one does. NaN = it cannot be turned here (held
            // to a wall face) or one of the two has no direction.
            public double TurnDegrees { get; set; } = double.NaN;
            public bool Turned { get; set; }

            // "a duct" / "a pipe" when it is joined to one: moving it
            // drags that, so the window leaves it unticked
            public string Joined { get; set; }

            // Said beside it, moved or not: what its host keeps, a length
            // that differs, a joint that came off
            public string Note { get; set; }

            // Why it cannot be aligned, or what went wrong when it was
            public string Problem { get; set; }
            public bool Moved { get; set; }

            public bool CanMove
            {
                get { return To != null && string.IsNullOrEmpty(Problem); }
            }

            public bool CanTurn
            {
                get { return !double.IsNaN(TurnDegrees) && Math.Abs(TurnDegrees) >= 0.5; }
            }
        }

        // Where a thing is: its insertion point, or the middle of the
        // line a line-based family (a strip light) is drawn along
        private class Spot
        {
            public XYZ Point;
            public XYZ Direction;   // in plan, unit; null if none
            public bool IsLine;
            public double Length;   // a line's, feet
        }

        private class Candidate
        {
            public Spot Spot;
            public long Kind;
            public string Family;
            public string Type;
            public string LinkName;
        }

        // ==================================================
        // Finding the matches
        // ==================================================

        public static List<Match> Plan(Document doc, Options options)
        {
            var matches = new List<Match>();

            if (doc == null || options == null)
                return matches;

            double maxFeet = ToFeet(options.MaxDistanceMm);
            double maxRise = options.MaxHeightMm > 0 ? ToFeet(options.MaxHeightMm) : 0;

            List<Candidate> targets = CollectFromLinks(doc, options);

            List<FamilyInstance> scope = InScope(doc, options);

            // What the matching needs, read off the model once; the
            // matching itself is ALIGNMATCH, Revit-free and tested
            var ours = new List<ALIGNMATCH.Point>();
            var byId = new Dictionary<long, FamilyInstance>();
            var spots = new Dictionary<long, Spot>();

            foreach (FamilyInstance item in scope)
            {
                long id = item.Id.ToValue();
                Spot spot = SpotOf(item);

                string problem = null;

                if (spot == null)
                    problem = "no insertion point to move";
                else if (item.SuperComponent != null)
                    problem = "part of another family - it moves with that";

                if (problem != null)
                {
                    matches.Add(new Match
                    {
                        TerminalId = id,
                        TerminalName = NameOf(item),
                        KindName = KindName(item),
                        Problem = problem
                    });

                    continue;
                }

                byId[id] = item;
                spots[id] = spot;

                ours.Add(new ALIGNMATCH.Point
                {
                    Id = id,
                    X = spot.Point.X,
                    Y = spot.Point.Y,
                    Z = spot.Point.Z,
                    Kind = CategoryOf(item),
                    Family = FamilyOf(item),
                    Type = TypeOf(item)
                });
            }

            List<ALIGNMATCH.Point> theirs = targets
                .Select(c => new ALIGNMATCH.Point
                {
                    X = c.Spot.Point.X,
                    Y = c.Spot.Point.Y,
                    Z = c.Spot.Point.Z,
                    Kind = c.Kind,
                    Family = c.Family,
                    Type = c.Type
                })
                .ToList();

            var used = new HashSet<long>();

            foreach (ALIGNMATCH.Pair pair in ALIGNMATCH.Match(
                         ours, theirs, maxFeet, options.SameFamily, options.SameType, maxRise))
            {
                FamilyInstance item = byId[pair.TerminalId];
                Spot spot = spots[pair.TerminalId];
                Candidate target = targets[pair.Target];

                used.Add(pair.TerminalId);

                matches.Add(Planned(item, spot, target, options));
            }

            // Everything left over had nothing near enough
            foreach (FamilyInstance item in scope)
            {
                long id = item.Id.ToValue();

                if (used.Contains(id))
                    continue;

                if (matches.Any(m => m.TerminalId == id))
                    continue;

                matches.Add(new Match
                {
                    TerminalId = id,
                    TerminalName = NameOf(item),
                    KindName = KindName(item),
                    Problem = "no " + Lower(KindName(item)) + " within " +
                              options.MaxDistanceMm.ToString("N0") + " mm" +
                              (options.MaxHeightMm > 0
                                  ? " on plan and " + options.MaxHeightMm.ToString("N0") +
                                    " mm up or down"
                                  : string.Empty)
                });
            }

            matches.Sort((a, b) =>
            {
                // Anything actionable first, farthest move at the top of
                // it - those are the ones worth looking at
                if (a.CanMove != b.CanMove)
                    return a.CanMove ? -1 : 1;

                return b.PlanDistanceMm.CompareTo(a.PlanDistanceMm);
            });

            return matches;
        }

        // Where one item goes, and what will be said about it
        private static Match Planned(
            FamilyInstance item, Spot spot, Candidate target, Options options)
        {
            XYZ from = spot.Point;
            XYZ to = target.Spot.Point;

            if (!options.MatchElevation)
                to = new XYZ(to.X, to.Y, from.Z);

            var notes = new List<string>();

            // HELD BY ITS HOST: a face-based socket on the linked wall can
            // only slide along that wall, a ceiling-hosted light only
            // across its ceiling. The move is laid in that plane, and what
            // is left over is said, never forced - it is never rehosted.
            XYZ normal = HeldBy(item);

            bool onWall = normal != null && Math.Abs(normal.Z) < 0.5;

            if (normal != null)
            {
                XYZ move = to - from;
                double off = move.DotProduct(normal);

                to = from + (move - normal * off);

                double offMm = FromFeet(Math.Abs(off));

                if (offMm > 1.0)
                {
                    if (onWall)
                        notes.Add("stays on its wall; the linked one is " +
                                  offMm.ToString("N0") + " mm off it");
                    else
                        notes.Add("height held by its host; the linked one is " +
                                  offMm.ToString("N0") + " mm " +
                                  (target.Spot.Point.Z > from.Z ? "higher" : "lower"));
                }
            }

            // A strip light keeps its own length
            if (spot.IsLine && target.Spot.IsLine &&
                FromFeet(Math.Abs(spot.Length - target.Spot.Length)) > 10.0)
            {
                notes.Add("length kept: " + FromFeet(spot.Length).ToString("N0") +
                          " mm here, " + FromFeet(target.Spot.Length).ToString("N0") +
                          " mm linked");
            }

            string joined = JoinedTo(item);

            if (joined != null)
                notes.Add("joined to " + joined + " - moving it drags that");

            return new Match
            {
                TerminalId = item.Id.ToValue(),
                TerminalName = NameOf(item),
                KindName = KindName(item),
                LinkName = target.LinkName,
                TargetName = target.Family + " : " + target.Type,
                From = from,
                To = to,
                PlanDistanceMm = FromFeet(PlanDistance(from, to)),
                RiseMm = FromFeet(to.Z - from.Z),
                TurnDegrees = onWall ? double.NaN : TurnBetween(spot, target.Spot),
                Joined = joined,
                Note = notes.Count == 0 ? null : string.Join("; ", notes)
            };
        }

        // ==================================================
        // Moving them
        // ==================================================

        // Must be called inside a transaction. turn: also turn each one
        // that can be to face the way its linked one does.
        public static int Apply(Document doc, IEnumerable<Match> matches, bool turn)
        {
            int moved = 0;

            foreach (Match match in matches)
            {
                if (!match.CanMove)
                    continue;

                var item = doc.GetElement(
                    REVITCOMPAT.NewId(match.TerminalId)) as FamilyInstance;

                if (item == null)
                {
                    match.Problem = "no longer in the model";
                    continue;
                }

                Spot before = SpotOf(item);

                if (before == null)
                {
                    match.Problem = "no insertion point to move";
                    continue;
                }

                bool wasJoined = JoinedTo(item) != null;

                try
                {
                    XYZ move = match.To - before.Point;

                    if (move.GetLength() > 1e-9)
                        ElementTransformUtils.MoveElement(doc, item.Id, move);
                }
                catch (Exception ex)
                {
                    match.Problem = Short(ex.Message);
                    continue;
                }

                // Turned about the point it now stands on, so where it
                // stands is unchanged
                if (turn && match.CanTurn)
                {
                    try
                    {
                        Line axis = Line.CreateBound(match.To, match.To + XYZ.BasisZ);

                        ElementTransformUtils.RotateElement(
                            doc, item.Id, axis, match.TurnDegrees * Math.PI / 180.0);

                        match.Turned = true;
                    }
                    catch (Exception ex)
                    {
                        match.Note = Add(match.Note, "not turned: " + Short(ex.Message));
                    }
                }

                // A host can quietly put it somewhere else. Say so rather
                // than reporting a success that did not happen.
                Spot after = SpotOf(item);

                if (after == null)
                {
                    match.Moved = true;
                    moved++;

                    continue;
                }

                double offMm = FromFeet(after.Point.DistanceTo(match.To));

                if (offMm > 1.0)
                {
                    double planOffMm =
                        FromFeet(PlanDistance(after.Point, match.To));

                    match.Problem = planOffMm <= 1.0
                        ? "aligned in plan; elevation held by its host"
                        : "host would not let it move (" +
                          offMm.ToString("N0") + " mm out)";

                    continue;
                }

                // Read from the model: did the duct or pipe stay on?
                if (wasJoined && JoinedTo(item) == null)
                    match.Note = Add(match.Note, "its " + Bare(match.Joined) + " came off - rejoin it");

                match.Moved = true;
                moved++;
            }

            return moved;
        }

        // ==================================================
        // Collecting
        // ==================================================

        // The elements this run is allowed to touch
        private static List<FamilyInstance> InScope(
            Document doc, Options options)
        {
            var scope = new List<FamilyInstance>();

            bool everything = options.OnlyTerminals == null ||
                              options.OnlyTerminals.Count == 0;

            foreach (FamilyInstance item in Items(doc, options.Kinds))
            {
                if (everything ||
                    options.OnlyTerminals.Contains(item.Id.ToValue()))
                    scope.Add(item);
            }

            return scope;
        }

        // Every family instance of the kinds given
        private static IEnumerable<FamilyInstance> Items(
            Document doc, IEnumerable<long> kinds)
        {
            var categories = new List<BuiltInCategory>();

            foreach (Kind kind in Kinds)
            {
                if (kinds != null && kinds.Contains(kind.Id))
                    categories.Add(kind.Category);
            }

            if (categories.Count == 0)
                return Enumerable.Empty<FamilyInstance>();

            return new FilteredElementCollector(doc)
                .WherePasses(new ElementMulticategoryFilter(categories))
                .WhereElementIsNotElementType()
                .OfClass(typeof(FamilyInstance))
                .Cast<FamilyInstance>();
        }

        private static List<Candidate> CollectFromLinks(
            Document doc, Options options)
        {
            var found = new List<Candidate>();

            foreach (long linkId in options.LinkIds)
            {
                var link = doc.GetElement(REVITCOMPAT.NewId(linkId))
                    as RevitLinkInstance;

                if (link == null)
                    continue;

                Document linkDoc = link.GetLinkDocument();

                if (linkDoc == null)
                    continue;

                Transform transform = link.GetTransform();

                foreach (FamilyInstance item in Items(linkDoc, options.Kinds))
                {
                    Spot spot = SpotOf(item);

                    if (spot == null)
                        continue;

                    found.Add(new Candidate
                    {
                        // The link has its own origin and rotation
                        Spot = new Spot
                        {
                            Point = transform.OfPoint(spot.Point),
                            Direction = spot.Direction == null
                                ? null
                                : InPlan(transform.OfVector(spot.Direction)),
                            IsLine = spot.IsLine,
                            Length = spot.Length
                        },
                        Kind = CategoryOf(item),
                        Family = FamilyOf(item),
                        Type = TypeOf(item),
                        LinkName = linkDoc.Title
                    });
                }
            }

            return found;
        }

        public static int CountInLinks(Document doc, Options options)
        {
            return CollectFromLinks(doc, options).Count;
        }

        // How many of each kind this model has, by category
        public static Dictionary<long, int> CountInModel(Document doc)
        {
            var counts = Kinds.ToDictionary(k => k.Id, k => 0);

            foreach (FamilyInstance item in Items(doc, counts.Keys.ToList()))
            {
                long category = CategoryOf(item);

                if (counts.ContainsKey(category))
                    counts[category]++;
            }

            return counts;
        }

        // ==================================================
        // Reading one
        // ==================================================

        private static Spot SpotOf(FamilyInstance instance)
        {
            if (instance == null)
                return null;

            Location location = instance.Location;

            if (location is LocationPoint point)
            {
                return new Spot
                {
                    Point = point.Point,
                    Direction = Facing(instance)
                };
            }

            // A line-based family - a strip light - goes by its middle
            if (location is LocationCurve line &&
                line.Curve != null && line.Curve.IsBound)
            {
                Curve curve = line.Curve;

                return new Spot
                {
                    Point = curve.Evaluate(0.5, true),
                    Direction = InPlan(curve.GetEndPoint(1) - curve.GetEndPoint(0)),
                    IsLine = true,
                    Length = curve.Length
                };
            }

            return null;
        }

        // The way it faces, in plan; its hand where the facing is upright
        private static XYZ Facing(FamilyInstance instance)
        {
            try
            {
                return InPlan(instance.FacingOrientation) ??
                       InPlan(instance.HandOrientation);
            }
            catch
            {
                return null;
            }
        }

        // The plane its host holds it to - as that plane's normal - or
        // null when nothing holds it (placed on a level, or free)
        private static XYZ HeldBy(FamilyInstance instance)
        {
            Element host;

            try
            {
                host = instance.Host;
            }
            catch
            {
                return null;
            }

            if (host == null || host is Level)
                return null;

            // Face-based (on a linked wall or ceiling, or one here): the
            // family's own Z is the face's normal
            try
            {
                if (instance.HostFace != null)
                    return Unit(instance.GetTransform().BasisZ);
            }
            catch
            {
                // no face to read - try the host below
            }

            var plane = host as ReferencePlane;

            if (plane != null)
                return Unit(plane.Normal);

            // Wall-based: it faces out of its wall
            if (host is Wall)
                return Facing(instance) ?? Unit(((Wall)host).Orientation);

            // A ceiling, floor or roof
            return XYZ.BasisZ;
        }

        // The angle in plan, degrees, that turns ours to face the way
        // theirs does: (-180, 180]; a line has no head, so (-90, 90]
        private static double TurnBetween(Spot ours, Spot theirs)
        {
            if (ours.Direction == null || theirs.Direction == null)
                return double.NaN;

            double angle = Math.Atan2(
                ours.Direction.X * theirs.Direction.Y - ours.Direction.Y * theirs.Direction.X,
                ours.Direction.X * theirs.Direction.X + ours.Direction.Y * theirs.Direction.Y)
                * 180.0 / Math.PI;

            if (ours.IsLine || theirs.IsLine)
            {
                if (angle > 90)
                    angle -= 180;
                else if (angle <= -90)
                    angle += 180;
            }

            return angle;
        }

        // "a duct" / "a pipe" when one is joined to it, else null
        private static string JoinedTo(FamilyInstance instance)
        {
            ConnectorSet connectors;

            try
            {
                MEPModel model = instance.MEPModel;

                if (model == null || model.ConnectorManager == null)
                    return null;

                connectors = model.ConnectorManager.Connectors;
            }
            catch
            {
                return null;
            }

            foreach (Connector connector in connectors)
            {
                try
                {
                    if (connector.Domain != Domain.DomainHvac &&
                        connector.Domain != Domain.DomainPiping)
                        continue;

                    if (!connector.IsConnected)
                        continue;

                    foreach (Connector other in connector.AllRefs)
                    {
                        Element owner = other.Owner;

                        if (owner == null || owner.Id == instance.Id)
                            continue;

                        // By CATEGORY: insulation is an MEPCurve too, and
                        // the system is in AllRefs as well
                        if (!Physical(owner))
                            continue;

                        return connector.Domain == Domain.DomainHvac
                            ? "a duct"
                            : "a pipe";
                    }
                }
                catch
                {
                    // a connector that will not answer is not a joint
                }
            }

            return null;
        }

        private static readonly BuiltInCategory[] Pipework =
        {
            BuiltInCategory.OST_DuctCurves,
            BuiltInCategory.OST_FlexDuctCurves,
            BuiltInCategory.OST_DuctFitting,
            BuiltInCategory.OST_DuctAccessory,
            BuiltInCategory.OST_PipeCurves,
            BuiltInCategory.OST_FlexPipeCurves,
            BuiltInCategory.OST_PipeFitting,
            BuiltInCategory.OST_PipeAccessory,
            BuiltInCategory.OST_MechanicalEquipment
        };

        private static bool Physical(Element element)
        {
            if (element.Category == null)
                return false;

            long id = element.Category.Id.ToValue();

            return Pipework.Any(c => (long)c == id);
        }

        // ==================================================
        // Small helpers
        // ==================================================

        // The grid, the matching and its filter are ALIGNMATCH (Revit-free)

        private static double PlanDistance(XYZ a, XYZ b)
        {
            double dx = a.X - b.X;
            double dy = a.Y - b.Y;

            return Math.Sqrt(dx * dx + dy * dy);
        }

        // Flat and of unit length; null when it points (nearly) straight
        // up or down
        private static XYZ InPlan(XYZ v)
        {
            if (v == null)
                return null;

            double length = Math.Sqrt(v.X * v.X + v.Y * v.Y);

            if (length < 0.5 * Math.Max(1e-9, v.GetLength()))
                return null;

            return new XYZ(v.X / length, v.Y / length, 0);
        }

        private static XYZ Unit(XYZ v)
        {
            if (v == null || v.GetLength() < 1e-9)
                return null;

            return v.Normalize();
        }

        private static long CategoryOf(Element element)
        {
            return element.Category == null ? 0 : element.Category.Id.ToValue();
        }

        private static string KindName(FamilyInstance instance)
        {
            Kind kind = KindOf(CategoryOf(instance));

            return kind == null ? string.Empty : kind.Name;
        }

        private static string FamilyOf(FamilyInstance instance)
        {
            if (instance.Symbol == null || instance.Symbol.Family == null)
                return string.Empty;

            return instance.Symbol.Family.Name;
        }

        private static string TypeOf(FamilyInstance instance)
        {
            return instance.Symbol == null
                ? string.Empty
                : instance.Symbol.Name;
        }

        private static string NameOf(FamilyInstance instance)
        {
            return FamilyOf(instance) + " : " + TypeOf(instance);
        }

        private static string Lower(string text)
        {
            return string.IsNullOrEmpty(text) ? "match" : text.ToLowerInvariant();
        }

        // "a duct" -> "duct"
        private static string Bare(string joined)
        {
            if (string.IsNullOrEmpty(joined))
                return "duct or pipe";

            return joined.StartsWith("a ") ? joined.Substring(2) : joined;
        }

        private static string Add(string note, string more)
        {
            return string.IsNullOrEmpty(note) ? more : note + "; " + more;
        }

        private static string Short(string message)
        {
            if (string.IsNullOrEmpty(message))
                return "could not be moved";

            message = message.Replace("\r", " ").Replace("\n", " ").Trim();

            return message.Length <= 90
                ? message
                : message.Substring(0, 87) + "...";
        }

        private static double ToFeet(double millimetres)
        {
            return UnitUtils.ConvertToInternalUnits(
                millimetres, UnitTypeId.Millimeters);
        }

        private static double FromFeet(double feet)
        {
            return UnitUtils.ConvertFromInternalUnits(
                feet, UnitTypeId.Millimeters);
        }
    }
}
