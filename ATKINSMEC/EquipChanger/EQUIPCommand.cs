using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ATKINSMEC
{
    // EQUIPMENT CHANGER. Swaps mechanical equipment or air terminals
    // for another type and brings the ductwork and pipework on them
    // with it. Pipe accessories: EQUIPPIPECOMMAND.
    //
    // PICK, FINISH, THE 3D WINDOW, OK (user, 2026-12-21: a window with its
    // own 3D viewer of what is picked and the types beside it; each item
    // its own type) - EQUIPVIEW. Before that it was the list below.
    //
    // PICK, FINISH, A TYPE, OK (user, 2026-11-18: "instead of using a big
    // window, we can make a revit element selection where you select the
    // element to be changed then after pressing finish it will give a
    // list of the types of the family ... and the resize the ductwork
    // checkbox to be removed"). It was a modeless window until then; now
    // it is one modal command, so it runs in the command's own API
    // context and needs no external event. The ductwork is always
    // resized.
    [Transaction(TransactionMode.Manual)]
    public class EQUIPCommand : IExternalCommand
    {
        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {
            UIApplication app = commandData.Application;
            UIDocument uiDoc = app.ActiveUIDocument;

            if (uiDoc == null || uiDoc.Document == null)
            {
                message = "Open a model first.";

                return Result.Failed;
            }

            Document doc = uiDoc.Document;

            // ---- what to change: picked in the model, Finish ----------
            List<long> picked;

            try
            {
                var already = new List<Reference>();

                foreach (long id in Wanted(doc, uiDoc.Selection.GetElementIds()))
                    already.Add(new Reference(doc.GetElement(REVITCOMPAT.NewId(id))));

                IList<Reference> refs = uiDoc.Selection.PickObjects(
                    ObjectType.Element,
                    new EQUIPFILTER(),
                    "Pick the equipment, air terminals or pipe accessories to change, then press Finish",
                    already);

                picked = Wanted(doc, refs.Select(r => r.ElementId).ToList());
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return Result.Cancelled;
            }

            if (picked.Count == 0)
            {
                Autodesk.Revit.UI.TaskDialog.Show("Equipment Changer",
                    "Nothing to change was picked - pick mechanical equipment, air terminals or pipe accessories.");

                return Result.Cancelled;
            }

            // PIPE ACCESSORIES (user, 2026-12-21): a type of their family,
            // and the pipes on them follow its size - EQUIPPIPECOMMAND
            int accessories = picked.Count(id =>
                EQUIPFILTER.IsPipeAccessory(doc.GetElement(REVITCOMPAT.NewId(id))));

            if (accessories > 0 && accessories < picked.Count)
            {
                Autodesk.Revit.UI.TaskDialog.Show("Equipment Changer",
                    "Pick equipment and air terminals, or pipe accessories - not both at once.");

                return Result.Cancelled;
            }

            if (accessories > 0)
                return EQUIPPIPECOMMAND.Run(app, uiDoc, picked);

            // ---- which type: each unit its own, of its own family -----
            //
            // THE 3D WINDOW (user, 2026-12-21; EQUIPVIEW): the units, what
            // is round them, and the types of their family beside it; each
            // unit can get its own type. The ductwork that follows each one
            // is coloured as soon as it has a type - the walk the change
            // itself takes (EQUIPWALK).
            EQUIPLOG.Start("Equipment: " + picked.Count + " picked");

            var items = new List<EQUIPITEM>();
            var families = new HashSet<long>();

            foreach (long id in picked)
            {
                var unit = doc.GetElement(REVITCOMPAT.NewId(id)) as FamilyInstance;

                if (unit == null || unit.Symbol == null || unit.Symbol.Family == null)
                    continue;

                families.Add(unit.Symbol.Family.Id.ToValue());

                items.Add(new EQUIPITEM
                {
                    Id = id,
                    Name = EQUIPCHANGE.Named(unit),
                    FamilyId = unit.Symbol.Family.Id.ToValue(),
                    Family = unit.Symbol.Family.Name,
                    TypeId = unit.Symbol.Id.ToValue(),
                    TypeName = unit.Symbol.Name
                });
            }

            var choices = new List<EQUIPCHOICE>();

            foreach (FamilySymbol symbol in EQUIPTYPES.For(doc, picked, false))
            {
                choices.Add(new EQUIPCHOICE
                {
                    Id = symbol.Id.ToValue(),
                    FamilyId = symbol.Family == null ? 0 : symbol.Family.Id.ToValue(),
                    Family = symbol.Family == null ? string.Empty : symbol.Family.Name,
                    Name = symbol.Name
                });
            }

            string said = (items.Count == 1 ? "1 picked" : items.Count + " picked") +
                          (families.Count > 1 ? ", " + families.Count + " families" : string.Empty) +
                          ". The ductwork on each follows its new type.";

            var drawn = new HashSet<long>();
            var walked = new Dictionary<long, List<EQUIPWALK.Branch>>();

            Func<List<EQUIPITEM>, EQUIPPREVIEW> preview =
                now => Preview(doc, now, choices, walked, drawn);

            bool viewed;

            Dictionary<long, long> wanted = EQUIPASK.Ask(
                app, doc, said, items, choices, picked, drawn, preview, false, out viewed);

            if (wanted == null || wanted.Count == 0)
            {
                EQUIPLOG.Say("Cancelled in the window");
                EQUIPLOG.Save();

                return Result.Cancelled;
            }

            // ---- doing it -------------------------------------------
            EQUIPCHANGE.Result result = EQUIPCHANGE.Run(doc, wanted, true);

            Report(result, picked.Count - wanted.Count);

            try
            {
                var changed = result.Outcomes
                    .Where(o => o.Changed)
                    .Select(o => REVITCOMPAT.NewId(o.Id))
                    .ToList();

                if (changed.Count > 0)
                    uiDoc.Selection.SetElementIds(changed);
            }
            catch
            {
            }

            return Result.Succeeded;
        }

        // What the types chosen so far would do: each unit's ductwork, out
        // to where the walk stops. Walked once per unit - which ducts follow
        // does not depend on the type.
        private static EQUIPPREVIEW Preview(
            Document doc,
            List<EQUIPITEM> items,
            List<EQUIPCHOICE> choices,
            Dictionary<long, List<EQUIPWALK.Branch>> walked,
            HashSet<long> drawn)
        {
            var preview = new EQUIPPREVIEW();

            var reach = new List<long>();

            int units = 0, pieces = 0;

            foreach (EQUIPITEM item in items)
            {
                if (!item.Changing)
                    continue;

                units++;

                preview.Set(item.Id, EQUIPROLE.Picked);

                List<EQUIPWALK.Branch> branches;

                if (!walked.TryGetValue(item.Id, out branches))
                    walked[item.Id] = branches = Walk(doc, item.Id);

                var parts = new List<string>();

                foreach (EQUIPWALK.Branch branch in branches)
                {
                    foreach (long id in branch.Ids)
                    {
                        preview.Set(id, EQUIPROLE.Resized);
                        reach.Add(id);
                    }

                    pieces += branch.Ids.Count;

                    if (branch.StoppedAt != 0)
                    {
                        preview.Set(branch.StoppedAt, EQUIPROLE.Stop);
                        reach.Add(branch.StoppedAt);
                    }

                    parts.Add("connector " + branch.Index + ": " + branch.Ids.Count +
                              (branch.Ids.Count == 1 ? " piece" : " pieces") + ", " + branch.Said);
                }

                EQUIPCHOICE choice = EQUIPCHOOSE.Find(choices, item.Chosen);

                preview.Lines.Add(item.Name + ": " + item.TypeName + " \u2192 " +
                                  (choice == null ? "?" : choice.Name) +
                                  (parts.Count == 0 ? "; no ductwork on it" : "; " + string.Join("; ", parts)));
            }

            preview.CanRun = units > 0;

            if (units > 0)
                preview.Headline = units + (units == 1 ? " unit" : " units") + " to change type" +
                                   (pieces > 0
                                       ? ", " + pieces + " duct piece" + (pieces == 1 ? "" : "s") + " follow"
                                       : string.Empty);

            try
            {
                preview.More = EQUIPGEOMETRY.More(doc, reach, drawn);
            }
            catch
            {
            }

            return preview;
        }

        private static List<EQUIPWALK.Branch> Walk(Document doc, long id)
        {
            var branches = new List<EQUIPWALK.Branch>();

            try
            {
                Element source = doc.GetElement(REVITCOMPAT.NewId(id));

                int index = 0;

                foreach (Connector end in EQUIPWALK.EndsOf(source))
                {
                    index++;

                    branches.Add(EQUIPWALK.From(doc, end, index));
                }
            }
            catch (Exception ex)
            {
                EQUIPLOG.Blew("Walk the ductwork of " + id, ex);
            }

            return branches;
        }

        // What happened, short; what was left open in the details
        private static void Report(EQUIPCHANGE.Result result, int leftAlone)
        {
            var dialog = new Autodesk.Revit.UI.TaskDialog("Equipment Changer");

            if (!string.IsNullOrEmpty(result.Blocked))
            {
                dialog.MainInstruction = result.Blocked;
                dialog.Show();

                return;
            }

            dialog.MainInstruction = result.Changed == 0
                ? "Nothing was changed"
                : result.Changed + " changed" +
                  (result.Open > 0 ? " - " + result.Open + " with a connection left open" : string.Empty);

            var said = new List<string>();

            if (result.Refused > 0)
                said.Add(result.Refused + " refused - put back as it was.");

            if (result.Already > 0)
                said.Add(result.Already + " already that type.");

            if (leftAlone > 0)
                said.Add(leftAlone + " left as " + (leftAlone == 1 ? "it was" : "they were") + " (no new type chosen).");

            dialog.MainContent = string.Join(Environment.NewLine, said);

            var detail = new StringBuilder();

            foreach (EQUIPCHANGE.Outcome o in result.Outcomes)
            {
                if (o.AlreadyThat)
                    continue;

                detail.AppendLine(o.Name + ": " + o.WasType + " -> " + o.NowType +
                                  (o.Changed ? string.Empty : " - REFUSED: " + o.Said));

                foreach (string line in o.LeftOpen)
                    detail.AppendLine("   OPEN: " + line);

                foreach (string line in o.Notes)
                    detail.AppendLine("   " + line);
            }

            if (detail.Length > 0)
                dialog.ExpandedContent = detail.ToString().TrimEnd();

            dialog.FooterText = "Every step is in " + EQUIPLOG.Where;

            dialog.Show();
        }

        // Only the kinds this can change. Anything else in the
        // selection is left alone rather than complained about - people
        // rubber-band a region and expect the tool to know its own
        // business.
        public static List<long> Wanted(
            Document doc, ICollection<ElementId> ids)
        {
            var wanted = new List<long>();

            if (doc == null || ids == null)
                return wanted;

            foreach (ElementId id in ids)
            {
                Element element = doc.GetElement(id);

                if (EQUIPFILTER.Changeable(element))
                    wanted.Add(element.Id.ToValue());
            }

            return wanted;
        }
    }

    // Shows the 3D window (EQUIPVIEW) over Revit and hands back each item's
    // new type, or null for Cancel. If the window cannot be made - WPF 3D
    // on a machine that will not draw it - the old list (EQUIPPICK) is
    // offered instead: one type, for the picked items of its family.
    public static class EQUIPASK
    {
        public static Dictionary<long, long> Ask(
            UIApplication app,
            Document doc,
            string said,
            List<EQUIPITEM> items,
            List<EQUIPCHOICE> choices,
            List<long> picked,
            HashSet<long> drawn,
            Func<List<EQUIPITEM>, EQUIPPREVIEW> preview,
            bool pipes,
            out bool viewed)
        {
            viewed = false;

            List<EQUIPMESH> meshes;

            try
            {
                meshes = EQUIPGEOMETRY.Scene(doc, picked);
            }
            catch (Exception ex)
            {
                EQUIPLOG.Blew("Read the shapes for the 3D window", ex);

                meshes = new List<EQUIPMESH>();
            }

            foreach (EQUIPMESH mesh in meshes)
                drawn.Add(mesh.Id);

            EQUIPLOG.Say("3D window: " + meshes.Count + " shapes, " +
                         meshes.Sum(m => m.TriangleCount) + " triangles");

            EQUIPVIEW window = null;

            try
            {
                window = new EQUIPVIEW(said, items, choices, meshes, preview, pipes);

                new System.Windows.Interop.WindowInteropHelper(window).Owner = app.MainWindowHandle;

                bool? ok = window.ShowDialog();

                viewed = true;

                return ok == true ? window.Wanted : null;
            }
            catch (Exception ex)
            {
                EQUIPLOG.Blew("The 3D window", ex);

                try
                {
                    if (window != null && window.IsVisible)
                        window.Close();
                }
                catch
                {
                }
            }

            // ---- the old list --------------------------------------------
            bool many = items.Select(i => i.FamilyId).Distinct().Count() > 1;

            var current = new HashSet<long>(items.Select(i => i.TypeId));

            var rows = choices.Select(c => new EQUIPPICK.Row
            {
                Id = c.Id,
                Label = c.Label(many) + (c.Size.Length > 0 ? "   -   " + c.Size : string.Empty),
                Current = current.Contains(c.Id)
            }).ToList();

            long chosen;

            using (var list = new EQUIPPICK(said + " Change them to:", rows))
            {
                if (list.ShowDialog(new EQUIPOWNER(app.MainWindowHandle)) !=
                    System.Windows.Forms.DialogResult.OK)
                    return null;

                chosen = list.Chosen;
            }

            EQUIPCHOICE choice = EQUIPCHOOSE.Find(choices, chosen);

            if (choice == null)
                return null;

            var wanted = new Dictionary<long, long>();

            foreach (EQUIPITEM item in items)
            {
                if (item.FamilyId == choice.FamilyId && item.TypeId != choice.Id)
                    wanted[item.Id] = choice.Id;
            }

            // Every one already that type: said by the change as before
            if (wanted.Count == 0)
            {
                foreach (EQUIPITEM item in items.Where(i => i.FamilyId == choice.FamilyId))
                    wanted[item.Id] = choice.Id;
            }

            return wanted;
        }
    }

    // What the pick lets through: mechanical equipment, air terminals
    // and pipe accessories
    public class EQUIPFILTER : ISelectionFilter
    {
        public static bool Changeable(Element element)
        {
            if (!(element is FamilyInstance) || element.Category == null)
                return false;

            long category = element.Category.Id.ToValue();

            return category == (long)BuiltInCategory.OST_MechanicalEquipment ||
                   category == (long)BuiltInCategory.OST_DuctTerminal ||
                   category == (long)BuiltInCategory.OST_PipeAccessory;
        }

        public static bool IsPipeAccessory(Element element)
        {
            return element is FamilyInstance &&
                   element.Category != null &&
                   element.Category.Id.ToValue() == (long)BuiltInCategory.OST_PipeAccessory;
        }

        public bool AllowElement(Element elem)
        {
            return Changeable(elem);
        }

        public bool AllowReference(Reference reference, XYZ position)
        {
            return false;
        }
    }

    // The button is only worth pressing with a model open, but it is
    // left available so the command can explain itself rather than the
    // button being mysteriously grey
    public class EQUIPAvailability : IExternalCommandAvailability
    {
        public bool IsCommandAvailable(
            UIApplication applicationData,
            CategorySet selectedCategories)
        {
            return true;
        }
    }
}
