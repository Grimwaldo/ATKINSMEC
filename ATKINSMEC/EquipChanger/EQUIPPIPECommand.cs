using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ATKINSMEC
{
    // EQUIPMENT CHANGER on PIPE ACCESSORIES (user, 2026-12-21: "change
    // pipe accessories from a certain size lets say 250mm to 300mm ...
    // also change the pipe sizes connected to them and the pipe
    // headers"). Same start as the equipment: pick, Finish, a TYPE of
    // their family - "it has to be type" - each shown with its size.
    // Then, before anything changes, everything it would touch is
    // selected with a summary and OK / Cancel.
    //
    // Called from EQUIPCommand once the picks are all pipe accessories.
    public static class EQUIPPIPECOMMAND
    {
        public static Result Run(UIApplication app, UIDocument uiDoc, List<long> picked)
        {
            Document doc = uiDoc.Document;

            var reader = new EQUIPPIPEREAD(doc);

            EQUIPLOG.Start("Pipe accessories: " + picked.Count + " picked");

            // Each family picked, and the first of its instances
            var firstOf = new Dictionary<long, FamilyInstance>();
            var current = new HashSet<long>();

            foreach (long id in picked)
            {
                var instance = doc.GetElement(REVITCOMPAT.NewId(id)) as FamilyInstance;

                if (instance == null || instance.Symbol == null)
                    continue;

                current.Add(instance.Symbol.Id.ToValue());

                long family = EQUIPPIPEREAD.FamilyOf(instance.Symbol);

                if (!firstOf.ContainsKey(family))
                    firstOf[family] = instance;
            }

            // ---- the size of every type: tried on, rolled back ------------
            var sizes = new Dictionary<long, double>();

            string trouble = Trying(doc, "Read the sizes", delegate
            {
                foreach (FamilyInstance instance in firstOf.Values)
                {
                    foreach (KeyValuePair<long, double> pair in reader.SizesOf(instance))
                        sizes[pair.Key] = pair.Value;
                }
            });

            if (trouble != null)
                return Stop("The types could not be read: " + trouble);

            // ---- which type -----------------------------------------------
            var rows = new List<EQUIPPICK.Row>();

            foreach (FamilySymbol symbol in EQUIPTYPES.For(doc, picked, false))
            {
                double size;

                sizes.TryGetValue(symbol.Id.ToValue(), out size);

                rows.Add(new EQUIPPICK.Row
                {
                    Id = symbol.Id.ToValue(),
                    Label = (firstOf.Count > 1 ? EQUIPTYPES.Label(symbol) : symbol.Name) +
                            (size > 0 ? "   -   " + EQUIPPIPEPLAN.Mm(size) + " mm" : string.Empty),
                    Current = current.Contains(symbol.Id.ToValue())
                });
            }

            string said = (picked.Count == 1
                              ? "1 pipe accessory picked"
                              : picked.Count + " pipe accessories picked" +
                                (firstOf.Count > 1 ? ", " + firstOf.Count + " families" : string.Empty)) +
                          ". Change to (the pipes on them follow its size):";

            long chosen;

            using (var window = new EQUIPPICK(said, rows))
            {
                if (window.ShowDialog(new EQUIPOWNER(app.MainWindowHandle)) !=
                    System.Windows.Forms.DialogResult.OK)
                    return Result.Cancelled;

                chosen = window.Chosen;
            }

            var type = doc.GetElement(REVITCOMPAT.NewId(chosen)) as FamilySymbol;

            if (type == null)
                return Result.Cancelled;

            double wanted;

            if (!sizes.TryGetValue(chosen, out wanted) || wanted <= 0)
                return Stop(type.Name + " has connections of different sizes, or will not " +
                            "say its size, so there is no one size for the pipes. Pick another type.");

            EQUIPLOG.Say("Chosen: " + EQUIPTYPES.Label(type) + " = " + EQUIPPIPEPLAN.Mm(wanted) + " mm");

            // The chosen type's family first: those are the ones asked for
            long chosenFamily = EQUIPPIPEREAD.FamilyOf(type);

            var seeds = picked
                .OrderBy(id =>
                {
                    var instance = doc.GetElement(REVITCOMPAT.NewId(id)) as FamilyInstance;

                    return instance != null &&
                           EQUIPPIPEREAD.FamilyOf(instance.Symbol) == chosenFamily ? 0 : 1;
                })
                .ToList();

            // ---- where it spreads: read with types tried on, rolled back --
            List<EQUIPPIPELINE> lines = null;

            trouble = Trying(doc, "Plan the resize", delegate
            {
                reader.Ask(wanted, type, picked);

                lines = EQUIPPIPEPLAN.Plan(seeds, reader.Read, wanted);
            });

            if (trouble != null || lines == null)
                return Stop("The pipework could not be read: " + trouble);

            EQUIPPIPECHANGE.Routing(doc, lines);

            // ---- ask first, with everything it would touch selected -------
            var touch = new List<ElementId>();

            foreach (EQUIPPIPELINE line in lines)
            {
                if (line.Refused)
                    continue;

                foreach (long id in line.Accessories.Concat(line.Pipes).Concat(line.Fittings))
                    touch.Add(REVITCOMPAT.NewId(id));
            }

            if (touch.Count == 0)
            {
                Refused(lines, reader, wanted);

                EQUIPLOG.Save();

                return Result.Cancelled;
            }

            try
            {
                uiDoc.Selection.SetElementIds(touch);
                uiDoc.RefreshActiveView();
            }
            catch
            {
            }

            if (!Confirm(lines, reader, wanted))
            {
                EQUIPLOG.Say("Cancelled at the confirm");
                EQUIPLOG.Save();

                try
                {
                    uiDoc.Selection.SetElementIds(picked.Select(id => REVITCOMPAT.NewId(id)).ToList());
                }
                catch
                {
                }

                return Result.Cancelled;
            }

            // ---- doing it ------------------------------------------------
            QACHWLOG.Start("Equipment Changer - pipe accessories");

            EQUIPPIPECHANGE.Result result = EQUIPPIPECHANGE.Run(doc, lines, reader.Read);

            EQUIPLOG.Head("What the pipe and fitting resize said (SHEET QA's CHW code)");
            EQUIPLOG.Say(QACHWLOG.Text);
            EQUIPLOG.Save();

            Report(result, wanted);

            try
            {
                var changed = new List<ElementId>();

                foreach (EQUIPPIPECHANGE.Outcome o in result.Lines)
                {
                    if (!o.Changed)
                        continue;

                    foreach (long id in o.Line.Accessories)
                    {
                        if (doc.GetElement(REVITCOMPAT.NewId(id)) != null)
                            changed.Add(REVITCOMPAT.NewId(id));
                    }
                }

                if (changed.Count > 0)
                    uiDoc.Selection.SetElementIds(changed);
            }
            catch
            {
            }

            return Result.Succeeded;
        }

        // A transaction that is ALWAYS rolled back: trying types on to read
        // their size. Null when the reading went through, else why not.
        private static string Trying(Document doc, string name, Action read)
        {
            using (var trying = new Transaction(doc, name))
            {
                try
                {
                    trying.Start();

                    read();

                    return null;
                }
                catch (Exception ex)
                {
                    EQUIPLOG.Blew(name, ex);

                    return EQUIPCHANGE.Short(ex);
                }
                finally
                {
                    if (trying.HasStarted() && !trying.HasEnded())
                        trying.RollBack();
                }
            }
        }

        private static Result Stop(string said)
        {
            EQUIPLOG.Say(said);
            EQUIPLOG.Save();

            Autodesk.Revit.UI.TaskDialog.Show("Equipment Changer", said);

            return Result.Cancelled;
        }

        // ==================================================
        // Before: what it will do
        // ==================================================

        private static bool Confirm(List<EQUIPPIPELINE> lines, EQUIPPIPEREAD reader, double size)
        {
            int accessories = 0, pipes = 0, fittings = 0;

            foreach (EQUIPPIPELINE line in lines)
            {
                if (line.Refused)
                    continue;

                accessories += line.Accessories.Count;
                pipes += line.Pipes.Count;
                fittings += line.Fittings.Count;
            }

            var dialog = new Autodesk.Revit.UI.TaskDialog("Equipment Changer");

            dialog.MainInstruction = "Change to " + EQUIPPIPEPLAN.Mm(size) + " mm: " +
                                     accessories + " accessor" + (accessories == 1 ? "y" : "ies") + ", " +
                                     pipes + " pipe" + (pipes == 1 ? "" : "s") + ", " +
                                     fittings + " fitting" + (fittings == 1 ? "" : "s") + "?";

            var content = new StringBuilder();
            var detail = new StringBuilder();

            foreach (EQUIPPIPELINE line in lines)
            {
                string name = EQUIPPIPECHANGE.Called(line, reader.Read);

                if (line.Refused)
                {
                    content.AppendLine(name + ": NOT changed - " + line.Why + ".");

                    continue;
                }

                var stops = line.Stops
                    .Select(s => Short(s))
                    .Distinct()
                    .ToList();

                content.AppendLine(name + ": " +
                                   Plural(line.Accessories.Count, "accessory", "accessories") + ", " +
                                   Plural(line.Pipes.Count, "pipe", "pipes") +
                                   (stops.Count == 0 ? string.Empty : "; stops at " + string.Join(", ", stops)) +
                                   ".");

                detail.AppendLine(name);

                foreach (long id in line.Accessories)
                {
                    EQUIPPIECE piece = reader.Read(id);

                    if (piece == null)
                        continue;

                    detail.AppendLine("   " + piece.Name + ": " + Change(piece));
                }

                foreach (EQUIPPIPESTOP stop in line.Stops)
                    detail.AppendLine("   " + Capital(stop.Said) +
                                      (stop.NeedsReducer ? " - a reducer goes in there" : string.Empty));

                foreach (string note in line.Notes)
                    detail.AppendLine("   " + note);
            }

            dialog.MainContent = content.ToString().TrimEnd();

            if (detail.Length > 0)
                dialog.ExpandedContent = detail.ToString().TrimEnd();

            dialog.FooterText = "Everything it will change is selected in the view. One undo afterwards.";

            dialog.CommonButtons = TaskDialogCommonButtons.Ok | TaskDialogCommonButtons.Cancel;
            dialog.DefaultButton = TaskDialogResult.Ok;

            return dialog.Show() == TaskDialogResult.Ok;
        }

        // Nothing at all can change: say why
        private static void Refused(List<EQUIPPIPELINE> lines, EQUIPPIPEREAD reader, double size)
        {
            var dialog = new Autodesk.Revit.UI.TaskDialog("Equipment Changer");

            dialog.MainInstruction = "Nothing can be changed to " + EQUIPPIPEPLAN.Mm(size) + " mm";

            var content = new StringBuilder();

            foreach (EQUIPPIPELINE line in lines)
            {
                content.AppendLine(EQUIPPIPECHANGE.Called(line, reader.Read) + ": " +
                                   (line.Refused ? line.Why : "nothing on it to change") + ".");
            }

            dialog.MainContent = content.ToString().TrimEnd();

            dialog.FooterText = "Every step is in " + EQUIPLOG.Where;

            dialog.Show();
        }

        // ==================================================
        // After: what happened, read back from the model
        // ==================================================

        private static void Report(EQUIPPIPECHANGE.Result result, double size)
        {
            var dialog = new Autodesk.Revit.UI.TaskDialog("Equipment Changer");

            dialog.MainInstruction = result.Changed == 0
                ? "Nothing was changed"
                : result.Changed + " changed to " + EQUIPPIPEPLAN.Mm(size) + " mm" +
                  (result.Open > 0 ? " - " + result.Open + " with a joint to check by hand" : string.Empty);

            var content = new StringBuilder();
            var detail = new StringBuilder();

            foreach (EQUIPPIPECHANGE.Outcome o in result.Lines)
            {
                if (!o.Changed)
                {
                    content.AppendLine(o.Name + ": NOT changed - " + o.Said + ".");

                    continue;
                }

                detail.AppendLine(o.Name + ": " + o.Accessories + " of " + o.Line.Accessories.Count +
                                  " accessories and " + o.Pipes + " of " + o.Line.Pipes.Count +
                                  " pipes are " + EQUIPPIPEPLAN.Mm(size) + " mm" +
                                  (o.Reducers > 0 ? ", " + o.Reducers + " reducer(s) put in" : string.Empty));

                foreach (string line in o.LeftOpen)
                    detail.AppendLine("   CHECK: " + line);

                foreach (string line in o.Notes)
                    detail.AppendLine("   " + line);
            }

            dialog.MainContent = content.ToString().TrimEnd();

            if (detail.Length > 0)
                dialog.ExpandedContent = detail.ToString().TrimEnd();

            dialog.FooterText = "Every step is in " + EQUIPLOG.Where;

            dialog.Show();
        }

        // ==================================================

        private static string Change(EQUIPPIECE piece)
        {
            switch (piece.Takes)
            {
                case EQUIPTAKE.Type:
                    return "to " + piece.TypeName;
                case EQUIPTAKE.Connector:
                    return "its size set (" + piece.TypeName + " takes any size)";
                case EQUIPTAKE.Already:
                    return "already that size";
                default:
                    return "left";
            }
        }

        // "the pump P-01 (reducer)" for the one-line summary
        private static string Short(EQUIPPIPESTOP stop)
        {
            string what;

            switch (stop.Kind)
            {
                case EQUIPPIPESTOPKIND.Reducer:
                    what = "a reducer";
                    break;
                case EQUIPPIPESTOPKIND.ReducingRun:
                    what = "a reducing tee";
                    break;
                case EQUIPPIPESTOPKIND.HeaderKept:
                    what = "a header already big enough";
                    break;
                case EQUIPPIPESTOPKIND.Bigger:
                    what = "a pipe already that size";
                    break;
                case EQUIPPIPESTOPKIND.Equipment:
                    what = stop.Name;
                    break;
                case EQUIPPIPESTOPKIND.Cannot:
                    what = stop.Name + " (no type of that size)";
                    break;
                default:
                    what = stop.Name;
                    break;
            }

            return stop.NeedsReducer ? what + " (a reducer goes in)" : what;
        }

        private static string Plural(int count, string one, string many)
        {
            return count + " " + (count == 1 ? one : many);
        }

        private static string Capital(string text)
        {
            return string.IsNullOrEmpty(text)
                ? text
                : char.ToUpperInvariant(text[0]) + text.Substring(1);
        }
    }
}
