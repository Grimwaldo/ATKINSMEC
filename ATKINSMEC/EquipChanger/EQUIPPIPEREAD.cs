using Autodesk.Revit.DB;
using System;
using System.Collections.Generic;
using System.Linq;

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

        // Each picked accessory given a type, and that type (the 3D window:
        // each item its own type)
        private Dictionary<long, FamilySymbol> _wanted = new Dictionary<long, FamilySymbol>();

        // The types chosen that are THIS size, by family: an accessory of
        // one of those families met on the way goes to one of them
        private Dictionary<long, List<FamilySymbol>> _chosenHere = new Dictionary<long, List<FamilySymbol>>();

        public EQUIPPIPEREAD(Document doc)
        {
            _doc = doc;
        }

        // What the walk is asked for: the size, and every picked accessory
        // given a type with that type (all sizes - one met on the way by a
        // walk of another size still goes to ITS type, and the two walks
        // meeting are refused as two sizes on one line). Clears what was
        // read for any size before.
        public void Ask(double size, IDictionary<long, FamilySymbol> wanted)
        {
            _size = size;
            _wanted = new Dictionary<long, FamilySymbol>();
            _chosenHere = new Dictionary<long, List<FamilySymbol>>();

            if (wanted != null)
            {
                foreach (KeyValuePair<long, FamilySymbol> pair in wanted)
                {
                    if (pair.Value == null)
                        continue;

                    _wanted[pair.Key] = pair.Value;

                    double typeSize;

                    if (!SizeKnown(pair.Value, out typeSize) ||
                        Math.Abs(typeSize - size) > EQUIPPIPEPLAN.Tolerance)
                        continue;

                    long family = FamilyOf(pair.Value);

                    List<FamilySymbol> types;

                    if (!_chosenHere.TryGetValue(family, out types))
                        _chosenHere[family] = types = new List<FamilySymbol>();

                    if (!types.Exists(t => t.Id.ToValue() == pair.Value.Id.ToValue()))
                        types.Add(pair.Value);
                }
            }

            _pieces.Clear();
            _connectors.Clear();
        }

        // Everything read since the last Ask, to hand on: the walk of
        // each size reads its own, and the change needs them all
        public void CopyTo(Dictionary<long, EQUIPPIECE> into)
        {
            foreach (KeyValuePair<long, EQUIPPIECE> pair in _pieces)
            {
                if (pair.Value != null && !into.ContainsKey(pair.Key))
                    into[pair.Key] = pair.Value;
            }
        }

        // A type's size from what SizesOf has read
        private bool SizeKnown(FamilySymbol type, out double size)
        {
            size = 0;

            Dictionary<long, double> sizes;

            return _sizes.TryGetValue(FamilyOf(type), out sizes) &&
                   sizes.TryGetValue(type.Id.ToValue(), out size) && size > 0;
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

            // Picked and given a type in the window: THAT type
            FamilySymbol mine;

            if (_wanted.TryGetValue(piece.Id, out mine))
            {
                if (instance.Symbol.Id.ToValue() == mine.Id.ToValue())
                {
                    piece.Takes = EQUIPTAKE.Already;

                    return;
                }

                piece.Takes = EQUIPTAKE.Type;
                piece.TypeId = mine.Id.ToValue();
                piece.TypeName = mine.Name;

                return;
            }

            // Met on the way, of a family a type of this size was chosen
            // of: that type, unless it is that size already (a PN25 valve
            // of the right size stays PN25). Two chosen: the one named most
            // like it.
            List<FamilySymbol> chosen;

            if (family != 0 && _chosenHere.TryGetValue(family, out chosen) && chosen.Count > 0)
            {
                if (already || chosen.Exists(t => t.Id.ToValue() == instance.Symbol.Id.ToValue()))
                {
                    piece.Takes = EQUIPTAKE.Already;

                    return;
                }

                var ordered = chosen.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();

                int pick = Math.Max(0, EQUIPPIPEPLAN.Closest(instance.Symbol.Name, ordered.Select(t => t.Name).ToList()));

                piece.Takes = EQUIPTAKE.Type;
                piece.TypeId = ordered[pick].Id.ToValue();
                piece.TypeName = ordered[pick].Name;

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
