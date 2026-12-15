using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace ATKINSMEC
{
    public partial class SPRINKLERForm : System.Windows.Forms.Form
    {
        private readonly Document _doc;

        private List<SPRINKLERPLAN.RoomPlan> _plans =
            new List<SPRINKLERPLAN.RoomPlan>();

        private List<FamilySymbol> _symbols = new List<FamilySymbol>();

        private bool _loading;

        private readonly SPRINKLEREVENT _handler;
        private readonly Autodesk.Revit.UI.ExternalEvent _event;

        public SPRINKLERForm(
            Document doc,
            SPRINKLEREVENT handler,
            Autodesk.Revit.UI.ExternalEvent externalEvent)
        {
            InitializeComponent();

            FORMSIZE.Remember(this);

            _doc = doc;
            _handler = handler;
            _event = externalEvent;

            this.Text = "SPRINKLERS - " + doc.Title;

            // READ HERE, inside the command's API context. Load would
            // happen to work too - WinForms raises it inside Show() - but
            // that is an accident of timing, not a promise.
            // ONE ROW PER LINKED MODEL, not per placement (user,
            // 2026-12-15) - SPRINKLERUNCHECK.Models
            _models = SPRINKLERUNCHECK.Models(
                RVTLINKSELECTION.GetLinks(doc)
                    .Select(l => new KeyValuePair<long, string>(l.Id, l.Name)));

            _symbols = SPRINKLERPLAN.GetSprinklerSymbols(doc);

            // The rooms to list unchecked - electrical, IDF (user,
            // 2026-12-15); a file on this PC, not the model
            _rules = SPRINKLERUNCHECK.Load();

            // The words naming the interior (ID) models, AUTOVENT's
            // "IND, ID" by default; a file on this PC
            _interiorKeyword = SPRINKLERID.LoadKeyword();

            // Sidewall heads: the chosen family type's settings come with
            // its choice (cmbSideFamily); the ceilings' on this PC
            SPRINKLERSIDEWALL.Current = new SPRINKLERSIDEWALL.Settings();
            SPRINKLERSIDEWALL.CombustibleCeiling = SPRINKLERSIDEWALL.LoadCombustible();

            // What the window says about each family, read now - the
            // family list and the Place confirmation used to ask the
            // FamilySymbol from their own handlers
            foreach (FamilySymbol symbol in _symbols)
            {
                _facts.Add(new SymbolFacts
                {
                    Label = symbol.FamilyName + " : " + symbol.Name,
                    Placement = SPRINKLERPLAN.PlacementDescription(symbol),
                    NeedsHost = SPRINKLERPLAN.NeedsHost(symbol)
                });
            }
        }

        // One per _symbols entry, in the same order
        private class SymbolFacts
        {
            public string Label;
            public string Placement;
            public bool NeedsHost;
        }

        private readonly List<SymbolFacts> _facts = new List<SymbolFacts>();

        // The model the window was opened on, for SPRINKLEREVENT's reads
        public Document Document
        {
            get { return _doc; }
        }

        // The linked models, each with every placement of it
        private readonly List<SPRINKLERUNCHECK.LinkModel> _models;

        // The room rules: listed unchecked, or with sidewall heads (Room rules...)
        private List<SPRINKLERUNCHECK.Rule> _rules;

        // The interior (ID) models' keyword (txtInterior); blank = none
        private string _interiorKeyword;

        // THE HEAD COLUMN'S CHOICES (SPRINKLERSIDEWALL; the sidewall
        // proposal, agreed 2026-12-15), in this order
        private static readonly string[] HeadNames = { "Pendent", "Sidewall", "Sidewall, other wall" };

        // The sidewall family being put back as last chosen, not chosen
        private bool _choosingSide;

        // EACH LINK'S ROOM LEVELS, read once through the external event
        // (SPRINKLEREVENT.ReadLevels) - never from the window's own
        // handlers, which are outside any API context. Keyed by placement;
        // a model is read on its first placement only, the level names
        // being its own document's.
        private readonly Dictionary<long, List<string>> _levelsOf =
            new Dictionary<long, List<string>>();

        private const string ReadingLevels = "Reading the link's floors...";

        // SPRINKLEREVENT's answer, on Revit's thread - the window's too
        public void ReportLevels(Dictionary<long, List<string>> read)
        {
            foreach (KeyValuePair<long, List<string>> link in read)
                _levelsOf[link.Key] = link.Value ?? new List<string>();

            if (lblSourceInfo.Text == ReadingLevels)
                lblSourceInfo.Text = string.Empty;

            RefreshLevels();
        }

        private void SPRINKLERForm_FormClosed(
            object sender,
            FormClosedEventArgs e)
        {
            SPRINKLERCommand.Form = null;
        }

        // ==================================================
        // Called back from the external event
        // ==================================================

        public void ReportRooms(
            List<SPRINKLERPLAN.RoomPlan> plans,
            SPRINKLERROOMS.Result found)
        {
            _plans = plans ?? new List<SPRINKLERPLAN.RoomPlan>();

            ShowFound(found);

            // The rooms a room rule makes sidewall
            foreach (SPRINKLERPLAN.RoomPlan plan in _plans)
            {
                if (SideRuleOf(plan) == null)
                    continue;

                plan.Sidewall = true;
                Recalculate(plan);
            }

            FillGrid();

            btnPlace.Enabled = _plans.Count > 0 && _symbols.Count > 0;
            btnLoadRooms.Enabled = true;
            this.Cursor = Cursors.Default;

            int unrecognised = _plans.Count(p => !p.HazardRecognised);
            int ruled = _plans.Count(p => RuleOf(p) != null);

            lblSourceInfo.Text =
                $"{_plans.Count} room(s) listed." +
                (unrecognised > 0
                    ? Environment.NewLine +
                      $"{unrecognised} name(s) not recognised - " +
                      "check their hazard."
                    : string.Empty) +
                (ruled > 0
                    ? Environment.NewLine +
                      $"{ruled} unchecked by the rules."
                    : string.Empty);
        }

        public void ReportPlaced(int placed, int hosted, int failed, string note)
        {
            this.Cursor = Cursors.Default;
            btnPlace.Enabled = true;
            MessageBox.Show(
                $"Placed {placed} sprinkler(s)" +
                (hosted > 0 ? $", {hosted} hosted on a ceiling." : ".") +
                (failed > 0
                    ? Environment.NewLine +
                      $"{failed} could not be placed."
                    : string.Empty) +
                (string.IsNullOrEmpty(note)
                    ? string.Empty
                    : Environment.NewLine + Environment.NewLine + note),
                "SPRINKLERS");
        }

        public void ReportError(string message)
        {
            this.Cursor = Cursors.Default;
            btnLoadRooms.Enabled = true;
            btnPlace.Enabled = _plans.Count > 0 && _symbols.Count > 0;

            MessageBox.Show(message, "SPRINKLERS");
        }

        private void SPRINKLERForm_Load(object sender, EventArgs e)
        {
            foreach (SPRINKLERUNCHECK.LinkModel model in _models)
                clbLinks.Items.Add(model);

            // Raises TextChanged, which shows the ID models found
            txtInterior.Text = _interiorKeyword;
            ShowInterior();

            foreach (SPRINKLERRULES.HazardRule rule in SPRINKLERRULES.Rules)
            {
                colHazard.Items.Add(rule.Name);
                cmbSetAll.Items.Add(rule.Name);
            }

            cmbSetAll.SelectedIndex = 0;

            foreach (SymbolFacts facts in _facts)
            {
                cmbFamily.Items.Add(facts.Label);
                cmbSideFamily.Items.Add(facts.Label);
            }

            foreach (string head in HeadNames)
            {
                colHead.Items.Add(head);
                cmbHeadSel.Items.Add(head);
            }

            cmbHeadSel.SelectedIndex = 1;

            // The sidewall family last chosen, else the first one named so,
            // else none until one is picked
            string sideFamily = SPRINKLERSIDEWALL.LoadFamily();

            int side = _facts.FindIndex(f => string.Equals(f.Label, sideFamily, StringComparison.OrdinalIgnoreCase));

            if (side < 0)
                side = _facts.FindIndex(f => LooksSidewall(f.Label));

            _choosingSide = true;
            cmbSideFamily.SelectedIndex = side;
            _choosingSide = false;

            ChooseSideFamily();

            cmbHosting.Items.Add("Automatic (from the family)");
            cmbHosting.Items.Add("Host on the ceiling face");
            cmbHosting.Items.Add("Do not host");
            cmbHosting.SelectedIndex = 0;

            if (_symbols.Count > 0)
            {
                cmbFamily.SelectedIndex = 0;
            }
            else
            {
                MessageBox.Show(
                    "This model has no sprinkler families loaded, so nothing " +
                    "can be placed.\r\n\r\nLoad a pendent concealed sprinkler " +
                    "family first; the layout can still be reviewed.",
                    "SPRINKLERS");
            }

            UpdateMode();
        }

        private int Col(string name)
        {
            return dgvRooms.Columns[name].Index;
        }

        // ==================================================
        // Which rooms take part
        // ==================================================

        private bool IsChecked(DataGridViewRow row)
        {
            object value = row.Cells[Col("colUse")].Value;

            return value != null && Convert.ToBoolean(value);
        }

        private List<SPRINKLERPLAN.RoomPlan> CheckedPlans()
        {
            var plans = new List<SPRINKLERPLAN.RoomPlan>();

            foreach (DataGridViewRow row in dgvRooms.Rows)
            {
                var plan = row.Tag as SPRINKLERPLAN.RoomPlan;

                if (plan != null && IsChecked(row))
                    plans.Add(plan);
            }

            return plans;
        }

        private void SetAllChecked(bool value)
        {
            _loading = true;

            foreach (DataGridViewRow row in dgvRooms.Rows)
                row.Cells[Col("colUse")].Value = value;

            _loading = false;

            UpdateTotals();
        }

        private void btnAllRooms_Click(object sender, EventArgs e)
        {
            SetAllChecked(true);
        }

        private void btnNoRooms_Click(object sender, EventArgs e)
        {
            SetAllChecked(false);
        }

        // Rows highlighted in the grid, however they were selected
        private List<DataGridViewRow> SelectedRows()
        {
            var rows = new List<DataGridViewRow>();

            foreach (DataGridViewRow row in dgvRooms.SelectedRows)
                rows.Add(row);

            // Selecting single cells still counts as picking their rows
            if (rows.Count == 0)
            {
                foreach (DataGridViewCell cell in dgvRooms.SelectedCells)
                {
                    if (!rows.Contains(cell.OwningRow))
                        rows.Add(cell.OwningRow);
                }
            }

            return rows;
        }

        private List<SPRINKLERPLAN.RoomPlan> SelectedPlans()
        {
            var plans = new List<SPRINKLERPLAN.RoomPlan>();

            foreach (DataGridViewRow row in SelectedRows())
            {
                var plan = row.Tag as SPRINKLERPLAN.RoomPlan;

                if (plan != null && !plans.Contains(plan))
                    plans.Add(plan);
            }

            return plans;
        }

        private void SetSelectedChecked(bool value)
        {
            List<DataGridViewRow> rows = SelectedRows();

            if (rows.Count == 0)
            {
                MessageBox.Show(
                    "Select the rows first - click a row, then shift-click " +
                    "or ctrl-click to add more.",
                    "SPRINKLERS");

                return;
            }

            _loading = true;

            foreach (DataGridViewRow row in rows)
                row.Cells[Col("colUse")].Value = value;

            _loading = false;

            UpdateTotals();
        }

        private void btnCheckSel_Click(object sender, EventArgs e)
        {
            SetSelectedChecked(true);
        }

        private void btnUncheckSel_Click(object sender, EventArgs e)
        {
            SetSelectedChecked(false);
        }

        private void dgvRooms_SelectionChanged(object sender, EventArgs e)
        {
            UpdateSetAllLabel();
        }

        // Says plainly what the hazard Apply button will act on
        private void UpdateSetAllLabel()
        {
            int selected = SelectedRows().Count;

            lblSetAll.Text = selected > 0
                ? $"Apply to {selected} selected:"
                : "Apply to checked rooms:";

            lblHeadSel.Text = selected > 0
                ? $"Head of {selected} selected:"
                : "Head of selected:";
        }

        private void cmbFamily_SelectedIndexChanged(object sender, EventArgs e)
        {
            UpdatePlacementInfo();
        }

        private void UpdatePlacementInfo()
        {
            if (cmbFamily.SelectedIndex < 0 ||
                cmbFamily.SelectedIndex >= _symbols.Count)
            {
                lblPlacementInfo.Text = string.Empty;
                return;
            }

            SymbolFacts facts = _facts[cmbFamily.SelectedIndex];

            string text = "This family is " + facts.Placement + ".";

            if (facts.NeedsHost)
                text += " It will not place without a ceiling.";

            lblPlacementInfo.Text = text;
        }

        private SPRINKLERPLAN.Hosting SelectedHosting()
        {
            switch (cmbHosting.SelectedIndex)
            {
                case 1: return SPRINKLERPLAN.Hosting.CeilingFace;
                case 2: return SPRINKLERPLAN.Hosting.NonHosted;
                default: return SPRINKLERPLAN.Hosting.Automatic;
            }
        }

        // ==================================================
        // Source selection
        // ==================================================

        private void clbLinks_ItemCheck(object sender, ItemCheckEventArgs e)
        {
            this.BeginInvoke(new Action(RefreshLevels));
        }

        private List<SPRINKLERUNCHECK.LinkModel> CheckedModels()
        {
            return clbLinks.CheckedItems
                .OfType<SPRINKLERUNCHECK.LinkModel>()
                .ToList();
        }

        // EVERY PLACEMENT of the ticked models: listing and placing still
        // work link instance by link instance
        private List<long> CheckedLinkIds()
        {
            return CheckedModels()
                .SelectMany(m => m.Ids)
                .Distinct()
                .ToList();
        }

        // The ticked links' floors that have rooms, from what was read.
        // A link not read yet is asked for, and the list is rebuilt when
        // its floors arrive (ReportLevels). One placement a model: its
        // floors are its document's, the same in every placement.
        private void RefreshLevels()
        {
            List<long> ids = CheckedModels()
                .Where(m => m.Ids.Count > 0)
                .Select(m => m.Ids[0])
                .ToList();

            List<long> missing = ids.Where(id => !_levelsOf.ContainsKey(id)).ToList();

            if (missing.Count > 0)
            {
                lblSourceInfo.Text = ReadingLevels;

                _handler.ReadLevels(missing);
                _event.Raise();

                return;
            }

            clbLevels.Items.Clear();

            // The same list one read of all of them gives: each floor
            // once, sorted by name
            foreach (string level in ids
                         .SelectMany(id => _levelsOf[id])
                         .Distinct(StringComparer.OrdinalIgnoreCase)
                         .OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                clbLevels.Items.Add(level, true);
            }
        }

        private HashSet<string> CheckedLevels()
        {
            var levels =
                new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (object item in clbLevels.CheckedItems)
                levels.Add(Convert.ToString(item).Trim());

            return levels;
        }

        // ==================================================
        // Listing the rooms
        // ==================================================

        private void btnLoadRooms_Click(object sender, EventArgs e)
        {
            List<long> ids = CheckedLinkIds();

            if (ids.Count == 0)
            {
                MessageBox.Show(
                    "Check the linked architectural model first.",
                    "SPRINKLERS");

                return;
            }

            HashSet<string> levels = CheckedLevels();

            if (levels.Count == 0)
            {
                MessageBox.Show(
                    "Check at least one floor.",
                    "SPRINKLERS");

                return;
            }

            this.Cursor = Cursors.WaitCursor;
            btnLoadRooms.Enabled = false;
            lblSourceInfo.Text = "Reading rooms...";

            SPRINKLERRULES.WallClearanceMm = WallClearance();

            _handler.Action = SPRINKLEREVENT.Request.ListRooms;
            _handler.LinkIds = ids;
            _handler.Levels = levels;
            _handler.FallbackCeilingM = FallbackCeiling();
            _handler.InteriorKeyword = _interiorKeyword;

            SPRINKLERID.SaveKeyword(_interiorKeyword);

            _event.Raise();
        }

        // ==================================================
        // Interior (ID) models
        // ==================================================

        private void txtInterior_TextChanged(object sender, EventArgs e)
        {
            _interiorKeyword = txtInterior.Text.Trim();
            ShowInterior();
        }

        private void txtInterior_Leave(object sender, EventArgs e)
        {
            SPRINKLERID.SaveKeyword(_interiorKeyword);
        }

        // Which linked models the keyword names as interior (ID) models
        private void ShowInterior()
        {
            lblInterior.ForeColor = System.Drawing.SystemColors.ControlText;

            if (SPRINKLERID.Off(_interiorKeyword))
            {
                lblInterior.Text = "None - rooms listed as each model has them.";
                return;
            }

            List<string> named = _models
                .Where(m => SPRINKLERID.IsInterior(m.Name, _interiorKeyword))
                .Select(m => m.Name)
                .ToList();

            lblInterior.Text = named.Count == 0
                ? "No linked model is named so."
                : "ID: " + string.Join(", ", named) +
                  " - their rooms replace the ARCH rooms they stand in.";
        }

        // After a listing: what the ID rooms did (the details are in
        // ATKINSMEC_sprinklers_log.txt)
        private void ShowFound(SPRINKLERROOMS.Result found)
        {
            if (found == null || found.InteriorModels.Count == 0)
            {
                ShowInterior();
                return;
            }

            var parts = new List<string>
            {
                found.Paired + " ID room(s) in ARCH rooms",
                found.Replaced + " ARCH room(s) replaced"
            };

            if (found.PartlyCovered > 0)
                parts.Add(found.PartlyCovered + " partly covered, kept unchecked");

            if (found.Outside > 0)
                parts.Add(found.Outside + " ID room(s) in no ARCH room");

            if (found.OtherStorey > 0)
                parts.Add(found.OtherStorey + " in an ARCH room on another floor only");

            lblInterior.Text =
                "ID: " + string.Join(", ", found.InteriorModels) + Environment.NewLine +
                string.Join("; ", parts) + ". Details: " +
                SPRINKLERROOMS.LogName;
        }

        // Brings the chosen room into view in Revit
        private void dgvRooms_CellContentClick(
            object sender,
            DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 ||
                e.ColumnIndex != dgvRooms.Columns["colShow"].Index)
                return;

            var plan = dgvRooms.Rows[e.RowIndex].Tag
                as SPRINKLERPLAN.RoomPlan;

            if (plan == null || plan.BoxMin == null)
                return;

            _handler.Action = SPRINKLEREVENT.Request.Zoom;
            _handler.BoxMin = plan.BoxMin;
            _handler.BoxMax = plan.BoxMax;
            _handler.ZoomLevelName = plan.LevelName;

            _event.Raise();
        }

        private double WallClearance()
        {
            double value;

            if (double.TryParse(
                    txtClearance.Text.Trim(),
                    NumberStyles.Any,
                    CultureInfo.InvariantCulture,
                    out value) &&
                value >= 0)
                return value;

            return 150;
        }

        private double FallbackCeiling()
        {
            double value;

            if (double.TryParse(
                    txtFallback.Text.Trim(),
                    NumberStyles.Any,
                    CultureInfo.InvariantCulture,
                    out value) &&
                value > 0)
                return value;

            return 2.7;
        }

        private void FillGrid()
        {
            FillGrid(null);
        }

        // The rule that lists this room unchecked, or null
        private SPRINKLERUNCHECK.Rule RuleOf(SPRINKLERPLAN.RoomPlan plan)
        {
            return SPRINKLERUNCHECK.RuleFor(plan.RoomName, plan.RoomNumber, _rules);
        }

        // The rooms checked now, to keep through a refill
        private HashSet<string> CheckedKeys()
        {
            return new HashSet<string>(CheckedPlans().Select(p => p.Key));
        }

        // keepChecked = the room keys to tick; null = a new listing: every
        // room but those the rules uncheck (SPRINKLERUNCHECK). A refill
        // (the hazard mode, Apply) passes the ticks as they stand - it
        // used to tick every room again, the rules' ones too.
        private void FillGrid(HashSet<string> keepChecked)
        {
            _loading = true;

            dgvRooms.Rows.Clear();

            foreach (SPRINKLERPLAN.RoomPlan plan in _plans)
            {
                SPRINKLERUNCHECK.Rule ruled = RuleOf(plan);

                // A new listing also leaves unchecked an ARCH room its ID
                // rooms cover only partly (SPRINKLERID.Covered)
                bool use = keepChecked == null
                    ? ruled == null && !plan.StartUnchecked
                    : keepChecked.Contains(plan.Key);

                int row = dgvRooms.Rows.Add(
                    use,
                    plan.LevelName,
                    plan.RoomNumber,
                    plan.RoomName,
                    plan.Inside,
                    plan.AreaM2.ToString("N1"),
                    plan.FreeAreaM2.ToString("N1"),
                    SPRINKLERRULES.RuleFor(plan.Hazard).Name,
                    HeadOf(plan),
                    plan.SprinklerCount.ToString(),
                    $"{plan.SpacingXM:N2} x {plan.SpacingYM:N2}",
                    plan.CoveragePerSprinklerM2.ToString("N1"),
                    plan.Coverage.ToString("P0"),
                    plan.CeilingHeightM.ToString("N2"),
                    plan.Note);

                dgvRooms.Rows[row].Tag = plan;

                dgvRooms.Rows[row].Cells[Col("colNote")].ToolTipText = NoteTip(plan.Note);

                dgvRooms.Rows[row].Cells[Col("colCeiling")].ToolTipText = HeightTip(plan);

                ShowRule(dgvRooms.Rows[row], ruled);

                SPRINKLERUNCHECK.Rule sided = SideRuleOf(plan);

                dgvRooms.Rows[row].Cells[Col("colHead")].ToolTipText = sided == null
                    ? string.Empty
                    : "Sidewall by the rule: " + SPRINKLERUNCHECK.Say(sided);

                if (!plan.HazardRecognised)
                {
                    dgvRooms.Rows[row].Cells[Col("colHazard")].Style.BackColor =
                        System.Drawing.Color.LightGoldenrodYellow;
                }

                if (plan.Coverage < 0.99 && plan.SprinklerCount > 0)
                {
                    dgvRooms.Rows[row].Cells[Col("colCoverage")].Style.BackColor =
                        System.Drawing.Color.MistyRose;
                }

                // Obstacles taking more than a tenth of the room shifts
                // where the heads end up, so make that visible
                if (plan.AreaM2 > 0 &&
                    plan.FreeAreaM2 < plan.AreaM2 * 0.9)
                {
                    dgvRooms.Rows[row].Cells[Col("colFree")].Style.BackColor =
                        System.Drawing.Color.MistyRose;

                    dgvRooms.Rows[row].Cells[Col("colFree")].ToolTipText =
                        $"{plan.WallObstacles} wall obstacle(s) applied";
                }
            }

            _loading = false;

            UpdateTotals();
            UpdateSetAllLabel();
        }

        // A room a rule fits: its name grey, the rule on hover over the tick
        // and the name
        private void ShowRule(DataGridViewRow row, SPRINKLERUNCHECK.Rule rule)
        {
            string tip = rule == null
                ? string.Empty
                : "Unchecked by the rule: " + SPRINKLERUNCHECK.Say(rule);

            row.Cells[Col("colUse")].ToolTipText = tip;
            row.Cells[Col("colName")].ToolTipText = tip;

            row.Cells[Col("colName")].Style.ForeColor = rule == null
                ? System.Drawing.Color.Empty
                : System.Drawing.SystemColors.GrayText;
        }

        // THE NOTES, one per line and each with what it means. The cell
        // wraps and the column takes the window's spare width, but four
        // notes and their reasons are more than any cell has room for -
        // it used to be a fixed 140 px that cut them off mid-word.
        private static string NoteTip(string note)
        {
            if (string.IsNullOrEmpty(note))
                return string.Empty;

            var lines = new List<string>();

            foreach (string part in note.Split(new[] { "; " }, StringSplitOptions.RemoveEmptyEntries))
            {
                string why =
                    part.EndsWith("pulled into the room")
                        ? "its grid point fell outside the room, or in a column or wall, so it went to the nearest clear spot of its cell"
                    : part.EndsWith("set off the wall")
                        ? "it was nearer a wall than the clearance allows, so it was moved out"
                    : part.EndsWith("added to close gaps")
                        ? "the grid left part of the room out of reach, so heads were added there"
                    : part.Contains("dropped")
                        ? "its cell had no clear spot left for it"
                    : part == "no ceiling found"
                        ? "no ceiling over this room's point in the ID or ARCH model - heads go at the fallback height below"
                    : part.StartsWith("ID rooms cover")
                        ? "the ID rooms inside it leave part of it out, so it is listed too, unchecked - check it if that part needs heads"
                    : part.StartsWith("sidewall on")
                        ? "the wall(s) needing the fewest heads with every point within the throw; \"Sidewall, other wall\" in the Head column takes the opposite one"
                    : part.EndsWith("slid off a door or window")
                        ? "its even spot along the wall was in front of a door, a window or glass, so it moved along the wall to the nearest clear spot"
                    : part.StartsWith("sidewall: the other wall")
                        ? "so the heads stay on the wall chosen first"
                    : part.StartsWith("sidewall:")
                        ? "no sidewall layout - set the Head to Pendent, or place these heads by hand"
                    : null;

                lines.Add(why == null ? part : part + " - " + why);
            }

            return string.Join(Environment.NewLine, lines);
        }

        // Where the clear height came from: floor finish to ceiling
        private static string HeightTip(SPRINKLERPLAN.RoomPlan plan)
        {
            string floor =
                plan.FloorFrom == "ID floor" ? "From the top of the ID model's floor finish"
                : plan.FloorFrom == "ARCH floor" ? "From the top of the ARCH model's floor finish"
                : "From the room's floor (no floor finish found)";

            string ceiling =
                plan.CeilingFrom == "ID ceiling" ? "to the underside of the ID model's ceiling."
                : plan.CeilingFrom == "ARCH ceiling" ? "to the underside of the ARCH model's ceiling."
                : "- no ceiling found, the fallback height.";

            return floor + " " + ceiling;
        }

        private void UpdateTotals()
        {
            List<SPRINKLERPLAN.RoomPlan> chosen = CheckedPlans();

            int heads = chosen.Sum(p => p.SprinklerCount);
            double area = chosen.Sum(p => p.AreaM2);

            int gaps = chosen.Count(
                p => p.SprinklerCount > 0 && p.Coverage < 0.99);

            int ruledOut = _plans.Count(p => RuleOf(p) != null) -
                           chosen.Count(p => RuleOf(p) != null);

            lblChecked.Text =
                $"{chosen.Count} of {_plans.Count} room(s) checked." +
                (ruledOut > 0
                    ? $"  {ruledOut} unchecked by the rules."
                    : string.Empty);

            int sideHeads = chosen.Where(p => p.Sidewall).Sum(p => p.SprinklerCount);

            lblTotals.Text =
                $"Checked: {chosen.Count} room(s), {area:N0} m2, " +
                $"{heads} sprinkler(s)" +
                (sideHeads > 0 ? $" ({sideHeads} sidewall)." : ".") +
                (gaps > 0
                    ? $"  {gaps} below 99% coverage - shown in red."
                    : string.Empty);

            btnPlace.Enabled = heads > 0 && _symbols.Count > 0;
        }

        // ==================================================
        // Hazard
        // ==================================================

        private void rdoMode_CheckedChanged(object sender, EventArgs e)
        {
            UpdateMode();
        }

        private void UpdateMode()
        {
            bool manual = rdoManual.Checked;

            colHazard.ReadOnly = !manual;
            lblSetAll.Enabled = manual;
            cmbSetAll.Enabled = manual;
            btnSetAll.Enabled = manual;

            // Grey the column out in automatic mode, so it is obvious the
            // hazard follows the room name and is not to be edited here
            colHazard.HeaderText = manual ? "Hazard" : "Hazard (auto)";

            colHazard.DisplayStyle = manual
                ? DataGridViewComboBoxDisplayStyle.ComboBox
                : DataGridViewComboBoxDisplayStyle.Nothing;

            colHazard.DefaultCellStyle.BackColor = manual
                ? System.Drawing.SystemColors.Window
                : System.Drawing.SystemColors.Control;

            colHazard.DefaultCellStyle.ForeColor = manual
                ? System.Drawing.SystemColors.ControlText
                : System.Drawing.SystemColors.GrayText;

            colHazard.ToolTipText = manual
                ? "Pick the NFPA 13 hazard for this room"
                : "Taken from the room name. Switch to \"Set manually per room\" to change it.";

            if (!manual && _plans.Count > 0)
            {
                // Back to the guess from each room's name
                foreach (SPRINKLERPLAN.RoomPlan plan in _plans)
                {
                    bool recognised;

                    plan.Hazard = SPRINKLERRULES.Guess(
                        plan.RoomName,
                        out recognised);

                    plan.HazardRecognised = recognised;

                    Recalculate(plan);
                }

                FillGrid(CheckedKeys());
            }
        }

        private void btnSetAll_Click(object sender, EventArgs e)
        {
            string name = cmbSetAll.SelectedItem as string;

            if (string.IsNullOrEmpty(name) || _plans.Count == 0)
                return;

            SPRINKLERRULES.Hazard hazard =
                SPRINKLERRULES.Rules.First(r => r.Name == name).Hazard;

            List<SPRINKLERPLAN.RoomPlan> chosen = SelectedPlans();

            if (chosen.Count == 0)
                chosen = CheckedPlans();

            if (chosen.Count == 0)
            {
                MessageBox.Show(
                    "Select some rows, or check the rooms to apply this to.",
                    "SPRINKLERS");

                return;
            }

            Cursor previous = this.Cursor;
            this.Cursor = Cursors.WaitCursor;

            try
            {
                HashSet<string> ticked = CheckedKeys();

                foreach (SPRINKLERPLAN.RoomPlan plan in chosen)
                {
                    plan.Hazard = hazard;
                    plan.HazardRecognised = true;

                    Recalculate(plan);
                }

                // The ticks as they were - applying a hazard to the
                // selected rows used to uncheck every other room
                FillGrid(ticked);
            }
            finally
            {
                this.Cursor = previous;
            }
        }

        // Commit a combo box change as soon as it is picked
        private void dgvRooms_CurrentCellDirtyStateChanged(
            object sender,
            EventArgs e)
        {
            if (dgvRooms.IsCurrentCellDirty)
                dgvRooms.CommitEdit(DataGridViewDataErrorContexts.Commit);
        }

        private void dgvRooms_CellValueChanged(
            object sender,
            DataGridViewCellEventArgs e)
        {
            if (_loading || e.RowIndex < 0)
                return;

            if (e.ColumnIndex == Col("colUse"))
            {
                UpdateTotals();
                return;
            }

            var plan = dgvRooms.Rows[e.RowIndex].Tag
                as SPRINKLERPLAN.RoomPlan;

            if (plan == null)
                return;

            DataGridViewRow row = dgvRooms.Rows[e.RowIndex];

            if (e.ColumnIndex == Col("colHead"))
            {
                SetHead(plan, Convert.ToString(row.Cells[Col("colHead")].Value));
                Recalculate(plan);
                RefreshRow(row, plan);
                UpdateTotals();
                return;
            }

            if (e.ColumnIndex != Col("colHazard"))
                return;

            string name = Convert.ToString(
                row.Cells[Col("colHazard")].Value);

            SPRINKLERRULES.HazardRule rule =
                SPRINKLERRULES.Rules.FirstOrDefault(r => r.Name == name);

            if (rule == null)
                return;

            plan.Hazard = rule.Hazard;
            plan.HazardRecognised = true;

            Recalculate(plan);

            RefreshRow(row, plan);

            row.Cells[Col("colHazard")].Style.BackColor = System.Drawing.Color.Empty;

            UpdateTotals();
        }

        // A row's layout columns, after its room was worked out again
        private void RefreshRow(DataGridViewRow row, SPRINKLERPLAN.RoomPlan plan)
        {
            _loading = true;

            row.Cells[Col("colCount")].Value = plan.SprinklerCount.ToString();
            row.Cells[Col("colSpacing")].Value = $"{plan.SpacingXM:N2} x {plan.SpacingYM:N2}";
            row.Cells[Col("colPerHead")].Value = plan.CoveragePerSprinklerM2.ToString("N1");
            row.Cells[Col("colCoverage")].Value = plan.Coverage.ToString("P0");
            row.Cells[Col("colFree")].Value = plan.FreeAreaM2.ToString("N1");
            row.Cells[Col("colNote")].Value = plan.Note;
            row.Cells[Col("colNote")].ToolTipText = NoteTip(plan.Note);
            row.Cells[Col("colHead")].Value = HeadOf(plan);

            row.Cells[Col("colCoverage")].Style.BackColor =
                plan.Coverage < 0.99 && plan.SprinklerCount > 0
                    ? System.Drawing.Color.MistyRose
                    : System.Drawing.Color.Empty;

            _loading = false;
        }

        // ==================================================
        // Head: pendent or sidewall
        // ==================================================

        private static string HeadOf(SPRINKLERPLAN.RoomPlan plan)
        {
            return HeadNames[!plan.Sidewall ? 0 : plan.OtherWall ? 2 : 1];
        }

        private static void SetHead(SPRINKLERPLAN.RoomPlan plan, string head)
        {
            int i = Array.IndexOf(HeadNames, head);

            plan.Sidewall = i > 0;
            plan.OtherWall = i == 2;
        }

        // The rule that makes a room sidewall, or null
        private SPRINKLERUNCHECK.Rule SideRuleOf(SPRINKLERPLAN.RoomPlan plan)
        {
            return SPRINKLERUNCHECK.RuleFor(plan.RoomName, plan.RoomNumber, _rules, true);
        }

        // The head picked beside "Head of selected" for the selected rows
        private void btnHeadSel_Click(object sender, EventArgs e)
        {
            string head = cmbHeadSel.SelectedItem as string;
            List<SPRINKLERPLAN.RoomPlan> chosen = SelectedPlans();

            if (string.IsNullOrEmpty(head) || _plans.Count == 0)
                return;

            if (chosen.Count == 0)
            {
                MessageBox.Show(
                    "Select the rows first - click a row, then shift-click " +
                    "or ctrl-click to add more.",
                    "SPRINKLERS");

                return;
            }

            Cursor previous = this.Cursor;
            this.Cursor = Cursors.WaitCursor;

            try
            {
                foreach (SPRINKLERPLAN.RoomPlan plan in chosen)
                {
                    SetHead(plan, head);
                    Recalculate(plan);
                }

                FillGrid(CheckedKeys());
            }
            finally
            {
                this.Cursor = previous;
            }
        }

        // Every sidewall room again - its family type or the settings changed
        private void RecalculateSidewalls()
        {
            if (!_plans.Any(p => p.Sidewall))
                return;

            foreach (SPRINKLERPLAN.RoomPlan plan in _plans.Where(p => p.Sidewall))
                Recalculate(plan);

            FillGrid(CheckedKeys());
        }

        // A family type named as a sidewall head: SIDEWALL, SIDE WALL, SW,
        // HSW, VSW as words of its name
        private static bool LooksSidewall(string label)
        {
            string[] words = SPRINKLERUNCHECK.Tokens(label);

            return words.Any(w => w.StartsWith("SIDEWALL", StringComparison.Ordinal) || w == "SW" || w == "HSW" || w == "VSW") ||
                   words.Zip(words.Skip(1), (a, b) => a == "SIDE" && b.StartsWith("WALL", StringComparison.Ordinal)).Any(x => x);
        }

        // The sidewall family type chosen, or null
        private string SideLabel()
        {
            int i = cmbSideFamily.SelectedIndex;

            return i < 0 || i >= _facts.Count ? null : _facts[i].Label;
        }

        private void cmbSideFamily_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_choosingSide)
                return;

            SPRINKLERSIDEWALL.SaveFamily(SideLabel() ?? string.Empty);

            ChooseSideFamily();
            RecalculateSidewalls();
        }

        // The chosen type's settings, and the line saying what they are
        private void ChooseSideFamily()
        {
            string label = SideLabel();

            SPRINKLERSIDEWALL.Current = label == null
                ? new SPRINKLERSIDEWALL.Settings()
                : SPRINKLERSIDEWALL.Load(label);

            ShowSideInfo();
        }

        private void ShowSideInfo()
        {
            int i = cmbSideFamily.SelectedIndex;

            if (i < 0 || i >= _facts.Count)
            {
                lblSideInfo.Text = "None chosen - needed for sidewall rooms only.";
                return;
            }

            lblSideInfo.Text = SPRINKLERSIDEWALL.Say(SPRINKLERSIDEWALL.Current, SPRINKLERSIDEWALL.CombustibleCeiling);

            new ToolTip().SetToolTip(
                lblSideInfo,
                lblSideInfo.Text + Environment.NewLine +
                (_facts[i].NeedsHost
                    ? "Face based: hosted on the wall's face."
                    : "Placed at the wall and turned to throw into the room."));
        }

        private void btnSideSettings_Click(object sender, EventArgs e)
        {
            string label = SideLabel();

            if (label == null)
            {
                MessageBox.Show("Choose the sidewall family first.", "SPRINKLERS");
                return;
            }

            var dialog = new SPRINKLERSIDEDIALOG(label, SPRINKLERSIDEWALL.Current, SPRINKLERSIDEWALL.CombustibleCeiling);

            new System.Windows.Interop.WindowInteropHelper(dialog).Owner = this.Handle;

            if (dialog.ShowDialog() != true || dialog.Result == null)
                return;

            SPRINKLERSIDEWALL.Current = dialog.Result;
            SPRINKLERSIDEWALL.CombustibleCeiling = dialog.Combustible;

            if (!SPRINKLERSIDEWALL.Save(label, dialog.Result) ||
                !SPRINKLERSIDEWALL.SaveCombustible(dialog.Combustible))
            {
                MessageBox.Show(
                    "The settings could not be saved to " + SPRINKLERID.SettingsPath +
                    ". They apply until this window is closed.",
                    "SPRINKLERS");
            }

            ShowSideInfo();
            RecalculateSidewalls();
        }

        private void Recalculate(SPRINKLERPLAN.RoomPlan plan)
        {
            SPRINKLERPLAN.Calculate(plan);
        }

        // ==================================================
        // Placing
        // ==================================================

        private void btnPlace_Click(object sender, EventArgs e)
        {
            List<SPRINKLERPLAN.RoomPlan> chosen = CheckedPlans();

            if (chosen.Count == 0)
            {
                MessageBox.Show(
                    "No rooms are checked.",
                    "SPRINKLERS");

                return;
            }

            int pendentHeads = chosen.Where(p => !p.Sidewall).Sum(p => p.SprinklerCount);
            int sideHeads = chosen.Where(p => p.Sidewall).Sum(p => p.SprinklerCount);

            if (pendentHeads + sideHeads == 0)
            {
                MessageBox.Show(
                    "The checked rooms have no sprinklers to place.",
                    "SPRINKLERS");

                return;
            }

            // Each family is needed only if some head is of its kind
            if (pendentHeads > 0 && (_symbols.Count == 0 || cmbFamily.SelectedIndex < 0))
            {
                MessageBox.Show(
                    "Choose a pendent family first.",
                    "SPRINKLERS");

                return;
            }

            if (sideHeads > 0 && (_symbols.Count == 0 || cmbSideFamily.SelectedIndex < 0))
            {
                MessageBox.Show(
                    "Choose the sidewall family first.",
                    "SPRINKLERS");

                return;
            }

            FamilySymbol symbol = pendentHeads > 0 ? _symbols[cmbFamily.SelectedIndex] : null;
            FamilySymbol sideSymbol = sideHeads > 0 ? _symbols[cmbSideFamily.SelectedIndex] : null;

            SPRINKLERPLAN.Hosting hosting = SelectedHosting();

            var lines = new List<string>();

            if (pendentHeads > 0)
            {
                SymbolFacts facts = _facts[cmbFamily.SelectedIndex];

                string hostingText;

                switch (hosting)
                {
                    case SPRINKLERPLAN.Hosting.CeilingFace:
                        hostingText = "hosted on the ceiling face";
                        break;
                    case SPRINKLERPLAN.Hosting.NonHosted:
                        hostingText = "unhosted, at ceiling height";
                        break;
                    default:
                        hostingText = facts.NeedsHost
                            ? "hosted on the ceiling face (this family needs a host)"
                            : "unhosted, at ceiling height";
                        break;
                }

                lines.Add(
                    $"{pendentHeads} pendent head(s) in " +
                    $"{chosen.Count(p => !p.Sidewall && p.SprinklerCount > 0)} room(s), " +
                    $"{facts.Label}, {hostingText}.");
            }

            if (sideHeads > 0)
            {
                SymbolFacts facts = _facts[cmbSideFamily.SelectedIndex];

                lines.Add(
                    $"{sideHeads} sidewall head(s) in " +
                    $"{chosen.Count(p => p.Sidewall && p.SprinklerCount > 0)} room(s), " +
                    $"{facts.Label}, " +
                    (facts.NeedsHost
                        ? "hosted on the wall face."
                        : "at the wall, turned to throw into the room."));
            }

            if (MessageBox.Show(
                    "Place these sprinklers?\r\n\r\n" +
                    string.Join("\r\n", lines) +
                    "\r\n\r\nThey can be removed with a single undo.",
                    "SPRINKLERS",
                    MessageBoxButtons.OKCancel) != DialogResult.OK)
                return;

            Cursor previous = this.Cursor;

            try
            {
                this.Cursor = Cursors.WaitCursor;
                btnPlace.Enabled = false;

                _handler.Action = SPRINKLEREVENT.Request.Place;
                _handler.Plans = chosen;
                _handler.Symbol = symbol;
                _handler.Hosting = hosting;
                _handler.LinkIds = CheckedLinkIds();
                _handler.SideSymbol = sideSymbol;
                _handler.SideTurn = (SPRINKLERSIDEWALL.Current ?? new SPRINKLERSIDEWALL.Settings()).Turn;

                _event.Raise();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "Could not place the sprinklers:\r\n\r\n" + ex.Message,
                    "SPRINKLERS");
            }
            finally
            {
                this.Cursor = previous;
            }
        }

        private void btnClose_Click(object sender, EventArgs e)
        {
            this.Close();
        }

        // ==================================================
        // Room rules...
        // ==================================================

        // The rules window (SPRINKLERUNCHECKDIALOG, WPF), over this one. OK
        // saves the rules on this PC and puts them to the rooms listed now:
        // a room a rule newly fits is unchecked, one no rule fits any more
        // is checked again, every other tick stands (SPRINKLERUNCHECK.After).
        private void btnRules_Click(object sender, EventArgs e)
        {
            var dialog = new SPRINKLERUNCHECKDIALOG(_rules);

            new System.Windows.Interop.WindowInteropHelper(dialog).Owner = this.Handle;

            if (dialog.ShowDialog() != true || dialog.Result == null)
                return;

            List<SPRINKLERUNCHECK.Rule> before = _rules;

            if (dialog.BackToDefaults)
            {
                SPRINKLERUNCHECK.Forget();
                _rules = SPRINKLERUNCHECK.Defaults();
            }
            else
            {
                _rules = dialog.Result;

                if (!SPRINKLERUNCHECK.Save(_rules))
                {
                    MessageBox.Show(
                        "The rules could not be saved to " +
                        SPRINKLERUNCHECK.DefaultPath +
                        ". They apply until this window is closed.",
                        "SPRINKLERS");
                }
            }

            if (_plans.Count == 0)
                return;

            var ticked = new HashSet<string>();

            Cursor previous = this.Cursor;
            this.Cursor = Cursors.WaitCursor;

            try
            {
                foreach (DataGridViewRow row in dgvRooms.Rows)
                {
                    var plan = row.Tag as SPRINKLERPLAN.RoomPlan;

                    if (plan == null)
                        continue;

                    bool was = SPRINKLERUNCHECK.RuleFor(
                        plan.RoomName, plan.RoomNumber, before) != null;

                    if (SPRINKLERUNCHECK.After(IsChecked(row), was, RuleOf(plan) != null))
                        ticked.Add(plan.Key);

                    // The head the same way: a sidewall rule newly fitting
                    // makes the room sidewall, one no longer fitting makes
                    // it pendent again, a head set by hand otherwise stands
                    bool sideWas = SPRINKLERUNCHECK.RuleFor(
                        plan.RoomName, plan.RoomNumber, before, true) != null;

                    bool sideNow = SideRuleOf(plan) != null;

                    if (sideNow == sideWas || plan.Sidewall == sideNow)
                        continue;

                    plan.Sidewall = sideNow;
                    plan.OtherWall = false;

                    Recalculate(plan);
                }

                FillGrid(ticked);
            }
            finally
            {
                this.Cursor = previous;
            }
        }
    }
}
