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
        // What a set of choices plans: the lines, every piece read for them
        // (each size's walk reads its own), and the picked items that cannot
        // be planned at all
        private class Planned
        {
            public List<EQUIPPIPELINE> Lines = new List<EQUIPPIPELINE>();

            public Dictionary<long, EQUIPPIECE> Pieces = new Dictionary<long, EQUIPPIECE>();

            // Picked items whose type has no one size: item id -> why
            public Dictionary<long, string> Unsized = new Dictionary<long, string>();

            public string Trouble;
        }

        public static Result Run(UIApplication app, UIDocument uiDoc, List<long> picked)
        {
            Document doc = uiDoc.Document;

            var reader = new EQUIPPIPEREAD(doc);

            EQUIPLOG.Start("Pipe accessories: " + picked.Count + " picked");

            // Each family picked, and the first of its instances
            var firstOf = new Dictionary<long, FamilyInstance>();

            foreach (long id in picked)
            {
                var instance = doc.GetElement(REVITCOMPAT.NewId(id)) as FamilyInstance;

                if (instance == null || instance.Symbol == null)
                    continue;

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

            // ---- the picked items and the types they can take ------------
            var items = new List<EQUIPITEM>();

            foreach (long id in picked)
            {
                var instance = doc.GetElement(REVITCOMPAT.NewId(id)) as FamilyInstance;

                if (instance == null || instance.Symbol == null)
                    continue;

                items.Add(new EQUIPITEM
                {
                    Id = id,
                    Name = EQUIPPIPEREAD.Label(instance),
                    FamilyId = EQUIPPIPEREAD.FamilyOf(instance.Symbol),
                    Family = instance.Symbol.Family == null ? string.Empty : instance.Symbol.Family.Name,
                    TypeId = instance.Symbol.Id.ToValue(),
                    TypeName = instance.Symbol.Name
                });
            }

            var choices = new List<EQUIPCHOICE>();

            foreach (FamilySymbol symbol in EQUIPTYPES.For(doc, picked, false))
            {
                double size;

                sizes.TryGetValue(symbol.Id.ToValue(), out size);

                choices.Add(new EQUIPCHOICE
                {
                    Id = symbol.Id.ToValue(),
                    FamilyId = EQUIPPIPEREAD.FamilyOf(symbol),
                    Family = symbol.Family == null ? string.Empty : symbol.Family.Name,
                    Name = symbol.Name,
                    Size = size > 0 ? EQUIPPIPEPLAN.Mm(size) + " mm" : "sizes differ"
                });
            }

            string said = (items.Count == 1
                              ? "1 pipe accessory picked"
                              : items.Count + " pipe accessories picked" +
                                (firstOf.Count > 1 ? ", " + firstOf.Count + " families" : string.Empty)) +
                          ". The pipes on each follow its new type's size.";

            // ---- the window: each item its own type ----------------------
            Func<Dictionary<long, long>, Planned> plan =
                wanted => PlanFor(doc, reader, sizes, wanted);

            var drawn = new HashSet<long>();

            Func<List<EQUIPITEM>, EQUIPPREVIEW> preview = delegate (List<EQUIPITEM> now)
            {
                Dictionary<long, long> wanted = EQUIPCHOOSE.Wanted(now);

                Planned planned = plan(wanted);

                return Preview(doc, planned, wanted, drawn);
            };

            bool viewed;

            Dictionary<long, long> chosen = EQUIPASK.Ask(
                app, doc, said, items, choices, picked, drawn, preview, true, out viewed);

            if (chosen == null || chosen.Count == 0)
            {
                EQUIPLOG.Say("Cancelled in the window");
                EQUIPLOG.Save();

                return Result.Cancelled;
            }

            foreach (KeyValuePair<long, long> pair in chosen)
            {
                EQUIPITEM item = items.Find(i => i.Id == pair.Key);
                EQUIPCHOICE choice = EQUIPCHOOSE.Find(choices, pair.Value);

                EQUIPLOG.Say("Chosen: " + (item == null ? pair.Key.ToString() : item.Name) + " -> " +
                             (choice == null ? pair.Value.ToString() : choice.Label(true) + " = " + choice.Size));
            }

            // ---- the plan for what was chosen ----------------------------
            Planned final = plan(chosen);

            if (final.Trouble != null)
                return Stop("The pipework could not be read: " + final.Trouble);

            Func<long, EQUIPPIECE> read = id =>
            {
                EQUIPPIECE piece;

                return final.Pieces.TryGetValue(id, out piece) ? piece : reader.Read(id);
            };

            var touch = new List<ElementId>();

            foreach (EQUIPPIPELINE line in final.Lines)
            {
                if (line.Refused)
                    continue;

                foreach (long id in line.Accessories.Concat(line.Pipes).Concat(line.Fittings))
                    touch.Add(REVITCOMPAT.NewId(id));
            }

            if (touch.Count == 0)
            {
                Refused(final, read, items);

                EQUIPLOG.Save();

                return Result.Cancelled;
            }

            // The simple list (the 3D window would not open) has no picture
            // of it: ask first, with everything it would touch selected
            if (!viewed)
            {
                try
                {
                    uiDoc.Selection.SetElementIds(touch);
                    uiDoc.RefreshActiveView();
                }
                catch
                {
                }

                if (!Confirm(final, read, items))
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
            }

            // ---- doing it ------------------------------------------------
            QACHWLOG.Start("Equipment Changer - pipe accessories");

            EQUIPPIPECHANGE.Result result = EQUIPPIPECHANGE.Run(doc, final.Lines, read);

            EQUIPLOG.Head("What the pipe and fitting resize said (SHEET QA's CHW code)");
            EQUIPLOG.Say(QACHWLOG.Text);
            EQUIPLOG.Save();

            Report(result, final, items);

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

        // ==================================================
        // Planning: one walk per size, then the lines that meet joined
        // ==================================================

        private static Planned PlanFor(
            Document doc,
            EQUIPPIPEREAD reader,
            Dictionary<long, double> sizes,
            Dictionary<long, long> wanted)
        {
            var planned = new Planned();

            if (wanted == null || wanted.Count == 0)
                return planned;

            var symbols = new Dictionary<long, FamilySymbol>();

            // Seeds by size, the chosen type's
            var bySize = new List<KeyValuePair<double, List<long>>>();

            foreach (KeyValuePair<long, long> pair in wanted)
            {
                var type = doc.GetElement(REVITCOMPAT.NewId(pair.Value)) as FamilySymbol;

                if (type == null)
                {
                    planned.Unsized[pair.Key] = "its new type could not be found";

                    continue;
                }

                double size;

                if (!sizes.TryGetValue(pair.Value, out size) || size <= 0)
                {
                    planned.Unsized[pair.Key] = type.Name + " has connections of different sizes, " +
                                                "so there is no one size for the pipes";

                    continue;
                }

                symbols[pair.Key] = type;

                int at = bySize.FindIndex(p => Math.Abs(p.Key - size) <= EQUIPPIPEPLAN.Tolerance);

                if (at < 0)
                    bySize.Add(new KeyValuePair<double, List<long>>(size, new List<long> { pair.Key }));
                else
                    bySize[at].Value.Add(pair.Key);
            }

            var lines = new List<EQUIPPIPELINE>();

            planned.Trouble = Trying(doc, "Plan the resize", delegate
            {
                foreach (KeyValuePair<double, List<long>> group in bySize)
                {
                    reader.Ask(group.Key, symbols);

                    lines.AddRange(EQUIPPIPEPLAN.Plan(group.Value, reader.Read, group.Key));

                    reader.CopyTo(planned.Pieces);
                }
            });

            if (planned.Trouble != null)
                return planned;

            planned.Lines = EQUIPPIPEPLAN.Merge(lines);

            EQUIPPIPECHANGE.Routing(doc, planned.Lines);

            return planned;
        }

        // What the window colours and says for a plan
        private static EQUIPPREVIEW Preview(
            Document doc, Planned planned, Dictionary<long, long> wanted, HashSet<long> drawn)
        {
            var preview = new EQUIPPREVIEW();

            if (planned.Trouble != null)
            {
                preview.Trouble = planned.Trouble;

                return preview;
            }

            Func<long, EQUIPPIECE> read = id =>
            {
                EQUIPPIECE piece;

                return planned.Pieces.TryGetValue(id, out piece) ? piece : null;
            };

            var reach = new List<long>();

            int accessories = 0, pipes = 0, fittings = 0;

            var sizesAsked = new HashSet<string>();

            foreach (EQUIPPIPELINE line in planned.Lines)
            {
                string name = EQUIPPIPECHANGE.Called(line, read);

                if (line.Refused)
                {
                    foreach (long id in line.Seeds)
                        preview.Set(id, EQUIPROLE.Refused);

                    preview.Lines.Add(name + ": NOT changed - " + line.Why + ".");

                    continue;
                }

                sizesAsked.Add(EQUIPPIPEPLAN.Mm(line.Size));

                foreach (long id in line.Pipes.Concat(line.Fittings))
                {
                    preview.Set(id, EQUIPROLE.Resized);
                    reach.Add(id);
                }

                foreach (long id in line.Accessories)
                {
                    reach.Add(id);

                    if (wanted.ContainsKey(id))
                    {
                        preview.Set(id, EQUIPROLE.Picked);

                        continue;
                    }

                    EQUIPPIECE piece = read(id);

                    if (piece != null && (piece.Takes == EQUIPTAKE.Type || piece.Takes == EQUIPTAKE.Connector))
                        preview.Set(id, EQUIPROLE.Swapped);
                }

                foreach (EQUIPPIPESTOP stop in line.Stops)
                {
                    if (stop.AtId == 0 || line.Changes(stop.AtId))
                        continue;

                    preview.Set(stop.AtId, EQUIPROLE.Stop);
                    reach.Add(stop.AtId);
                }

                accessories += line.Accessories.Count(id => Changing(read(id), wanted));
                pipes += line.Pipes.Count;
                fittings += line.Fittings.Count;

                var stops = line.Stops
                    .Select(s => Short(s))
                    .Distinct()
                    .ToList();

                preview.Lines.Add(name + " (" + EQUIPPIPEPLAN.Mm(line.Size) + " mm): " +
                                  Plural(line.Pipes.Count, "pipe", "pipes") +
                                  (line.Accessories.Count > 1
                                      ? ", " + Plural(line.Accessories.Count, "accessory", "accessories")
                                      : string.Empty) +
                                  (stops.Count == 0 ? string.Empty : "; stops at " + string.Join(", ", stops)) +
                                  ".");

                foreach (long id in line.Accessories)
                {
                    EQUIPPIECE piece = read(id);

                    if (piece != null && !wanted.ContainsKey(id) && Changing(piece, wanted))
                        preview.Lines.Add("   " + piece.Name + ": " + Change(piece));
                }

                foreach (string note in line.Notes)
                    preview.Lines.Add("   " + note);

                preview.CanRun = true;
            }

            foreach (KeyValuePair<long, string> pair in planned.Unsized)
            {
                preview.Set(pair.Key, EQUIPROLE.Refused);

                preview.Lines.Add(EQUIPPIPEREAD.Label(doc.GetElement(REVITCOMPAT.NewId(pair.Key))) +
                                  ": NOT changed - " + pair.Value + ".");
            }

            if (preview.CanRun)
                preview.Headline = "Change " + Plural(accessories, "accessory", "accessories") + ", " +
                                   Plural(pipes, "pipe", "pipes") + " and " +
                                   Plural(fittings, "fitting", "fittings") +
                                   (sizesAsked.Count == 1 ? " to " + sizesAsked.First() + " mm" : string.Empty);
            else if (wanted.Count > 0)
                preview.Headline = "Nothing can be changed as chosen";

            try
            {
                preview.More = EQUIPGEOMETRY.More(doc, reach, drawn);
            }
            catch
            {
            }

            return preview;
        }

        private static bool Changing(EQUIPPIECE piece, Dictionary<long, long> wanted)
        {
            return piece != null &&
                   (wanted.ContainsKey(piece.Id) ||
                    piece.Takes == EQUIPTAKE.Type || piece.Takes == EQUIPTAKE.Connector);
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

        private static bool Confirm(Planned planned, Func<long, EQUIPPIECE> read, List<EQUIPITEM> items)
        {
            int accessories = 0, pipes = 0, fittings = 0;

            var sizes = new HashSet<string>();

            foreach (EQUIPPIPELINE line in planned.Lines)
            {
                if (line.Refused)
                    continue;

                accessories += line.Accessories.Count;
                pipes += line.Pipes.Count;
                fittings += line.Fittings.Count;

                sizes.Add(EQUIPPIPEPLAN.Mm(line.Size));
            }

            var dialog = new Autodesk.Revit.UI.TaskDialog("Equipment Changer");

            dialog.MainInstruction = "Change " + Plural(accessories, "accessory", "accessories") + ", " +
                                     Plural(pipes, "pipe", "pipes") + ", " +
                                     Plural(fittings, "fitting", "fittings") +
                                     (sizes.Count == 1 ? " to " + sizes.First() + " mm" : string.Empty) + "?";

            var content = new StringBuilder();
            var detail = new StringBuilder();

            foreach (EQUIPPIPELINE line in planned.Lines)
            {
                string name = EQUIPPIPECHANGE.Called(line, read);

                if (line.Refused)
                {
                    content.AppendLine(name + ": NOT changed - " + line.Why + ".");

                    continue;
                }

                var stops = line.Stops
                    .Select(s => Short(s))
                    .Distinct()
                    .ToList();

                content.AppendLine(name + " (" + EQUIPPIPEPLAN.Mm(line.Size) + " mm): " +
                                   Plural(line.Accessories.Count, "accessory", "accessories") + ", " +
                                   Plural(line.Pipes.Count, "pipe", "pipes") +
                                   (stops.Count == 0 ? string.Empty : "; stops at " + string.Join(", ", stops)) +
                                   ".");

                detail.AppendLine(name);

                foreach (long id in line.Accessories)
                {
                    EQUIPPIECE piece = read(id);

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

            foreach (KeyValuePair<long, string> pair in planned.Unsized)
                content.AppendLine(NameOf(items, pair.Key) + ": NOT changed - " + pair.Value + ".");

            dialog.MainContent = content.ToString().TrimEnd();

            if (detail.Length > 0)
                dialog.ExpandedContent = detail.ToString().TrimEnd();

            dialog.FooterText = "Everything it will change is selected in the view. One undo afterwards.";

            dialog.CommonButtons = TaskDialogCommonButtons.Ok | TaskDialogCommonButtons.Cancel;
            dialog.DefaultButton = TaskDialogResult.Ok;

            return dialog.Show() == TaskDialogResult.Ok;
        }

        // Nothing at all can change: say why
        private static void Refused(Planned planned, Func<long, EQUIPPIECE> read, List<EQUIPITEM> items)
        {
            var dialog = new Autodesk.Revit.UI.TaskDialog("Equipment Changer");

            dialog.MainInstruction = "Nothing can be changed as chosen";

            var content = new StringBuilder();

            foreach (EQUIPPIPELINE line in planned.Lines)
            {
                content.AppendLine(EQUIPPIPECHANGE.Called(line, read) + ": " +
                                   (line.Refused ? line.Why : "nothing on it to change") + ".");
            }

            foreach (KeyValuePair<long, string> pair in planned.Unsized)
                content.AppendLine(NameOf(items, pair.Key) + ": " + pair.Value + ".");

            dialog.MainContent = content.ToString().TrimEnd();

            dialog.FooterText = "Every step is in " + EQUIPLOG.Where;

            dialog.Show();
        }

        // ==================================================
        // After: what happened, read back from the model
        // ==================================================

        private static void Report(EQUIPPIPECHANGE.Result result, Planned planned, List<EQUIPITEM> items)
        {
            var dialog = new Autodesk.Revit.UI.TaskDialog("Equipment Changer");

            var sizes = new HashSet<string>();

            foreach (EQUIPPIPECHANGE.Outcome o in result.Lines)
            {
                if (o.Changed)
                    sizes.Add(EQUIPPIPEPLAN.Mm(o.Line.Size));
            }

            dialog.MainInstruction = result.Changed == 0
                ? "Nothing was changed"
                : result.Changed + " changed" +
                  (sizes.Count == 1 ? " to " + sizes.First() + " mm" : string.Empty) +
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

                string size = EQUIPPIPEPLAN.Mm(o.Line.Size);

                detail.AppendLine(o.Name + ": " + o.Accessories + " of " + o.Line.Accessories.Count +
                                  " accessories and " + o.Pipes + " of " + o.Line.Pipes.Count +
                                  " pipes are " + size + " mm" +
                                  (o.Reducers > 0 ? ", " + o.Reducers + " reducer(s) put in" : string.Empty));

                foreach (string line in o.LeftOpen)
                    detail.AppendLine("   CHECK: " + line);

                foreach (string line in o.Notes)
                    detail.AppendLine("   " + line);
            }

            foreach (KeyValuePair<long, string> pair in planned.Unsized)
                content.AppendLine(NameOf(items, pair.Key) + ": NOT changed - " + pair.Value + ".");

            dialog.MainContent = content.ToString().TrimEnd();

            if (detail.Length > 0)
                dialog.ExpandedContent = detail.ToString().TrimEnd();

            dialog.FooterText = "Every step is in " + EQUIPLOG.Where;

            dialog.Show();
        }

        private static string NameOf(List<EQUIPITEM> items, long id)
        {
            EQUIPITEM item = items.Find(i => i.Id == id);

            return item == null ? id.ToString() : item.Name;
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
