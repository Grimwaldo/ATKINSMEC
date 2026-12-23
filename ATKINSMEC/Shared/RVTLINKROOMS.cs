using System;
using System.Collections.Generic;
using System.Linq;

namespace ATKINSMEC
{
    // THE REVIT-FREE HALF OF RVTLINKSELECTION: the linked rooms as plain
    // data, and the arithmetic that puts them under this model's levels.
    //
    // AUTOVENT's window used to read every ticked link's rooms through the
    // API on every tick, from its own handlers - outside any API context,
    // which Autodesk does not support, and slow once apartments made each
    // tick search every room of every loaded link. Now each link's rooms
    // are read ONCE, inside the external event (VENTREAD), and a tick only
    // runs RoomsOn over what was read. Being arithmetic, it is tested
    // directly - tests\ventleveltest.
    public partial class RVTLINKSELECTION
    {
        // "link id:room id" - the key REVITROOMS already files rooms by.
        // Defined once, beside the window's room rows, so the rooms the
        // window unticks are exactly the rooms the runs skip.
        public static string RoomKey(long linkId, long roomId)
        {
            return VENTWindow.RoomRow.KeyOf(linkId, roomId);
        }

        // THE ROOM COUNT ON A LINK'S ROW of AUTOVENT's links list (after
        // LevelSpan's span): "412 room(s)", and how many will be skipped for
        // standing below every level of this model or a storey or more over
        // its top one. Short where the span has just said "below
        // B1_BASEMENT" or "above L17": the two usually come together - rooms
        // down there stand on a slab down there - and the long form ran off
        // the end of the row at 100% scaling.
        //
        // A MODEL WHOSE ROOMS ALL HAVE NO AREA SAYS SO (user, 2026-12-06:
        // "it doesnt detect the ID model in revit 2024" - its row said "no
        // rooms" and nothing said why). Every AUTOVENT list reads rooms WITH
        // an area only, so "no rooms" hid rooms that were there but not
        // enclosed (or redundant), or never placed: "37 room(s), none
        // enclosed", "37 room(s): 30 not enclosed, 7 not placed". Only when
        // none has an area - the row stays short otherwise.
        public static string Counted(
            int rooms, int below, int above, bool spanSaysSo,
            int notEnclosed = 0, int notPlaced = 0)
        {
            if (rooms == 0)
            {
                int without = notEnclosed + notPlaced;

                if (without == 0)
                    return "no rooms";

                if (notPlaced == 0)
                    return without + " room(s), none enclosed";

                if (notEnclosed == 0)
                    return without + " room(s), none placed";

                return without + " room(s): " + notEnclosed + " not enclosed, " + notPlaced + " not placed";
            }

            var outside = new List<string>();

            if (below > 0)
                outside.Add(below + " below");

            if (above > 0)
                outside.Add(above + " above");

            if (outside.Count == 0)
                return rooms + " room(s)";

            return rooms + " room(s), " + string.Join(", ", outside) +
                   (spanSaysSo ? string.Empty : " this model's levels");
        }

        public class LinkedRoom
        {
            public long LinkId { get; set; }
            public long RoomId { get; set; }
            public string Name { get; set; }
            public string Number { get; set; }
            public string LinkName { get; set; }

            // The level it hangs from IN THE LINK, and its floor in this
            // model's internal coordinates - so the window can say why it
            // was put where it was
            public string LinkLevel { get; set; }
            public double Floor { get; set; }

            // As the export writes them (user, 2026-10-24: "show a column
            // for the room area and height in the levels and rooms window"):
            // m2, and m to the false ceiling over it - or the room's own
            // height where there is none (HeightToCeiling false)
            public double AreaM2 { get; set; }
            public double HeightM { get; set; }
            public bool HeightToCeiling { get; set; }

            // The apartment it stands in (VENTAPARTMENTS), or null
            public string ApartmentKey { get; set; }
            public string Apartment { get; set; }
            public string ApartmentNumber { get; set; }

            // The model's own names, where Name and Apartment carry a
            // name given for the sheet (VENTARRANGE.Names)
            public string ModelName { get; set; }
            public string ModelApartment { get; set; }

            public string Key
            {
                get { return RoomKey(LinkId, RoomId); }
            }
        }

        // THE TICKED LINKS' ROOMS, GROUPED BY THE STOREY OF THIS MODEL each
        // one stands on - the band rule the export and the airflow write
        // use (VENTLEVELMAP.StoreyOf), so what the list shows under a level
        // is exactly what a run would process there.
        //
        // roomsOf holds every room READ for each link (ReadRooms), with no
        // apartment on it; this decides which of them the list shows:
        //
        //   - a ticked link gives all its rooms; an interior placement
        //     nobody ticked gives only the rooms inside an apartment
        //     (VENTAPARTMENTS.Map.Takes) - the export does the same;
        //   - an apartment with rooms inside is not a row, its rooms are;
        //   - a room below every level of this model, or a storey or more
        //     over its top one, is in no band.
        //
        // A link not in roomsOf has not been read yet, and gives nothing.
        // The rooms handed back are COPIES, so marking one with its
        // apartment never touches what was read.
        //
        // ARRANGED BY HAND when `arrangement` is given (VENTARRANGE): an
        // interior room taken out of its apartment is listed as a room of
        // its own, and each level comes in the order chosen for the sheet -
        // the export applies the same arrangement, so the list still shows
        // exactly what the sheet will get. Null: the default order.
        public static Dictionary<string, List<LinkedRoom>> RoomsOn(
            IEnumerable<long> tickedLinks,
            IDictionary<long, List<LinkedRoom>> roomsOf,
            VENTAPARTMENTS.Map apartments,
            IList<VENTLEVELMAP.Storey> storeys,
            VENTARRANGE.Arrangement arrangement = null)
        {
            var byLevel = new Dictionary<string, List<LinkedRoom>>(
                StringComparer.OrdinalIgnoreCase);

            if (tickedLinks == null || roomsOf == null || storeys == null)
                return byLevel;

            apartments = apartments ?? new VENTAPARTMENTS.Map();

            var ticked = new HashSet<long>(tickedLinks);

            // NOTHING TICKED IS NOTHING LISTED, apartments or not: no run
            // starts without a ticked link, and the list shows what a run
            // would do. (The Apartments tick ticks its row, but the row
            // can be unticked again.)
            if (ticked.Count == 0)
                return byLevel;

            foreach (long linkId in apartments.RoomLinks(ticked))
            {
                List<LinkedRoom> rooms;

                if (!roomsOf.TryGetValue(linkId, out rooms) || rooms == null)
                    continue;

                foreach (LinkedRoom room in rooms)
                {
                    string key = RoomKey(linkId, room.RoomId);

                    if (!apartments.Takes(linkId, key, ticked))
                        continue;

                    if (apartments.Holding.Contains(key))
                        continue;

                    string level = VENTLEVELMAP.NameAt(storeys, room.Floor);

                    if (level.Length == 0)
                        continue;

                    VENTAPARTMENTS.Apartment apartment = apartments.Of(key);

                    // Taken out of its apartment by hand: a row of its own
                    if (apartment != null && arrangement != null && arrangement.Ungrouped.Contains(key))
                        apartment = null;

                    List<LinkedRoom> list;

                    if (!byLevel.TryGetValue(level, out list))
                    {
                        list = new List<LinkedRoom>();
                        byLevel.Add(level, list);
                    }

                    // Named as the sheet will name it (VENTARRANGE.Names)
                    list.Add(new LinkedRoom
                    {
                        LinkId = linkId,
                        RoomId = room.RoomId,
                        Name = arrangement == null ? room.Name ?? string.Empty : arrangement.NameOf(key, room.Name ?? string.Empty),
                        ModelName = room.Name ?? string.Empty,
                        Number = room.Number ?? string.Empty,
                        LinkName = room.LinkName ?? string.Empty,
                        LinkLevel = room.LinkLevel ?? string.Empty,
                        Floor = room.Floor,
                        AreaM2 = room.AreaM2,
                        HeightM = room.HeightM,
                        HeightToCeiling = room.HeightToCeiling,
                        ApartmentKey = apartment == null ? null : apartment.Key,
                        Apartment = apartment == null
                            ? null
                            : arrangement == null ? apartment.Name : arrangement.NameOf(apartment.Key, apartment.Name),
                        ModelApartment = apartment == null ? null : apartment.Name,
                        ApartmentNumber = apartment == null ? null : apartment.Number
                    });
                }
            }

            foreach (List<LinkedRoom> list in byLevel.Values)
                list.Sort(ByApartmentThenNumber);

            if (arrangement != null)
            {
                foreach (string level in byLevel.Keys.ToList())
                {
                    byLevel[level] = VENTARRANGE.Order(
                        byLevel[level], level, arrangement, r => r.Key, r => r.ApartmentKey);
                }
            }

            return byLevel;
        }

        // An apartment's rooms together, as the export writes them: an
        // apartment sorts among the rooms by its own number and name, its
        // rooms by theirs inside it
        private static int ByApartmentThenNumber(LinkedRoom a, LinkedRoom b)
        {
            LinkedRoom ua = a.ApartmentKey == null ? a : new LinkedRoom { Number = a.ApartmentNumber ?? string.Empty, Name = a.Apartment ?? string.Empty };
            LinkedRoom ub = b.ApartmentKey == null ? b : new LinkedRoom { Number = b.ApartmentNumber ?? string.Empty, Name = b.Apartment ?? string.Empty };

            int byUnit = ByNumber(ua, ub);

            if (byUnit != 0)
                return byUnit;

            // Two apartments numbered and named alike stay apart
            int byKey = string.CompareOrdinal(a.ApartmentKey ?? string.Empty, b.ApartmentKey ?? string.Empty);

            return byKey != 0 ? byKey : ByNumber(a, b);
        }

        // Room numbers are usually numeric but may carry letters; the
        // same order the export writes them in
        private static int ByNumber(LinkedRoom a, LinkedRoom b)
        {
            double na, nb;

            if (double.TryParse(a.Number, out na) &&
                double.TryParse(b.Number, out nb) &&
                na != nb)
                return na.CompareTo(nb);

            int byNumber = string.Compare(
                a.Number, b.Number, StringComparison.OrdinalIgnoreCase);

            return byNumber != 0
                ? byNumber
                : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        }
    }
}
