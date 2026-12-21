using Autodesk.Revit.DB;
using System;
using System.Collections.Generic;

namespace ATKINSMEC
{
    // Reads the model for EQUIPPIPEPLAN: each element as an EQUIPPIECE,
    // and for an accessory, how it would take the size asked.
    //
    // WHAT SIZE A TYPE IS CAN ONLY BE READ BY PUTTING IT ON. A family with
    // one type per size (the user's valves) carries the size in
    // parameters nobody names the same way, so each type is tried on one
    // instance of the family, unhooked, inside a SubTransaction that is
    // ALWAYS rolled back - and the caller holds a Transaction that is
    // rolled back as well. Once per family.
    public class EQUIPPIPEREAD
    {
        private readonly Document _doc;

        private readonly Dictionary<long, EQUIPPIECE> _pieces =
            new Dictionary<long, EQUIPPIECE>();

        // family id -> type id -> its size in feet (0 = its connections
        // are not one size, or it would not say)
        private readonly Dictionary<long, Dictionary<long, double>> _sizes =
            new Dictionary<long, Dictionary<long, double>>();

        // family id -> its connectors take the size asked
        private readonly Dictionary<long, bool> _connectors =
            new Dictionary<long, bool>();

        private double _size;
        private FamilySymbol _chosen;
        private HashSet<long> _picked = new HashSet<long>();

        public EQUIPPIPEREAD(Document doc)
        {
            _doc = doc;
        }

        // What the walk is asked for: the size, the type the person chose
        // and the accessories they picked. Clears what was read for any
        // size before.
        public void Ask(double size, FamilySymbol chosen, IEnumerable<long> picked)
        {
            _size = size;
            _chosen = chosen;
            _picked = new HashSet<long>(picked ?? new long[0]);

            _pieces.Clear();
            _connectors.Clear();
        }

        // ==================================================
        // One element
        // ==================================================

        public EQUIPPIECE Read(long id)
        {
            EQUIPPIECE piece;

            if (_pieces.TryGetValue(id, out piece))
                return piece;

            Element element = _doc.GetElement(REVITCOMPAT.NewId(id));

            piece = element == null ? null : Make(element);

            _pieces[id] = piece;

            return piece;
        }

        private EQUIPPIECE Make(Element element)
        {
            var piece = new EQUIPPIECE
            {
                Id = element.Id.ToValue(),
                Name = Label(element)
            };

            long category = element.Category == null
                ? 0
                : element.Category.Id.ToValue();

            if (category == (long)BuiltInCategory.OST_PipeCurves)
            {
                piece.What = EQUIPPIECE.Sort.Pipe;
                piece.Diameter = DiameterOf(element);
            }
            else if (category == (long)BuiltInCategory.OST_FlexPipeCurves)
                piece.What = EQUIPPIECE.Sort.Flex;
            else if (category == (long)BuiltInCategory.OST_PipeFitting)
            {
                piece.What = EQUIPPIECE.Sort.Fitting;
                piece.PartType = EQUIPWALK.PartTypeOf(element);
            }
            else if (category == (long)BuiltInCategory.OST_PipeAccessory)
                piece.What = EQUIPPIECE.Sort.Accessory;
            else if (category == (long)BuiltInCategory.OST_MechanicalEquipment ||
                     category == (long)BuiltInCategory.OST_PlumbingFixtures ||
                     category == (long)BuiltInCategory.OST_Sprinklers)
                piece.What = EQUIPPIECE.Sort.Equipment;
            else
                piece.What = EQUIPPIECE.Sort.Other;

            foreach (Connector connector in QACHWRUNS.Ends(element))
                piece.Ends.Add(EndOf(connector, piece.Id));

            if (piece.What == EQUIPPIECE.Sort.Accessory)
                Takes(piece, element as FamilyInstance);

            return piece;
        }

        private static EQUIPPIPEEND EndOf(Connector connector, long owner)
        {
            var end = new EQUIPPIPEEND();

            try
            {
                end.Id = connector.Id;
            }
            catch
            {
            }

            end.Diameter = DiameterOf(connector);

            XYZ facing = EQUIPWALK.Facing(connector);

            if (facing != null)
                end.Facing = EQUIPWALK.V(facing);

            Connector other = JoinedTo(connector, owner);

            if (other != null)
            {
                end.OtherId = other.Owner.Id.ToValue();
                end.OtherEnd = other.Id;
            }

            return end;
        }

        // The pipework on the other side of this end, by CATEGORY: pipe
        // insulation is in AllRefs and is an MEPCurve too
        public static Connector JoinedTo(Connector connector, long owner)
        {
            try
            {
                if (!connector.IsConnected)
                    return null;

                foreach (Connector other in connector.AllRefs)
                {
                    if (other.Owner == null ||
                        other.Owner.Id.ToValue() == owner ||
                        other.Domain != Domain.DomainPiping ||
                        other.ConnectorType != ConnectorType.End)
                        continue;

                    if (EQUIPWALK.Pipework(other.Owner))
                        return other;
                }
            }
            catch
            {
            }

            return null;
        }

        // ==================================================
        // An accessory: how it takes the size
        // ==================================================

        private void Takes(EQUIPPIECE piece, FamilyInstance instance)
        {
            piece.Takes = EQUIPTAKE.Cannot;

            if (instance == null || instance.Symbol == null || piece.Ends.Count == 0)
                return;

            piece.TypeId = instance.Symbol.Id.ToValue();
            piece.TypeName = instance.Symbol.Name;

            bool already = OneSize(piece.Ends) > 0 &&
                           Math.Abs(OneSize(piece.Ends) - _size) <= EQUIPPIPEPLAN.Tolerance;

            long family = FamilyOf(instance.Symbol);

            // The family the person chose a type of. A picked one goes to
            // THAT type; one met on the way only if it is not that size
            // already (a PN25 valve of the right size stays PN25).
            if (_chosen != null && family != 0 && family == FamilyOf(_chosen))
            {
                if (instance.Symbol.Id.ToValue() == _chosen.Id.ToValue() ||
                    (already && !_picked.Contains(piece.Id)))
                {
                    piece.Takes = EQUIPTAKE.Already;

                    return;
                }

                piece.Takes = EQUIPTAKE.Type;
                piece.TypeId = _chosen.Id.ToValue();
                piece.TypeName = _chosen.Name;

                return;
            }

            if (already)
            {
                piece.Takes = EQUIPTAKE.Already;

                return;
            }

            // Another family: its own type of that size, named most like
            // the one it has now
            Dictionary<long, double> sizes = SizesOf(instance);

            var ids = new List<long>();
            var names = new List<string>();

            foreach (KeyValuePair<long, double> pair in sizes)
            {
                if (pair.Value <= 0 ||
                    Math.Abs(pair.Value - _size) > EQUIPPIPEPLAN.Tolerance)
                    continue;

                var symbol = _doc.GetElement(REVITCOMPAT.NewId(pair.Key)) as FamilySymbol;

                if (symbol == null)
                    continue;

                ids.Add(pair.Key);
                names.Add(symbol.Name);
            }

            if (ids.Count > 0)
            {
                // Sorted by name, so a tie goes the same way every time
                var order = new List<int>();

                for (int i = 0; i < ids.Count; i++)
                    order.Add(i);

                order.Sort((a, b) => string.Compare(names[a], names[b], StringComparison.OrdinalIgnoreCase));

                var sortedNames = new List<string>();

                foreach (int i in order)
                    sortedNames.Add(names[i]);

                int pick = EQUIPPIPEPLAN.Closest(instance.Symbol.Name, sortedNames);

                piece.Takes = EQUIPTAKE.Type;
                piece.TypeId = ids[order[pick]];
                piece.TypeName = names[order[pick]];

                return;
            }

            // No type of that size: perhaps a family sized by an instance
            // parameter, whose connectors take it
            if (ConnectorsTake(instance))
                piece.Takes = EQUIPTAKE.Connector;
        }

        // Every type of this instance's family, and its size. Must be
        // called inside a Transaction the caller rolls back.
        public Dictionary<long, double> SizesOf(FamilyInstance instance)
        {
            var map = new Dictionary<long, double>();

            if (instance == null || instance.Symbol == null)
                return map;

            long family = FamilyOf(instance.Symbol);

            Dictionary<long, double> known;

            if (_sizes.TryGetValue(family, out known))
                return known;

            // The type it has now needs no trying
            map[instance.Symbol.Id.ToValue()] = OneSize(Ends(instance));

            Family owner = instance.Symbol.Family;

            if (owner == null)
            {
                _sizes[family] = map;

                return map;
            }

            using (var trying = new SubTransaction(_doc))
            {
                try
                {
                    trying.Start();

                    Unhook(instance);

                    foreach (ElementId typeId in owner.GetFamilySymbolIds())
                    {
                        long id = typeId.ToValue();

                        if (map.ContainsKey(id))
                            continue;

                        try
                        {
                            var symbol = _doc.GetElement(typeId) as FamilySymbol;

                            if (symbol == null)
                                continue;

                            if (!symbol.IsActive)
                                symbol.Activate();

                            instance.Symbol = symbol;

                            _doc.Regenerate();

                            map[id] = OneSize(Ends(instance));
                        }
                        catch (Exception ex)
                        {
                            map[id] = 0;

                            EQUIPLOG.Blew("reading the size of type " + id, ex);
                        }
                    }
                }
                catch (Exception ex)
                {
                    EQUIPLOG.Blew("reading the sizes of " + owner.Name, ex);
                }
                finally
                {
                    if (trying.HasStarted() && !trying.HasEnded())
                        trying.RollBack();
                }
            }

            _sizes[family] = map;

            EQUIPLOG.Say("   sizes of " + owner.Name + ": " + Described(map));

            return map;
        }

        // A family sized by an instance parameter: its connectors take
        // the size, read back. Tried once per family, rolled back.
        private bool ConnectorsTake(FamilyInstance instance)
        {
            long family = FamilyOf(instance.Symbol);

            bool known;

            if (_connectors.TryGetValue(family, out known))
                return known;

            bool takes = false;

            using (var trying = new SubTransaction(_doc))
            {
                try
                {
                    trying.Start();

                    Unhook(instance);

                    foreach (Connector end in Ends(instance))
                    {
                        try
                        {
                            end.Radius = _size / 2.0;
                        }
                        catch
                        {
                            // not mapped to a writable parameter
                        }
                    }

                    _doc.Regenerate();

                    double now = OneSize(Ends(instance));

                    takes = now > 0 && Math.Abs(now - _size) <= EQUIPPIPEPLAN.Tolerance;
                }
                catch (Exception ex)
                {
                    EQUIPLOG.Blew("trying the size on " + Label(instance), ex);
                }
                finally
                {
                    if (trying.HasStarted() && !trying.HasEnded())
                        trying.RollBack();
                }
            }

            _connectors[family] = takes;

            return takes;
        }

        // Take every pipe off it, so trying a type drags nothing
        public static void Unhook(Element element)
        {
            long owner = element.Id.ToValue();

            foreach (Connector end in Ends(element))
            {
                var others = new List<Connector>();

                try
                {
                    if (!end.IsConnected)
                        continue;

                    foreach (Connector other in end.AllRefs)
                    {
                        if (other.Owner != null &&
                            other.Owner.Id.ToValue() != owner &&
                            other.ConnectorType == ConnectorType.End &&
                            EQUIPWALK.Pipework(other.Owner))
                            others.Add(other);
                    }
                }
                catch
                {
                    continue;
                }

                foreach (Connector other in others)
                {
                    try
                    {
                        end.DisconnectFrom(other);
                    }
                    catch
                    {
                    }
                }
            }
        }

        // ==================================================

        public static List<Connector> Ends(Element element)
        {
            return QACHWRUNS.Ends(element);
        }

        // The one size every piping end has, feet; 0 when they differ or
        // will not say
        public static double OneSize(List<Connector> ends)
        {
            var sizes = new List<EQUIPPIPEEND>();

            foreach (Connector end in ends)
                sizes.Add(new EQUIPPIPEEND { Diameter = DiameterOf(end) });

            return OneSize(sizes);
        }

        public static double OneSize(List<EQUIPPIPEEND> ends)
        {
            if (ends == null || ends.Count == 0)
                return 0;

            double first = ends[0].Diameter;

            if (first <= 0)
                return 0;

            foreach (EQUIPPIPEEND end in ends)
            {
                if (Math.Abs(end.Diameter - first) > EQUIPPIPEPLAN.Tolerance)
                    return 0;
            }

            return first;
        }

        public static double DiameterOf(Connector connector)
        {
            try
            {
                if (connector.Shape != ConnectorProfileType.Round)
                    return 0;

                return connector.Radius * 2.0;
            }
            catch
            {
                return 0;
            }
        }

        public static double DiameterOf(Element pipe)
        {
            try
            {
                Parameter size = pipe.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);

                return size == null || !size.HasValue ? 0 : size.AsDouble();
            }
            catch
            {
                return 0;
            }
        }

        public static long FamilyOf(FamilySymbol symbol)
        {
            try
            {
                return symbol == null || symbol.Family == null
                    ? 0
                    : symbol.Family.Id.ToValue();
            }
            catch
            {
                return 0;
            }
        }

        // "Pipe Accessories BV-01" when it has a mark, else
        // "Pipe Accessories - Butterfly Valve 300 123456"
        public static string Label(Element element)
        {
            if (element == null)
                return string.Empty;

            try
            {
                Parameter mark = element.get_Parameter(BuiltInParameter.ALL_MODEL_MARK);

                string said = mark == null ? string.Empty : (mark.AsString() ?? string.Empty);

                string kind = element.Category == null ? string.Empty : element.Category.Name;

                return said.Length > 0
                    ? (kind + " " + said).Trim()
                    : EQUIPWALK.Describe(element) + " " + element.Id.ToValue();
            }
            catch
            {
                return element.Id.ToValue().ToString();
            }
        }

        private string Described(Dictionary<long, double> map)
        {
            var parts = new List<string>();

            foreach (KeyValuePair<long, double> pair in map)
            {
                Element type = _doc.GetElement(REVITCOMPAT.NewId(pair.Key));

                parts.Add((type == null ? pair.Key.ToString() : type.Name) + " = " +
                          (pair.Value > 0 ? EQUIPPIPEPLAN.Mm(pair.Value) + " mm" : "not one size"));
            }

            return string.Join(", ", parts.ToArray());
        }
    }
}
