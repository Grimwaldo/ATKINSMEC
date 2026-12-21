using Autodesk.Revit.DB;
using System;
using System.Collections.Generic;

namespace ATKINSMEC
{
    // Doing what EQUIPPIPEPLAN decided: the accessories on each line to
    // their new type, the pipes and fittings to the new size, the
    // accessories joined back on, a reducer where it stops.
    //
    // THE ORDER, for the reasons EQUIPCHANGE and QACHWFIX learned on real
    // models: an accessory is never swapped while it is joined (Revit
    // cannot keep the connectivity through a bigger body), and a fitting
    // is driven only once the pipes on it have stopped moving.
    //
    //   1. every joint of every piece on the line written down;
    //   2. ONE transaction: the accessories unhooked and changed, the
    //      pipes resized (room made for the bigger fittings first, as
    //      SHEET QA's CHW sizes does), the fittings driven - all of it
    //      or none;
    //   3. each accessory joint back on in its own transaction, the pipe
    //      slid along its own line to the longer body (EQUIPCHANGE.Join);
    //   4. one transaction: joints that came apart put back, and a
    //      reducer wherever the two sides now differ - at the pump,
    //      before an accessory with no type of that size.
    //
    // Every line in one TransactionGroup: one undo.
    public static class EQUIPPIPECHANGE
    {
        public class Outcome
        {
            public EQUIPPIPELINE Line;

            // "Pipe Accessories BV-01 and 2 more"
            public string Name = string.Empty;

            public bool Changed;

            // Why not
            public string Said = string.Empty;

            // Read back from the model afterwards
            public int Accessories;
            public int Pipes;
            public int Reducers;

            // Joints for a person: left open, or joined at two sizes with
            // nowhere to put a reducer - one line each
            public List<string> LeftOpen = new List<string>();

            public List<string> Notes = new List<string>();

            // Fittings QACHWFITTINGS replaced: their old joints went with them
            public List<long> Gone = new List<long>();
        }

        public class Result
        {
            public List<Outcome> Lines = new List<Outcome>();

            public int Changed;
            public int Refused;

            // Changed, with a joint for a person to look at
            public int Open;
        }

        // ==================================================
        // Before anything changes
        // ==================================================

        // A size the pipe type's routing preferences do not have has no
        // segment behind it and no fitting to join it with: the whole
        // line is refused, so the person can add it and run again (agreed
        // with the user: a 300 valve between two reducers on 250 pipe is
        // not what was asked for).
        public static void Routing(Document doc, List<EQUIPPIPELINE> lines)
        {
            var offered = new Dictionary<string, bool>();

            foreach (EQUIPPIPELINE line in lines)
            {
                if (line.Refused)
                    continue;

                double mm = line.Size * 304.8;

                foreach (long id in line.Pipes)
                {
                    Element pipe = doc.GetElement(REVITCOMPAT.NewId(id));

                    if (pipe == null)
                        continue;

                    string key = pipe.GetTypeId().ToValue() + "@" + Math.Round(mm);

                    bool ok;

                    if (!offered.TryGetValue(key, out ok))
                    {
                        ok = QACHWRUNS.Offers(QACHWRUNS.SizesFor(doc, pipe), mm, 2.0);

                        offered[key] = ok;
                    }

                    if (ok)
                        continue;

                    Element type = doc.GetElement(pipe.GetTypeId());

                    line.Refuse("pipe type \"" + (type == null ? "?" : type.Name) +
                                "\" has no " + EQUIPPIPEPLAN.Mm(line.Size) +
                                " mm in its routing preferences - add it there, then run again");

                    break;
                }
            }
        }

        // ==================================================
        // Doing it
        // ==================================================

        public static Result Run(
            Document doc, List<EQUIPPIPELINE> lines, Func<long, EQUIPPIECE> read)
        {
            var result = new Result();

            using (var group = new TransactionGroup(doc, "Change pipe accessories"))
            {
                group.Start();

                foreach (EQUIPPIPELINE line in lines)
                {
                    var outcome = new Outcome
                    {
                        Line = line,
                        Name = Called(line, read)
                    };

                    result.Lines.Add(outcome);

                    if (line.Refused)
                    {
                        outcome.Said = line.Why;

                        result.Refused++;

                        EQUIPLOG.Head(outcome.Name + ": REFUSED - " + line.Why);

                        continue;
                    }

                    One(doc, line, read, outcome);

                    if (outcome.Changed)
                    {
                        result.Changed++;

                        if (outcome.LeftOpen.Count > 0)
                            result.Open++;
                    }
                    else
                        result.Refused++;
                }

                if (result.Changed > 0)
                    group.Assimilate();
                else
                    group.RollBack();
            }

            EQUIPLOG.Head("Done");
            EQUIPLOG.Say("   " + result.Changed + " line(s) changed (" + result.Open +
                         " with a connection left open), " + result.Refused + " refused");

            return result;
        }

        private static void One(
            Document doc, EQUIPPIPELINE line, Func<long, EQUIPPIECE> read, Outcome outcome)
        {
            EQUIPLOG.Head(outcome.Name + "  ->  " + EQUIPPIPEPLAN.Mm(line.Size) + " mm");
            EQUIPLOG.Say("   " + line.Accessories.Count + " accessory(ies), " +
                         line.Pipes.Count + " pipe(s), " + line.Fittings.Count + " fitting(s)");

            foreach (EQUIPPIPESTOP stop in line.Stops)
                EQUIPLOG.Say("   " + stop.Said + (stop.NeedsReducer ? " - a reducer goes in" : string.Empty));

            foreach (string note in line.Notes)
                EQUIPLOG.Say("   " + note);

            // Which accessories change, and how
            var swapped = new List<EQUIPPIECE>();

            foreach (long id in line.Accessories)
            {
                EQUIPPIECE piece = read(id);

                if (piece != null &&
                    (piece.Takes == EQUIPTAKE.Type || piece.Takes == EQUIPTAKE.Connector))
                    swapped.Add(piece);
            }

            var swappedIds = new HashSet<long>();

            foreach (EQUIPPIECE piece in swapped)
                swappedIds.Add(piece.Id);

            // Every accessory already that size and no pipe smaller:
            // nothing to do, and saying "changed" would look like it did
            if (swapped.Count == 0 && line.Pipes.Count == 0)
            {
                outcome.Said = "already " + EQUIPPIPEPLAN.Mm(line.Size) + " mm - nothing to change";

                EQUIPLOG.Say("   " + outcome.Said);

                return;
            }

            // ---- 1. written down --------------------------------------
            List<QACHWRUNS.Joint> joints = JointsOf(doc, line);

            var hooks = new List<EQUIPJOINT>();

            foreach (EQUIPPIECE piece in swapped)
            {
                Element element = doc.GetElement(REVITCOMPAT.NewId(piece.Id));

                int index = 0;

                foreach (Connector end in EQUIPWALK.PipeEndsOf(element))
                {
                    index++;

                    EQUIPJOINT hook = EQUIPJOINT.Of(end, piece.Name + " connection " + index);

                    if (hook != null)
                        hooks.Add(hook);
                }
            }

            // ---- 2. the change ----------------------------------------
            if (!Change(doc, line, swapped, hooks, outcome))
                return;

            outcome.Changed = true;

            // ---- 3. the accessories back on ---------------------------
            foreach (EQUIPJOINT hook in hooks)
            {
                // A joint between two accessories that both changed is
                // written down from each side: once is enough
                if (Joined(doc, hook))
                    continue;

                if (doc.GetElement(REVITCOMPAT.NewId(hook.OtherId)) == null)
                {
                    outcome.LeftOpen.Add(hook.Called + ": the fitting it was on was " +
                                         "replaced to take the size - check it is joined");

                    continue;
                }

                var moved = new List<string>();

                string why = EQUIPCHANGE.Join(doc, hook, hook.MyIndex, true, moved);

                if (why == null)
                    outcome.Notes.AddRange(moved);
                else
                    outcome.LeftOpen.Add(hook.Called + " left open: " + why);
            }

            // ---- 4. joints put back, reducers where it stops ----------
            Mend(doc, joints, swappedIds, outcome);

            Count(doc, line, outcome);

            EQUIPLOG.Say("   now: " + outcome.Accessories + " of " + line.Accessories.Count +
                         " accessory(ies) and " + outcome.Pipes + " of " + line.Pipes.Count +
                         " pipe(s) are " + EQUIPPIPEPLAN.Mm(line.Size) + " mm, " +
                         outcome.Reducers + " reducer(s) put in, " +
                         outcome.LeftOpen.Count + " left open");
        }

        // ==================================================
        // 2. One transaction: all of it or none
        // ==================================================

        private static bool Change(
            Document doc,
            EQUIPPIPELINE line,
            List<EQUIPPIECE> swapped,
            List<EQUIPJOINT> hooks,
            Outcome outcome)
        {
            using (var transaction = new Transaction(doc, "Change pipe accessories"))
            {
                var quiet = new EQUIPFAILURES();

                transaction.Start();

                FailureHandlingOptions options = transaction.GetFailureHandlingOptions();

                options.SetFailuresPreprocessor(quiet);
                options.SetClearAfterRollback(true);

                transaction.SetFailureHandlingOptions(options);

                string why;

                try
                {
                    why = Steps(doc, line, swapped, hooks, outcome);
                }
                catch (Exception ex)
                {
                    why = EQUIPCHANGE.Short(ex);

                    EQUIPLOG.Blew("changing " + outcome.Name, ex);
                }

                if (why != null)
                {
                    transaction.RollBack();

                    outcome.Said = why;
                    outcome.Notes.Clear();
                    outcome.Gone.Clear();

                    EQUIPLOG.Say("   rolled back - " + why);

                    return false;
                }

                TransactionStatus status;

                try
                {
                    status = transaction.Commit();
                }
                catch (Exception ex)
                {
                    EQUIPLOG.Blew("committing " + outcome.Name, ex);

                    status = TransactionStatus.Error;
                }

                if (status != TransactionStatus.Committed)
                {
                    if (transaction.HasStarted() && !transaction.HasEnded())
                        transaction.RollBack();

                    outcome.Said = string.IsNullOrEmpty(quiet.Said)
                        ? "Revit put it back when the change was committed"
                        : "Revit refused it: " + quiet.Said;

                    outcome.Notes.Clear();
                    outcome.Gone.Clear();

                    EQUIPLOG.Say("   rolled back at the commit - " + outcome.Said);

                    return false;
                }

                EQUIPLOG.Say("   changed; joining the accessories back on");

                return true;
            }
        }

        // Null when every step went through, else why the line is refused
        private static string Steps(
            Document doc,
            EQUIPPIPELINE line,
            List<EQUIPPIECE> swapped,
            List<EQUIPJOINT> hooks,
            Outcome outcome)
        {
            // The types, made active
            foreach (EQUIPPIECE piece in swapped)
            {
                if (piece.Takes != EQUIPTAKE.Type)
                    continue;

                var symbol = doc.GetElement(REVITCOMPAT.NewId(piece.TypeId)) as FamilySymbol;

                if (symbol == null)
                    return "the type " + piece.TypeName + " could not be found";

                if (!symbol.IsActive)
                    symbol.Activate();
            }

            doc.Regenerate();

            // Unhooked, on purpose: never swapped while joined
            foreach (EQUIPJOINT hook in hooks)
                hook.Undo(doc);

            doc.Regenerate();

            // The accessories
            foreach (EQUIPPIECE piece in swapped)
            {
                var instance = doc.GetElement(REVITCOMPAT.NewId(piece.Id)) as FamilyInstance;

                if (instance == null)
                    return piece.Name + " could not be found";

                if (piece.Takes == EQUIPTAKE.Type)
                {
                    string was = instance.Symbol == null ? "?" : instance.Symbol.Name;

                    instance.Symbol = doc.GetElement(REVITCOMPAT.NewId(piece.TypeId)) as FamilySymbol;

                    EQUIPLOG.Say("   " + piece.Name + ": " + was + " -> " + piece.TypeName);
                }
                else
                {
                    foreach (Connector end in EQUIPPIPEREAD.Ends(instance))
                    {
                        try
                        {
                            end.Radius = line.Size / 2.0;
                        }
                        catch
                        {
                            // read back below
                        }
                    }

                    EQUIPLOG.Say("   " + piece.Name + ": its connections set to " +
                                 EQUIPPIPEPLAN.Mm(line.Size) + " mm");
                }
            }

            doc.Regenerate();

            // Read back: a family can take the write and go back
            foreach (EQUIPPIECE piece in swapped)
            {
                Element instance = doc.GetElement(REVITCOMPAT.NewId(piece.Id));

                double now = EQUIPPIPEREAD.OneSize(EQUIPPIPEREAD.Ends(instance));

                if (Math.Abs(now - line.Size) > EQUIPPIPEPLAN.Tolerance)
                    return piece.Name + " would not take " + EQUIPPIPEPLAN.Mm(line.Size) +
                           " mm (it is " + (now > 0 ? EQUIPPIPEPLAN.Mm(now) + " mm" : "not one size") + ")";
            }

            // The pipes
            string refused = Pipes(doc, line, outcome);

            if (refused != null)
                return refused;

            // The fittings: driven once the pipes have stopped moving.
            // Accessories are never driven here - each one changed above
            // or is where the line stops.
            var fittings = new HashSet<long>(line.Fittings);

            foreach (long id in QACHWFITTINGS.Touching(doc, line.Pipes))
                fittings.Add(id);

            fittings.RemoveWhere(id =>
                QACHWRUNS.IsAccessory(doc.GetElement(REVITCOMPAT.NewId(id))));

            var followed = new QACHWFITTINGS.Result();

            if (fittings.Count > 0)
            {
                QACHWFITTINGS.Reconcile(doc, fittings, followed);

                doc.Regenerate();
            }

            EQUIPLOG.Say("   fittings: " + fittings.Count + " asked, " + followed.Followed +
                         " already right, " + followed.Resized + " took the size, " +
                         followed.Replaced + " replaced, " + followed.Stubborn + " would not");

            if (followed.Stretched > 0)
                outcome.Notes.Add(followed.Stretched + " pipe(s) kept by sliding a fitting " +
                                  "along before it grew");

            if (followed.Stubborn > 0)
            {
                outcome.Notes.Add(followed.Stubborn + " fitting(s) would not take the size " +
                                  "of their pipes - a reducer goes in beside them");

                foreach (string note in followed.Notes)
                    EQUIPLOG.Say("      " + note);
            }

            outcome.Gone.AddRange(followed.Gone);

            return null;
        }

        // The pipes to the new size: room first, then the size, then the
        // model's own verdict - the steps of QACHWFIX.Apply, with the
        // size given rather than read from a table
        private static string Pipes(Document doc, EQUIPPIPELINE line, Outcome outcome)
        {
            if (line.Pipes.Count == 0)
                return null;

            double mm = line.Size * 304.8;

            var run = new QACHWRUNS.Run
            {
                PipeIds = new List<long>(line.Pipes),
                Mixed = true
            };

            QACHWROOM.Verdict room = QACHWROOM.Room(doc, run, mm);

            var made = new QACHWROOM.Result();

            foreach (QACHWROOM.Short shortfall in room.Shorts)
            {
                if (QACHWROOM.Make(doc, shortfall, made))
                {
                    EQUIPLOG.Say("   made room for pipe " + shortfall.PipeId +
                                 " by sliding a fitting");

                    continue;
                }

                return shortfall.Name + " is " + shortfall.NowMm.ToString("N0") +
                       " mm long and the " + EQUIPPIPEPLAN.Mm(line.Size) +
                       " mm fittings would leave it " +
                       (shortfall.AfterMm <= 0
                           ? "nothing"
                           : shortfall.AfterMm.ToString("N0") + " mm") +
                       " - Revit would delete it, and no fitting could slide to make room";
            }

            if (made.Stretched > 0)
                outcome.Notes.Add(made.Stretched + " fitting(s) slid along to make room " +
                                  "for the bigger ones");

            int written = 0;

            foreach (long id in line.Pipes)
            {
                Element pipe = doc.GetElement(REVITCOMPAT.NewId(id));

                if (pipe == null)
                    continue;

                Parameter size = pipe.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);

                if (size == null || size.IsReadOnly)
                    return EQUIPPIPEREAD.Label(pipe) + ": its diameter cannot be changed " +
                           "(somebody else owns it, or it is in a group)";

                if (Math.Abs(size.AsDouble() - line.Size) <= EQUIPPIPEPLAN.Tolerance)
                    continue;

                size.Set(line.Size);

                written++;
            }

            doc.Regenerate();

            EQUIPLOG.Say("   wrote " + written + " pipe(s) to " + EQUIPPIPEPLAN.Mm(line.Size) + " mm");

            // Did they all survive it? The room was an estimate; this is
            // the model's answer
            var watch = new List<long>(line.Pipes);

            watch.AddRange(room.Watched);

            foreach (long id in watch)
            {
                if (doc.GetElement(REVITCOMPAT.NewId(id)) == null)
                    return "a pipe did not survive the new size (Revit deletes one " +
                           "left too short by its fittings)";

                if (QACHWROOM.TooShort(doc, id))
                    return "a pipe would be left too short to keep once its fittings grew";
            }

            return null;
        }

        // ==================================================
        // 4. Joints put back, reducers where the sizes differ
        // ==================================================

        private static void Mend(
            Document doc,
            List<QACHWRUNS.Joint> joints,
            HashSet<long> swapped,
            Outcome outcome)
        {
            var gone = new HashSet<long>(outcome.Gone);

            using (var transaction = new Transaction(doc, "Change pipe accessories"))
            {
                var quiet = new EQUIPFAILURES();

                transaction.Start();

                FailureHandlingOptions options = transaction.GetFailureHandlingOptions();

                options.SetFailuresPreprocessor(quiet);
                options.SetClearAfterRollback(true);

                transaction.SetFailureHandlingOptions(options);

                int reducers = 0;

                var open = new List<string>();

                foreach (QACHWRUNS.Joint joint in joints)
                {
                    // An accessory that changed was joined back on by
                    // step 3, which said what it could not join - but one
                    // joined straight to a pump flange of the old size
                    // still wants a reducer
                    bool hooked = swapped.Contains(joint.OneId) || swapped.Contains(joint.TwoId);

                    // A replaced fitting's joints went with it
                    if (gone.Contains(joint.OneId) || gone.Contains(joint.TwoId))
                        continue;

                    string said;

                    bool reducer;

                    try
                    {
                        said = Put(doc, joint, hooked, out reducer);
                    }
                    catch (Exception ex)
                    {
                        said = joint.Where + ": " + EQUIPCHANGE.Short(ex);
                        reducer = false;
                    }

                    if (reducer)
                        reducers++;

                    if (said != null)
                        open.Add(said);
                }

                TransactionStatus status;

                try
                {
                    status = transaction.Commit();
                }
                catch (Exception ex)
                {
                    EQUIPLOG.Blew("committing the joints", ex);

                    status = TransactionStatus.Error;
                }

                if (status != TransactionStatus.Committed)
                {
                    if (transaction.HasStarted() && !transaction.HasEnded())
                        transaction.RollBack();

                    outcome.LeftOpen.Add("Revit refused putting the joints back" +
                                         (string.IsNullOrEmpty(quiet.Said) ? string.Empty : " (" + quiet.Said + ")") +
                                         " - where the sizes changed they may be open or need a reducer");

                    EQUIPLOG.Say("   joints rolled back at the commit - " + quiet.Said);

                    return;
                }

                outcome.Reducers += reducers;

                outcome.LeftOpen.AddRange(open);

                foreach (string one in open)
                    EQUIPLOG.Say("   LEFT OPEN: " + one);
            }
        }

        // One joint: nothing when it is joined at one size; joined again
        // when it came apart in place; a reducer where the sizes now
        // differ. Null when that worked, else what is left for a person.
        private static string Put(
            Document doc, QACHWRUNS.Joint joint, bool hooked, out bool reducer)
        {
            reducer = false;

            Connector one = QADUCTS.Lookup(doc, joint.OneId, joint.OneConnector);
            Connector two = QADUCTS.Lookup(doc, joint.TwoId, joint.TwoConnector);

            if (one == null || two == null)
                return null;

            bool joined = one.IsConnectedTo(two);

            double a = EQUIPPIPEREAD.DiameterOf(one);
            double b = EQUIPPIPEREAD.DiameterOf(two);

            bool differ = a > 0 && b > 0 && Math.Abs(a - b) > EQUIPPIPEPLAN.Tolerance;

            if (joined && !differ)
                return null;

            // Step 3 joined it back on, or said why not
            if (!joined && hooked)
                return null;

            // Something else took its place - often Revit's own reducer
            if (!joined && (one.IsConnected || two.IsConnected))
                return null;

            // A resize does not move a centreline: ends that moved apart
            // are not guessed back together
            if (!joined && one.Origin.DistanceTo(two.Origin) > 2.0 / 304.8)
                return joint.Where + ": came apart and moved - left open";

            using (var step = new SubTransaction(doc))
            {
                step.Start();

                try
                {
                    if (joined)
                    {
                        one.DisconnectFrom(two);

                        doc.Regenerate();

                        one = QADUCTS.Lookup(doc, joint.OneId, joint.OneConnector);
                        two = QADUCTS.Lookup(doc, joint.TwoId, joint.TwoConnector);
                    }

                    if (!differ)
                    {
                        one.ConnectTo(two);

                        step.Commit();

                        EQUIPLOG.Say("   joined " + joint.Where + " back up");

                        return null;
                    }

                    // "The owner of connector1 should be a (flex) duct or
                    // pipe" - the API's rule
                    FamilyInstance fitting = one.Owner is MEPCurve
                        ? doc.Create.NewTransitionFitting(one, two)
                        : two.Owner is MEPCurve
                            ? doc.Create.NewTransitionFitting(two, one)
                            : null;

                    if (fitting == null)
                    {
                        step.RollBack();

                        return joint.Where + ": " + (joined ? "joined straight, but " : string.Empty) +
                               "the sizes differ (" + EQUIPPIPEPLAN.Mm(a) + " to " +
                               EQUIPPIPEPLAN.Mm(b) + " mm) and there is no pipe between to put " +
                               "a reducer on - add one by hand";
                    }

                    doc.Regenerate();

                    step.Commit();

                    reducer = true;

                    EQUIPLOG.Say("   reducer " + fitting.Id.ToValue() + " put in: " + joint.Where +
                                 " (" + EQUIPPIPEPLAN.Mm(a) + " to " + EQUIPPIPEPLAN.Mm(b) + " mm)");

                    return null;
                }
                catch (Exception ex)
                {
                    step.RollBack();

                    return joint.Where + ": " +
                           (differ
                               ? "a reducer would not go in (" + EQUIPCHANGE.Short(ex) +
                                 ") - the pipe type may have no transition in its routing preferences"
                               : "would not join back up (" + EQUIPCHANGE.Short(ex) + ")");
                }
            }
        }

        // ==================================================

        // Every piping joint of every piece on the line, to pipework only
        // (insulation is in AllRefs and is an MEPCurve too)
        private static List<QACHWRUNS.Joint> JointsOf(Document doc, EQUIPPIPELINE line)
        {
            var joints = new List<QACHWRUNS.Joint>();
            var seen = new HashSet<string>();

            var ids = new List<long>(line.Pipes);

            ids.AddRange(line.Fittings);
            ids.AddRange(line.Accessories);

            foreach (long id in ids)
            {
                Element element = doc.GetElement(REVITCOMPAT.NewId(id));

                if (element == null)
                    continue;

                foreach (Connector end in EQUIPPIPEREAD.Ends(element))
                {
                    Connector other = EQUIPPIPEREAD.JoinedTo(end, id);

                    if (other == null)
                        continue;

                    var joint = new QACHWRUNS.Joint
                    {
                        OneId = id,
                        OneConnector = end.Id,
                        TwoId = other.Owner.Id.ToValue(),
                        TwoConnector = other.Id,
                        Where = EQUIPPIPEREAD.Label(element) + " to " +
                                EQUIPPIPEREAD.Label(other.Owner)
                    };

                    if (seen.Add(joint.Key))
                        joints.Add(joint);
                }
            }

            return joints;
        }

        private static bool Joined(Document doc, EQUIPJOINT hook)
        {
            try
            {
                Connector mine = QADUCTS.Lookup(doc, hook.OwnerId, hook.MyIndex);
                Connector theirs = QADUCTS.Lookup(doc, hook.OtherId, hook.OtherIndex);

                return mine != null && theirs != null && mine.IsConnectedTo(theirs);
            }
            catch
            {
                return false;
            }
        }

        // Read back from the model: how many are the new size now
        private static void Count(Document doc, EQUIPPIPELINE line, Outcome outcome)
        {
            outcome.Accessories = 0;
            outcome.Pipes = 0;

            foreach (long id in line.Accessories)
            {
                Element element = doc.GetElement(REVITCOMPAT.NewId(id));

                double now = EQUIPPIPEREAD.OneSize(EQUIPPIPEREAD.Ends(element));

                if (now > 0 && Math.Abs(now - line.Size) <= EQUIPPIPEPLAN.Tolerance)
                    outcome.Accessories++;
            }

            foreach (long id in line.Pipes)
            {
                Element pipe = doc.GetElement(REVITCOMPAT.NewId(id));

                if (pipe != null &&
                    Math.Abs(EQUIPPIPEREAD.DiameterOf(pipe) - line.Size) <= EQUIPPIPEPLAN.Tolerance)
                    outcome.Pipes++;
            }
        }

        // "Pipe Accessories BV-01 and 2 more"
        public static string Called(EQUIPPIPELINE line, Func<long, EQUIPPIECE> read)
        {
            if (line.Seeds.Count == 0)
                return "a line";

            EQUIPPIECE first = read(line.Seeds[0]);

            string name = first == null ? line.Seeds[0].ToString() : first.Name;

            return line.Seeds.Count == 1
                ? name
                : name + " and " + (line.Seeds.Count - 1) + " more";
        }
    }
}
