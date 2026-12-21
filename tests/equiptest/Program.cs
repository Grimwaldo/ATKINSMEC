using System;
using ATKINSMEC;

// Where an equipment resize STOPS. The real EQUIPSTOP is compiled in,
// not mirrored, because this one decision is the whole add-in: get it
// wrong in the "keep going" direction and a swapped fan coil resizes
// somebody's main.
internal static class Program
{
    private static int _failed;

    private static void Check(string what, bool ok)
    {
        Console.WriteLine((ok ? "  pass  " : "  FAIL  ") + what);

        if (!ok)
            _failed++;
    }

    private static EQUIPNODE Node(
        EQUIPNODE.Sort what, string partType, int ends, bool differ)
    {
        return new EQUIPNODE
        {
            What = what,
            PartType = partType,
            Ends = ends,
            EndsDiffer = differ
        };
    }

    // Mirrors what EQUIPJOINT.Bring and QACHWROOM.Restretch do with the
    // answer: build the new line, keeping its direction
    private static string[] Rebuilt(
        bool movingStart, string start, string finish, string moved)
    {
        return movingStart
            ? new[] { moved, finish }
            : new[] { start, moved };
    }

    // Millimetres to feet, Revit's units
    private static double M(double mm)
    {
        return mm / 304.8;
    }

    private static EQUIPV P(double x, double y, double z)
    {
        return new EQUIPV(M(x), M(y), M(z));
    }

    private static bool Near(double feet, double mm)
    {
        return Math.Abs(feet * 304.8 - mm) < 0.01;
    }

    // --- bringing a duct or pipe to the new connector ----------------
    //
    // USER-REPORTED, 2026-11-18: FCU-02 -> FCU-10 was thrown out with
    // "The duct/pipe has been modified to be in the opposite
    // direction". The bigger unit's connections were further out than
    // the stubs on them were long. A run is only ever slid along its
    // own line, short of its far end; anything else is left open.
    private static void Reach()
    {
        Console.WriteLine();
        Console.WriteLine("Bringing a run to the new connector");
        Console.WriteLine();

        // A 150 mm pipe stub along +X off the unit; the unit's
        // connector faces +X, into it
        EQUIPV here = P(0, 0, 0);
        EQUIPV far = P(150, 0, 0);
        EQUIPV? faces = new EQUIPV(1, 0, 0);
        double shortest = M(5);

        EQUIPREACH r;

        r = EQUIPREACH.Decide(here, far, P(0.2, 0, 0), faces, faces,
            false, shortest, "pipe");
        Check("a connection that stayed put needs nothing",
            r.Kind == EQUIPREACHKIND.There);

        r = EQUIPREACH.Decide(here, far, P(320, 0, 0), faces, faces,
            false, shortest, "pipe");
        Check("320 mm further out past a 150 mm stub is LEFT OPEN, " +
              "never turned inside out",
            r.Kind == EQUIPREACHKIND.Open && r.Why.Contains("past the end"));
        Check("...and says by how much and how long the pipe is",
            r.Why.Contains("320 mm") && r.Why.Contains("150 mm pipe"));

        r = EQUIPREACH.Decide(here, far, P(100, 0, 0), faces, faces,
            false, shortest, "pipe");
        Check("further out but inside the run slides the end along it",
            r.Kind == EQUIPREACHKIND.Stretch && Near(r.Left, 50));

        r = EQUIPREACH.Decide(here, far, P(-80, 0, 0), faces, faces,
            false, shortest, "pipe");
        Check("a connection that moved back lengthens the run",
            r.Kind == EQUIPREACHKIND.Stretch && Near(r.Left, 230));

        r = EQUIPREACH.Decide(here, far, P(147, 0, 0), faces, faces,
            false, shortest, "pipe");
        Check("leaving 3 mm of pipe is left open, not a sliver",
            r.Kind == EQUIPREACHKIND.Open && r.Why.Contains("3 mm long"));

        r = EQUIPREACH.Decide(here, far, P(150, 0, 0), faces, faces,
            false, shortest, "pipe");
        Check("exactly at the far end is left open",
            r.Kind == EQUIPREACHKIND.Open);

        r = EQUIPREACH.Decide(here, far, P(50, 35, 0), faces, faces,
            false, shortest, "pipe");
        Check("35 mm to the side is left open - it would have to bend",
            r.Kind == EQUIPREACHKIND.Open && r.Why.Contains("to the side") &&
            r.Why.Contains("35 mm"));

        r = EQUIPREACH.Decide(here, far, P(50, 0, 0.5), faces, faces,
            false, shortest, "pipe");
        Check("half a millimetre off the line is still straight",
            r.Kind == EQUIPREACHKIND.Stretch);

        r = EQUIPREACH.Decide(here, far, P(320, 35, 0), faces, faces,
            true, shortest, "pipe");
        Check("a stub with nothing on its far end is moved whole",
            r.Kind == EQUIPREACHKIND.Shift);

        r = EQUIPREACH.Decide(here, far, P(100, 0, 0), faces,
            new EQUIPV(0, 1, 0), true, shortest, "pipe");
        Check("a connection facing another way is left open, even free",
            r.Kind == EQUIPREACHKIND.Open && r.Why.Contains("another way"));

        double one = Math.PI / 180.0;

        r = EQUIPREACH.Decide(here, far, P(100, 0, 0), faces,
            new EQUIPV(Math.Cos(one), Math.Sin(one), 0), false, shortest,
            "pipe");
        Check("a degree round is the same way",
            r.Kind == EQUIPREACHKIND.Stretch);

        r = EQUIPREACH.Decide(here, far, P(100, 0, 0), null, null,
            false, shortest, "pipe");
        Check("a family that will not say which way it faces is not " +
              "refused for it", r.Kind == EQUIPREACHKIND.Stretch);

        // Any direction, not just +X: a duct running down -Y
        r = EQUIPREACH.Decide(P(0, 0, 0), P(0, -200, 0), P(0, -60, 0),
            new EQUIPV(0, -1, 0), new EQUIPV(0, -1, 0), false, shortest,
            "duct");
        Check("a run in any direction slides along its own line",
            r.Kind == EQUIPREACHKIND.Stretch && Near(r.Left, 140));

        r = EQUIPREACH.Decide(P(0, 0, 0), P(0, -200, 0), P(0, 60, 0),
            null, null, false, shortest, "duct");
        Check("...and moving back along it lengthens it",
            r.Kind == EQUIPREACHKIND.Stretch && Near(r.Left, 260));

        r = EQUIPREACH.Decide(P(0, 0, 0), P(0, -200, 0), P(0, -60, 55),
            null, null, false, shortest, "duct");
        Check("a taller unit's spigot 55 mm up is left open on a joined duct",
            r.Kind == EQUIPREACHKIND.Open && r.Why.Contains("55 mm") &&
            r.Why.Contains("duct"));

        Check("...and not as a turn, so it may still be carried over",
            !r.Turned);

        r = EQUIPREACH.Decide(here, far, P(100, 0, 0), faces,
            new EQUIPV(0, 1, 0), false, shortest, "pipe");
        Check("a turned connection says it is turned", r.Turned);

        // --- moving the UNIT onto its duct ---------------------------
        //
        // The user's FCU-02 -> FCU-10, 2026-11-18: a 42 mm stub along +Y
        // to a transition, and FCU-10's spigot 327 mm to the side of it
        EQUIPV stub = P(0, 42, 0);

        EQUIPV m = EQUIPREACH.Anchor(here, stub, P(327, 0, 0), shortest);
        Check("the user's spigot 327 mm aside: the unit moves 327 mm back",
            Near(m.X, -327) && Near(m.Y, 0) && Near(m.Z, 0));

        m = EQUIPREACH.Anchor(here, stub, P(327, 20, 55), shortest);
        Check("only the sideways part, while the stub can take the rest",
            Near(m.X, -327) && Near(m.Y, 0) && Near(m.Z, -55));

        m = EQUIPREACH.Anchor(here, stub, P(327, 60, 0), shortest);
        Check("the whole offset when the stub is too short for the rest",
            Near(m.X, -327) && Near(m.Y, -60) && Near(m.Z, 0));

        m = EQUIPREACH.Anchor(here, stub, P(0, -100, 0), shortest);
        Check("a spigot that moved back along the duct moves nothing - " +
              "the duct stretches", m.Length < 1e-9);

        m = EQUIPREACH.Anchor(here, stub, P(0, 20, 0), shortest);
        Check("one the stub reaches as it is moves nothing",
            m.Length < 1e-9);

        m = EQUIPREACH.Anchor(here, stub, P(0.4, 0, 0), shortest);
        Check("under a millimetre aside moves nothing", m.Length < 1e-9);

        // After the move the duct reaches: decided again, it is There
        EQUIPV moved = P(327, 0, 0) + EQUIPREACH.Anchor(here, stub,
            P(327, 0, 0), shortest);

        r = EQUIPREACH.Decide(here, stub, moved, faces, faces, false,
            shortest, "duct");
        Check("moved onto its duct, the stub joins as it is",
            r.Kind == EQUIPREACHKIND.There);

        // --- a slanted carry, in parts --------------------------------
        //
        // The user's next run: with the unit on its duct, each CHW
        // elbow was 322 mm out and 55 mm down from its connection
        EQUIPV slant = P(0, 322, -55);

        var sides = new[]
        {
            new EQUIPV(1, 0, 0), new EQUIPV(0, 1, 0), new EQUIPV(0, 0, 1)
        };

        var parts = EQUIPREACH.Parts(slant, sides);

        Check("322 out and 55 down is two parts, one along each side",
            parts.Count == 2 &&
            Near(parts[0].Y, 322) && Near(parts[0].X, 0) && Near(parts[0].Z, 0) &&
            Near(parts[1].Z, -55) && Near(parts[1].X, 0) && Near(parts[1].Y, 0));

        // The drop takes the 55, the branch the 322 - neither takes the
        // whole slant
        EQUIPV elbow = P(0, 0, 0);

        r = EQUIPREACH.Decide(elbow, P(0, 0, 400), elbow + slant, null, null,
            false, shortest, "pipe");
        Check("a 400 mm drop cannot take the whole slant",
            r.Kind == EQUIPREACHKIND.Open);

        r = EQUIPREACH.Decide(elbow, P(0, 0, 400), elbow + parts[1], null,
            null, false, shortest, "pipe");
        Check("...but takes its 55 mm down part",
            r.Kind == EQUIPREACHKIND.Stretch && Near(r.Left, 455));

        r = EQUIPREACH.Decide(elbow, P(0, 1500, 0), elbow + parts[0], null,
            null, false, shortest, "pipe");
        Check("...and a branch along the unit takes the 322 mm",
            r.Kind == EQUIPREACHKIND.Stretch && Near(r.Left, 1178));

        // A building turned 30 degrees: split along the unit's own sides
        double c = Math.Cos(Math.PI / 6), s = Math.Sin(Math.PI / 6);

        var turned = new[]
        {
            new EQUIPV(c, s, 0), new EQUIPV(-s, c, 0), new EQUIPV(0, 0, 1)
        };

        parts = EQUIPREACH.Parts(new EQUIPV(-s, c, 0) * M(322) +
                                 new EQUIPV(0, 0, 1) * M(-55), turned);
        Check("a unit turned 30 degrees splits along its own sides",
            parts.Count == 2 && Near(parts[0].Length, 322) &&
            Near(parts[1].Length, 55));

        Check("a move along one side is one part",
            EQUIPREACH.Parts(P(0, 322, 0), sides).Count == 1);

        // --- an offset, where nothing can stretch to the step ---------
        //
        // The probe (2026-11-18): unit 231's CHW runs are horizontal for
        // pieces on end, and FCU-10 puts each connection 55 mm off them
        // vertically. DN20, threaded elbows 30-35 mm centre to end.
        EQUIPV unitEnd = P(0, 0, 0);
        EQUIPV outward = new EQUIPV(0, 1, 0);
        double dn20 = M(20);

        EQUIPDOGLEG plan = EQUIPDOGLEG.Plan(unitEnd, outward, P(0, 200, 55), dn20, 90);
        Check("a 55 mm step is too small for two square DN20 elbows",
            !plan.Ok && plan.Why.Contains("too small"));

        plan = EQUIPDOGLEG.Plan(unitEnd, outward, P(0, 200, 55), dn20, 45);
        Check("...but takes two 45-degree ones with 200 mm of room",
            plan.Ok && Near(plan.Offset, 55) && Near(plan.P1.Y, 38) &&
            Near(plan.P2.Y, 93) && Near(plan.P2.Z, 55) && Near(plan.P1.Z, 0));

        plan = EQUIPDOGLEG.Fitting(unitEnd, outward, P(0, -321, 55), dn20);
        Check("FCU-10's connection inside where the pipework was: the 45 " +
              "plan says how much room to make",
            plan != null && plan.Angle == 45 && !plan.Ok &&
            Near(plan.Room, 131) && Near(plan.Gap, -321));

        // Unit 164: pipes never joined, 100 mm across and 122 mm out
        plan = EQUIPDOGLEG.Fitting(unitEnd, outward, P(100, 122, 2), dn20);
        Check("unit 164's 100 mm step fits square elbows in 122 mm",
            plan != null && plan.Ok && plan.Angle == 90 &&
            Near(plan.P1.Y, 45) && Near(plan.P2.X, 100));

        plan = EQUIPDOGLEG.Plan(unitEnd, outward, P(0, 200, 0), dn20, 90);
        Check("in line is no offset", !plan.Ok && plan.Why.Contains("in line"));

        Check("a step too small for every angle has no offset",
            EQUIPDOGLEG.Fitting(unitEnd, outward, P(0, 300, 12), dn20) == null);
    }

    // --- which new connector each joint belongs to --------------------
    private static EQUIPPORT Port(int id, int domain, int system,
        double x, double y)
    {
        return new EQUIPPORT
        {
            Id = id,
            Domain = domain,
            System = system,
            At = P(x, y, 0)
        };
    }

    private static bool Goes(
        System.Collections.Generic.Dictionary<int, int> map, int was, int now)
    {
        int got;

        return map.TryGetValue(was, out got) && got == now;
    }

    // --- pipe accessories to another size: where it spreads ---------
    //
    // User, 2026-12-21: "change pipe accessories from a certain size lets
    // say 250mm to 300mm ... also change the pipe sizes connected to them
    // and the pipe headers". A small pipe network, built by hand.
    private sealed class Net
    {
        public readonly System.Collections.Generic.Dictionary<long, EQUIPPIECE> Pieces =
            new System.Collections.Generic.Dictionary<long, EQUIPPIECE>();

        public EQUIPPIECE Add(long id, EQUIPPIECE.Sort what, double mm, int ends,
            string partType = "", EQUIPTAKE takes = EQUIPTAKE.None)
        {
            var piece = new EQUIPPIECE
            {
                Id = id,
                What = what,
                PartType = partType,
                Name = what + " " + id,
                Diameter = what == EQUIPPIECE.Sort.Pipe ? M(mm) : 0,
                Takes = takes
            };

            for (int i = 1; i <= ends; i++)
                piece.Ends.Add(new EQUIPPIPEEND { Id = i, Diameter = M(mm) });

            Pieces[id] = piece;

            return piece;
        }

        public EQUIPPIECE Pipe(long id, double mm)
        {
            return Add(id, EQUIPPIECE.Sort.Pipe, mm, 2);
        }

        public EQUIPPIECE Valve(long id, double mm, EQUIPTAKE takes)
        {
            return Add(id, EQUIPPIECE.Sort.Accessory, mm, 2, "", takes);
        }

        // A tee: ends 1 and 2 are the run (along X), 3 the branch (+Y)
        public EQUIPPIECE Tee(long id, double run, double branch)
        {
            EQUIPPIECE tee = Add(id, EQUIPPIECE.Sort.Fitting, run, 3, "Tee");

            tee.Ends[0].Facing = new EQUIPV(-1, 0, 0);
            tee.Ends[1].Facing = new EQUIPV(1, 0, 0);
            tee.Ends[2].Facing = new EQUIPV(0, 1, 0);
            tee.Ends[2].Diameter = M(branch);

            return tee;
        }

        public void Join(long a, int aEnd, long b, int bEnd)
        {
            EQUIPPIPEEND one = Pieces[a].End(aEnd);
            EQUIPPIPEEND two = Pieces[b].End(bEnd);

            one.OtherId = b;
            one.OtherEnd = bEnd;
            two.OtherId = a;
            two.OtherEnd = aEnd;
        }

        public EQUIPPIECE Read(long id)
        {
            EQUIPPIECE piece;

            return Pieces.TryGetValue(id, out piece) ? piece : null;
        }

        public System.Collections.Generic.List<EQUIPPIPELINE> Plan(double mm, params long[] seeds)
        {
            return EQUIPPIPEPLAN.Plan(seeds, Read, M(mm));
        }
    }

    private static bool Same(System.Collections.Generic.List<long> ids, params long[] want)
    {
        if (ids.Count != want.Length)
            return false;

        foreach (long id in want)
        {
            if (!ids.Contains(id))
                return false;
        }

        return true;
    }

    private static EQUIPPIPESTOP StopAt(EQUIPPIPELINE line, long id)
    {
        return line.Stops.Find(s => s.AtId == id);
    }

    private static void PipeAccessories()
    {
        Console.WriteLine();
        Console.WriteLine("Pipe accessories to another size: where it spreads");
        Console.WriteLine();

        // A pump set: pump 1 = 250 pipe 2 = valve 3 = 250 pipe 4 =
        // elbow 5 = 250 pipe 6 = tee 7 by its BRANCH, on a 400 header
        // (pipes 8 and 9)
        {
            var n = new Net();

            n.Add(1, EQUIPPIECE.Sort.Equipment, 250, 1);
            n.Pipe(2, 250);
            n.Valve(3, 250, EQUIPTAKE.Type);
            n.Pipe(4, 250);
            n.Add(5, EQUIPPIECE.Sort.Fitting, 250, 2, "Elbow");
            n.Pipe(6, 250);
            n.Tee(7, 400, 250);
            n.Pipe(8, 400);
            n.Pipe(9, 400);

            n.Join(1, 1, 2, 1);
            n.Join(2, 2, 3, 1);
            n.Join(3, 2, 4, 1);
            n.Join(4, 2, 5, 1);
            n.Join(5, 2, 6, 1);
            n.Join(6, 2, 7, 3);
            n.Join(7, 1, 8, 2);
            n.Join(7, 2, 9, 1);

            var lines = n.Plan(300, 3);
            EQUIPPIPELINE line = lines[0];

            Check("one valve, one line", lines.Count == 1 && !line.Refused);
            Check("the pipes either side of the valve, up to the pump and the tee, " +
                  "take the size", Same(line.Pipes, 2, 4, 6));
            Check("the elbow follows, and the tee is driven on its branch",
                Same(line.Fittings, 5, 7));
            Check("the valve itself changes", Same(line.Accessories, 3));
            Check("it stops at the pump, and a reducer goes in there",
                StopAt(line, 1) != null &&
                StopAt(line, 1).Kind == EQUIPPIPESTOPKIND.Equipment &&
                StopAt(line, 1).NeedsReducer);
            Check("a 400 header is bigger than 300: kept, the tee adapts",
                StopAt(line, 7) != null &&
                StopAt(line, 7).Kind == EQUIPPIPESTOPKIND.HeaderKept &&
                StopAt(line, 7).Driven && !StopAt(line, 7).NeedsReducer);
            Check("...and the header pipes are not touched",
                !line.Pipes.Contains(8) && !line.Pipes.Contains(9));
        }

        // CASE (b): the same pump set into a 250 header - smaller than the
        // new 300, so the header goes up along its length: pipe 8 to a
        // cap 10, pipe 9 to a reducer 11 (250 x 200) and a 200 pipe 12
        {
            var n = new Net();

            n.Valve(3, 250, EQUIPTAKE.Type);
            n.Pipe(6, 250);
            n.Tee(7, 250, 250);
            n.Pipe(8, 250);
            n.Pipe(9, 250);
            n.Add(10, EQUIPPIECE.Sort.Fitting, 250, 1, "Cap");
            n.Add(11, EQUIPPIECE.Sort.Fitting, 250, 2, "Transition");
            n.Pieces[11].Ends[1].Diameter = M(200);
            n.Pipe(12, 200);

            n.Join(3, 2, 6, 1);
            n.Join(6, 2, 7, 3);
            n.Join(7, 1, 8, 2);
            n.Join(8, 1, 10, 1);
            n.Join(7, 2, 9, 1);
            n.Join(9, 2, 11, 1);
            n.Join(11, 2, 12, 1);

            EQUIPPIPELINE line = n.Plan(300, 3)[0];

            Check("in from a branch onto a SMALLER header: the header goes up " +
                  "both ways", Same(line.Pipes, 6, 8, 9));
            Check("...its cap follows and the tee changes",
                line.Fittings.Contains(10) && line.Fittings.Contains(7));
            Check("...as far as its reducer, which is driven on this side",
                StopAt(line, 11) != null &&
                StopAt(line, 11).Kind == EQUIPPIPESTOPKIND.Reducer &&
                StopAt(line, 11).Driven && line.Fittings.Contains(11));
            Check("...and nothing past the reducer", !line.Pipes.Contains(12));
            Check("...and it says the header went up",
                line.Notes.Exists(t => t.Contains("header was smaller")));
        }

        // CASE (a): the valve ON the header. Reducer 1 = header pipe 2 =
        // tee 3 (branch pipe 4, 100) = pipe 5 = valve 6 = pipe 7 = tee 8
        // (branch pipe 9) = pipe 10 = cap 11
        {
            var n = new Net();

            n.Add(1, EQUIPPIECE.Sort.Fitting, 250, 2, "Transition");
            n.Pieces[1].Ends[0].Diameter = M(350);
            n.Pipe(2, 250);
            n.Tee(3, 250, 100);
            n.Pipe(4, 100);
            n.Pipe(5, 250);
            n.Valve(6, 250, EQUIPTAKE.Type);
            n.Pipe(7, 250);
            n.Tee(8, 250, 250);
            n.Pipe(9, 250);
            n.Pipe(10, 250);
            n.Add(11, EQUIPPIECE.Sort.Fitting, 250, 1, "Cap");

            n.Join(1, 2, 2, 1);
            n.Join(2, 2, 3, 1);
            n.Join(3, 3, 4, 1);
            n.Join(3, 2, 5, 1);
            n.Join(5, 2, 6, 1);
            n.Join(6, 2, 7, 1);
            n.Join(7, 2, 8, 1);
            n.Join(8, 3, 9, 1);
            n.Join(8, 2, 10, 1);
            n.Join(10, 2, 11, 1);

            EQUIPPIPELINE line = n.Plan(300, 6)[0];

            Check("along a header: straight on through both tees",
                Same(line.Pipes, 2, 5, 7, 10));
            Check("...the branches keep their size, even an equal one",
                !line.Pipes.Contains(4) && !line.Pipes.Contains(9));
            Check("...the tees and the cap change, the reducer is driven",
                Same(line.Fittings, 1, 3, 8, 11));
            Check("...and it stops at the reducer",
                line.Stops.Count == 1 && line.Stops[0].AtId == 1);
        }

        // Another accessory in line: a strainer with a 300 type is crossed
        // and changes; one with none stops the line, a reducer before it
        {
            var n = new Net();

            n.Valve(1, 250, EQUIPTAKE.Type);
            n.Pipe(2, 250);
            n.Valve(3, 250, EQUIPTAKE.Type);
            n.Pipe(4, 250);
            n.Valve(5, 250, EQUIPTAKE.Cannot);
            n.Pipe(6, 250);

            n.Join(1, 2, 2, 1);
            n.Join(2, 2, 3, 1);
            n.Join(3, 2, 4, 1);
            n.Join(4, 2, 5, 1);
            n.Join(5, 2, 6, 1);

            EQUIPPIPELINE line = n.Plan(300, 1)[0];

            Check("an in-line accessory with a type of that size changes too",
                Same(line.Accessories, 1, 3));
            Check("one with no type of that size stops it, named, with a reducer",
                StopAt(line, 5) != null &&
                StopAt(line, 5).Kind == EQUIPPIPESTOPKIND.Cannot &&
                StopAt(line, 5).NeedsReducer);
            Check("...and nothing beyond it changes",
                Same(line.Pipes, 2, 4) && !line.Pipes.Contains(6));
        }

        // A picked accessory whose family has no type of that size: its
        // line is refused and nothing round it changes
        {
            var n = new Net();

            n.Valve(1, 250, EQUIPTAKE.Cannot);
            n.Pipe(2, 250);
            n.Join(1, 2, 2, 1);

            EQUIPPIPELINE line = n.Plan(300, 1)[0];

            Check("a picked accessory with no type of that size is refused",
                line.Refused && line.Count == 0 && line.Why.Contains("300"));
        }

        // Two valves picked on one stretch (a valve set): one line. Two on
        // separate stretches: two lines.
        {
            var n = new Net();

            n.Valve(1, 250, EQUIPTAKE.Type);
            n.Pipe(2, 250);
            n.Valve(3, 250, EQUIPTAKE.Type);
            n.Valve(4, 250, EQUIPTAKE.Type);
            n.Pipe(5, 250);

            n.Join(1, 2, 2, 1);
            n.Join(2, 2, 3, 1);

            var lines = n.Plan(300, 1, 3, 4);

            Check("two valves on one stretch are one line, a third apart is its own",
                lines.Count == 2 &&
                Same(lines[0].Seeds, 1, 3) && Same(lines[1].Seeds, 4));
        }

        // A pipe already 300 (or bigger) is where it stops; nothing goes in
        // between two 300s
        {
            var n = new Net();

            n.Valve(1, 250, EQUIPTAKE.Type);
            n.Pipe(2, 300);
            n.Pipe(3, 350);
            n.Valve(4, 250, EQUIPTAKE.Type);

            n.Join(1, 2, 2, 1);
            n.Join(1, 1, 3, 2);
            n.Join(4, 1, 2, 2);

            EQUIPPIPELINE line = n.Plan(300, 1)[0];

            Check("a pipe already 300 stops it with no reducer",
                StopAt(line, 2) != null &&
                StopAt(line, 2).Kind == EQUIPPIPESTOPKIND.Bigger &&
                !StopAt(line, 2).NeedsReducer);
            Check("a 350 pipe stops it and needs a reducer",
                StopAt(line, 3) != null && StopAt(line, 3).NeedsReducer);
            Check("...and nothing beyond either is walked",
                line.Pipes.Count == 0 && !line.Accessories.Contains(4));
        }

        // A tee met along its run whose run changes size there
        {
            var n = new Net();

            n.Valve(1, 250, EQUIPTAKE.Type);
            n.Pipe(2, 250);
            n.Tee(3, 250, 100);
            n.Pieces[3].Ends[1].Diameter = M(200);
            n.Pipe(4, 200);

            n.Join(1, 2, 2, 1);
            n.Join(2, 2, 3, 1);
            n.Join(3, 2, 4, 1);

            EQUIPPIPELINE line = n.Plan(300, 1)[0];

            Check("a tee whose run reduces is where it stops, driven",
                StopAt(line, 3) != null &&
                StopAt(line, 3).Kind == EQUIPPIPESTOPKIND.ReducingRun &&
                StopAt(line, 3).Driven && !line.Pipes.Contains(4));
        }

        // A tap on a pipe (one end, not a cap), flexible pipe
        {
            var n = new Net();

            n.Valve(1, 250, EQUIPTAKE.Type);
            n.Pipe(2, 250);
            n.Add(3, EQUIPPIECE.Sort.Fitting, 250, 1, "SpudAdjustable");
            n.Add(4, EQUIPPIECE.Sort.Flex, 250, 2);

            n.Join(1, 2, 2, 1);
            n.Join(2, 2, 3, 1);
            n.Join(1, 1, 4, 1);

            EQUIPPIPELINE line = n.Plan(300, 1)[0];

            Check("a tap on a pipe stops it, with a reducer",
                StopAt(line, 3) != null &&
                StopAt(line, 3).Kind == EQUIPPIPESTOPKIND.Tap &&
                StopAt(line, 3).NeedsReducer && !line.Fittings.Contains(3));
            Check("flexible pipe stops it",
                StopAt(line, 4) != null && StopAt(line, 4).Kind == EQUIPPIPESTOPKIND.Flex);
        }

        // A cross met from one side goes straight across
        {
            var n = new Net();

            n.Valve(1, 250, EQUIPTAKE.Type);
            n.Pipe(2, 250);

            EQUIPPIECE cross = n.Add(3, EQUIPPIECE.Sort.Fitting, 250, 4, "Cross");

            cross.Ends[0].Facing = new EQUIPV(-1, 0, 0);
            cross.Ends[1].Facing = new EQUIPV(1, 0, 0);
            cross.Ends[2].Facing = new EQUIPV(0, 1, 0);
            cross.Ends[3].Facing = new EQUIPV(0, -1, 0);

            n.Pipe(4, 250);
            n.Pipe(5, 250);
            n.Pipe(6, 250);

            n.Join(1, 2, 2, 1);
            n.Join(2, 2, 3, 1);
            n.Join(3, 2, 4, 1);
            n.Join(3, 3, 5, 1);
            n.Join(3, 4, 6, 1);

            EQUIPPIPELINE line = n.Plan(300, 1)[0];

            Check("a cross is crossed straight, its sides kept",
                Same(line.Pipes, 2, 4));
        }

        // A loop back to the valve ends; a run longer than the limit is
        // refused rather than resizing a main
        {
            var n = new Net();

            n.Valve(1, 250, EQUIPTAKE.Type);
            n.Pipe(2, 250);
            n.Add(3, EQUIPPIECE.Sort.Fitting, 250, 2, "Elbow");
            n.Pipe(4, 250);

            n.Join(1, 2, 2, 1);
            n.Join(2, 2, 3, 1);
            n.Join(3, 2, 4, 1);
            n.Join(4, 2, 1, 1);

            EQUIPPIPELINE line = n.Plan(300, 1)[0];

            Check("a loop back to the valve ends", !line.Refused && Same(line.Pipes, 2, 4));

            var m = new Net();

            m.Valve(1, 250, EQUIPTAKE.Type);

            long last = 1;
            int lastEnd = 2;

            for (long id = 2; id < 2 + 2 * (EQUIPPIPEPLAN.Limit + 10); id += 2)
            {
                m.Pipe(id, 250);
                m.Add(id + 1, EQUIPPIECE.Sort.Fitting, 250, 2, "Coupling");
                m.Join(last, lastEnd, id, 1);
                m.Join(id, 2, id + 1, 1);
                last = id + 1;
                lastEnd = 2;
            }

            EQUIPPIPELINE longOne = m.Plan(300, 1)[0];

            Check("more than " + EQUIPPIPEPLAN.Limit + " pieces is refused",
                longOne.Refused && longOne.Why.Contains("main"));
        }

        // Two walks that meet, asked for different sizes: refused
        {
            var a = new EQUIPPIPELINE { Size = M(300) };
            var b = new EQUIPPIPELINE { Size = M(350) };

            a.Pipes.Add(7);
            b.Pipes.Add(7);

            var merged = EQUIPPIPEPLAN.Merge(
                new System.Collections.Generic.List<EQUIPPIPELINE> { a, b });

            Check("two sizes asked on one stretch is refused",
                merged.Count == 1 && merged[0].Refused && merged[0].Why.Contains("two sizes"));
        }

        // Which type of a family is the size: the one named like the type
        // it has now, the size in the name aside
        {
            Check("BFV 250 PN16 -> BFV 300 PN16, not PN25",
                EQUIPPIPEPLAN.Closest("BFV 250 PN16",
                    new[] { "BFV 300 PN25", "BFV 300 PN16" }) == 1);
            Check("250mm Gate Valve -> 300mm Gate Valve, not the flanged one",
                EQUIPPIPEPLAN.Closest("250mm Gate Valve",
                    new[] { "300mm Gate Valve - Flanged", "300mm Gate Valve" }) == 1);
            Check("DN250 -> DN300, the only one",
                EQUIPPIPEPLAN.Closest("DN250", new[] { "DN300" }) == 0);
            Check("a 10\" valve -> 12\" by the same words",
                EQUIPPIPEPLAN.Closest("Check Valve 10\" Wafer",
                    new[] { "Check Valve 12\" Lug", "Check Valve 12\" Wafer" }) == 1);
            Check("nothing to choose from is -1",
                EQUIPPIPEPLAN.Closest("BFV 250", new string[0]) == -1);
        }
    }

    private static void Match()
    {
        Console.WriteLine();
        Console.WriteLine("Which new connector each joint goes on");
        Console.WriteLine();

        const int Hvac = 1, Piping = 3;
        const int SupplyAir = 1, ReturnAir = 2, Flow = 7, Back = 8;

        // FCU-02: supply air, return air, CHW flow and return 100 mm apart
        var was = new System.Collections.Generic.List<EQUIPPORT>
        {
            Port(1, Hvac, SupplyAir, 0, 0),
            Port(2, Hvac, ReturnAir, -600, 0),
            Port(3, Piping, Flow, 300, 100),
            Port(4, Piping, Back, 300, 200)
        };

        // FCU-10, same family: everything has moved, and the CHW RETURN
        // now sits 50 mm from where the FLOW used to be
        var now = new System.Collections.Generic.List<EQUIPPORT>
        {
            Port(1, Hvac, SupplyAir, 320, 0),
            Port(2, Hvac, ReturnAir, -920, 0),
            Port(3, Piping, Flow, 300, 350),
            Port(4, Piping, Back, 300, 150)
        };

        var map = EQUIPMATCH.Assign(was, now, true);

        Check("same family: every joint goes on the SAME connector, " +
              "though another is nearer",
            Goes(map, 1, 1) && Goes(map, 2, 2) && Goes(map, 3, 3) &&
            Goes(map, 4, 4));

        // The rule that was replaced, to show the test can tell
        Check("(nearest-by-position would have put the flow on the return)",
            (now[3].At - was[2].At).Length < (now[2].At - was[2].At).Length);

        // Two supply spigots: the system cannot tell them apart, only
        // the family's own connector can
        map = EQUIPMATCH.Assign(
            new System.Collections.Generic.List<EQUIPPORT>
            {
                Port(1, Hvac, SupplyAir, 0, 0),
                Port(5, Hvac, SupplyAir, 0, 400)
            },
            new System.Collections.Generic.List<EQUIPPORT>
            {
                Port(1, Hvac, SupplyAir, 0, 500),
                Port(5, Hvac, SupplyAir, 0, 100)
            },
            true);

        Check("same family, two supply spigots: each keeps its own " +
              "though they passed each other",
            Goes(map, 1, 1) && Goes(map, 5, 5));

        // Another family: its own connector ids
        var other = new System.Collections.Generic.List<EQUIPPORT>
        {
            Port(11, Hvac, SupplyAir, 320, 0),
            Port(12, Hvac, ReturnAir, -920, 0),
            Port(13, Piping, Flow, 300, 350),
            Port(14, Piping, Back, 300, 150)
        };

        map = EQUIPMATCH.Assign(was, other, true);

        Check("another family: flow to flow and return to return, by system",
            Goes(map, 1, 11) && Goes(map, 2, 12) && Goes(map, 3, 13) &&
            Goes(map, 4, 14));

        var silent = new System.Collections.Generic.List<EQUIPPORT>
        {
            Port(13, Piping, -1, 300, 350),
            Port(14, Piping, -1, 300, 150)
        };

        map = EQUIPMATCH.Assign(was, silent, false);

        Check("connectors that will not say: nearest first, each once",
            Goes(map, 3, 14) && Goes(map, 4, 13));

        Check("a duct joint never goes on a pipe connector",
            !map.ContainsKey(1) && !map.ContainsKey(2));

        var onlyReturn = new System.Collections.Generic.List<EQUIPPORT>
        {
            Port(14, Piping, Back, 300, 100)
        };

        map = EQUIPMATCH.Assign(was, onlyReturn, false);

        Check("supply never goes on a return, however close",
            !map.ContainsKey(3) && Goes(map, 4, 14));

        var missing = new System.Collections.Generic.List<EQUIPPORT>
        {
            Port(1, Hvac, SupplyAir, 320, 0),
            Port(9, Hvac, ReturnAir, -920, 0)
        };

        map = EQUIPMATCH.Assign(
            new System.Collections.Generic.List<EQUIPPORT> { was[0], was[1] },
            missing, true);

        Check("same family, a connector not there: matched by system",
            Goes(map, 1, 1) && Goes(map, 2, 9));

        Check("the rank: same system first, a silent one next, a " +
              "different one never",
            EQUIPMATCH.Rank(Flow, Flow) == 0 &&
            EQUIPMATCH.Rank(-1, Back) == 1 &&
            EQUIPMATCH.Rank(Flow, -1) == 1 &&
            EQUIPMATCH.Rank(Flow, Back) < 0);
    }

    // Each item its own type (the 3D window, 2026-12-21): walks of two
    // sizes, planned apart and then joined
    private static void TwoSizes()
    {
        Console.WriteLine();
        Console.WriteLine("Each item its own type: lines of two sizes");
        Console.WriteLine();

        // valve 1 = 250 pipe 2 = reducer 3 (250 x 200) = 200 pipe 4 =
        // valve 5. Valve 1 to 300, valve 5 to 250: each drives the reducer
        // from its own side, so they stay two lines
        {
            var n = new Net();

            n.Valve(1, 250, EQUIPTAKE.Type);
            n.Pipe(2, 250);

            EQUIPPIECE reducer = n.Add(3, EQUIPPIECE.Sort.Fitting, 250, 2, "Transition");
            reducer.Ends[1].Diameter = M(200);

            n.Pipe(4, 200);
            n.Valve(5, 200, EQUIPTAKE.Type);

            n.Join(1, 2, 2, 1);
            n.Join(2, 2, 3, 1);
            n.Join(3, 2, 4, 1);
            n.Join(4, 2, 5, 1);

            var lines = n.Plan(300, 1);
            lines.AddRange(n.Plan(250, 5));

            var merged = EQUIPPIPEPLAN.Merge(lines);

            Check("two sizes meeting at a reducer both drive stay two lines",
                merged.Count == 2 && !merged[0].Refused && !merged[1].Refused);

            Check("... and each drives the reducer from its own side",
                merged.TrueForAll(l => l.Fittings.Contains(3) && StopAt(l, 3) != null && StopAt(l, 3).Driven));
        }

        // valve 1 = pipe 2 = pipe 3 = valve 4, both picked, 300 and 250:
        // one stretch, two sizes - refused, nothing changes
        {
            var n = new Net();

            n.Valve(1, 250, EQUIPTAKE.Type);
            n.Pipe(2, 250);
            n.Add(3, EQUIPPIECE.Sort.Fitting, 250, 2, "Elbow");
            n.Valve(4, 250, EQUIPTAKE.Type);

            n.Join(1, 2, 2, 1);
            n.Join(2, 2, 3, 1);
            n.Join(3, 2, 4, 1);

            var lines = n.Plan(300, 1);
            lines.AddRange(n.Plan(250, 4));

            var merged = EQUIPPIPEPLAN.Merge(lines);

            Check("two sizes on one stretch are one line, refused",
                merged.Count == 1 && merged[0].Refused && merged[0].Why.Contains("two sizes"));
        }

        // valve 1 (to 300) = 250 pipe 2 = valve 3 with no 300 type = 200
        // pipe 4 = valve 5 (to 250, and valve 3 has a 250): the 300 line
        // stops at valve 3 while the 250 line swaps it (and stops at pipe
        // 2, already 250) - no piece in common, still joined and refused
        {
            var a = new Net();

            a.Valve(1, 250, EQUIPTAKE.Type);
            a.Pipe(2, 250);
            a.Valve(3, 200, EQUIPTAKE.Cannot);
            a.Pipe(4, 200);
            a.Valve(5, 200, EQUIPTAKE.Type);

            a.Join(1, 2, 2, 1);
            a.Join(2, 2, 3, 1);
            a.Join(3, 2, 4, 1);
            a.Join(4, 2, 5, 1);

            var lines = a.Plan(300, 1);

            // At 250 valve 3 has a type
            a.Pieces[3].Takes = EQUIPTAKE.Type;

            lines.AddRange(a.Plan(250, 5));

            Check("(the two walks share no piece)",
                lines.Count == 2 &&
                !lines[0].Changes(4) && !lines[0].Changes(3) && !lines[1].Changes(2) && !lines[1].Changes(1));

            var merged = EQUIPPIPEPLAN.Merge(lines);

            Check("a line stopping at a valve the other size changes is joined and refused",
                merged.Count == 1 && merged[0].Refused);
        }

        // Same size, same reducer from both sides: one line, as before
        {
            var n = new Net();

            n.Valve(1, 250, EQUIPTAKE.Type);
            n.Pipe(2, 250);

            EQUIPPIECE reducer = n.Add(3, EQUIPPIECE.Sort.Fitting, 250, 2, "Transition");
            reducer.Ends[1].Diameter = M(200);

            n.Pipe(4, 200);
            n.Valve(5, 200, EQUIPTAKE.Type);

            n.Join(1, 2, 2, 1);
            n.Join(2, 2, 3, 1);
            n.Join(3, 2, 4, 1);
            n.Join(4, 2, 5, 1);

            var lines = n.Plan(300, 1);
            lines.AddRange(n.Plan(300, 5));

            var merged = EQUIPPIPEPLAN.Merge(lines);

            Check("one size from both sides of a reducer is still one line",
                merged.Count == 1 && !merged[0].Refused);
        }
    }

    // The 3D window's Revit-free parts: types per item, shapes, camera
    private static void Window()
    {
        Console.WriteLine();
        Console.WriteLine("The 3D window: types per item, shapes, camera");
        Console.WriteLine();

        var fcu1 = new EQUIPITEM { Id = 1, Name = "FCU-01", FamilyId = 10, Family = "FCU", TypeId = 100, TypeName = "CW-10" };
        var fcu2 = new EQUIPITEM { Id = 2, Name = "FCU-02", FamilyId = 10, Family = "FCU", TypeId = 100, TypeName = "CW-10" };
        var valve = new EQUIPITEM { Id = 3, Name = "BV-01", FamilyId = 20, Family = "Valve", TypeId = 200, TypeName = "BV 250" };

        var all = new System.Collections.Generic.List<EQUIPCHOICE>
        {
            new EQUIPCHOICE { Id = 100, FamilyId = 10, Family = "FCU", Name = "CW-10" },
            new EQUIPCHOICE { Id = 101, FamilyId = 10, Family = "FCU", Name = "CW-12" },
            new EQUIPCHOICE { Id = 201, FamilyId = 20, Family = "Valve", Name = "BV 1000", Size = "1000 mm" },
            new EQUIPCHOICE { Id = 200, FamilyId = 20, Family = "Valve", Name = "BV 250", Size = "250 mm" },
            new EQUIPCHOICE { Id = 202, FamilyId = 20, Family = "Valve", Name = "BV 300", Size = "300 mm" },
            new EQUIPCHOICE { Id = 300, FamilyId = 30, Family = "Pump", Name = "P-1" }
        };

        var offered = EQUIPCHOOSE.Offered(new[] { valve }, all);

        Check("the types offered are the selected items' family's only, by size (250 before 1000)",
            offered.Count == 3 && offered[0].Id == 200 && offered[1].Id == 202 && offered[2].Id == 201);

        Check("two families selected: both families' types, family by family",
            EQUIPCHOOSE.Offered(new[] { fcu1, valve }, all).Count == 5 &&
            EQUIPCHOOSE.Offered(new[] { fcu1, valve }, all)[0].FamilyId == 10);

        Check("nothing selected: nothing offered",
            EQUIPCHOOSE.Offered(new EQUIPITEM[0], all).Count == 0);

        int changed = EQUIPCHOOSE.Apply(new[] { fcu1, fcu2, valve }, all[1]);

        Check("a type goes to the selected items of its own family only",
            changed == 2 && fcu1.Chosen == 101 && fcu2.Chosen == 101 && valve.Chosen == 0);

        EQUIPCHOOSE.Apply(new[] { fcu2 }, all[0]);

        Check("choosing the type it has is 'as it is'",
            fcu2.Chosen == 0 && !fcu2.Changing);

        Check("the common type of a mixture is none (-1); of one item its own",
            EQUIPCHOOSE.Common(new[] { fcu1, fcu2 }) == -1 &&
            EQUIPCHOOSE.Common(new[] { fcu1 }) == 101 &&
            EQUIPCHOOSE.Common(new[] { fcu2 }) == 0);

        EQUIPCHOOSE.Apply(new[] { valve }, all[4]);

        var wanted = EQUIPCHOOSE.Wanted(new[] { fcu1, fcu2, valve });

        Check("what OK hands back: each item to change with its own type",
            wanted.Count == 2 && wanted[1] == 101 && wanted[3] == 202 && !wanted.ContainsKey(2));

        Check("the item list says the change",
            EQUIPCHOOSE.TypeLine(fcu1, all) == "CW-10  \u2192  CW-12" &&
            EQUIPCHOOSE.TypeLine(fcu2, all) == "CW-10");

        EQUIPCHOOSE.Apply(new[] { fcu1, valve }, null);

        Check("'Keep as it is' puts every selected item back",
            fcu1.Chosen == 0 && valve.Chosen == 0);

        // --- shapes ------------------------------------------------------
        var pipe = new EQUIPMESH();

        EQUIPSHAPES.Cylinder(pipe, new double[] { 0, 0, 0 }, new double[] { 10, 0, 0 }, 0.5, 12);

        double[] box = pipe.Bounds();

        Check("a pipe is a cylinder on its line, as wide as it is",
            pipe.TriangleCount == 12 * 4 &&
            Close(box[0], 0) && Close(box[3], 10) &&
            Close(box[1], -0.5, 0.02) && Close(box[4], 0.5, 0.02) &&
            Close(box[2], -0.5, 0.02) && Close(box[5], 0.5, 0.02));

        var duct = new EQUIPMESH();

        EQUIPSHAPES.Along(duct, new double[] { 0, 0, 0 }, new double[] { 0, 10, 0 }, new double[] { 1, 0, 0 }, 2, 1);

        box = duct.Bounds();

        Check("a rectangular duct is a box: width along its connector's X, height up",
            duct.TriangleCount == 12 && duct.PointCount == 24 &&
            Close(box[0], -1) && Close(box[3], 1) && Close(box[2], -0.5) && Close(box[5], 0.5) &&
            Close(box[1], 0) && Close(box[4], 10));

        var upright = new EQUIPMESH();

        EQUIPSHAPES.Along(upright, new double[] { 0, 0, 0 }, new double[] { 0, 0, 10 }, null, 2, 1);

        Check("an upright duct with no width way given still has a box",
            upright.TriangleCount == 12 && upright.Bounds()[5] > 9.99);

        // A joined end is open: its disc would lie on the fitting's face
        var open = new EQUIPMESH();

        EQUIPSHAPES.Cylinder(open, new double[] { 0, 0, 0 }, new double[] { 10, 0, 0 }, 0.5, 12, false, true);

        var openBoth = new EQUIPMESH();

        EQUIPSHAPES.Cylinder(openBoth, new double[] { 0, 0, 0 }, new double[] { 10, 0, 0 }, 0.5, 12, false, false);

        var openDuct = new EQUIPMESH();

        EQUIPSHAPES.Along(openDuct, new double[] { 0, 0, 0 }, new double[] { 0, 10, 0 }, new double[] { 1, 0, 0 }, 2, 1, true, false);

        Check("a joined end is left open (no disc on the fitting's face), the free end closed",
            open.TriangleCount == 12 * 3 && openBoth.TriangleCount == 12 * 2 &&
            openDuct.TriangleCount == 10 && Close(openDuct.Bounds()[4], 10));

        var nothing = new EQUIPMESH();

        EQUIPSHAPES.Cylinder(nothing, new double[] { 1, 1, 1 }, new double[] { 1, 1, 1 }, 0.5, 12);

        Check("a pipe of no length draws nothing", nothing.Empty);

        bool inRange = true;

        foreach (EQUIPMESH m in new[] { pipe, duct, upright })
        {
            foreach (int i in m.Triangles)
            {
                if (i < 0 || i >= m.PointCount)
                    inRange = false;
            }
        }

        Check("every triangle names points that exist", inRange);

        // --- the camera ----------------------------------------------------
        var eye = new EQUIPCAMERA();

        double[] look = eye.Look();
        double[] right = eye.Right();
        double[] up = eye.Up();

        Check("the camera's axes are square to each other, up is up",
            Close(EQUIPSHAPES.Dot(look, right), 0) && Close(EQUIPSHAPES.Dot(look, up), 0) &&
            Close(EQUIPSHAPES.Dot(right, up), 0) && up[2] > 0 && look[2] < 0);

        double[] bounds = { 100, 200, 0, 140, 230, 10 };

        eye.Fit(bounds, 1.6);

        double[] position = eye.Position();
        double[] toCentre = EQUIPSHAPES.Minus(new double[] { 120, 215, 5 }, position);

        double widest = 0;
        bool inView = true;

        for (int corner = 0; corner < 8; corner++)
        {
            double[] p =
            {
                (corner & 1) == 0 ? bounds[0] : bounds[3],
                (corner & 2) == 0 ? bounds[1] : bounds[4],
                (corner & 4) == 0 ? bounds[2] : bounds[5]
            };

            double sx, sy;

            if (!eye.Project(p, 1.6, out sx, out sy) || Math.Abs(sx) > 1 || Math.Abs(sy) > 1)
                inView = false;

            widest = Math.Max(widest, Math.Max(Math.Abs(sx), Math.Abs(sy)));
        }

        Check("Fit looks at the middle of everything",
            Close(eye.Target[0], 120) && Close(eye.Target[1], 215) && Close(eye.Target[2], 5) &&
            Close(EQUIPSHAPES.Dot(EQUIPSHAPES.Unit(toCentre), look), 1));

        Check("... every corner in view, and it fills the view (" + widest.ToString("0.00") + " of the way to an edge)",
            inView && widest > 0.85);

        // Fit all fits the SHAPES: a long header and a branch, from a
        // corner. Their box's corners stand well clear of them.
        var header = new EQUIPMESH();

        EQUIPSHAPES.Cylinder(header, new double[] { 100, 200, 5 }, new double[] { 140, 200, 5 }, 0.3, 14);
        EQUIPSHAPES.Cylinder(header, new double[] { 110, 200, 5 }, new double[] { 110, 213, 5 }, 0.2, 14);

        var byShape = new EQUIPCAMERA();
        var byBox = new EQUIPCAMERA();

        byShape.Fit(header.Points, 1.6);
        byBox.Fit(header.Bounds(), 1.6);

        double left = double.MaxValue, rightMost = double.MinValue, bottom = double.MaxValue, top = double.MinValue;
        bool allIn = true;

        for (int i = 0; i < header.PointCount; i++)
        {
            double[] p = { header.Points[i * 3], header.Points[i * 3 + 1], header.Points[i * 3 + 2] };

            double sx, sy;

            if (!byShape.Project(p, 1.6, out sx, out sy) || Math.Abs(sx) > 1 || Math.Abs(sy) > 1)
                allIn = false;

            left = Math.Min(left, sx);
            rightMost = Math.Max(rightMost, sx);
            bottom = Math.Min(bottom, sy);
            top = Math.Max(top, sy);
        }

        // The tight way: its edge points 1 / Margin from an edge, and the
        // other way round centred
        double fill = Math.Max(rightMost - left, top - bottom) / 2;

        Check("Fit all fits the shapes, not their box (" + fill.ToString("0.00") + " of the view; box fit " +
              (byBox.Distance / byShape.Distance).ToString("0.00") + "x further back)",
            allIn && fill > 0.88 && byShape.Distance < byBox.Distance * 0.9 &&
            Math.Abs(left + rightMost) < 0.05 && Math.Abs(bottom + top) < 0.05);

        double before = eye.Distance;

        eye.Zoom(1, null);

        Check("a wheel notch in comes closer", eye.Distance < before && Close(eye.Target[0], 120));

        double[] toward = { 130, 215, 5 };
        double[] gap = EQUIPSHAPES.Minus(eye.Target, toward);

        eye.Zoom(2, toward);

        double[] gapAfter = EQUIPSHAPES.Minus(eye.Target, toward);

        Check("zooming at the cursor keeps that point where it is (the target closes in on it)",
            Close(EQUIPSHAPES.Length(gapAfter), EQUIPSHAPES.Length(gap) * Math.Pow(0.85, 2), 1e-6) &&
            Close(EQUIPSHAPES.Dot(EQUIPSHAPES.Unit(gap), EQUIPSHAPES.Unit(gapAfter)), 1));

        for (int i = 0; i < 200; i++)
            eye.Zoom(5, null);

        Check("it never zooms through: the nearest is " + EQUIPCAMERA.Nearest + " ft",
            eye.Distance >= EQUIPCAMERA.Nearest - 1e-9);

        eye.Distance = 50;

        double[] target = (double[])eye.Target.Clone();

        eye.Pan(100, 0, 800, 500);

        double moved = EQUIPSHAPES.Length(EQUIPSHAPES.Minus(eye.Target, target));
        double perPixel = 2 * 50 * Math.Tan(eye.HalfHeightAngle(1.6)) / 500;

        Check("a pan drags the view with the cursor, at the target's depth",
            Close(moved, 100 * perPixel, 1e-6) &&
            EQUIPSHAPES.Dot(EQUIPSHAPES.Minus(eye.Target, target), eye.Right()) < 0);

        eye.Orbit(0, 10000);

        Check("an orbit never turns over the top", eye.Pitch <= 89 && eye.Up()[2] > 0);

        eye.Top();

        Check("Top looks straight down with north up",
            eye.Look()[2] < -0.99 && eye.Up()[1] > 0.99 && eye.Right()[0] > 0.99);

        // --- the plan's colours ----------------------------------------------
        var plan = new EQUIPPREVIEW();

        plan.Set(5, EQUIPROLE.Stop);
        plan.Set(5, EQUIPROLE.Resized);
        plan.Set(6, EQUIPROLE.Picked);
        plan.Set(6, EQUIPROLE.Resized);
        plan.Set(7, EQUIPROLE.Picked);
        plan.Set(7, EQUIPROLE.Refused);

        Check("a change outranks a stop, picked outranks a walk, refused outranks picked",
            plan.Roles[5] == EQUIPROLE.Resized && plan.Roles[6] == EQUIPROLE.Picked &&
            plan.Roles[7] == EQUIPROLE.Refused);
    }

    private static bool Close(double a, double b, double within = 1e-9)
    {
        return Math.Abs(a - b) <= within;
    }

    private static int Main()
    {
        Console.WriteLine();
        Console.WriteLine("EQUIPMENT CHANGER - where a resize stops");
        Console.WriteLine();

        // --- the things that follow ----------------------------------
        {
            Check("a duct follows",
                EQUIPSTOP.Decide(Node(EQUIPNODE.Sort.Duct, "", 2, false))
                    == EQUIPSTOPKIND.Cross);

            // Grille 227 (user, 2026-11-18): walking back from a grille, a
            // duct with a tap-off on its side carries more than its air
            EQUIPNODE tapped = Node(EQUIPNODE.Sort.Duct, "", 2, false);
            tapped.Tapped = true;

            Check("a duct with a tap-off on its side ends a grille's resize",
                EQUIPSTOP.Decide(tapped) == EQUIPSTOPKIND.Branch);

            Check("an elbow follows",
                EQUIPSTOP.Decide(
                    Node(EQUIPNODE.Sort.Fitting, "Elbow", 2, false))
                    == EQUIPSTOPKIND.Cross);

            Check("a union follows",
                EQUIPSTOP.Decide(
                    Node(EQUIPNODE.Sort.Fitting, "Union", 2, false))
                    == EQUIPSTOPKIND.Cross);

            Check("an in-line accessory follows",
                EQUIPSTOP.Decide(
                    Node(EQUIPNODE.Sort.Accessory, "", 2, false))
                    == EQUIPSTOPKIND.Cross);

            Check("a two-ended fitting that says nothing follows",
                EQUIPSTOP.Decide(
                    Node(EQUIPNODE.Sort.Fitting, "", 2, false))
                    == EQUIPSTOPKIND.Cross);
        }

        // --- a reducer ends it ---------------------------------------
        {
            Check("a Transition is a reducer",
                EQUIPSTOP.Decide(
                    Node(EQUIPNODE.Sort.Fitting, "Transition", 2, false))
                    == EQUIPSTOPKIND.Reducer);

            // The one that matters most: a family that will not say
            // what it is, whose two ends are simply different sizes
            Check("two ends of different sizes IS a reducer, unnamed",
                EQUIPSTOP.Decide(
                    Node(EQUIPNODE.Sort.Fitting, "", 2, true))
                    == EQUIPSTOPKIND.Reducer);

            // And the other way round: what it calls itself wins, so a
            // transition whose ends happen to measure the same today is
            // still left alone
            Check("a Transition with equal ends is still a reducer",
                EQUIPSTOP.Decide(
                    Node(EQUIPNODE.Sort.Fitting, "Transition", 2, false))
                    == EQUIPSTOPKIND.Reducer);

            Check("an accessory with different ends is a reducer too",
                EQUIPSTOP.Decide(
                    Node(EQUIPNODE.Sort.Accessory, "", 2, true))
                    == EQUIPSTOPKIND.Reducer);
        }

        // --- a tap ends it -------------------------------------------
        {
            foreach (string named in new[]
                     {
                         "TapAdjustable", "TapPerpendicular",
                         "SpudAdjustable", "SpudPerpendicular"
                     })
            {
                Check("a " + named + " is a tap-off",
                    EQUIPSTOP.Decide(
                        Node(EQUIPNODE.Sort.Fitting, named, 1, false))
                        == EQUIPSTOPKIND.Tap);
            }

            // A tap's main side is hosted on the duct's body and is not
            // an end connector at all, so it has ONE - the same thing
            // that made QADUCTFIX replace a hanging tap rather than
            // repair it
            Check("one end alone is a tap, whatever it is called",
                EQUIPSTOP.Decide(
                    Node(EQUIPNODE.Sort.Fitting, "", 1, false))
                    == EQUIPSTOPKIND.Tap);

            Check("no ends at all is a tap rather than a crossing",
                EQUIPSTOP.Decide(
                    Node(EQUIPNODE.Sort.Fitting, "", 0, false))
                    == EQUIPSTOPKIND.Tap);
        }

        // --- a tee ends it -------------------------------------------
        {
            Check("a Tee is a branch",
                EQUIPSTOP.Decide(
                    Node(EQUIPNODE.Sort.Fitting, "Tee", 3, false))
                    == EQUIPSTOPKIND.Branch);

            Check("a Cross is a branch",
                EQUIPSTOP.Decide(
                    Node(EQUIPNODE.Sort.Fitting, "Cross", 4, false))
                    == EQUIPSTOPKIND.Branch);

            Check("three ends is a branch, unnamed",
                EQUIPSTOP.Decide(
                    Node(EQUIPNODE.Sort.Fitting, "", 3, false))
                    == EQUIPSTOPKIND.Branch);

            // The fitting in the user's screenshot:
            // ATR_ME_DUF_Branch_RectangularSquareSlipJoint, a takeoff
            Check("a branch takeoff off a main is never crossed",
                EQUIPSTOP.Decide(
                    Node(EQUIPNODE.Sort.Fitting, "TapPerpendicular", 1, false))
                    != EQUIPSTOPKIND.Cross);
        }

        // --- the ends of the line ------------------------------------
        {
            Check("an air terminal ends it",
                EQUIPSTOP.Decide(Node(EQUIPNODE.Sort.Terminal, "", 1, false))
                    == EQUIPSTOPKIND.Terminal);

            Check("other equipment ends it",
                EQUIPSTOP.Decide(Node(EQUIPNODE.Sort.Equipment, "", 2, false))
                    == EQUIPSTOPKIND.Equipment);

            Check("anything else ends it rather than being guessed at",
                EQUIPSTOP.Decide(Node(EQUIPNODE.Sort.Other, "", 2, false))
                    == EQUIPSTOPKIND.Unknown);

            Check("nothing at all ends it",
                EQUIPSTOP.Decide(null) == EQUIPSTOPKIND.Unknown);

            // WHY EQUIPWALK.Ductwork EXISTS, in one line.
            //
            // A duct insulation sleeve is in Connector.AllRefs and
            // DuctInsulation derives from MEPCurve, so an unfiltered
            // walk hands one back instead of the duct. Describe() then
            // reads a category that is neither duct nor fitting and
            // calls it Other - and Other lands HERE, on Unknown, which
            // EQUIPCHANGE turns into a refusal of the whole type change
            // when it comes back on the first hop. An insulated duct on
            // a fan coil is the ordinary case, so this assertion is the
            // difference between a working button and a dead one.
            //
            // The category test itself cannot be asserted here: naming
            // Revit's enum values in a Revit-free file would be a guess
            // with no way to check it, the same reason QACHWALIGN
            // carries no PipeSystemType numbers.
            Check("a sleeve reads as Other, which refuses the change",
                EQUIPSTOP.Decide(Node(EQUIPNODE.Sort.Other, "", 2, false))
                    == EQUIPSTOPKIND.Unknown &&
                EQUIPSTOP.Why(EQUIPSTOPKIND.Unknown)
                    .Contains("could not read"));
        }

        // --- Crosses agrees with Decide ------------------------------
        {
            Check("Crosses is true only for a crossing",
                EQUIPSTOP.Crosses(Node(EQUIPNODE.Sort.Duct, "", 2, false)) &&
                !EQUIPSTOP.Crosses(
                    Node(EQUIPNODE.Sort.Fitting, "Tee", 3, false)) &&
                !EQUIPSTOP.Crosses(
                    Node(EQUIPNODE.Sort.Terminal, "", 1, false)));

            Check("every stop has something to say",
                EQUIPSTOP.Why(EQUIPSTOPKIND.Reducer).Length > 0 &&
                EQUIPSTOP.Why(EQUIPSTOPKIND.Tap).Length > 0 &&
                EQUIPSTOP.Why(EQUIPSTOPKIND.Branch).Length > 0 &&
                EQUIPSTOP.Why(EQUIPSTOPKIND.Terminal).Length > 0 &&
                EQUIPSTOP.Why(EQUIPSTOPKIND.Equipment).Length > 0 &&
                EQUIPSTOP.Why(EQUIPSTOPKIND.Unknown).Length > 0);
        }

        // --- sizes ---------------------------------------------------
        {
            // Everything is in feet, Revit's internal unit
            const double mm = 1.0 / 304.8;

            var small = new EQUIPSIZE
            { Round = false, Width = 400 * mm, Height = 200 * mm };

            var same = new EQUIPSIZE
            { Round = false, Width = 400 * mm, Height = 200 * mm };

            var bigger = new EQUIPSIZE
            { Round = false, Width = 500 * mm, Height = 200 * mm };

            var round = new EQUIPSIZE { Round = true, Diameter = 400 * mm };

            Check("the same size is the same size", small.Same(same));

            Check("a different width is a different size",
                !small.Same(bigger));

            Check("round is never the same as rectangular",
                !round.Same(small) && !small.Same(round));

            // A duct size is a round number of millimetres; anything
            // finer is noise out of the unit conversion
            var hair = new EQUIPSIZE
            {
                Round = false,
                Width = 400 * mm + 1e-6,
                Height = 200 * mm - 1e-6
            };

            Check("a thousandth of a millimetre is not a resize",
                small.Same(hair));

            var halfMm = new EQUIPSIZE
            { Round = false, Width = 401 * mm, Height = 200 * mm };

            Check("a whole millimetre IS a resize", !small.Same(halfMm));

            Check("an unknown size is known to be unknown",
                !new EQUIPSIZE().Known && small.Known && round.Known);

            Check("a size reads the way a duct is spoken about",
                small.ToString() == "400 x 200" &&
                round.ToString() == "400 dia" &&
                new EQUIPSIZE().ToString() == "(unknown)");

            Check("nothing is the same as nothing it cannot measure",
                !small.Same(null));
        }

        // --- moving one end of a duct --------------------------------
        //
        // The rule that was wrong. Every step of a real equipment change
        // succeeded and the whole transaction was thrown out at the
        // commit with "The duct/pipe has been modified to be in the
        // opposite direction causing the connections to be invalid",
        // because the new line was built far-end-first and so ran
        // backwards. A line is (start, finish) and must stay that way.
        {
            // A duct from x=0 to x=10. Its start is the end being moved.
            Check("the end nearest the start IS the start",
                EQUIPLINE.MovingIsStart(0.2, 9.8));

            // The same duct, but it is the finish that is moving
            Check("the end nearest the finish is NOT the start",
                !EQUIPLINE.MovingIsStart(9.8, 0.2));

            // Exactly in the middle cannot happen on a real duct, but
            // it must still answer rather than throw
            Check("a dead heat picks the start and does not throw",
                EQUIPLINE.MovingIsStart(5.0, 5.0));

            // What the caller does with it, written out, because the
            // answer alone is not the thing that was broken
            string[] a = Rebuilt(true, "start", "finish", "moved");
            string[] b = Rebuilt(false, "start", "finish", "moved");

            Check("moving the start gives (moved, finish) - not reversed",
                a[0] == "moved" && a[1] == "finish");

            Check("moving the finish gives (start, moved) - not reversed",
                b[0] == "start" && b[1] == "moved");

            Check("neither case ever puts the far end first",
                a[0] != "finish" && b[1] != "start");
        }

        Reach();
        Match();
        PipeAccessories();
        TwoSizes();
        Window();

        Console.WriteLine();
        Console.WriteLine(_failed == 0
            ? "all checks passed"
            : _failed + " check(s) FAILED");

        return _failed == 0 ? 0 : 1;
    }
}
