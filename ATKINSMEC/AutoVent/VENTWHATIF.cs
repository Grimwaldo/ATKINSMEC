using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using OfficeOpenXml;

namespace ATKINSMEC
{
    // THE SHEET'S OWN FORMULAS OVER LEVELS AND ROOMS' OCCUPANCY (user,
    // 2026-10-26: "select the occupancy of the space just like the excel
    // sheet ... put the new values that are about to be changed in another
    // columns called 'new values'"; asked, chose the sheet's own formulas).
    //
    // A COPY of the imported workbook, held in memory - read from the file
    // once and NEVER written back. A room's two categories, nature of use,
    // occupants and units go into its row of the copy, the row is worked
    // out again by EPPlus, and its air and the rest of the calculation are
    // read back. A row with no choice reads as the sheet has it (taken when
    // the copy is opened), so an untouched room's new values ARE the
    // sheet's - whatever EPPlus would make of a formula Excel saved.
    //
    // What an update would calculate with: "Dwelling Unit" and the
    // apartment kitchen mended in the copy (VENTOCCUPANCY.DwellingCheck,
    // KitchenCheck), as an export mends them in the sheet.
    //
    // Revit-free; tests\officetest (WhatIfTests).
    public sealed class VENTWHATIF : IDisposable
    {
        private readonly ExcelPackage _package;
        private readonly ExcelWorksheet _ws;
        private readonly int _lastCol;

        public VENTSHEET.SheetLayout Layout { get; private set; }

        // The sheet's other columns, as it heads them (ReadColumns)
        public List<VENTFLOWS.CalcColumn> Columns { get; private set; }

        // Each row as the sheet has it - what a row with no choice reads as
        private readonly Dictionary<int, VENTFLOWS.Calc> _asSheet = new Dictionary<int, VENTFLOWS.Calc>();

        // An input cell as the sheet had it (formula, value), kept before
        // its first change - put back when the choice goes
        private readonly Dictionary<long, KeyValuePair<string, object>> _original = new Dictionary<long, KeyValuePair<string, object>>();

        // What is in the copy now, by row
        private readonly Dictionary<int, VENTARRANGE.RoomOccupancy> _applied = new Dictionary<int, VENTARRANGE.RoomOccupancy>();

        public static VENTWHATIF Open(string path, string sheetName, out string trouble)
        {
            trouble = null;

            try
            {
                return new VENTWHATIF(path, sheetName);
            }
            catch (Exception ex)
            {
                trouble = ex.Message;
                return null;
            }
        }

        private VENTWHATIF(string path, string sheetName)
        {
            ExcelPackage.License.SetNonCommercialPersonal("Mohamad Hamza");

            // The bytes, not the file: nothing here can write to it, and a
            // workbook open in Excel is still read
            byte[] bytes;

            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var memory = new MemoryStream())
            {
                stream.CopyTo(memory);
                bytes = memory.ToArray();
            }

            _package = new ExcelPackage(new MemoryStream(bytes));

            _ws = string.IsNullOrEmpty(sheetName) ? null : _package.Workbook.Worksheets[sheetName];

            if (_ws == null)
                throw new Exception("The workbook has no worksheet named \"" + sheetName + "\".");

            if (_ws.Dimension == null)
                throw new Exception("Worksheet \"" + sheetName + "\" is empty.");

            Layout = VENTSHEET.DetectLayout(_ws);

            _lastCol = _ws.Dimension.End.Column;
            int lastRow = _ws.Dimension.End.Row;

            // AUTOVENT's own export, never saved by Excel: no results to read
            // (as VENTSHEET reads it)
            if (VENTSHEET.NoResults(_ws, Layout, lastRow))
                Calculate(option => _package.Workbook.Calculate(option));

            Columns = ReadColumns();

            for (int r = Layout.FirstDataRow; r <= lastRow; r++)
                _asSheet[r] = Read(r);

            Mend(lastRow);
        }

        public void Dispose()
        {
            _package.Dispose();
        }

        // ==================================================
        // The columns
        // ==================================================

        // EVERY OTHER COLUMN OF THE SHEET: after the Space block, up to the
        // last headed one - not those shown already (number, area, the
        // inputs, the two airflows), not a hidden one, not the model ID.
        // Typed and empty ones too (user, 2026-12-14: "i cant see the
        // airflow for balancing column in the levels and rooms window, also
        // many columns from excel sheet are missing") - from 2026-10-28 only
        // those a formula worked out had been shown: height, bedrooms, air
        // changes, over-ride, balancing and remarks were left out.
        private List<VENTFLOWS.CalcColumn> ReadColumns()
        {
            var columns = new List<VENTFLOWS.CalcColumn>();

            bool made;
            int keyCol = VENTUPDATE.KeyColumn(_ws, Layout, false, out made);

            var shown = new HashSet<int>
            {
                Layout.RoomNumberCol, Layout.AreaCol, Layout.FreshCategoryCol, Layout.ExhaustCategoryCol,
                Layout.UseCol, Layout.OccupantsCol, Layout.UnitsCol, Layout.FreshAirCol, Layout.ExhaustAirCol, keyCol
            };

            for (int c = Math.Max(Layout.SpaceEndCol, Layout.SpaceNameCol) + 1; c <= _lastCol; c++)
            {
                if (shown.Contains(c) || _ws.Column(c).Hidden)
                    continue;

                List<string> parts = HeadingOf(c);

                if (parts.Count == 0)
                    continue;

                string units = parts.LastOrDefault(IsUnit) ?? string.Empty;
                string label = LabelOf(parts);

                string letter = ExcelCellAddress.GetColumnLetter(c);

                columns.Add(new VENTFLOWS.CalcColumn
                {
                    Col = c,
                    Letter = letter,
                    Label = label ?? letter,
                    Units = units,
                    Heading = string.Join(" / ", parts)
                });
            }

            return columns;
        }

        // What a column is called: its own heading - the lowest part that is
        // not a unit, a sign-off or a formula written out ("Rp x N1 + Ra x
        // A"); a formula in brackets after a name left off
        private static string LabelOf(List<string> parts)
        {
            List<string> names = parts.Where(p => !IsUnit(p) && !IsNoise(p))
                                      .Select(p => Regex.Replace(p, @"\s*\[[^\]]*\]", string.Empty).Trim())
                                      .Where(p => p.Length > 0)
                                      .ToList();

            return names.LastOrDefault(p => !IsFormula(p)) ?? names.OrderByDescending(p => p.Length).FirstOrDefault();
        }

        private static bool IsFormula(string part)
        {
            return part.Contains("+") || part.Contains("=") || Regex.IsMatch(part, @"\s[x×*]\s", RegexOptions.IgnoreCase);
        }

        // A column's heading, cell by cell down the header rows
        private List<string> HeadingOf(int col)
        {
            var parts = new List<string>();

            for (int r = Layout.HeaderRow; r <= Layout.HeaderEndRow; r++)
            {
                string text = Regex.Replace(_ws.Cells[r, col].Text ?? string.Empty, @"\s+", " ").Trim();

                if (text.Length > 0)
                    parts.Add(text);
            }

            return parts;
        }

        // l/s, L/s*person, l/s.m², #, No., %
        private static bool IsUnit(string part)
        {
            string p = part.Trim();

            return p.Length <= 14 &&
                   (p.IndexOf("/s", StringComparison.OrdinalIgnoreCase) >= 0 || p == "#" || p == "%" ||
                    p.Equals("No.", StringComparison.OrdinalIgnoreCase) || p.Contains("m²") || p.Contains("m2"));
        }

        // The office's sign-off cells among the headings: a date, initials,
        // "Calc. by", "Checked by"
        private static bool IsNoise(string part)
        {
            string p = part.Trim();

            return Regex.IsMatch(p, @"^\d{1,2}[-/ ][A-Za-z]{3,9}[-/ ]\d{2,4}$") ||
                   Regex.IsMatch(p, @"^\d{1,2}/\d{1,2}/\d{2,4}$") ||
                   Regex.IsMatch(p, @"^[A-Z]{2,4}(/[A-Z]{2,4})*$") ||
                   Regex.IsMatch(p, @"^(date|date of issue|calc\.? by|checked by|default values)$", RegexOptions.IgnoreCase);
        }

        // ==================================================
        // The lists a cell offers
        // ==================================================

        public List<string> FreshChoices(int row)
        {
            return VENTOCCUPANCY.Choices(_ws, Layout.FreshCategoryCol, row, false);
        }

        public List<string> ExhaustChoices(int row)
        {
            return VENTOCCUPANCY.Choices(_ws, Layout.ExhaustCategoryCol, row, true);
        }

        // The Table 6-4 categories the sheet multiplies by "No. of Units"
        // (VENTOCCUPANCY.PerUnit: lower case, one space, plain dashes)
        public HashSet<string> PerUnit()
        {
            return VENTOCCUPANCY.PerUnit(_package.Workbook);
        }

        public List<string> UseChoices(int row)
        {
            return Layout.UseCol <= 0 ? null : VENTOCCUPANCY.ListAt(_ws, Layout.UseCol, row) ?? VENTOCCUPANCY.Uses(_package.Workbook);
        }

        // ==================================================
        // Working it out
        // ==================================================

        // THE CHOICES, BY ROW, AS THEY STAND NOW: what changed since the last
        // call goes into the copy and those rows are worked out again. Every
        // row back: a row with a choice - and the first row of a merge it is
        // in, which holds the merge's air - as worked out; the rest as the
        // sheet has them.
        public Dictionary<int, VENTFLOWS.Calc> Apply(IDictionary<int, VENTARRANGE.RoomOccupancy> wanted)
        {
            wanted = wanted ?? new Dictionary<int, VENTARRANGE.RoomOccupancy>();

            var dirty = new List<int>();

            foreach (int row in _applied.Keys.Union(wanted.Keys).ToList())
            {
                VENTARRANGE.RoomOccupancy now;
                VENTARRANGE.RoomOccupancy next;

                _applied.TryGetValue(row, out now);
                wanted.TryGetValue(row, out next);

                if (next != null && next.IsEmpty)
                    next = null;

                if (Same(now, next))
                    continue;

                Put(row, next);

                if (next == null)
                    _applied.Remove(row);
                else
                    _applied[row] = next.Copy();

                dirty.Add(row);
            }

            // The merged groups those rows are in, made again (a % typed)
            Totals(dirty);

            var tops = new HashSet<int>();

            foreach (int row in _applied.Keys)
            {
                foreach (int col in new[] { Layout.FreshAirCol, Layout.ExhaustAirCol })
                {
                    int top = TopOf(row, col);

                    if (top > 0 && top != row)
                        tops.Add(top);
                }
            }

            if (dirty.Count > 0)
            {
                Calculate(option =>
                {
                    foreach (int row in dirty)
                        _ws.Cells[row, 1, row, _lastCol].Calculate(option);

                    foreach (int row in dirty)
                    {
                        foreach (int col in new[] { Layout.FreshAirCol, Layout.ExhaustAirCol })
                        {
                            int top = TopOf(row, col);

                            if (top > 0 && top != row)
                                _ws.Cells[top, col].Calculate(option);
                        }
                    }
                });
            }

            var result = new Dictionary<int, VENTFLOWS.Calc>();

            foreach (KeyValuePair<int, VENTFLOWS.Calc> row in _asSheet)
            {
                if (_applied.ContainsKey(row.Key))
                {
                    VENTFLOWS.Calc live = Read(row.Key);
                    live.SheetCells = new Dictionary<int, string>(row.Value.Cells);

                    result[row.Key] = live;
                }
                else if (tops.Contains(row.Key))
                {
                    // Its own calculation as the sheet has it; the merge's air
                    // as worked out
                    VENTFLOWS.Calc live = Read(row.Key);
                    VENTFLOWS.Calc kept = row.Value.Copy();

                    kept.Air = live.Air;
                    kept.Balancing = live.Balancing;
                    kept.FreshError = live.FreshError;
                    kept.ExtractError = live.ExtractError;

                    result[row.Key] = kept;
                }
                else
                {
                    result[row.Key] = row.Value;
                }
            }

            return result;
        }

        // A cell's merge's first row, when it runs down more than one; 0 else
        private int TopOf(int row, int col)
        {
            if (col <= 0)
                return 0;

            string merged = _ws.MergedCells[row, col];

            if (string.IsNullOrEmpty(merged))
                return 0;

            var address = new ExcelAddress(merged);

            return address.Start.Row == address.End.Row ? 0 : address.Start.Row;
        }

        private static bool Same(VENTARRANGE.RoomOccupancy a, VENTARRANGE.RoomOccupancy b)
        {
            if (a == null || b == null)
                return a == null && b == null;

            return a.FreshCategory == b.FreshCategory && a.ExhaustCategory == b.ExhaustCategory && a.Use == b.Use &&
                   Same(a.Occupants, b.Occupants) && Same(a.Units, b.Units) && Same(a.Balancing, b.Balancing);
        }

        private static bool Same(double? a, double? b)
        {
            if (!a.HasValue || !b.HasValue)
                return a.HasValue == b.HasValue;

            return (double.IsNaN(a.Value) && double.IsNaN(b.Value)) || a.Value == b.Value;
        }

        // One row's inputs: each as chosen, or as the sheet had it
        private void Put(int row, VENTARRANGE.RoomOccupancy chosen)
        {
            PutText(row, Layout.FreshCategoryCol, chosen == null ? null : chosen.FreshCategory);
            PutText(row, Layout.ExhaustCategoryCol, chosen == null ? null : chosen.ExhaustCategory);
            PutText(row, Layout.UseCol, chosen == null ? null : chosen.Use);
            PutNumber(row, Layout.OccupantsCol, chosen == null ? null : chosen.Occupants);
            PutNumber(row, Layout.UnitsCol, chosen == null ? null : chosen.Units);
            PutBalancing(row, chosen == null ? null : chosen.Balancing);
        }

        // THE BALANCING % TYPED IN LEVELS AND ROOMS: into the row's cell, as
        // a percentage - and, where the row's fresh air does not take the %
        // yet (the office's own sheet, or one AUTOVENT made before
        // 2026-12-08), its fresh air and exhaust made as an export makes
        // them (VENTBALANCE.Formulas), so the new values are what that
        // export would work out. A cell holding a merged group's total, or
        // nothing, is left to Totals, which makes the total again from each
        // room's own part; a fresh air of its own whose exhaust cell is a
        // group's reads the room's part of that group (OwnExhaust). None
        // chosen: the cells as the sheet had them.
        private void PutBalancing(int row, double? fraction)
        {
            if (!VENTBALANCE.Ready(Layout))
                return;

            int fresh = Layout.FreshAirCol, exhaust = Layout.ExhaustAirCol, balancing = Layout.BalancingCol;

            if (!fraction.HasValue)
            {
                Restore(row, balancing);
                Restore(row, fresh);
                Restore(row, exhaust);
                RestoreFormat(row, balancing);
                return;
            }

            Write(row, balancing, double.IsNaN(fraction.Value) ? 0d : fraction.Value);
            Format(row, balancing, VENTBALANCE.Format);

            // A cell holding a merged group's total (or nothing) is the
            // group's: Totals makes it
            bool freshMerged = TopOf(row, fresh) > 0, exhaustMerged = TopOf(row, exhaust) > 0;

            if (freshMerged && exhaustMerged)
                return;

            try
            {
                var formulas = new string[_lastCol + 1];

                foreach (int col in new[] { fresh, exhaust })
                {
                    if (!(col == fresh ? freshMerged : exhaustMerged) && !string.IsNullOrEmpty(_ws.Cells[row, col].Formula))
                        formulas[col] = _ws.Cells[row, col].FormulaR1C1;
                }

                var before = (string[])formulas.Clone();

                VENTBALANCE.Formulas(Layout, formulas);

                // Its own fresh air, its exhaust a group's: the fresh air reads
                // its own part of that group - not known, the cell as it was
                string own = null;

                if (exhaustMerged && formulas[fresh] != before[fresh] && (own = OwnExhaust(row)) == null)
                    formulas[fresh] = before[fresh];

                foreach (int col in new[] { fresh, exhaust })
                {
                    if (formulas[col] != before[col] && !string.IsNullOrEmpty(formulas[col]))
                        WriteFormula(row, col, formulas[col]);
                }

                if (own != null && formulas[fresh] != before[fresh])
                {
                    ExcelRange cell = _ws.Cells[row, fresh];
                    cell.Formula = VENTBALANCE.WithOwnExhaust(Layout, row, cell.Formula, own);
                }
            }
            catch
            {
                // the row's own formulas, then
            }
        }

        // ==================================================
        // Merged groups
        // ==================================================

        // EVERY MERGED GROUP A CHANGED ROW IS IN, EITHER SIDE: its total made
        // again from the sheet's own (VENTBALANCE.Total), each room with a %
        // typed read through its own part, as an export makes it - a sheet
        // made before 2026-12-08 has parts that do not read the % (user,
        // 2026-12-24: KIFAF 9, exported 27 Oct, had 26 merged rooms whose %
        // changed nothing). No room with a %: the sheet's total. A total
        // MergeAir did not write stays as it is.
        private void Totals(IEnumerable<int> rows)
        {
            if (!VENTBALANCE.Ready(Layout))
                return;

            var done = new HashSet<string>(StringComparer.Ordinal);

            foreach (int row in rows)
            {
                foreach (int col in new[] { Layout.FreshAirCol, Layout.ExhaustAirCol })
                {
                    int top = TopOf(row, col);

                    if (top <= 0 || !done.Add(col + ":" + top))
                        continue;

                    try
                    {
                        Total(top, BottomOf(row, col), col);
                    }
                    catch
                    {
                        // the sheet's total, then
                    }
                }
            }
        }

        private void Total(int top, int bottom, int col)
        {
            bool fresh = col == Layout.FreshAirCol;

            VENTBALANCE.Total total = VENTBALANCE.TotalOf(SheetFormula(top, col), top, bottom);

            if (total == null)
                return;

            bool changed = false;

            for (int i = 0; i < total.Parts.Count; i++)
            {
                int row = total.Parts[i].Key;

                if (row <= 0 || !Typed(row))
                    continue;

                string part = total.Parts[i].Value;

                string made = fresh
                    ? VENTBALANCE.FreshPart(Layout, row, part, OwnExhaust(row), TopOf(row, Layout.ExhaustAirCol) > 0)
                    : VENTBALANCE.ExhaustPart(Layout, row, part);

                if (made == null || made == part)
                    continue;

                total.Parts[i] = new KeyValuePair<int, string>(row, made);
                changed = true;
            }

            if (!changed)
            {
                Restore(top, col);
                return;
            }

            ExcelRange cell = _ws.Cells[top, col];

            long at = Address(top, col);

            if (!_original.ContainsKey(at))
                _original[at] = new KeyValuePair<string, object>(cell.Formula, cell.Value);

            cell.Formula = total.Formula();
        }

        // A room with a % typed here
        private bool Typed(int row)
        {
            VENTARRANGE.RoomOccupancy chosen;

            return _applied.TryGetValue(row, out chosen) && chosen != null && chosen.Balancing.HasValue;
        }

        // A ROOM'S OWN EXHAUST where its cell is part of an extract group: its
        // part of the sheet's total, freed of the % (VENTBALANCE.ExhaustPart);
        // "0" for a room with no part; null when the total is not MergeAir's
        private string OwnExhaust(int row)
        {
            int col = Layout.ExhaustAirCol;
            int top = TopOf(row, col);

            if (top <= 0)
                return null;

            VENTBALANCE.Total total = VENTBALANCE.TotalOf(SheetFormula(top, col), top, BottomOf(row, col));

            if (total == null)
                return null;

            string part = total.PartOf(row);

            if (part == null)
                return total.Parts.Any(p => p.Key == 0 && !IsNumber(p.Value)) ? null : "0";

            return VENTBALANCE.ExhaustPart(Layout, row, part);
        }

        private static bool IsNumber(string text)
        {
            double number;

            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number);
        }

        // A cell's formula as the sheet had it (A1), before any choice here
        private string SheetFormula(int row, int col)
        {
            KeyValuePair<string, object> was;

            return _original.TryGetValue(Address(row, col), out was) ? was.Key : _ws.Cells[row, col].Formula;
        }

        // A cell's merge's last row
        private int BottomOf(int row, int col)
        {
            string merged = _ws.MergedCells[row, col];

            return string.IsNullOrEmpty(merged) ? row : new ExcelAddress(merged).End.Row;
        }

        private void PutText(int row, int col, string text)
        {
            if (col <= 0)
                return;

            if (text == null)
                Restore(row, col);
            else
                Write(row, col, text.Trim().Length == 0 ? null : (object)text.Trim());
        }

        private void PutNumber(int row, int col, double? value)
        {
            if (col <= 0)
                return;

            if (!value.HasValue)
                Restore(row, col);
            else
                Write(row, col, double.IsNaN(value.Value) ? null : (object)value.Value);
        }

        private long Address(int row, int col)
        {
            return (long)row * 100000 + col;
        }

        private void Write(int row, int col, object value)
        {
            ExcelRange cell = _ws.Cells[row, col];

            long at = Address(row, col);

            if (!_original.ContainsKey(at))
                _original[at] = new KeyValuePair<string, object>(cell.Formula, cell.Value);

            if (!string.IsNullOrEmpty(cell.Formula))
                cell.Formula = null;

            cell.Value = value;
        }

        // A formula (R1C1) in place of the cell's - the cell as it was kept
        // first, as Write keeps it
        private void WriteFormula(int row, int col, string formulaR1C1)
        {
            ExcelRange cell = _ws.Cells[row, col];

            long at = Address(row, col);

            if (!_original.ContainsKey(at))
                _original[at] = new KeyValuePair<string, object>(cell.Formula, cell.Value);

            cell.FormulaR1C1 = formulaR1C1;
        }

        // A cell's number format, the sheet's kept before its first change
        private readonly Dictionary<long, string> _format = new Dictionary<long, string>();

        private void Format(int row, int col, string format)
        {
            ExcelRange cell = _ws.Cells[row, col];

            long at = Address(row, col);

            try
            {
                if (!_format.ContainsKey(at))
                    _format[at] = cell.Style.Numberformat.Format;

                cell.Style.Numberformat.Format = format;
            }
            catch
            {
                // the look only
            }
        }

        private void RestoreFormat(int row, int col)
        {
            string was;

            if (!_format.TryGetValue(Address(row, col), out was))
                return;

            try
            {
                _ws.Cells[row, col].Style.Numberformat.Format = was;
            }
            catch
            {
            }
        }

        private void Restore(int row, int col)
        {
            KeyValuePair<string, object> was;

            if (!_original.TryGetValue(Address(row, col), out was))
                return;

            ExcelRange cell = _ws.Cells[row, col];

            if (!string.IsNullOrEmpty(was.Key))
            {
                cell.Formula = was.Key;
            }
            else
            {
                cell.Formula = null;
                cell.Value = was.Value;
            }
        }

        // A calculation - again with circular references allowed, when it
        // stopped on one
        private static void Calculate(Action<OfficeOpenXml.FormulaParsing.ExcelCalculationOption> calculate)
        {
            try
            {
                calculate(new OfficeOpenXml.FormulaParsing.ExcelCalculationOption());
                return;
            }
            catch
            {
            }

            try
            {
                calculate(new OfficeOpenXml.FormulaParsing.ExcelCalculationOption { AllowCircularReferences = true });
            }
            catch
            {
                // what could be worked out stands; the rest reads as it was
            }
        }

        // A row as the copy has it now
        private VENTFLOWS.Calc Read(int row)
        {
            var calc = new VENTFLOWS.Calc();

            string error;

            // Less any balancing air - the sheet's only (VENTBALANCE)
            double whole = Number(row, Layout.FreshAirCol, out error);

            calc.Air.Fresh = VENTBALANCE.ForTerminals(_ws, Layout, row, whole);
            calc.Balancing = Math.Max(0, whole - calc.Air.Fresh);
            calc.FreshError = error;

            calc.Air.Extract = Number(row, Layout.ExhaustAirCol, out error);
            calc.ExtractError = error;

            foreach (VENTFLOWS.CalcColumn column in Columns)
                calc.Cells[column.Col] = (_ws.Cells[row, column.Col].Text ?? string.Empty).Trim();

            return calc;
        }

        // A final airflow as the sheet's are read (VENTSHEET): blank or not a
        // number, 0 - and an error said
        private double Number(int row, int col, out string error)
        {
            error = null;

            if (col <= 0)
                return 0;

            object raw = _ws.Cells[row, col].Value;

            if (raw == null)
                return 0;

            if (raw is ExcelErrorValue)
            {
                error = raw.ToString();
                return 0;
            }

            double value;

            return double.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Float,
                                   CultureInfo.InvariantCulture, out value) && !double.IsNaN(value)
                ? value
                : 0;
        }

        // "Dwelling Unit" and the apartment kitchen mended in every room row
        // of the copy, as an export mends the sheet's room row
        private void Mend(int lastRow)
        {
            try
            {
                for (int r = Layout.FirstDataRow; r <= lastRow; r++)
                {
                    var formulas = new string[_lastCol + 1];
                    bool any = false;

                    for (int c = 1; c <= _lastCol; c++)
                    {
                        if (string.IsNullOrEmpty(_ws.Cells[r, c].Formula))
                            continue;

                        formulas[c] = _ws.Cells[r, c].FormulaR1C1;
                        any = true;
                    }

                    if (!any)
                        continue;

                    var before = (string[])formulas.Clone();

                    VENTOCCUPANCY.DwellingCheck(_package.Workbook, formulas);
                    VENTOCCUPANCY.KitchenCheck(_package.Workbook, formulas);

                    for (int c = 1; c <= _lastCol; c++)
                    {
                        if (formulas[c] != before[c])
                            _ws.Cells[r, c].FormulaR1C1 = formulas[c];
                    }
                }
            }
            catch
            {
                // the sheet's formulas as they are, then
            }
        }
    }
}
