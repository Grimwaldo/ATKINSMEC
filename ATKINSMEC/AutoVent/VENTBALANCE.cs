using OfficeOpenXml;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace ATKINSMEC
{
    // "AIRFLOW FOR BALANCING" IS A PERCENTAGE OF THE EXHAUST (user,
    // 2026-12-08: "when user enters percentage value in that column it will
    // automatically override the fresh air value for that room and that
    // percentage value will be a percent of the exhaust air flow assigned,
    // keep in mind that this value shall not be assigned to any air
    // terminals, its just an air balancing value for the space").
    //
    // In the office's workbook the column (AL, once the Room Number column
    // is in) held an exhaust AIRFLOW: with "Over-ride ASHRAE Value?" Yes,
    // the total exhaust (AM - what AUTOVENT writes to extract terminals)
    // was the larger of it and the air changes. The office balanced fresh
    // air against exhaust by hand instead, in the alternate approach
    // (X = AL x 0.95). Every export and update now changes the room row:
    //
    //   - the fresh air used (AA - what AUTOVENT writes to fresh air
    //     terminals) is CEILING(% x the room's total exhaust, 5) when the
    //     cell holds a number above 0, whatever ASHRAE gives - else as
    //     before (Formulas). Below 100 % the room is negative, above it
    //     positive (user, 2026-12-15: "above 100% should be considered a
    //     positive pressure for the room"). A ROOM WITH NO EXHAUST keeps
    //     its own fresh air (agreed 2026-12-15 - 110 % of nothing had made
    //     an office's fresh air 0); sheets made 8-15 Dec without that test
    //     are given it by their next update (Upgrade);
    //   - the total exhaust no longer reads the cell, so the percentage
    //     never reaches a terminal; "Over-ride ASHRAE Value?" Yes still
    //     means the air changes alone;
    //   - the room cells are formatted as a percentage, so typing 90 gives
    //     90% (Format), and the unit under the heading says % (Unit).
    //
    // A cell holding an AIRFLOW from before (a row whose fresh air formula
    // did not read the cell yet) is not carried by an update - 45 L/s would
    // read as 4500 %, and the office's =AA33*0.9 would go round in a circle
    // - it goes into a note on the cell instead (VENTUPDATE.Fill).
    //
    // A room in a merged EXTRACT group: its exhaust cell is about to hold
    // the group's total, or nothing, so its fresh air reads its own exhaust
    // formula instead (OwnExhaust, from VENTROWS.MergeAir).
    //
    // THE BALANCING AIR IS THE SHEET'S ONLY (asked; the user chose "No,
    // sheet only" over writing it to the room's fresh air terminals): it is
    // the room's fresh air in the sheet - its totals, the AHU's - and NO
    // TERMINAL OR ENDCAP IS GIVEN IT. Taken off the fresh air AUTOVENT
    // reads for the room (ForTerminals, from VENTSHEET and VENTWHATIF), so
    // the run, Levels and rooms' Sheet and New values columns and a write
    // all leave it out; a merged group's total loses its rooms' parts.
    //
    // Revit-free: tests\officetest (BalancingTests).
    public static class VENTBALANCE
    {
        public class Done
        {
            // The room formulas: the fresh air reads the cell, the exhaust
            // no longer does; a fresh air formula of 8-15 Dec given the "no
            // exhaust" test
            public bool Fresh;
            public bool ExhaustFreed;
            public bool Upgraded;

            // The unit under the heading made %
            public bool Unit;

            // Airflows taken out of the column by an update, one line each
            public List<string> Moved = new List<string>();

            // The three columns' letters, for the log
            public string Balancing = string.Empty;
            public string FreshAir = string.Empty;
            public string Exhaust = string.Empty;
        }

        // One line for the export log
        public static string Said(Done done)
        {
            return "Airflow for Balancing (" + done.Balancing + ") is a % of the room's total exhaust (" +
                   done.Exhaust + "): a % typed there makes the room's fresh air (" + done.FreshAir +
                   ") that much, rounded up to 5 L/s - not in a room with no exhaust. The exhaust does not read it, so no terminal is given it.";
        }

        public const string Format = "0%";

        // All three columns found, and three different ones
        public static bool Ready(VENTSHEET.SheetLayout layout)
        {
            return layout != null &&
                   layout.BalancingCol > 0 && layout.FreshAirCol > 0 && layout.ExhaustAirCol > 0 &&
                   layout.BalancingCol != layout.FreshAirCol &&
                   layout.BalancingCol != layout.ExhaustAirCol &&
                   layout.FreshAirCol != layout.ExhaustAirCol;
        }

        // ==================================================
        // The room row's formulas
        // ==================================================

        // On the room template's formulas (R1C1, by column), before any row
        // is written. Made once: a formula that reads the cell already is
        // left as it is.
        public static Done Formulas(VENTSHEET.SheetLayout layout, string[] formulasR1C1)
        {
            var done = new Done();

            if (Ready(layout))
            {
                done.Balancing = ExcelCellAddress.GetColumnLetter(layout.BalancingCol);
                done.FreshAir = ExcelCellAddress.GetColumnLetter(layout.FreshAirCol);
                done.Exhaust = ExcelCellAddress.GetColumnLetter(layout.ExhaustAirCol);
            }

            if (!Ready(layout) || formulasR1C1 == null ||
                Math.Max(layout.BalancingCol, Math.Max(layout.FreshAirCol, layout.ExhaustAirCol)) >= formulasR1C1.Length)
                return done;

            // The balancing cell is typed room by room: a formula in the
            // template would be given to every room
            formulasR1C1[layout.BalancingCol] = null;

            // The exhaust: every reading of the cell is "" - then the tests
            // that reading makes are worked out (Simplify)
            string exhaust = formulasR1C1[layout.ExhaustAirCol];

            if (!string.IsNullOrEmpty(exhaust))
            {
                string rel = Ref(layout.BalancingCol - layout.ExhaustAirCol);
                string abs = "RC" + layout.BalancingCol;

                string without = Replace(R1C1, exhaust, r => r == rel || r == abs, "\"\"");

                if (without != exhaust)
                {
                    formulasR1C1[layout.ExhaustAirCol] = Simplify(without);
                    done.ExhaustFreed = true;
                }
            }

            // The fresh air: the percentage first - where the room has an
            // exhaust - the sheet's own formula after it
            string fresh = formulasR1C1[layout.FreshAirCol];

            if (!string.IsNullOrEmpty(fresh))
            {
                string upgraded = Upgrade(layout, fresh);

                if (upgraded != fresh)
                {
                    formulasR1C1[layout.FreshAirCol] = upgraded;
                    done.Upgraded = true;
                }
                else if (!Reads(layout, fresh))
                {
                    formulasR1C1[layout.FreshAirCol] = Taken(layout) + fresh.TrimStart('=', '+') + ")";
                    done.Fresh = true;
                }
            }

            return done;
        }

        // SUM, not N: EPPlus, which works out a sheet never opened in Excel,
        // makes N() of an empty cell #VALUE!
        private static string PercentRef(VENTSHEET.SheetLayout layout)
        {
            return "SUM(" + Ref(layout.BalancingCol - layout.FreshAirCol) + ")";
        }

        private static string ExhaustRef(VENTSHEET.SheetLayout layout)
        {
            return "SUM(" + Ref(layout.ExhaustAirCol - layout.FreshAirCol) + ")";
        }

        // The start of the fresh air formula: the % of the exhaust, when
        // there is a % and an exhaust
        private static string Taken(VENTSHEET.SheetLayout layout)
        {
            string pct = PercentRef(layout), ex = ExhaustRef(layout);

            return "IF(AND(" + pct + ">0," + ex + ">0),CEILING(" + pct + "*" + ex + ",5),";
        }

        // ...as made 8-15 Dec 2026: no test of the exhaust, so 110 % of none
        // was a fresh air of 0
        private static string TakenBefore(VENTSHEET.SheetLayout layout)
        {
            string pct = PercentRef(layout), ex = ExhaustRef(layout);

            return "IF(" + pct + ">0,CEILING(" + pct + "*" + ex + ",5),";
        }

        // A fresh air formula (R1C1) of 8-15 Dec given the exhaust test; any
        // other as it is
        public static string Upgrade(VENTSHEET.SheetLayout layout, string freshR1C1)
        {
            if (!Ready(layout) || string.IsNullOrEmpty(freshR1C1))
                return freshR1C1;

            string before = TakenBefore(layout);
            string formula = freshR1C1.TrimStart('=', '+');

            return formula.StartsWith(before, StringComparison.OrdinalIgnoreCase)
                ? Taken(layout) + formula.Substring(before.Length)
                : freshR1C1;
        }

        // Whether a fresh air formula (R1C1, on its own row) takes the
        // percentage - a row made since 2026-12-08, with the exhaust test or
        // without it
        public static bool Reads(VENTSHEET.SheetLayout layout, string freshR1C1)
        {
            if (!Ready(layout) || string.IsNullOrEmpty(freshR1C1))
                return false;

            string pct = PercentRef(layout);

            return freshR1C1.IndexOf("IF(" + pct + ">0,", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   freshR1C1.IndexOf("IF(AND(" + pct + ">0,", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // The rows written: their balancing cells a percentage
        public static void Percent(ExcelWorksheet ws, VENTSHEET.SheetLayout layout, IEnumerable<int> rows)
        {
            if (!Ready(layout))
                return;

            foreach (int row in rows)
            {
                try
                {
                    ws.Cells[row, layout.BalancingCol].Style.Numberformat.Format = Format;
                }
                catch
                {
                    // the look only - the formula reads the number either way
                }
            }
        }

        // The unit under the heading - "l/s" in the office's sheet - says %
        public static void Unit(ExcelWorksheet ws, VENTSHEET.SheetLayout layout, Done done)
        {
            if (!Ready(layout))
                return;

            for (int r = layout.HeaderEndRow; r > layout.HeaderRow; r--)
            {
                ExcelRange cell = ws.Cells[r, layout.BalancingCol];
                string text = cell.Text.Trim();

                if (text == "%")
                    return;

                if (Regex.IsMatch(text, @"^(l/s|lps|cfm|m3/h|m³/h)$", RegexOptions.IgnoreCase))
                {
                    cell.Value = "%";
                    done.Unit = true;
                    return;
                }

                if (text.Length > 0 || ws.MergedCells[r, layout.BalancingCol] != null)
                    return;
            }
        }

        // ==================================================
        // Off the terminals
        // ==================================================

        // The fresh air a row's terminals are given: its fresh air cell
        // (fresh) less the balancing air in it. A merged group's total, on
        // its first row, less each of its rooms' parts; its other rows, as
        // they are (nothing).
        public static double ForTerminals(ExcelWorksheet ws, VENTSHEET.SheetLayout layout, int row, double fresh)
        {
            if (!Ready(layout) || row <= 0 || ws == null)
                return fresh;

            string merged = ws.MergedCells[row, layout.FreshAirCol];
            ExcelAddress group = string.IsNullOrEmpty(merged) ? null : new ExcelAddress(merged);

            if (group != null && group.Start.Row == group.End.Row)
                group = null;

            if (group != null && group.Start.Row != row)
                return fresh;

            double off = 0;

            try
            {
                if (group == null)
                {
                    // On its own: all of it, when its formula takes the % -
                    // and it has an exhaust to take it of (none: its own
                    // fresh air, the terminals')
                    if (Percent(ws, layout, row) > 0 && Reads(layout, ws.Cells[row, layout.FreshAirCol].FormulaR1C1) &&
                        OwnExhaustAir(ws, layout, row) > 0)
                        off = fresh;
                }
                else
                {
                    string total = ws.Cells[row, layout.FreshAirCol].Formula ?? string.Empty;
                    string column = ExcelCellAddress.GetColumnLetter(layout.BalancingCol);

                    for (int r = group.Start.Row; r <= group.End.Row; r++)
                    {
                        double pct = Percent(ws, layout, r);

                        // Only a room whose part of the total takes its %
                        if (pct <= 0 || total.IndexOf("SUM(" + column + r.ToString(CultureInfo.InvariantCulture) + ")",
                                                      StringComparison.OrdinalIgnoreCase) < 0)
                            continue;

                        off += Ceiling5(pct * OwnExhaustAir(ws, layout, r));
                    }
                }
            }
            catch
            {
                // as the sheet has it, then
                off = 0;
            }

            return Math.Max(0, fresh - Math.Min(off, Math.Max(0, fresh)));
        }

        // The % in a row's balancing cell: a number above 0, else 0
        public static double Percent(ExcelWorksheet ws, VENTSHEET.SheetLayout layout, int row)
        {
            object value = ws.Cells[row, layout.BalancingCol].Value;
            double pct;

            return value != null && !(value is string) && !(value is ExcelErrorValue) &&
                   double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float,
                                   CultureInfo.InvariantCulture, out pct) && pct > 0 && !double.IsInfinity(pct)
                ? pct
                : 0;
        }

        // A room's own exhaust: its cell, unless the cell holds a merged
        // group's total or nothing - then the sheet's room formula worked
        // out on its row
        private static double OwnExhaustAir(ExcelWorksheet ws, VENTSHEET.SheetLayout layout, int row)
        {
            string merged = ws.MergedCells[row, layout.ExhaustAirCol];
            var group = string.IsNullOrEmpty(merged) ? null : new ExcelAddress(merged);

            if (group == null || group.Start.Row == group.End.Row)
                return Number(ws.Cells[row, layout.ExhaustAirCol].Value);

            // Its own part of the group's total, where that is MergeAir's; else
            // the sheet's room formula
            Total total = TotalOf(ws.Cells[group.Start.Row, layout.ExhaustAirCol].Formula, group.Start.Row, group.End.Row);
            string part = total == null ? null : total.PartOf(row);

            if (part != null)
                return Number(ws.Calculate("N(" + part + ")"));

            string formula = RoomExhaust(ws, layout);

            if (formula == null)
                return 0;

            string a1 = OfficeOpenXml.Core.R1C1Translator.FromR1C1Formula(formula, row, layout.ExhaustAirCol, false);

            return Number(ws.Calculate("N(" + a1 + ")"));
        }

        // The room rows' own exhaust formula (R1C1): the commonest on a row
        // on its own whose fresh air takes the %
        private static string RoomExhaust(ExcelWorksheet ws, VENTSHEET.SheetLayout layout)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            int last = ws.Dimension == null ? 0 : ws.Dimension.End.Row;

            for (int r = layout.FirstDataRow; r <= last; r++)
            {
                if (ws.MergedCells[r, layout.ExhaustAirCol] != null ||
                    string.IsNullOrEmpty(ws.Cells[r, layout.ExhaustAirCol].Formula) ||
                    !Reads(layout, ws.Cells[r, layout.FreshAirCol].FormulaR1C1))
                    continue;

                string f = ws.Cells[r, layout.ExhaustAirCol].FormulaR1C1;
                int n;
                counts.TryGetValue(f, out n);
                counts[f] = n + 1;
            }

            return counts.Count == 0 ? null : counts.OrderByDescending(c => c.Value).First().Key;
        }

        private static double Number(object value)
        {
            double number;

            return value != null && !(value is ExcelErrorValue) &&
                   double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float,
                                   CultureInfo.InvariantCulture, out number) && !double.IsNaN(number)
                ? number
                : 0;
        }

        // The sheet's CEILING(x, 5) - x first cut to 9 places, as Excel
        // works to 15 figures and 0.9 x 50 is not 45 in a double
        private static double Ceiling5(double x)
        {
            return x <= 0 ? 0 : Math.Ceiling(Math.Round(x, 9) / 5) * 5;
        }

        // ==================================================
        // A merged group's total, room by room
        // ==================================================
        //
        // A MERGED GROUP'S TOTAL AS VENTROWS.MergeAir WRITES IT - each room's
        // own formula, or number, added through N(), "" while every part is
        // "" - taken apart, so a % typed in Levels and rooms on a room of a
        // sheet made before 2026-12-08 (its parts not reading the % yet) can
        // be read through its own part, as an export would make it (user,
        // 2026-12-24: KIFAF 9's merged rooms, "1. yes").

        public sealed class Total
        {
            // IF(<parts joined>="","",<sum>) - else the sum alone (MergeAir,
            // past 8000 characters)
            public bool Blank;

            // Each part, in order, and the row of the group it reads - 0 for
            // a number, or a part reading more than one row of the group
            public List<KeyValuePair<int, string>> Parts = new List<KeyValuePair<int, string>>();

            // As MergeAir writes it
            public string Formula()
            {
                string sum = string.Join("+", Parts.Select(p => "N(" + p.Value + ")"));

                if (!Blank)
                    return sum;

                string blank = "IF(" + string.Join("&", Parts.Select(p => "(" + p.Value + ")")) + "=\"\",\"\"," + sum + ")";

                return blank.Length <= 8000 ? blank : sum;
            }

            // A row's own part; null when it has none
            public string PartOf(int row)
            {
                foreach (KeyValuePair<int, string> part in Parts)
                {
                    if (part.Key == row)
                        return part.Value;
                }

                return null;
            }
        }

        // The total on a group's first cell (A1, rows top to bottom) taken
        // apart; null for any formula MergeAir did not write - a total typed,
        // or one made by hand
        public static Total TotalOf(string formulaA1, int top, int bottom)
        {
            string f = (formulaA1 ?? string.Empty).Trim().TrimStart('=');

            if (f.Length == 0)
                return null;

            var total = new Total();

            string sum = f;
            string joined = null;

            if (f.StartsWith("IF(", StringComparison.OrdinalIgnoreCase))
            {
                int close;
                List<string> args = Args(f, 2, out close);

                if (args == null || close != f.Length - 1 || args.Count != 3 || args[1] != "\"\"" ||
                    !args[0].EndsWith("=\"\"", StringComparison.Ordinal))
                    return null;

                joined = args[0].Substring(0, args[0].Length - 3);
                sum = args[2];
                total.Blank = true;
            }

            List<string> terms = Terms(sum);

            if (terms == null || terms.Count == 0)
                return null;

            var parts = new List<string>();

            foreach (string term in terms)
            {
                if (!term.StartsWith("N(", StringComparison.OrdinalIgnoreCase))
                    return null;

                int close;
                List<string> args = Args(term, 1, out close);

                if (args == null || close != term.Length - 1 || args.Count != 1 || args[0].Length == 0)
                    return null;

                parts.Add(args[0]);
            }

            if (joined != null && joined != string.Join("&", parts.Select(p => "(" + p + ")")))
                return null;

            // Each part's row: the one row of the group it reads
            var rows = parts.Select(p => RowRead(p, top, bottom)).ToList();

            for (int i = 0; i < parts.Count; i++)
            {
                int row = rows[i];

                // Two parts on one row: neither is that row's
                if (row > 0 && rows.Count(r => r == row) > 1)
                    row = 0;

                total.Parts.Add(new KeyValuePair<int, string>(row, parts[i]));
            }

            return total;
        }

        // The one row between top and bottom a formula's cells are on; 0
        // for none, or more than one
        private static int RowRead(string formulaA1, int top, int bottom)
        {
            var rows = new HashSet<int>();

            foreach (Match m in A1.Matches(formulaA1))
            {
                if (m.Groups["str"].Success || m.Groups["sheet"].Success)
                    continue;

                foreach (Match cell in Regex.Matches(m.Groups["ref"].Value, @"\$?[A-Za-z]{1,3}\$?(\d+)"))
                {
                    int row;

                    if (int.TryParse(cell.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out row) &&
                        row >= top && row <= bottom)
                        rows.Add(row);
                }
            }

            return rows.Count == 1 ? rows.First() : 0;
        }

        // A sum's terms, split where a + stands outside any brackets and
        // text; null if the brackets do not close
        private static List<string> Terms(string f)
        {
            var terms = new List<string>();
            int depth = 0;
            int start = 0;
            bool inString = false;

            for (int i = 0; i < f.Length; i++)
            {
                char ch = f[i];

                if (inString)
                {
                    if (ch == '"')
                    {
                        if (i + 1 < f.Length && f[i + 1] == '"')
                            i++;
                        else
                            inString = false;
                    }

                    continue;
                }

                switch (ch)
                {
                    case '"':
                        inString = true;
                        break;

                    case '(':
                    case '{':
                        depth++;
                        break;

                    case ')':
                    case '}':
                        depth--;

                        if (depth < 0)
                            return null;

                        break;

                    case '+':
                        if (depth == 0)
                        {
                            terms.Add(f.Substring(start, i - start));
                            start = i + 1;
                        }

                        break;
                }
            }

            if (depth != 0 || inString)
                return null;

            terms.Add(f.Substring(start));

            return terms;
        }

        // A room's part of a FRESH AIR total, with a % typed: the % of its
        // exhaust first - where it has one - its own part after it, as
        // Formulas makes a room's fresh air; and where its exhaust cell holds
        // its extract group's total, its own exhaust (ownExhaust) in place of
        // the cell, as OwnExhaust makes it. A part reading the % already, as
        // it is; null when its exhaust is a group's and its own is not known.
        public static string FreshPart(VENTSHEET.SheetLayout layout, int row, string partA1, string ownExhaust, bool exhaustMerged)
        {
            if (!Ready(layout) || string.IsNullOrEmpty(partA1))
                return partA1;

            string pct = "SUM(" + ExcelCellAddress.GetColumnLetter(layout.BalancingCol) + row.ToString(CultureInfo.InvariantCulture) + ")";

            if (partA1.IndexOf("IF(AND(" + pct + ">0,", StringComparison.OrdinalIgnoreCase) >= 0 ||
                partA1.IndexOf("IF(" + pct + ">0,", StringComparison.OrdinalIgnoreCase) >= 0)
                return partA1;

            if (exhaustMerged && ownExhaust == null)
                return null;

            string ex = "SUM(" + ExcelCellAddress.GetColumnLetter(layout.ExhaustAirCol) + row.ToString(CultureInfo.InvariantCulture) + ")";

            // As Taken, on the room's own row
            string made = "IF(AND(" + pct + ">0," + ex + ">0),CEILING(" + pct + "*" + ex + ",5)," + partA1.TrimStart('=', '+') + ")";

            if (exhaustMerged)
                made = Replace(A1, made, r => Is(r, row, layout.ExhaustAirCol), "N(" + ownExhaust + ")");

            return made;
        }

        // A room's part of an EXTRACT total, with a % typed: no reading of
        // the % - as Formulas frees the exhaust
        public static string ExhaustPart(VENTSHEET.SheetLayout layout, int row, string partA1)
        {
            if (!Ready(layout) || string.IsNullOrEmpty(partA1))
                return partA1;

            string without = Replace(A1, partA1, r => Is(r, row, layout.BalancingCol), "\"\"");

            return without == partA1 ? partA1 : Simplify(without);
        }

        // ...and a fresh air formula (A1) on its own row whose exhaust cell
        // holds its extract group's total: the room's own exhaust in place of
        // the cell, as OwnExhaust makes it
        public static string WithOwnExhaust(VENTSHEET.SheetLayout layout, int row, string formulaA1, string ownExhaust)
        {
            if (!Ready(layout) || string.IsNullOrEmpty(formulaA1) || ownExhaust == null)
                return formulaA1;

            return Replace(A1, formulaA1, r => Is(r, row, layout.ExhaustAirCol), "N(" + ownExhaust + ")");
        }

        // ==================================================
        // A merged extract group
        // ==================================================

        // The room's exhaust cell is about to hold its group's total, or
        // nothing: its fresh air reads the room's own exhaust instead - the
        // cell's formula, or number, where it read the cell. Before
        // VENTROWS.MergeAir takes any sum.
        public static void OwnExhaust(ExcelWorksheet ws, VENTSHEET.SheetLayout layout, int row)
        {
            if (!Ready(layout))
                return;

            ExcelRange fresh = ws.Cells[row, layout.FreshAirCol];
            ExcelRange exhaust = ws.Cells[row, layout.ExhaustAirCol];

            string formula = fresh.Formula;

            if (string.IsNullOrEmpty(formula))
                return;

            string own;
            double number;

            // N(): SUM("") of a formula's "" is #VALUE! - of a cell's, 0
            if (!string.IsNullOrEmpty(exhaust.Formula))
                own = "N(" + exhaust.Formula.TrimStart('=') + ")";
            else if (exhaust.Value != null &&
                     double.TryParse(Convert.ToString(exhaust.Value, CultureInfo.InvariantCulture),
                                     NumberStyles.Float, CultureInfo.InvariantCulture, out number))
                own = number.ToString("R", CultureInfo.InvariantCulture);
            else
                own = "0";

            string with = Replace(A1, formula, r => Is(r, row, layout.ExhaustAirCol), own);

            if (with != formula)
                fresh.Formula = with;
        }

        // ==================================================
        // Formula text
        // ==================================================

        // A cell on the same row, offset columns away, as R1C1 writes it
        public static string Ref(int offset)
        {
            return offset == 0 ? "RC" : "RC[" + offset.ToString(CultureInfo.InvariantCulture) + "]";
        }

        // As VENTOFFICE.Refs reads them: string literals and other sheets'
        // cells skipped, a range never taken apart
        private const string Sheet = @"(?:'(?:[^']|'')+'|[A-Za-z_][\w.]*)!";
        private const string R1C1Cell = @"R(?:\[-?\d+\]|\d+)?C(?:\[-?\d+\]|\d+)?";
        private const string A1Cell = @"\$?[A-Za-z]{1,3}\$?\d+";

        private static readonly Regex R1C1 = new Regex(
            "(?<str>\"(?:[^\"]|\"\")*\")" +
            "|(?<sheet>" + Sheet + ")(?<ref>" + R1C1Cell + "(?::" + R1C1Cell + ")?)" +
            @"|(?<![\w.$\]])(?<ref>" + R1C1Cell + "(?::" + R1C1Cell + @")?)(?![\w(\[!])");

        private static readonly Regex A1 = new Regex(
            "(?<str>\"(?:[^\"]|\"\")*\")" +
            "|(?<sheet>" + Sheet + ")(?<ref>" + A1Cell + "(?::" + A1Cell + ")?)" +
            @"|(?<![\w.$])(?<ref>" + A1Cell + "(?::" + A1Cell + @")?)(?![\w(!])");

        private static string Replace(Regex cells, string formula, Func<string, bool> isIt, string with)
        {
            return cells.Replace(formula, m =>
                m.Groups["str"].Success || m.Groups["sheet"].Success || !isIt(m.Groups["ref"].Value)
                    ? m.Value
                    : with);
        }

        // An A1 reference to exactly this cell, $ or not
        private static bool Is(string reference, int row, int col)
        {
            Match m = Regex.Match(reference, @"^\$?([A-Za-z]{1,3})\$?(\d+)$");

            if (!m.Success)
                return false;

            int c = 0;

            foreach (char ch in m.Groups[1].Value.ToUpperInvariant())
                c = c * 26 + (ch - 'A' + 1);

            return c == col && m.Groups[2].Value == row.ToString(CultureInfo.InvariantCulture);
        }

        // ""="" worked out where a cell's reading was taken away: IF(""="",
        // a, b) is a, IF(""<>"", a, b) is b, and AND drops a ""="" - so the
        // office's exhaust total reads as it would have been written
        // without the cell
        public static string Simplify(string formula)
        {
            for (int guard = 0; guard < 100; guard++)
            {
                string next = SimplifyOnce(formula);

                if (next == formula)
                    break;

                formula = next;
            }

            return formula;
        }

        private const string Always = "\"\"=\"\"";
        private const string Never = "\"\"<>\"\"";

        private static string SimplifyOnce(string f)
        {
            bool inString = false;

            for (int i = 0; i < f.Length; i++)
            {
                char ch = f[i];

                if (inString)
                {
                    if (ch == '"')
                    {
                        if (i + 1 < f.Length && f[i + 1] == '"')
                            i++;
                        else
                            inString = false;
                    }

                    continue;
                }

                if (ch == '"')
                {
                    inString = true;
                    continue;
                }

                if (ch != '(')
                    continue;

                int s = i;

                while (s > 0 && (char.IsLetterOrDigit(f[s - 1]) || f[s - 1] == '.' || f[s - 1] == '_'))
                    s--;

                string name = f.Substring(s, i - s).ToUpperInvariant();

                if (name != "IF" && name != "AND")
                    continue;

                int close;
                List<string> args = Args(f, i, out close);

                if (args == null)
                    return f;

                if (name == "IF" && args.Count >= 2)
                {
                    string test = args[0].Trim();

                    string kept = test == Always ? args[1]
                                : test == Never ? (args.Count > 2 ? args[2] : "FALSE")
                                : null;

                    if (kept != null)
                        return f.Substring(0, s) + kept + f.Substring(close + 1);
                }

                if (name == "AND")
                {
                    List<string> left = args.Where(a => a.Trim() != Always).ToList();

                    if (left.Count > 0 && left.Count < args.Count)
                        return f.Substring(0, i + 1) + string.Join(",", left) + f.Substring(close);
                }
            }

            return f;
        }

        // The arguments of the call whose "(" is at open, and where it
        // closes; null if it never does
        private static List<string> Args(string f, int open, out int close)
        {
            var args = new List<string>();
            int depth = 0;
            int start = open + 1;
            bool inString = false;

            close = -1;

            for (int i = open; i < f.Length; i++)
            {
                char ch = f[i];

                if (inString)
                {
                    if (ch == '"')
                    {
                        if (i + 1 < f.Length && f[i + 1] == '"')
                            i++;
                        else
                            inString = false;
                    }

                    continue;
                }

                switch (ch)
                {
                    case '"':
                        inString = true;
                        break;

                    case '(':
                    case '{':
                        depth++;
                        break;

                    case ')':
                    case '}':
                        depth--;

                        if (depth == 0)
                        {
                            args.Add(f.Substring(start, i - start));
                            close = i;
                            return args;
                        }

                        break;

                    case ',':
                        if (depth == 1)
                        {
                            args.Add(f.Substring(start, i - start));
                            start = i + 1;
                        }

                        break;
                }
            }

            return null;
        }
    }
}
