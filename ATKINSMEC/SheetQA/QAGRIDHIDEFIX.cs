using Autodesk.Revit.DB;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ATKINSMEC
{
    // Hiding linked models' grids: reads each link's worksets for
    // QAGRIDHIDECHECK, and closes the ones holding the grids for the
    // Grids tab's "Put the grids right". QAGRIDHIDE (Revit-free) decides.
    //
    // The close is a reload of the link (RevitLinkType.LoadFrom with a
    // WorksetConfiguration) - what Manage Links > Manage Worksets does.
    // It must run OUTSIDE any transaction, and Revit clears the Undo list
    // when it does: nothing done before it can be undone afterwards.
    // Manage Links > the link > Manage Worksets opens the workset again.
    public class QAGRIDHIDEFIX
    {
        public const string Kind = "grid-link-workset";

        // One linked MODEL (link type): every placement of it shares one
        // document and one set of open worksets
        public class Linked
        {
            public long TypeId;
            public long InstanceId;
            public string Name;
            public bool Workshared;
            public QAGRIDHIDE.Plan Plan;
        }

        // ==================================================
        // Reading
        // ==================================================

        // only: one model's type id, or every model
        public static List<Linked> Read(Document doc, long only = 0)
        {
            var found = new List<Linked>();

            // The first loaded placement of each model. Nested links are
            // left out: they are reloaded with the model they sit in.
            var firstOf = new Dictionary<long, RevitLinkInstance>();

            foreach (RevitLinkInstance instance in new FilteredElementCollector(doc)
                         .OfClass(typeof(RevitLinkInstance))
                         .Cast<RevitLinkInstance>()
                         .OrderBy(i => i.Id.ToValue()))
            {
                var type = doc.GetElement(instance.GetTypeId()) as RevitLinkType;

                if (type == null || type.IsNestedLink)
                    continue;

                if (instance.GetLinkDocument() == null)
                    continue;

                long key = type.Id.ToValue();

                if (only != 0 && key != only)
                    continue;

                if (!firstOf.ContainsKey(key))
                    firstOf[key] = instance;
            }

            foreach (KeyValuePair<long, RevitLinkInstance> pair in firstOf)
            {
                var type = doc.GetElement(REVITCOMPAT.NewId(pair.Key)) as RevitLinkType;

                Linked linked = Of(type, pair.Value);

                if (linked != null)
                    found.Add(linked);
            }

            return found.OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static Linked Of(RevitLinkType type, RevitLinkInstance instance)
        {
            Document linkDoc = instance.GetLinkDocument();

            if (type == null || linkDoc == null)
                return null;

            List<Grid> grids = new FilteredElementCollector(linkDoc)
                .OfClass(typeof(Grid))
                .Cast<Grid>()
                .ToList();

            var worksets = new List<QAGRIDHIDE.Workset>();

            bool workshared = false;

            try
            {
                workshared = linkDoc.IsWorkshared;
            }
            catch
            {
                // a link that will not say is treated as not workshared:
                // its grids are reported, never closed
            }

            if (workshared)
            {
                var byId = new Dictionary<int, QAGRIDHIDE.Workset>();

                foreach (Workset workset in new FilteredWorksetCollector(linkDoc)
                             .OfKind(WorksetKind.UserWorkset))
                {
                    var entry = new QAGRIDHIDE.Workset
                    {
                        Id = workset.Id.IntegerValue,
                        Name = workset.Name,
                        Open = workset.IsOpen
                    };

                    byId[workset.Id.IntegerValue] = entry;
                    worksets.Add(entry);
                }

                foreach (Grid grid in grids)
                {
                    QAGRIDHIDE.Workset entry;

                    if (byId.TryGetValue(grid.WorksetId.IntegerValue, out entry))
                        entry.Grids++;
                }

                // What else a close would take with the grids - read only
                // for the worksets that would close
                foreach (QAGRIDHIDE.Workset entry in worksets)
                {
                    if (entry.Open && entry.Grids > 0)
                        Contents(linkDoc, entry);
                }
            }

            return new Linked
            {
                TypeId = type.Id.ToValue(),
                InstanceId = instance.Id.ToValue(),
                Name = NameOf(type, linkDoc),
                Workshared = workshared,
                Plan = QAGRIDHIDE.Decide(workshared, grids.Count, worksets)
            };
        }

        private static void Contents(Document linkDoc, QAGRIDHIDE.Workset entry)
        {
            var filter = new ElementWorksetFilter(new WorksetId((int)entry.Id));

            foreach (Element element in new FilteredElementCollector(linkDoc)
                         .WherePasses(filter)
                         .WhereElementIsNotElementType())
            {
                // The grids are counted on their own
                if (element is Grid)
                    continue;

                Category category = element.Category;

                // Revit's own bookkeeping has no category and draws
                // nothing
                if (category == null)
                    continue;

                bool viewSpecific = false;

                try
                {
                    viewSpecific = element.ViewSpecific;
                }
                catch
                {
                    // counted as part of the building: the safe side
                }

                if (viewSpecific)
                {
                    entry.InItsViews++;
                    continue;
                }

                string key;

                try
                {
                    key = ((BuiltInCategory)(int)category.Id.ToValue()).ToString();
                }
                catch
                {
                    key = category.Name;
                }

                entry.Add(key, category.Name);
            }
        }

        private static string NameOf(RevitLinkType type, Document linkDoc)
        {
            string name = null;

            try
            {
                name = type.Name;
            }
            catch
            {
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                try
                {
                    name = linkDoc.Title;
                }
                catch
                {
                }
            }

            return string.IsNullOrWhiteSpace(name) ? "(link)" : name;
        }

        // ==================================================
        // Closing
        // ==================================================

        // Must be called OUTSIDE any transaction. Each link is read again
        // first (the findings may be minutes old) and again after its
        // reload: a link counts as done only if the model then shows none
        // of its grids on an open workset.
        public static void Hide(
            Document doc, IEnumerable<QAFinding> findings, QAGRIDFIX.Result result)
        {
            var typeIds = new List<long>();

            foreach (QAFinding finding in findings)
            {
                if (finding.FixKind != Kind)
                    continue;

                long typeId;

                if (!long.TryParse(finding.FixData, out typeId))
                {
                    result.Skipped++;
                    continue;
                }

                if (!typeIds.Contains(typeId))
                    typeIds.Add(typeId);
            }

            foreach (long typeId in typeIds)
            {
                Linked before = Read(doc, typeId).FirstOrDefault();

                if (before == null)
                {
                    result.Skipped++;
                    result.Note("A link was not loaded any more, so its grids " +
                                "were left as they are.");
                    continue;
                }

                if (before.Plan.Verdict == QAGRIDHIDE.Verdict.Hidden)
                {
                    result.Fixed++;
                    continue;
                }

                if (before.Plan.Verdict != QAGRIDHIDE.Verdict.Hide)
                {
                    result.Skipped++;
                    result.Note(before.Name + ": " + QAGRIDHIDE.Problem(before.Plan) + ".");
                    continue;
                }

                var type = doc.GetElement(REVITCOMPAT.NewId(typeId)) as RevitLinkType;
                var instance = doc.GetElement(REVITCOMPAT.NewId(before.InstanceId))
                    as RevitLinkInstance;

                Document linkDoc = instance == null ? null : instance.GetLinkDocument();

                // Taken before the reload: the link's document goes with it
                ModelPath path = type == null || linkDoc == null
                    ? null
                    : PathOf(type, linkDoc);

                if (path == null)
                {
                    result.Skipped++;
                    result.Note(before.Name + ": Revit would not say where the link " +
                                "is loaded from, so it was not reloaded.");
                    continue;
                }

                string closing = QAGRIDHIDE.Names(before.Plan.ToClose);

                LinkLoadResult loaded = null;

                try
                {
                    // Start from "all closed" and open again every workset
                    // open now but the grids' - a workset somebody closed
                    // by hand stays closed. (Closing from "all open" did
                    // not close anything for others on the API forum.)
                    using (var config = new WorksetConfiguration(
                               WorksetConfigurationOption.CloseAllWorksets))
                    {
                        config.Open(before.Plan.KeepOpen
                            .Select(id => new WorksetId((int)id))
                            .ToList());

                        result.UndoCleared = true;

                        loaded = type.LoadFrom(path, config);
                    }
                }
                catch (Exception ex)
                {
                    result.Skipped++;
                    result.Note(before.Name + ": Revit would not reload it to close " +
                                closing + " - " + ex.Message +
                                (doc.IsWorkshared
                                    ? " (in a workshared model the link must be " +
                                      "editable by you: nobody else may hold it)"
                                    : string.Empty));
                    continue;
                }

                // From the model, not from what was asked for
                Linked after = Read(doc, typeId).FirstOrDefault();

                if (after == null)
                {
                    result.Skipped++;
                    result.Note(before.Name + ": did not load again" +
                                (loaded == null ? string.Empty
                                    : " (Revit: " + loaded.LoadResult + ")") +
                                ". Manage Links > Reload brings it back.");
                    continue;
                }

                if (after.Plan.GridsShowing == 0)
                {
                    result.Fixed++;
                    result.Note(before.Name + ": closed " + closing +
                                " - its grids are hidden in every view" +
                                (QAGRIDHIDE.HasLevels(before.Plan)
                                    ? ", and so are its levels"
                                    : string.Empty) +
                                ". Manage Links > " + before.Name +
                                " > Manage Worksets opens it again.");
                }
                else
                {
                    result.Skipped++;
                    result.Note(before.Name + ": reloaded, but " +
                                after.Plan.GridsShowing + " of its grids still show" +
                                (loaded == null ? string.Empty
                                    : " (Revit: " + loaded.LoadResult + ")") + ".");
                }
            }
        }

        private static ModelPath PathOf(RevitLinkType type, Document linkDoc)
        {
            try
            {
                if (linkDoc.IsModelInCloud)
                    return linkDoc.GetCloudModelPath();
            }
            catch
            {
                // not a cloud model, or one that will not say: try the
                // link's own reference
            }

            try
            {
                ExternalFileReference reference = type.GetExternalFileReference();

                if (reference != null)
                    return reference.GetAbsolutePath();
            }
            catch
            {
            }

            return null;
        }

        // For the grid comparison check: the link's user worksets that
        // are closed - where its grids may be once they were hidden
        public static List<string> ClosedWorksets(Document linkDoc)
        {
            var closed = new List<string>();

            try
            {
                if (linkDoc == null || !linkDoc.IsWorkshared)
                    return closed;

                foreach (Workset workset in new FilteredWorksetCollector(linkDoc)
                             .OfKind(WorksetKind.UserWorkset))
                {
                    if (!workset.IsOpen)
                        closed.Add(workset.Name);
                }
            }
            catch
            {
            }

            return closed;
        }
    }
}
