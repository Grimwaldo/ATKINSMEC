using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ATKINSMEC
{
    // Hiding a linked model's grids by closing the link's workset that
    // holds them (user, 2026-12-15: "an option for turning off grids in
    // the linked models in the view templates"; offered three ways, chose
    // closing the workset on 2026-12-21).
    //
    // Why not the view templates: the switch that hides one link's grids
    // in a view (V/G > Revit Links > the link > Custom > Annotation
    // Categories > Grids) has no API in any Revit up to 2027 -
    // RevitLinkGraphicsSettings carries the linked view, filters, view
    // range, phase, detail level, discipline, object styles, nested links,
    // colour fill and line weights, never the categories. Closing a link
    // workset is what Manage Links > Manage Worksets does, and that the
    // API can do (RevitLinkType.LoadFrom with a WorksetConfiguration).
    // It is per link, every view and every placement, not per template.
    //
    // Revit-free: the add-in reads each link's worksets and what is on
    // them, and this decides what may be closed. Test: gridhidetest.
    public class QAGRIDHIDE
    {
        // One user workset of a linked model, as read from it
        public class Workset
        {
            public long Id;
            public string Name;
            public bool Open;

            public int Grids;

            // Everything else on it that is not a grid, by category: the
            // BuiltInCategory's name (OST_Levels) for deciding, and the
            // category's own name for telling a person
            public Dictionary<string, int> Others =
                new Dictionary<string, int>(StringComparer.Ordinal);

            public Dictionary<string, string> Names =
                new Dictionary<string, string>(StringComparer.Ordinal);

            // Elements drawn in the link's own views (text, dimensions,
            // tags). They never show in this model unless a view shows the
            // link "By linked view", so they do not stop a close
            public int InItsViews;

            public void Add(string category, string name)
            {
                int count;
                Others.TryGetValue(category ?? string.Empty, out count);
                Others[category ?? string.Empty] = count + 1;

                if (!string.IsNullOrEmpty(name))
                    Names[category ?? string.Empty] = name;
            }

            public string NameOf(string category)
            {
                string name;

                if (Names.TryGetValue(category ?? string.Empty, out name) &&
                    !string.IsNullOrEmpty(name))
                    return name;

                // OST_VolumeOfInterest -> VolumeOfInterest: better than
                // nothing for a category Revit gave no name
                return (category ?? string.Empty).StartsWith("OST_")
                    ? category.Substring(4)
                    : category ?? string.Empty;
            }
        }

        public enum Verdict
        {
            // No grid on an open workset: nothing shows, nothing to do
            Hidden,

            // Grids on open worksets that hold only datums and such:
            // closing them hides the grids
            Hide,

            // A workset with the grids also holds walls, doors, ducts...
            // closing it would hide those too, so it is never closed
            Blocked,

            // Grids not on any user workset: the link is not workshared,
            // or its grids sit on a workset Revit will not close
            CannotClose
        }

        public class Plan
        {
            public Verdict Verdict;

            // The open worksets holding grids: what a close would close
            public List<Workset> ToClose = new List<Workset>();

            // Every user workset open now that stays open - closing
            // starts from "close all" and opens these again, so a
            // workset somebody closed by hand stays closed
            public List<long> KeepOpen = new List<long>();

            // Grids that would still show after the close (on a system
            // workset, or the link not workshared)
            public int GridsElsewhere;

            public int GridsShowing;
        }

        // What may sit on a workset beside the grids and be hidden with
        // them: datums and the like, nothing that is drawn as part of the
        // building. Shared Levels and Grids holds these in most models.
        private static readonly HashSet<string> CompanionCategories =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "OST_Grids",
                "OST_GridChains",
                "OST_Levels",
                "OST_CLines",              // reference planes
                "OST_VolumeOfInterest",    // scope boxes
                "OST_Matchline",
                "OST_ProjectBasePoint",
                "OST_SharedBasePoint",
                "OST_IOS_GeoSite",
                // the link's own section, elevation and camera marks:
                // they never show in this model
                "OST_Viewers",
                "OST_Sections",
                "OST_Elev",
                "OST_ElevationMarks",
                "OST_Cameras"
            };

        public static bool Companion(string category)
        {
            return CompanionCategories.Contains(category ?? string.Empty);
        }

        // workshared: whether the link is workshared at all.
        // gridsTotal: every grid the link has, so grids on no user
        // workset (not workshared, or a system workset) are counted.
        public static Plan Decide(
            bool workshared, int gridsTotal, IList<Workset> worksets)
        {
            var plan = new Plan();

            worksets = worksets ?? new List<Workset>();

            int onUser = 0;

            foreach (Workset workset in worksets)
            {
                onUser += workset.Grids;

                if (workset.Open && workset.Grids > 0)
                {
                    plan.ToClose.Add(workset);
                    plan.GridsShowing += workset.Grids;
                }
            }

            plan.GridsElsewhere = Math.Max(0, gridsTotal - onUser);
            plan.GridsShowing += plan.GridsElsewhere;

            foreach (Workset workset in worksets)
            {
                if (workset.Open && !plan.ToClose.Contains(workset))
                    plan.KeepOpen.Add(workset.Id);
            }

            if (plan.GridsShowing == 0)
            {
                plan.Verdict = Verdict.Hidden;
                return plan;
            }

            // Grids no workset close can reach: all or nothing, since a
            // close that leaves grids showing has not done what was asked
            if (!workshared || plan.GridsElsewhere > 0)
            {
                plan.Verdict = Verdict.CannotClose;
                return plan;
            }

            // Closing every workset there is would leave the link empty -
            // and WorksetConfiguration ignores a "close all" anyway
            if (plan.KeepOpen.Count == 0)
            {
                plan.Verdict = Verdict.Blocked;
                return plan;
            }

            foreach (Workset workset in plan.ToClose)
            {
                if (Building(workset) > 0)
                {
                    plan.Verdict = Verdict.Blocked;
                    return plan;
                }
            }

            plan.Verdict = Verdict.Hide;
            return plan;
        }

        // How many elements on a workset are part of the building rather
        // than datums - what a close would take away with the grids
        public static int Building(Workset workset)
        {
            int count = 0;

            foreach (KeyValuePair<string, int> pair in workset.Others)
            {
                if (!Companion(pair.Key))
                    count += pair.Value;
            }

            return count;
        }

        // ==================================================
        // In words, for the findings and the question
        // ==================================================

        public static string Names(IEnumerable<Workset> worksets)
        {
            return string.Join(", ",
                worksets.Select(w => "'" + w.Name + "'").ToArray());
        }

        // The Problem column
        public static string Problem(Plan plan)
        {
            switch (plan.Verdict)
            {
                case Verdict.Hide:
                    return "grids show (workset " + Names(plan.ToClose) +
                           " open)";

                case Verdict.Blocked:
                    return plan.KeepOpen.Count == 0
                        ? "grids show - their workset is the link's only " +
                          "one open, not closed"
                        : "grids show - their workset " +
                          Names(plan.ToClose) + " also holds the " +
                          "building, not closed";

                case Verdict.CannotClose:
                    return "grids show - not on a workset that can be " +
                           "closed (hide them per view: V/G > Revit Links)";

                default:
                    return string.Empty;
            }
        }

        // The Value column: what is on the worksets that would close
        public static string Value(Plan plan)
        {
            var parts = new List<string>
            {
                Count(plan.GridsShowing, "grid", "grids")
            };

            if (plan.Verdict == Verdict.CannotClose)
                return parts[0];

            if (plan.Verdict == Verdict.Blocked && plan.KeepOpen.Count > 0)
            {
                // What would go with them, biggest first: the reason it
                // is refused
                var building = new Dictionary<string, int>();
                var names = new Dictionary<string, string>();

                foreach (Workset workset in plan.ToClose)
                {
                    foreach (KeyValuePair<string, int> pair in workset.Others)
                    {
                        if (Companion(pair.Key))
                            continue;

                        int count;
                        building.TryGetValue(pair.Key, out count);
                        building[pair.Key] = count + pair.Value;
                        names[pair.Key] = workset.NameOf(pair.Key);
                    }
                }

                int total = building.Values.Sum();

                string biggest = string.Join(", ", building
                    .OrderByDescending(p => p.Value)
                    .ThenBy(p => names[p.Key], StringComparer.OrdinalIgnoreCase)
                    .Take(3)
                    .Select(p => names[p.Key] + " " + N(p.Value))
                    .ToArray());

                parts.Add("also " + N(total) + " other elements (" +
                          biggest + (building.Count > 3 ? ", ..." : "") +
                          ")");

                return string.Join("; ", parts.ToArray());
            }

            parts.AddRange(Companions(plan));

            return string.Join(", ", parts.ToArray());
        }

        // What closes with the grids, besides them: "18 levels",
        // "3 scope boxes". The question names these so nobody is
        // surprised that the link's levels went too.
        public static List<string> Companions(Plan plan)
        {
            var counts = new Dictionary<string, int>();
            var names = new Dictionary<string, string>();
            int inViews = 0;

            foreach (Workset workset in plan.ToClose)
            {
                inViews += workset.InItsViews;

                foreach (KeyValuePair<string, int> pair in workset.Others)
                {
                    if (!Companion(pair.Key) || pair.Key == "OST_Grids")
                        continue;

                    int count;
                    counts.TryGetValue(pair.Key, out count);
                    counts[pair.Key] = count + pair.Value;
                    names[pair.Key] = workset.NameOf(pair.Key);
                }
            }

            var parts = new List<string>();

            // Levels first: the one a person most needs to know about
            foreach (KeyValuePair<string, int> pair in counts
                         .OrderBy(p => p.Key == "OST_Levels" ? 0 : 1)
                         .ThenBy(p => names[p.Key], StringComparer.OrdinalIgnoreCase))
            {
                parts.Add(N(pair.Value) + " " + Lower(names[pair.Key]));
            }

            if (inViews > 0)
                parts.Add(N(inViews) + " drawn in its own views");

            return parts;
        }

        public static bool HasLevels(Plan plan)
        {
            return plan.ToClose.Any(w =>
                w.Others.ContainsKey("OST_Levels") && w.Others["OST_Levels"] > 0);
        }

        private static string Count(int n, string one, string many)
        {
            return N(n) + " " + (n == 1 ? one : many);
        }

        private static string N(int n)
        {
            return n.ToString("N0", CultureInfo.InvariantCulture);
        }

        private static string Lower(string name)
        {
            return string.IsNullOrEmpty(name)
                ? string.Empty
                : name.ToLowerInvariant();
        }
    }
}
