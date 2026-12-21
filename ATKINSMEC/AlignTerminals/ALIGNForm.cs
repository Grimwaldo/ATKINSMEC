using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace ATKINSMEC
{
    // Modeless, so the model stays usable and a terminal can be shown in
    // the view from the list. Nothing here touches the Revit API - every
    // request goes through ALIGNEVENT and comes back through the Show*
    // methods below, which run on Revit's own thread.
    public partial class ALIGNForm : System.Windows.Forms.Form
    {
        private const string RuleAny = "any of the same kind";
        private const string RuleFamily = "the same family";
        private const string RuleType = "the same family and type";

        private const int ColCheckIndex = 0;
        private const int ColShowIndex = 1;

        private readonly Document _doc;
        private readonly ALIGNEVENT _handler;
        private readonly ExternalEvent _event;

        private List<ALIGNTERMINALS.Match> _matches =
            new List<ALIGNTERMINALS.Match>();

        // Terminals picked in the model; empty means the whole model
        private HashSet<long> _picked = new HashSet<long>();

        // How many of each kind this model has, by category
        private Dictionary<long, int> _counts = new Dictionary<long, int>();

        // One row of "What to move": a kind and how many this model has
        private class KindItem
        {
            public ALIGNTERMINALS.Kind Kind;
            public int Count;

            public override string ToString()
            {
                return Kind.Label + "  (" + Count.ToString("N0") + ")";
            }
        }

        public ALIGNForm(
            Document doc, ALIGNEVENT handler, ExternalEvent externalEvent)
        {
            InitializeComponent();

            FORMSIZE.Remember(this);

            _doc = doc;
            _handler = handler;
            _event = externalEvent;

            this.Text = "ALIGN TERMINALS - " + doc.Title;
        }

        private void ALIGNForm_Load(object sender, EventArgs e)
        {
            // Before FORMSIZE takes the size as the minimum (its Load
            // handler runs after this one)
            FitToScreen();

            cmbRule.Items.Add(RuleAny);
            cmbRule.Items.Add(RuleFamily);
            cmbRule.Items.Add(RuleType);
            cmbRule.SelectedIndex = 0;

            // Listed before the model is read, so the box is never empty
            foreach (ALIGNTERMINALS.Kind kind in ALIGNTERMINALS.Kinds)
                clbKinds.Items.Add(new KindItem { Kind = kind }, false);

            // ItemCheck comes BEFORE the tick changes
            clbKinds.ItemCheck += (s, a) => BeginInvoke((Action)(() =>
            {
                ShowScope();
                ClearTable();
            }));

            dgvMatches.CellContentClick += dgvMatches_CellContentClick;

            Raise(ALIGNEVENT.Request.Refresh);
        }

        // A 1080p laptop at 150% is shorter than the window: the results
        // table shrinks so Align stays on the screen
        private void FitToScreen()
        {
            try
            {
                System.Drawing.Rectangle area = Screen.FromControl(this).WorkingArea;

                int width = Math.Min(Width, area.Width);
                int height = Math.Min(Height, area.Height);

                if (width == Width && height == Height)
                    return;

                Size = new System.Drawing.Size(width, height);
                Location = new System.Drawing.Point(
                    area.Left + (area.Width - width) / 2,
                    area.Top + (area.Height - height) / 2);
            }
            catch
            {
                // a window a little too big is not worth failing over
            }
        }

        private void Raise(ALIGNEVENT.Request what)
        {
            if (_handler == null || _event == null)
                return;

            _handler.Action = what;

            _event.Raise();
        }

        // ==================================================
        // Coming back from ALIGNEVENT
        // ==================================================

        public void ShowLinks(
            List<RVTLINKSELECTION.LinkItem> links,
            Dictionary<long, int> counts,
            HashSet<long> alreadySelected,
            HashSet<long> selectedKinds)
        {
            _counts = counts ?? new Dictionary<long, int>();

            clbLinks.Items.Clear();

            foreach (RVTLINKSELECTION.LinkItem link in links)
                clbLinks.Items.Add(link, true);

            if (alreadySelected != null && alreadySelected.Count > 0)
                _picked = alreadySelected;

            FillKinds(selectedKinds);

            if (clbLinks.Items.Count == 0)
            {
                lblLinksInfo.Text =
                    "This model has no loaded linked models, so there is " +
                    "nothing to align to.";

                btnFind.Enabled = false;
            }
            else
            {
                lblLinksInfo.Text =
                    "Tick the links that hold the ones to align to - " +
                    "ticking one without any does no harm. Each is only " +
                    "matched to its own kind: a light to a light.";
            }

            ShowScope();
        }

        // Ticked: the kinds already selected in the model, else every
        // kind this model has, else air terminals
        private void FillKinds(HashSet<long> selectedKinds)
        {
            bool bySelection = selectedKinds != null && selectedKinds.Count > 0;
            bool any = _counts.Values.Any(n => n > 0);

            clbKinds.BeginUpdate();
            clbKinds.Items.Clear();

            foreach (ALIGNTERMINALS.Kind kind in ALIGNTERMINALS.Kinds)
            {
                int count;

                _counts.TryGetValue(kind.Id, out count);

                bool tick = bySelection
                    ? selectedKinds.Contains(kind.Id)
                    : any
                        ? count > 0
                        : kind.Category == Autodesk.Revit.DB.BuiltInCategory.OST_DuctTerminal;

                clbKinds.Items.Add(new KindItem { Kind = kind, Count = count }, tick);
            }

            clbKinds.EndUpdate();
        }

        private HashSet<long> TickedKinds()
        {
            var kinds = new HashSet<long>();

            foreach (object item in clbKinds.CheckedItems)
            {
                var kind = item as KindItem;

                if (kind != null)
                    kinds.Add(kind.Kind.Id);
            }

            return kinds;
        }

        // How many of the ticked kinds this model has
        private int TickedCount()
        {
            int total = 0;

            foreach (long kind in TickedKinds())
            {
                int count;

                if (_counts.TryGetValue(kind, out count))
                    total += count;
            }

            return total;
        }

        public void ShowMatches(
            List<ALIGNTERMINALS.Match> matches, int inLinks)
        {
            _matches = matches ?? new List<ALIGNTERMINALS.Match>();

            FillTable();

            lblLinksInfo.Text =
                $"{TickedCount():N0} of the ticked kinds in this model, " +
                $"{inLinks:N0} in the ticked link(s).";

            Cursor = Cursors.Default;
        }

        public void SetPicked(HashSet<long> picked)
        {
            _picked = picked ?? new HashSet<long>();

            rbSelected.Checked = _picked.Count > 0;

            ShowScope();

            ClearTable();
        }

        public void Applied(int moved, int attempted)
        {
            Cursor = Cursors.Default;

            FillTable();

            int refused = attempted - moved;
            int turned = _matches.Count(m => m.Turned);
            int cameOff = _matches.Count(m => m.Moved && m.Note != null &&
                                             m.Note.Contains("came off"));

            string text = $"Moved {moved} of {attempted}.";

            if (turned > 0)
                text += $" {turned} turned to face the way the linked one does.";

            if (refused > 0)
                text += Environment.NewLine + Environment.NewLine +
                        $"{refused} would not move. The Note column says why - " +
                        "usually something held by its host.";

            if (cameOff > 0)
                text += Environment.NewLine + Environment.NewLine +
                        $"{cameOff} came off their duct or pipe. The Note " +
                        "column says which.";

            MessageBox.Show(
                this,
                text,
                "ALIGN TERMINALS",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        public void ReportError(string message)
        {
            Cursor = Cursors.Default;

            MessageBox.Show(
                this,
                message,
                "ALIGN TERMINALS",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }

        // ==================================================
        // Scope
        // ==================================================

        private void ShowScope()
        {
            rbAll.Text =
                $"Every one of the ticked kinds in this model   ({TickedCount():N0})";

            rbSelected.Text = _picked.Count == 0
                ? "Only the ones picked in the model   (none picked yet)"
                : $"Only the ones picked in the model   ({_picked.Count} picked)";

            rbSelected.Enabled = _picked.Count > 0;

            if (_picked.Count == 0)
                rbAll.Checked = true;
        }

        private void Scope_CheckedChanged(object sender, EventArgs e)
        {
            ClearTable();
        }

        private void btnPick_Click(object sender, EventArgs e)
        {
            HashSet<long> kinds = TickedKinds();

            if (kinds.Count == 0)
            {
                MessageBox.Show(
                    "Tick at least one kind to move.",
                    "ALIGN TERMINALS");

                return;
            }

            _handler.PickKinds = kinds;

            Raise(ALIGNEVENT.Request.Pick);
        }

        // ==================================================
        // Options
        // ==================================================

        private ALIGNTERMINALS.Options ReadOptions()
        {
            var options = new ALIGNTERMINALS.Options
            {
                MaxDistanceMm = (double)numDistance.Value,
                MaxHeightMm = (double)numHeight.Value,
                MatchElevation = chkElevation.Checked,
                Kinds = TickedKinds()
            };

            string rule = cmbRule.SelectedItem as string;

            options.SameFamily = rule == RuleFamily || rule == RuleType;
            options.SameType = rule == RuleType;

            foreach (object item in clbLinks.CheckedItems)
            {
                var link = item as RVTLINKSELECTION.LinkItem;

                if (link != null)
                    options.LinkIds.Add(link.Id);
            }

            if (rbSelected.Checked)
                options.OnlyTerminals = new HashSet<long>(_picked);

            return options;
        }

        private void btnFind_Click(object sender, EventArgs e)
        {
            ALIGNTERMINALS.Options options = ReadOptions();

            if (options.LinkIds.Count == 0)
            {
                MessageBox.Show(
                    "Tick at least one linked model.",
                    "ALIGN TERMINALS");

                return;
            }

            if (options.Kinds.Count == 0)
            {
                MessageBox.Show(
                    "Tick at least one kind to move.",
                    "ALIGN TERMINALS");

                return;
            }

            Cursor = Cursors.WaitCursor;

            _handler.Options = options;

            Raise(ALIGNEVENT.Request.Find);
        }

        // ==================================================
        // The table
        // ==================================================

        private void ClearTable()
        {
            dgvMatches.Rows.Clear();

            _matches.Clear();

            btnAlign.Enabled = false;

            lblSummary.Text = string.Empty;
        }

        private void FillTable()
        {
            dgvMatches.Rows.Clear();

            int movable = 0;
            int joined = 0;
            double furthest = 0;

            foreach (ALIGNTERMINALS.Match match in _matches)
            {
                int index = dgvMatches.Rows.Add();

                DataGridViewRow row = dgvMatches.Rows[index];

                row.Tag = match;

                bool can = match.CanMove;

                // Joined to a duct or pipe: moving it drags that, so it is
                // ticked only on purpose
                row.Cells[ColCheckIndex].Value =
                    can && !match.Moved && match.Joined == null;
                row.Cells[ColCheckIndex].ReadOnly = !can;

                row.Cells[ColShowIndex].Value = "Show";

                row.Cells[colKind.Index].Value = match.KindName ?? string.Empty;

                row.Cells[colTerminal.Index].Value = match.TerminalName;

                row.Cells[colTarget.Index].Value = can
                    ? match.TargetName + "   (" + match.LinkName + ")"
                    : string.Empty;

                row.Cells[colMove.Index].Value = can
                    ? match.PlanDistanceMm.ToString("N0")
                    : string.Empty;

                row.Cells[colRise.Index].Value = can
                    ? match.RiseMm.ToString("N0")
                    : string.Empty;

                row.Cells[colTurn.Index].Value = can && match.CanTurn
                    ? match.TurnDegrees.ToString("N0")
                    : string.Empty;

                row.Cells[colTurn.Index].ToolTipText = !can
                    ? string.Empty
                    : match.CanTurn
                        ? "Turn to match turns it this far to face the way the linked one does"
                        : double.IsNaN(match.TurnDegrees)
                            ? "Not turned: held to its wall, or no direction to compare"
                            : "Already faces the way the linked one does";

                row.Cells[colNote.Index].Value = NoteOf(match);

                row.Cells[colNote.Index].ToolTipText =
                    row.Cells[colNote.Index].Value as string ?? string.Empty;

                row.Cells[colTarget.Index].ToolTipText =
                    row.Cells[colTarget.Index].Value as string ?? string.Empty;

                if (match.Moved)
                {
                    row.DefaultCellStyle.ForeColor =
                        System.Drawing.Color.SeaGreen;
                }
                else if (!can)
                {
                    row.DefaultCellStyle.ForeColor =
                        System.Drawing.Color.Firebrick;
                }
                else
                {
                    movable++;

                    if (match.Joined != null)
                    {
                        joined++;

                        row.DefaultCellStyle.ForeColor =
                            System.Drawing.Color.DarkGoldenrod;
                    }

                    if (match.PlanDistanceMm > furthest)
                        furthest = match.PlanDistanceMm;
                }
            }

            btnAlign.Enabled = movable > 0;

            int stranded = _matches.Count - movable;

            string joinedText = joined == 0
                ? string.Empty
                : $" {joined} joined to a duct or pipe left unticked.";

            lblSummary.Text =
                $"{movable} can be aligned, furthest move " +
                $"{furthest:N0} mm. {stranded} left where they are." +
                joinedText + Environment.NewLine +
                "Press Show on a row to find it in the model. " +
                "A big move usually means it matched the wrong one.";
        }

        private static string NoteOf(ALIGNTERMINALS.Match match)
        {
            if (match.Moved)
            {
                string done = match.Turned ? "moved and turned" : "moved";

                return string.IsNullOrEmpty(match.Note)
                    ? done
                    : done + "; " + match.Note;
            }

            if (!string.IsNullOrEmpty(match.Problem))
                return match.Problem;

            return match.Note ?? string.Empty;
        }

        // The Show column is a button; every other cell click is normal
        private void dgvMatches_CellContentClick(
            object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex != ColShowIndex)
                return;

            var match = dgvMatches.Rows[e.RowIndex].Tag
                as ALIGNTERMINALS.Match;

            if (match == null)
                return;

            _handler.ZoomTo = match.TerminalId;

            Raise(ALIGNEVENT.Request.Zoom);
        }

        // ==================================================
        // Aligning
        // ==================================================

        private void btnAlign_Click(object sender, EventArgs e)
        {
            dgvMatches.EndEdit();

            var wanted = new List<ALIGNTERMINALS.Match>();

            foreach (DataGridViewRow row in dgvMatches.Rows)
            {
                var match = row.Tag as ALIGNTERMINALS.Match;

                bool ticked = row.Cells[ColCheckIndex].Value is bool &&
                              (bool)row.Cells[ColCheckIndex].Value;

                if (match != null && ticked && match.CanMove)
                    wanted.Add(match);
            }

            if (wanted.Count == 0)
            {
                MessageBox.Show(
                    "Tick at least one row to align.",
                    "ALIGN TERMINALS");

                return;
            }

            bool turn = chkTurn.Checked;
            int turning = turn ? wanted.Count(m => m.CanTurn) : 0;
            int dragging = wanted.Count(m => m.Joined != null);

            string question =
                $"Move {wanted.Count} onto the linked ones" +
                (turning > 0 ? $", turning {turning} to face the way they do" : string.Empty) +
                "?";

            if (dragging > 0)
                question += Environment.NewLine + Environment.NewLine +
                            $"{dragging} of them are joined to a duct or pipe, " +
                            "which will be dragged with them.";

            DialogResult sure = MessageBox.Show(
                this,
                question + Environment.NewLine + Environment.NewLine +
                "This changes the model. One Ctrl+Z afterwards undoes the " +
                "whole lot.",
                "ALIGN TERMINALS",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);

            if (sure != DialogResult.Yes)
                return;

            Cursor = Cursors.WaitCursor;

            _handler.ToApply = wanted;
            _handler.Turn = turn;

            Raise(ALIGNEVENT.Request.Apply);
        }

        // ==================================================
        // Small handlers
        // ==================================================

        private void btnAllLinks_Click(object sender, EventArgs e)
        {
            for (int i = 0; i < clbLinks.Items.Count; i++)
                clbLinks.SetItemChecked(i, true);
        }

        private void btnNoLinks_Click(object sender, EventArgs e)
        {
            for (int i = 0; i < clbLinks.Items.Count; i++)
                clbLinks.SetItemChecked(i, false);
        }

        private void btnTickAll_Click(object sender, EventArgs e)
        {
            SetTicks(true);
        }

        private void btnUntickAll_Click(object sender, EventArgs e)
        {
            SetTicks(false);
        }

        private void SetTicks(bool ticked)
        {
            dgvMatches.EndEdit();

            // A row with nothing to move stays unticked whatever
            foreach (DataGridViewRow row in Target())
            {
                var match = row.Tag as ALIGNTERMINALS.Match;

                if (match != null && match.CanMove)
                    row.Cells[ColCheckIndex].Value = ticked;
            }
        }

        // The selection when there is a real one, otherwise every row
        private List<DataGridViewRow> Target()
        {
            var rows = new List<DataGridViewRow>();

            if (dgvMatches.SelectedRows.Count > 1)
            {
                foreach (DataGridViewRow row in dgvMatches.SelectedRows)
                    rows.Add(row);

                return rows;
            }

            foreach (DataGridViewRow row in dgvMatches.Rows)
                rows.Add(row);

            return rows;
        }

        private void btnHelp_Click(object sender, EventArgs e)
        {
            using (ALIGNHELPForm help = new ALIGNHELPForm())
            {
                help.ShowDialog(this);
            }
        }

        private void btnClose_Click(object sender, EventArgs e)
        {
            this.Close();
        }

        // Let the command open a fresh window next time
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);

            ALIGNCommand.Form = null;
        }
    }
}
