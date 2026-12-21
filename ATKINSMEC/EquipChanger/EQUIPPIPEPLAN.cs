using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace ATKINSMEC
{
    // PIPE ACCESSORIES TO ANOTHER SIZE (user, 2026-12-21: "change pipe
    // accessories from a certain size lets say 250mm to 300mm ... it
    // should also change the pipe sizes connected to them and the pipe
    // headers"). His valves have ONE TYPE PER SIZE; he picks the TYPE and
    // the size comes from it.
    //
    // WHERE THE NEW SIZE SPREADS, AND WHERE IT STOPS. Revit-free, like
    // EQUIPSTOP: EQUIPPIPEREAD describes each element as an EQUIPPIECE,
    // this decides, tests/equiptest checks it. Agreed with the user
    // before it was built:
    //
    //   - out of each accessory both ways, everything in line takes the
    //     new size: pipes, elbows, couplings, and other in-line
    //     accessories (each to its own family's type of that size);
    //   - it stops at a reducer (that change was designed in), at
    //     equipment (a reducer goes in at its connection), at an open
    //     end or a cap (the cap follows), at a pipe already that size or
    //     bigger, and at anything that cannot take the size (a reducer
    //     goes in before it, and it is named);
    //   - HEADERS, both cases met on his jobs: going ALONG a header (into
    //     a tee by its run) it carries straight on and the branches keep
    //     their size; coming IN from a branch, the header goes up only
    //     where it is smaller than the new size, along its length.
    public enum EQUIPTAKE
    {
        // Not asked, or not an accessory
        None = 0,

        // Already that size
        Already,

        // Another type of its own family is that size
        Type,

        // Its connectors take the size: a family sized by an instance
        // parameter rather than by type
        Connector,

        // No type of its family is that size and its connectors will not
        // take it
        Cannot
    }

    // One piping END connector, as the walk sees it
    public class EQUIPPIPEEND
    {
        public int Id;

        // Feet; 0 when it will not say
        public double Diameter;

        // Which way it faces; null when it will not say
        public EQUIPV? Facing;

        // What it is joined to: 0 = nothing (an open end)
        public long OtherId;

        public int OtherEnd;
    }

    // One element, as the walk sees it
    public class EQUIPPIECE
    {
        public enum Sort
        {
            Pipe = 0,
            Flex,
            Fitting,
            Accessory,
            Equipment,
            Other
        }

        public long Id;

        public Sort What;

        // MechanicalFitting.PartType as text, empty when it will not say
        public string PartType = string.Empty;

        public string Name = string.Empty;

        public List<EQUIPPIPEEND> Ends = new List<EQUIPPIPEEND>();

        // A pipe's own diameter, feet
        public double Diameter;

        // An accessory: how it takes the size asked, and the type it
        // goes to when that is a type
        public EQUIPTAKE Takes;

        public long TypeId;

        public string TypeName = string.Empty;

        public EQUIPPIPEEND End(int id)
        {
            foreach (EQUIPPIPEEND end in Ends)
            {
                if (end.Id == id)
                    return end;
            }

            return null;
        }
    }

    public enum EQUIPPIPESTOPKIND
    {
        // A reducer: the size change there was designed in
        Reducer = 0,

        // A tee whose own run changes size
        ReducingRun,

        // In from a branch onto a header already that size or bigger
        HeaderKept,

        // A pipe already that size or bigger
        Bigger,

        // A pump, a chiller, a fixture: its connection keeps its size
        Equipment,

        // An accessory with no type of that size
        Cannot,

        // An accessory with three or more ends
        NotInLine,

        // A tap or spud on the side of a pipe
        Tap,

        // Flexible pipe
        Flex,

        // Something it could not read
        Unknown
    }

    // Where a line stops: the last piece that changes, and what it meets
    public class EQUIPPIPESTOP
    {
        public long FromId;
        public int FromEnd;

        public long AtId;
        public int AtEnd;

        public EQUIPPIPESTOPKIND Kind;

        public string Name = string.Empty;

        // The stop is a fitting that is driven to the new size on our
        // side (a reducer, a tee): it adapts, nothing goes in
        public bool Driven;

        // The two sides will differ: a reducer goes in at this joint
        public bool NeedsReducer;

        public string Said
        {
            get
            {
                string what = EQUIPPIPEPLAN.Why(Kind);

                return Name.Length == 0 ? what : what + " (" + Name + ")";
            }
        }
    }

    // Everything that changes together: the accessories picked on one
    // stretch of pipework, and what follows them
    public class EQUIPPIPELINE
    {
        // The new size, feet
        public double Size;

        // The accessories picked on it
        public List<long> Seeds = new List<long>();

        public List<long> Pipes = new List<long>();

        // Elbows, couplings and caps it crosses, and the reducers and tees
        // it stops at: each is driven to the size of its pipes
        public List<long> Fittings = new List<long>();

        // Accessories to change, picked or met on the way
        public List<long> Accessories = new List<long>();

        public List<EQUIPPIPESTOP> Stops = new List<EQUIPPIPESTOP>();

        // Headers raised or kept, branches kept
        public List<string> Notes = new List<string>();

        public bool Refused;

        public string Why = string.Empty;

        public int Count
        {
            get { return Pipes.Count + Fittings.Count + Accessories.Count; }
        }

        public bool Changes(long id)
        {
            return Pipes.Contains(id) || Fittings.Contains(id) ||
                   Accessories.Contains(id);
        }

        public void Note(string text)
        {
            if (!Notes.Contains(text))
                Notes.Add(text);
        }

        public void Refuse(string why)
        {
            if (Refused)
            {
                if (!Why.Contains(why))
                    Why = Why + "; " + why;

                return;
            }

            Refused = true;
            Why = why;
        }
    }

    public static class EQUIPPIPEPLAN
    {
        // How many pieces one line may change before it is refused: a
        // pump set with its valves, the pipe to the header and the header
        // itself is a few dozen; past this it has escaped onto a main
        public const int Limit = 150;

        // Two ends facing apart within 2 degrees are a tee's run - the
        // same number QACHWROOM uses for "in line"
        public const double InLine = 0.9994;

        // A millimetre, in feet: sizes closer than this are the same size
        public const double Tolerance = 1.0 / 304.8;

        private static readonly string[] Reducers = { "Transition" };

        private static readonly string[] Caps = { "Cap" };

        // Every accessory picked, the new size, and how to read an
        // element. Gives one line per stretch of pipework: accessories
        // whose walks meet are one line.
        public static List<EQUIPPIPELINE> Plan(
            IList<long> seeds, Func<long, EQUIPPIECE> read, double size)
        {
            var lines = new List<EQUIPPIPELINE>();

            if (seeds == null || read == null)
                return lines;

            foreach (long seed in seeds)
            {
                // Already walked through from another one: the same line
                EQUIPPIPELINE met = lines.Find(l => !l.Refused && l.Accessories.Contains(seed));

                if (met != null)
                {
                    if (!met.Seeds.Contains(seed))
                        met.Seeds.Add(seed);

                    continue;
                }

                lines.Add(Walk(seed, read, size));
            }

            return Merge(lines);
        }

        // One accessory's walk, out of every end
        public static EQUIPPIPELINE Walk(
            long seed, Func<long, EQUIPPIECE> read, double size)
        {
            var line = new EQUIPPIPELINE { Size = size };

            line.Seeds.Add(seed);

            EQUIPPIECE first = read(seed);

            if (first == null)
            {
                line.Refuse("it could not be read");

                return line;
            }

            if (first.What != EQUIPPIECE.Sort.Accessory)
            {
                line.Refuse("it is not a pipe accessory");

                return line;
            }

            if (first.Takes == EQUIPTAKE.Cannot || first.Takes == EQUIPTAKE.None)
            {
                line.Refuse("no type of its family is " + Mm(size) + " mm");

                return line;
            }

            line.Accessories.Add(first.Id);

            var queue = new Queue<KeyValuePair<EQUIPPIECE, EQUIPPIPEEND>>();

            // Entered as "id:end", so a tee met from its branch AND along
            // its run answers both
            var entered = new HashSet<string>();

            var walked = new HashSet<long> { first.Id };

            foreach (EQUIPPIPEEND end in first.Ends)
                queue.Enqueue(new KeyValuePair<EQUIPPIECE, EQUIPPIPEEND>(first, end));

            while (queue.Count > 0)
            {
                if (line.Count > Limit)
                {
                    line.Refuse("more than " + Limit + " pieces would change - " +
                                "it would run onto a main");

                    return line;
                }

                KeyValuePair<EQUIPPIECE, EQUIPPIPEEND> step = queue.Dequeue();

                EQUIPPIECE from = step.Key;
                EQUIPPIPEEND leaving = step.Value;

                // An open end: nothing more this way
                if (leaving.OtherId == 0)
                    continue;

                EQUIPPIECE next = read(leaving.OtherId);

                if (next == null)
                {
                    Stop(line, from, leaving, null, null, EQUIPPIPESTOPKIND.Unknown, false);

                    continue;
                }

                EQUIPPIPEEND entry = next.End(leaving.OtherEnd);

                if (!entered.Add(next.Id + ":" + leaving.OtherEnd))
                    continue;

                // Back onto something already changing, from its other
                // side: a loop, nothing new beyond it
                if (walked.Contains(next.Id) && next.What != EQUIPPIECE.Sort.Fitting)
                    continue;

                switch (next.What)
                {
                    case EQUIPPIECE.Sort.Pipe:
                        if (next.Diameter >= size - Tolerance)
                        {
                            Stop(line, from, leaving, next, entry, EQUIPPIPESTOPKIND.Bigger, false);

                            break;
                        }

                        walked.Add(next.Id);
                        line.Pipes.Add(next.Id);

                        Onward(queue, next, entry);

                        break;

                    case EQUIPPIECE.Sort.Flex:
                        Stop(line, from, leaving, next, entry, EQUIPPIPESTOPKIND.Flex, false);

                        break;

                    case EQUIPPIECE.Sort.Fitting:
                        Fitting(line, queue, walked, from, leaving, next, entry, size);

                        break;

                    case EQUIPPIECE.Sort.Accessory:
                        if (next.Takes == EQUIPTAKE.Cannot || next.Takes == EQUIPTAKE.None)
                        {
                            Stop(line, from, leaving, next, entry, EQUIPPIPESTOPKIND.Cannot, false);

                            break;
                        }

                        if (next.Ends.Count > 2)
                        {
                            Stop(line, from, leaving, next, entry, EQUIPPIPESTOPKIND.NotInLine, false);

                            break;
                        }

                        walked.Add(next.Id);

                        if (!line.Accessories.Contains(next.Id))
                            line.Accessories.Add(next.Id);

                        Onward(queue, next, entry);

                        break;

                    case EQUIPPIECE.Sort.Equipment:
                        Stop(line, from, leaving, next, entry, EQUIPPIPESTOPKIND.Equipment, false);

                        break;

                    default:
                        Stop(line, from, leaving, next, entry, EQUIPPIPESTOPKIND.Unknown, false);

                        break;
                }
            }

            if (line.Count > Limit)
                line.Refuse("more than " + Limit + " pieces would change - " +
                            "it would run onto a main");

            return line;
        }

        private static void Fitting(
            EQUIPPIPELINE line,
            Queue<KeyValuePair<EQUIPPIECE, EQUIPPIPEEND>> queue,
            HashSet<long> walked,
            EQUIPPIECE from,
            EQUIPPIPEEND leaving,
            EQUIPPIECE next,
            EQUIPPIPEEND entry,
            double size)
        {
            int ends = next.Ends.Count;

            if (entry == null || ends == 0)
            {
                Stop(line, from, leaving, next, entry, EQUIPPIPESTOPKIND.Unknown, false);

                return;
            }

            // A cap follows its pipe; any other one-ended fitting is a tap
            // on the side of a pipe, which this does not grow
            if (ends == 1)
            {
                if (Named(next.PartType, Caps))
                {
                    Add(line.Fittings, next.Id);

                    return;
                }

                Stop(line, from, leaving, next, entry, EQUIPPIPESTOPKIND.Tap, false);

                return;
            }

            if (ends == 2)
            {
                EQUIPPIPEEND other = next.Ends[0] == entry ? next.Ends[1] : next.Ends[0];

                if (Named(next.PartType, Reducers) || Differ(entry, other))
                {
                    // Driven: its end on this side takes the new size
                    Add(line.Fittings, next.Id);

                    Stop(line, from, leaving, next, entry, EQUIPPIPESTOPKIND.Reducer, true);

                    return;
                }

                // An elbow, a coupling, a union: crossed
                if (!walked.Add(next.Id))
                    return;

                Add(line.Fittings, next.Id);

                Onward(queue, next, entry);

                return;
            }

            // A tee, a cross, a wye. Its RUN is two ends facing apart.
            EQUIPPIPEEND opposite = Opposite(next, entry);

            Add(line.Fittings, next.Id);

            if (opposite != null)
            {
                // ALONG A HEADER: straight on; the branches keep their size
                if (Differ(entry, opposite))
                {
                    Stop(line, from, leaving, next, entry, EQUIPPIPESTOPKIND.ReducingRun, true);

                    return;
                }

                walked.Add(next.Id);

                if (ends > 2)
                    line.Note(Label(next) + ": straight through, its branch kept its size");

                queue.Enqueue(new KeyValuePair<EQUIPPIECE, EQUIPPIPEEND>(next, opposite));

                return;
            }

            // IN FROM A BRANCH: the header is the run. It goes up only
            // where it is smaller than the new size.
            var run = new List<EQUIPPIPEEND>();

            foreach (EQUIPPIPEEND end in next.Ends)
            {
                if (end != entry && Opposite(next, end) != null)
                    run.Add(end);
            }

            if (run.Count == 0)
            {
                Stop(line, from, leaving, next, entry, EQUIPPIPESTOPKIND.Unknown, true);

                return;
            }

            bool raised = false;

            foreach (EQUIPPIPEEND end in run)
            {
                if (end.Diameter > 0 && end.Diameter < size - Tolerance)
                {
                    queue.Enqueue(new KeyValuePair<EQUIPPIECE, EQUIPPIPEEND>(next, end));

                    raised = true;
                }
            }

            if (raised)
            {
                walked.Add(next.Id);

                line.Note(Label(next) + ": the header was smaller, so it goes up to " +
                          Mm(size) + " mm");

                return;
            }

            Stop(line, from, leaving, next, entry, EQUIPPIPESTOPKIND.HeaderKept, true);

            line.Note(Label(next) + ": the header is already " + Mm(Biggest(run)) +
                      " mm, kept");
        }

        // The end facing the other way from this one, on the same line
        public static EQUIPPIPEEND Opposite(EQUIPPIECE piece, EQUIPPIPEEND end)
        {
            if (piece == null || end == null || end.Facing == null)
                return null;

            EQUIPV mine = end.Facing.Value.Unit;

            foreach (EQUIPPIPEEND other in piece.Ends)
            {
                if (other == end || other.Facing == null)
                    continue;

                if (mine.Dot(other.Facing.Value.Unit) < -InLine)
                    return other;
            }

            return null;
        }

        private static void Onward(
            Queue<KeyValuePair<EQUIPPIECE, EQUIPPIPEEND>> queue,
            EQUIPPIECE piece,
            EQUIPPIPEEND entry)
        {
            foreach (EQUIPPIPEEND end in piece.Ends)
            {
                if (end != entry)
                    queue.Enqueue(new KeyValuePair<EQUIPPIECE, EQUIPPIPEEND>(piece, end));
            }
        }

        private static void Stop(
            EQUIPPIPELINE line,
            EQUIPPIECE from,
            EQUIPPIPEEND leaving,
            EQUIPPIECE at,
            EQUIPPIPEEND entry,
            EQUIPPIPESTOPKIND kind,
            bool driven)
        {
            var stop = new EQUIPPIPESTOP
            {
                FromId = from.Id,
                FromEnd = leaving.Id,
                AtId = at == null ? leaving.OtherId : at.Id,
                AtEnd = leaving.OtherEnd,
                Kind = kind,
                Name = at == null ? string.Empty : Label(at),
                Driven = driven
            };

            // What it meets will still be its old size on this side
            stop.NeedsReducer = !driven &&
                                entry != null &&
                                entry.Diameter > 0 &&
                                Math.Abs(entry.Diameter - line.Size) > Tolerance;

            foreach (EQUIPPIPESTOP already in line.Stops)
            {
                if (already.AtId == stop.AtId && already.AtEnd == stop.AtEnd)
                    return;
            }

            line.Stops.Add(stop);
        }

        // ==================================================
        // Lines whose walks met are one line
        // ==================================================

        public static List<EQUIPPIPELINE> Merge(List<EQUIPPIPELINE> lines)
        {
            var merged = new List<EQUIPPIPELINE>();

            foreach (EQUIPPIPELINE line in lines)
            {
                EQUIPPIPELINE into = null;

                if (!line.Refused || line.Count > 0)
                {
                    into = merged.Find(m => Share(m, line));
                }

                if (into == null)
                {
                    merged.Add(line);

                    continue;
                }

                Join(into, line);

                // Joining may have made it meet another one already kept
                EQUIPPIPELINE again;

                while ((again = merged.Find(m => m != into && Share(m, into))) != null)
                {
                    Join(into, again);

                    merged.Remove(again);
                }
            }

            // A stop at something another walk changes is a joint inside
            // the line now
            foreach (EQUIPPIPELINE line in merged)
            {
                line.Stops.RemoveAll(s =>
                    line.Pipes.Contains(s.AtId) || line.Accessories.Contains(s.AtId) ||
                    (!s.Driven && line.Fittings.Contains(s.AtId)));
            }

            return merged;
        }

        // Two lines are one when they change the same piece.
        //
        // OF TWO SIZES (each item its own type, 2026-12-21): a reducer or a
        // tee that both drive from their own side - the 300 line up to it on
        // one side, the 250 line on the other - is not a shared piece; each
        // drives its own end and the fitting is reconciled to both. But a
        // line that STOPS at a piece the other one changes (a valve with no
        // 300 type that the 250 line swaps) is joined, and so refused: a
        // reducer would go in against a valve that is changing under it.
        private static bool Share(EQUIPPIPELINE a, EQUIPPIPELINE b)
        {
            bool sameSize = Math.Abs(a.Size - b.Size) <= Tolerance;

            foreach (long id in b.Pipes)
            {
                if (a.Pipes.Contains(id))
                    return true;
            }

            foreach (long id in b.Accessories)
            {
                if (a.Accessories.Contains(id))
                    return true;
            }

            foreach (long id in b.Fittings)
            {
                if (!a.Fittings.Contains(id))
                    continue;

                if (sameSize || !DrivenStop(a, id) || !DrivenStop(b, id))
                    return true;
            }

            if (!sameSize)
            {
                if (a.Stops.Exists(s => b.Pipes.Contains(s.AtId) || b.Accessories.Contains(s.AtId)) ||
                    b.Stops.Exists(s => a.Pipes.Contains(s.AtId) || a.Accessories.Contains(s.AtId)))
                    return true;
            }

            return false;
        }

        // The line stops at this fitting and drives it on its own side
        private static bool DrivenStop(EQUIPPIPELINE line, long id)
        {
            return line.Stops.Exists(s => s.AtId == id && s.Driven);
        }

        private static void Join(EQUIPPIPELINE into, EQUIPPIPELINE other)
        {
            if (Math.Abs(into.Size - other.Size) > Tolerance)
                into.Refuse("two sizes were asked for on one stretch of pipework (" +
                            Mm(into.Size) + " and " + Mm(other.Size) + " mm)");

            if (other.Refused)
                into.Refuse(other.Why);

            foreach (long id in other.Seeds)
                Add(into.Seeds, id);

            foreach (long id in other.Pipes)
                Add(into.Pipes, id);

            foreach (long id in other.Fittings)
                Add(into.Fittings, id);

            foreach (long id in other.Accessories)
                Add(into.Accessories, id);

            foreach (string note in other.Notes)
                into.Note(note);

            foreach (EQUIPPIPESTOP stop in other.Stops)
            {
                if (!into.Stops.Exists(s => s.AtId == stop.AtId && s.AtEnd == stop.AtEnd))
                    into.Stops.Add(stop);
            }
        }

        // ==================================================
        // Which type of a family is the size asked
        // ==================================================

        // Two types of one family the same size ("BFV 300 PN16", "BFV 300
        // PN25"): the one named most like the type it has now, the sizes
        // in the names aside. -1 for an empty list; a tie goes to the
        // first, so the caller sorts.
        public static int Closest(string now, IList<string> names)
        {
            if (names == null || names.Count == 0)
                return -1;

            List<string> mine = Words(now);

            int best = 0;
            int bestCommon = -1;
            int bestExtra = int.MaxValue;

            for (int i = 0; i < names.Count; i++)
            {
                List<string> theirs = Words(names[i]);

                var left = new List<string>(mine);

                int common = 0;

                foreach (string word in theirs)
                {
                    if (left.Remove(word))
                        common++;
                }

                int extra = mine.Count + theirs.Count - 2 * common;

                if (common > bestCommon || (common == bestCommon && extra < bestExtra))
                {
                    best = i;
                    bestCommon = common;
                    bestExtra = extra;
                }
            }

            return best;
        }

        // A type name's words, lower case, without the ones that are a
        // size: 250, 250mm, DN250, 10", 2.5
        private static List<string> Words(string name)
        {
            var words = new List<string>();

            if (string.IsNullOrEmpty(name))
                return words;

            foreach (string raw in Regex.Split(name.ToLowerInvariant(), "[^a-z0-9.\"]+"))
            {
                string word = raw.Trim('.');

                if (word.Length == 0)
                    continue;

                if (Regex.IsMatch(word, "^(dn)?[0-9]+(\\.[0-9]+)?(mm|\")?$"))
                    continue;

                words.Add(word);
            }

            return words;
        }

        // ==================================================

        public static string Why(EQUIPPIPESTOPKIND kind)
        {
            switch (kind)
            {
                case EQUIPPIPESTOPKIND.Reducer:
                    return "stops at a reducer";
                case EQUIPPIPESTOPKIND.ReducingRun:
                    return "stops at a tee whose run changes size";
                case EQUIPPIPESTOPKIND.HeaderKept:
                    return "stops at a header already that size or bigger";
                case EQUIPPIPESTOPKIND.Bigger:
                    return "stops at a pipe already that size or bigger";
                case EQUIPPIPESTOPKIND.Equipment:
                    return "stops at equipment";
                case EQUIPPIPESTOPKIND.Cannot:
                    return "stops at an accessory with no type of that size";
                case EQUIPPIPESTOPKIND.NotInLine:
                    return "stops at an accessory with three or more connections";
                case EQUIPPIPESTOPKIND.Tap:
                    return "stops at a tap on a pipe";
                case EQUIPPIPESTOPKIND.Flex:
                    return "stops at a flexible pipe";
                default:
                    return "stops at something it could not read";
            }
        }

        public static string Mm(double feet)
        {
            return Math.Round(feet * 304.8).ToString("0", CultureInfo.InvariantCulture);
        }

        public static string Label(EQUIPPIECE piece)
        {
            if (piece == null)
                return string.Empty;

            return string.IsNullOrEmpty(piece.Name)
                ? piece.Id.ToString(CultureInfo.InvariantCulture)
                : piece.Name;
        }

        private static bool Differ(EQUIPPIPEEND a, EQUIPPIPEEND b)
        {
            if (a == null || b == null || a.Diameter <= 0 || b.Diameter <= 0)
                return false;

            return Math.Abs(a.Diameter - b.Diameter) > Tolerance;
        }

        private static double Biggest(List<EQUIPPIPEEND> ends)
        {
            double biggest = 0;

            foreach (EQUIPPIPEEND end in ends)
                biggest = Math.Max(biggest, end.Diameter);

            return biggest;
        }

        private static void Add(List<long> list, long id)
        {
            if (!list.Contains(id))
                list.Add(id);
        }

        private static bool Named(string partType, string[] among)
        {
            if (string.IsNullOrEmpty(partType))
                return false;

            foreach (string one in among)
            {
                if (string.Equals(one, partType, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }
    }
}
