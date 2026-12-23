using System;
using System.Collections.Generic;
using System.Linq;

namespace ATKINSMEC
{
    // WHICH LINKED PLACEMENTS ARE INTERIOR (IND) MODELS, LEVEL BY LEVEL.
    //
    // At the user's request (2026-10-09): "instead of identifying IND model
    // where their rooms sit, you can identify the instance links in each
    // level defined by keyword from user, and the user selects the links
    // found in each level". Before this, EVERY loaded placement was
    // searched for rooms standing inside an apartment, whatever it was.
    //
    //   - KEYWORDS name them (default "IND, ID" - "ID" added 2026-10-19,
    //     the user: "can the container also detect models with 'ID'
    //     instead of 'IND'"): any one of them, commas between, as WORDS of
    //     the label (Named) - "ID" finds ...-3DM-ID-001220, never GRID or
    //     SIDE. Until then one keyword, VENTLINKFILTER's substring rule.
    //   - Each candidate is offered under every storey of THIS model where
    //     it has ROOMS (each room's floor by VENTLEVELMAP.StoreyOf, the
    //     rule everything else uses) - so an interior model placed once
    //     per floor appears once per floor, and the user ticks which to
    //     use on each.
    //   - EVERYTHING FOUND STARTS TICKED, and ticks that still say "all
    //     found" are kept as "follow the keyword" (Chosen == false) - so a
    //     placement added later is picked up. Once the user changes a
    //     tick, exactly what is ticked is kept, NONE included.
    //   - AN EMPTY KEYWORD MATCHES EVERY PLACEMENT: the way it worked
    //     before, kept as the fallback.
    //
    // The rooms still join an apartment only by standing in it on the same
    // storey (VENTAPARTMENTMAP.Settle); this decides which placements are
    // searched for them. Revit-free - tests/ventsettingstest.
    public static class VENTINTERIOR
    {
        // AN INTERIOR MODEL BY ITS NAME: any of the keywords (commas or
        // semicolons between), each a word of the label - a word of three
        // letters or more STARTS one ("IND" finds IND-001220), one of one or
        // two IS one ("ID" finds ID-001220, not GRID, SIDE or IND). A keyword
        // of several words needs them all, in any order. No keyword at all:
        // every placement, as before.
        public static bool Named(string label, string keywords)
        {
            string[] name = Words(label);
            bool any = false;

            foreach (string keyword in (keywords ?? string.Empty).Split(',', ';'))
            {
                string[] words = Words(keyword);

                if (words.Length == 0)
                    continue;

                any = true;

                if (words.All(w => name.Any(n => w.Length >= 3 ? n.StartsWith(w, StringComparison.Ordinal) : n == w)))
                    return true;
            }

            return !any;
        }

        private static string[] Words(string text)
        {
            return System.Text.RegularExpressions.Regex.Split((text ?? string.Empty).ToUpperInvariant(), "[^A-Z0-9]+")
                .Where(w => w.Length > 0)
                .ToArray();
        }

        // One candidate placement on one storey of this model
        public class Found
        {
            public int Storey;                       // index into the storeys
            public string StoreyName = string.Empty;
            public long LinkId;
            public string Label = string.Empty;
            public int Rooms;                        // its rooms on this storey
            public int Idle;                         // ... and those with no area there
        }

        // THE CANDIDATES, storey by storey (lowest first), then by label.
        //
        // links: every loaded placement, id -> label. floors: link id -> the
        // floor (feet, this model's internal Z) of each of its rooms.
        // exclude: the apartment links themselves, never interior.
        //
        // EVERY PLACEMENT THE KEYWORDS NAME IS LISTED (user, 2026-12-06:
        // "it should detect the ID models from the "interior models"
        // window" - SID-TG-ATR-ID-MDL-05091 was loaded and named by "ID",
        // and was not listed: none of its rooms had an area). A level is
        // offered by its rooms with an area (floors), else by its rooms
        // with none (idle: placed, not enclosed or inside another room -
        // counted as Idle), else, with no placed room at all, on every
        // level of this model its model content spans (spans: link id ->
        // LevelSpan's lowest and highest storey). Only rooms with an area
        // are ever grouped (VENTAPARTMENTS) - the dialog says so.
        public static List<Found> Find(
            IEnumerable<KeyValuePair<long, string>> links,
            IDictionary<long, List<double>> floors,
            IList<VENTLEVELMAP.Storey> storeys,
            string keyword,
            ICollection<long> exclude,
            IDictionary<long, List<double>> idle = null,
            IDictionary<long, KeyValuePair<int, int>> spans = null)
        {
            var found = new List<Found>();

            if (links == null || storeys == null || (floors == null && idle == null && spans == null))
                return found;

            foreach (KeyValuePair<long, string> link in links)
            {
                if (exclude != null && exclude.Contains(link.Key))
                    continue;

                if (!Named(link.Value, keyword))
                    continue;

                Dictionary<int, int> counts = OnStoreys(floors, link.Key, storeys);
                Dictionary<int, int> idles = OnStoreys(idle, link.Key, storeys);

                var on = new SortedSet<int>(counts.Keys);
                on.UnionWith(idles.Keys);

                // No placed room on any level: the levels it stands on
                KeyValuePair<int, int> span;

                if (on.Count == 0 && spans != null && spans.TryGetValue(link.Key, out span) && !HasRooms(floors, idle, link.Key))
                    on.UnionWith(SpanStoreys(span.Key, span.Value, storeys.Count));

                foreach (int storey in on)
                {
                    int rooms, idles2;
                    counts.TryGetValue(storey, out rooms);
                    idles.TryGetValue(storey, out idles2);

                    found.Add(new Found
                    {
                        Storey = storey,
                        StoreyName = storeys[storey].Name ?? string.Empty,
                        LinkId = link.Key,
                        Label = link.Value ?? string.Empty,
                        Rooms = rooms,
                        Idle = idles2
                    });
                }
            }

            return found
                .OrderBy(f => f.Storey)
                .ThenBy(f => f.Label, StringComparer.OrdinalIgnoreCase)
                .ThenBy(f => f.LinkId)
                .ToList();
        }

        // How many of one placement's floors stand on each storey (below
        // every level, or a storey or more over the top one: on none)
        private static Dictionary<int, int> OnStoreys(
            IDictionary<long, List<double>> floors, long linkId, IList<VENTLEVELMAP.Storey> storeys)
        {
            var counts = new Dictionary<int, int>();

            List<double> its;

            if (floors == null || !floors.TryGetValue(linkId, out its) || its == null)
                return counts;

            foreach (double floor in its)
            {
                int storey = VENTLEVELMAP.StoreyOf(storeys, floor);

                if (storey < 0)
                    continue;

                int n;
                counts.TryGetValue(storey, out n);
                counts[storey] = n + 1;
            }

            return counts;
        }

        // Any placed room at all, on a level or not
        private static bool HasRooms(
            IDictionary<long, List<double>> floors, IDictionary<long, List<double>> idle, long linkId)
        {
            List<double> its;

            return (floors != null && floors.TryGetValue(linkId, out its) && its != null && its.Count > 0) ||
                   (idle != null && idle.TryGetValue(linkId, out its) && its != null && its.Count > 0);
        }

        // THE STOREYS A SPAN COVERS: LevelSpan's lowest and highest
        // (VENTLEVELMAP.StoreyOf - an index, Below or Above; int.MinValue
        // for nothing modelled). From below the lowest level it starts at
        // the lowest, up past the top it stops at the top; all below or all
        // above is none.
        public static List<int> SpanStoreys(int lowest, int highest, int count)
        {
            var storeys = new List<int>();

            if (count <= 0 || lowest == int.MinValue || highest == int.MinValue)
                return storeys;

            int from = lowest >= 0 ? lowest : lowest == VENTLEVELMAP.Below ? 0 : -1;
            int to = highest >= 0 ? highest : highest == VENTLEVELMAP.Above ? count - 1 : -1;

            if (from < 0 || to < 0 || from > to || to >= count)
                return storeys;

            for (int i = from; i <= to; i++)
                storeys.Add(i);

            return storeys;
        }

        // THE KEYWORD'S MODELS THAT FIND NOTHING, said under the dialog's
        // list - each placement the keywords name that is listed on no
        // level (Find): rooms, but none on this model's levels, or nothing
        // at all to place it by. Empty when there are none, or no keyword
        // (every placement - the old way).
        public static string NothingFound(
            IEnumerable<KeyValuePair<long, string>> links,
            IDictionary<long, List<double>> floors,
            IList<VENTLEVELMAP.Storey> storeys,
            string keyword,
            ICollection<long> exclude,
            IDictionary<long, List<double>> idle = null,
            IDictionary<long, KeyValuePair<int, int>> spans = null)
        {
            if (links == null || storeys == null || Words(keyword).Length == 0)
                return string.Empty;

            var listed = new HashSet<long>(
                Find(links, floors, storeys, keyword, exclude, idle, spans).Select(f => f.LinkId));

            var none = new List<string>();
            var off = new List<string>();

            foreach (KeyValuePair<long, string> link in links)
            {
                if (exclude != null && exclude.Contains(link.Key))
                    continue;

                if (listed.Contains(link.Key) || !Named(link.Value, keyword))
                    continue;

                if (HasRooms(floors, idle, link.Key))
                    off.Add(link.Value ?? string.Empty);
                else
                    none.Add(link.Value ?? string.Empty);
            }

            var said = new List<string>();

            if (none.Count > 0)
            {
                said.Add(string.Join(", ", none.Distinct(StringComparer.OrdinalIgnoreCase)) +
                         (none.Count == 1 ? " has" : " have") + " no rooms on this model's levels.");
            }

            if (off.Count > 0)
            {
                said.Add(string.Join(", ", off.Distinct(StringComparer.OrdinalIgnoreCase)) +
                         (off.Count == 1 ? " has" : " have") +
                         " rooms on none of this model's levels.");
            }

            return string.Join(" ", said);
        }

        // WHAT THE DIALOG SAYS of one row: "12 room(s)", "12 room(s),
        // none enclosed" (all with no area there), "no rooms" (listed by
        // its span) - and, with rooms with an area, those with none only
        // when there are any
        public static string RoomsSaid(Found found)
        {
            if (found == null)
                return string.Empty;

            if (found.Rooms == 0)
                return found.Idle == 0 ? "no rooms" : found.Idle + " room(s), none enclosed";

            return found.Rooms + " room(s)" + (found.Idle > 0 ? ", " + found.Idle + " not enclosed" : string.Empty);
        }

        // IS THIS PLACEMENT AN INTERIOR MODEL ON THIS STOREY? - what the
        // apartments map asks for every room it considers.
        //
        // chosen false: follow the keyword - every matching placement, on
        // every storey. chosen true: exactly the picks, storey by storey.
        public static bool Allowed(
            string storeyName, long linkId, string label,
            string keyword, bool chosen, IDictionary<string, HashSet<long>> picks)
        {
            if (!chosen)
                return Named(label, keyword);

            HashSet<long> on;

            return picks != null &&
                   picks.TryGetValue(storeyName ?? string.Empty, out on) &&
                   on != null && on.Contains(linkId);
        }

        // WHAT TO KEEP from the dialog's ticks: null when they are exactly
        // everything found ("follow the keyword"), otherwise the ticked
        // placements per storey - possibly none at all.
        public static Dictionary<string, HashSet<long>> Choice(
            IEnumerable<Found> found, IEnumerable<KeyValuePair<string, long>> ticked)
        {
            var all = new HashSet<string>(
                (found ?? Enumerable.Empty<Found>()).Select(f => Pair(f.StoreyName, f.LinkId)),
                StringComparer.OrdinalIgnoreCase);

            var picks = new Dictionary<string, HashSet<long>>(StringComparer.OrdinalIgnoreCase);
            var on = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (KeyValuePair<string, long> t in ticked ?? Enumerable.Empty<KeyValuePair<string, long>>())
            {
                string storey = t.Key ?? string.Empty;

                HashSet<long> set;

                if (!picks.TryGetValue(storey, out set))
                {
                    set = new HashSet<long>();
                    picks[storey] = set;
                }

                set.Add(t.Value);
                on.Add(Pair(storey, t.Value));
            }

            return on.SetEquals(all) ? null : picks;
        }

        // What the cached apartments map was built for - the apartment
        // links, the keyword and the picks. A change to any of them builds
        // it again.
        public static string Key(
            IEnumerable<long> sources, string keyword, bool chosen,
            IDictionary<string, HashSet<long>> picks)
        {
            string key = string.Join(",", (sources ?? Enumerable.Empty<long>()).OrderBy(i => i)) +
                         "|" + (keyword ?? string.Empty).Trim().ToLowerInvariant();

            if (!chosen)
                return key + "|follow";

            return key + "|" + string.Join(";",
                (picks ?? new Dictionary<string, HashSet<long>>())
                    .OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(p => p.Key.ToLowerInvariant() + "=" +
                                 string.Join(",", (p.Value ?? new HashSet<long>()).OrderBy(i => i))));
        }

        private static string Pair(string storey, long id)
        {
            return (storey ?? string.Empty).ToLowerInvariant() + "\u0001" + id;
        }
    }
}
