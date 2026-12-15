using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ATKINSMEC
{
    // ROOM RULES... - the rules that list a room unchecked by its name or
    // number (SPRINKLERUNCHECK): electrical and IDF rooms, at the user's
    // request (2026-12-15: "a rule window like the autovent"). The same
    // window as AUTOVENT's occupancy rules (VENTOCCUPANCYDIALOG): a row per
    // rule, Add rule, Reset to defaults, Try a room, OK / Cancel.
    // Office-wide: saved on this PC, not per model. Each rule's ACTION:
    // Uncheck, or Sidewall - the room listed with sidewall heads (the
    // sidewall proposal, agreed 2026-12-15).
    //
    // Built in code and REVIT-FREE; opened from SPRINKLERForm (WinForms)
    // with the form as its owner. Cancel changes nothing.
    public class SPRINKLERUNCHECKDIALOG : Window
    {
        // The rules, once OK is pressed - null for Cancel
        public List<SPRINKLERUNCHECK.Rule> Result { get; private set; }

        // True when Reset was pressed and nothing changed after: the file
        // goes and the built-in rules apply again
        public bool BackToDefaults { get; private set; }

        private class Row
        {
            public ComboBox Field;
            public ComboBox Match;
            public TextBox Words;
            public ComboBox Action;
            public Grid Panel;
        }

        private readonly List<Row> _rows = new List<Row>();
        private readonly StackPanel _list = new StackPanel();
        private readonly TextBox _tryName;
        private readonly TextBox _tryNumber;
        private readonly TextBlock _tryResult;
        private bool _reset;

        private static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(0x1F, 0x29, 0x33));
        private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0x6B, 0x77, 0x85));
        private static readonly Brush Hairline = new SolidColorBrush(Color.FromRgb(0xDC, 0xE3, 0xEA));
        private static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0x16, 0x5E, 0x9B));

        private static readonly string[] Fields = { "Name", "Number" };
        private static readonly string[] Matches = { "contains", "equals" };
        private static readonly string[] Actions = { "Uncheck", "Sidewall" };

        private const double FieldWidth = 100;
        private const double MatchWidth = 96;
        private const double ActionWidth = 96;

        public SPRINKLERUNCHECKDIALOG(IEnumerable<SPRINKLERUNCHECK.Rule> rules)
        {
            Title = "SPRINKLERS - room rules";
            Width = 720;
            Height = 520;
            MinWidth = 640;
            MinHeight = 380;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            ShowInTaskbar = false;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 13;
            Background = new SolidColorBrush(Color.FromRgb(0xF4, 0xF6, 0xF8));
            UseLayoutRounding = true;

            var grid = new Grid { Margin = new Thickness(18) };

            foreach (GridLength height in new[]
                     {
                         GridLength.Auto, GridLength.Auto, GridLength.Auto,
                         new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto
                     })
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = height });
            }

            Add(grid, 0, new TextBlock
            {
                Text = "Room rules",
                FontWeight = FontWeights.SemiBold,
                Foreground = Ink,
                Margin = new Thickness(0, 0, 0, 6)
            });

            Add(grid, 1, new TextBlock
            {
                Text = "Uncheck: the room is listed unchecked. Sidewall: it is listed with sidewall heads. Either can be changed in the list.",
                Foreground = Muted,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });

            Add(grid, 2, Columns(new UIElement[]
                                 {
                                     Heading("Room"), Heading("Match"),
                                     Heading("Words", "\"ELEC\" finds ELEC., ELECTRICAL ROOM, ELEC RM"), Heading("Action"), null
                                 }, new Thickness(7, 0, 24, 4)));

            foreach (SPRINKLERUNCHECK.Rule rule in rules ?? Enumerable.Empty<SPRINKLERUNCHECK.Rule>())
                AddRow(rule);

            Add(grid, 3, new Border
            {
                BorderBrush = Hairline,
                BorderThickness = new Thickness(1),
                Background = Brushes.White,
                Child = new ScrollViewer
                {
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Content = _list,
                    Padding = new Thickness(6, 4, 6, 4)
                }
            });

            // Add / Reset
            var edit = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };

            var add = new Button { Content = "Add rule", Padding = new Thickness(12, 3, 12, 3) };
            add.Click += (s, e) =>
            {
                Row row = AddRow(new SPRINKLERUNCHECK.Rule());
                row.Words.Focus();
                Changed();
            };

            var reset = new Button { Content = "Reset to defaults", Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(8, 0, 0, 0) };
            reset.Click += (s, e) =>
            {
                _list.Children.Clear();
                _rows.Clear();

                foreach (SPRINKLERUNCHECK.Rule rule in SPRINKLERUNCHECK.Defaults())
                    AddRow(rule);

                Changed();
                _reset = true;
            };

            edit.Children.Add(add);
            edit.Children.Add(reset);
            Add(grid, 4, edit);

            // Try a room: does a rule uncheck it, and which
            var test = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = true };

            test.Children.Add(Docked(new TextBlock
            {
                Text = "Try a room",
                Foreground = Ink,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            }));

            _tryName = new TextBox { Width = 170, Padding = new Thickness(4, 3, 4, 3), Text = "ELEC. ROOM", ToolTip = "Name" };
            test.Children.Add(Docked(_tryName));

            _tryNumber = new TextBox { Width = 80, Padding = new Thickness(4, 3, 4, 3), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Number" };
            test.Children.Add(Docked(_tryNumber));

            _tryResult = new TextBlock
            {
                Foreground = Accent,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            test.Children.Add(_tryResult);

            Add(grid, 5, test);

            _tryName.TextChanged += (s, e) => Changed();
            _tryNumber.TextChanged += (s, e) => Changed();

            // OK / Cancel
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 14, 0, 0)
            };

            var ok = new Button { Content = "OK", Width = 90, Padding = new Thickness(0, 4, 0, 4), IsDefault = true };
            ok.Click += (s, e) =>
            {
                Result = Rules();
                BackToDefaults = _reset;
                DialogResult = true;
            };

            var cancel = new Button { Content = "Cancel", Width = 90, Padding = new Thickness(0, 4, 0, 4), Margin = new Thickness(8, 0, 0, 0), IsCancel = true };

            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            Add(grid, 6, buttons);

            Content = grid;

            Changed();
        }

        // The rules as the rows stand - a row naming nothing is left out
        public List<SPRINKLERUNCHECK.Rule> Rules()
        {
            return _rows
                .Where(r => SPRINKLERUNCHECK.Tokens(r.Words.Text).Length > 0)
                .Select(r => new SPRINKLERUNCHECK.Rule
                {
                    Number = r.Field.SelectedIndex == 1,
                    Exact = r.Match.SelectedIndex == 1,
                    Words = r.Words.Text.Trim(),
                    Sidewall = r.Action.SelectedIndex == 1
                })
                .ToList();
        }

        private Row AddRow(SPRINKLERUNCHECK.Rule rule)
        {
            var row = new Row
            {
                Field = new ComboBox { ItemsSource = Fields, VerticalAlignment = VerticalAlignment.Center },
                Match = new ComboBox { ItemsSource = Matches, VerticalAlignment = VerticalAlignment.Center },
                Action = new ComboBox { ItemsSource = Actions, VerticalAlignment = VerticalAlignment.Center },
                Words = new TextBox
                {
                    Text = rule.Words ?? string.Empty,
                    Padding = new Thickness(4, 2, 4, 2),
                    VerticalAlignment = VerticalAlignment.Center
                }
            };

            row.Field.SelectedIndex = rule.Number ? 1 : 0;
            row.Match.SelectedIndex = rule.Exact ? 1 : 0;
            row.Action.SelectedIndex = rule.Sidewall ? 1 : 0;

            var remove = new Button
            {
                Content = "✕",
                Width = 24,
                Padding = new Thickness(0),
                ToolTip = "Remove this rule",
                VerticalAlignment = VerticalAlignment.Center
            };

            row.Panel = Columns(new UIElement[] { row.Field, row.Match, row.Words, row.Action, remove }, new Thickness(0, 2, 0, 2));

            remove.Click += (s, e) =>
            {
                _list.Children.Remove(row.Panel);
                _rows.Remove(row);
                Changed();
            };

            row.Field.SelectionChanged += (s, e) => Changed();
            row.Match.SelectionChanged += (s, e) => Changed();
            row.Action.SelectionChanged += (s, e) => Changed();
            row.Words.TextChanged += (s, e) => Changed();

            _rows.Add(row);
            _list.Children.Add(row.Panel);

            return row;
        }

        private static TextBlock Heading(string text, string tip = null)
        {
            return new TextBlock { Text = text, Foreground = Muted, FontSize = 12, ToolTip = tip, TextTrimming = TextTrimming.CharacterEllipsis };
        }

        // One line's cells - room field, match, words, action, remove - the
        // same widths as the headings over them
        private static Grid Columns(UIElement[] cells, Thickness margin)
        {
            var line = new Grid { Margin = margin };

            foreach (GridLength width in new[]
                     {
                         new GridLength(FieldWidth), new GridLength(MatchWidth), new GridLength(1, GridUnitType.Star),
                         new GridLength(ActionWidth), new GridLength(30)
                     })
            {
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            }

            for (int c = 0; c < cells.Length; c++)
            {
                if (cells[c] == null)
                    continue;

                var element = cells[c] as FrameworkElement;

                if (element != null && c < cells.Length - 1)
                    element.Margin = new Thickness(0, 0, 6, 0);

                Grid.SetColumn(cells[c], c);
                line.Children.Add(cells[c]);
            }

            return line;
        }

        private void Changed()
        {
            _reset = false;

            if (_tryResult == null)
                return;

            string name = _tryName.Text ?? string.Empty;
            string number = _tryNumber.Text ?? string.Empty;

            if (name.Trim().Length == 0 && number.Trim().Length == 0)
            {
                _tryResult.Text = string.Empty;
                return;
            }

            List<SPRINKLERUNCHECK.Rule> rules = Rules();

            SPRINKLERUNCHECK.Rule rule = SPRINKLERUNCHECK.RuleFor(name, number, rules);
            SPRINKLERUNCHECK.Rule side = SPRINKLERUNCHECK.RuleFor(name, number, rules, true);

            var says = new List<string>();

            if (rule != null)
                says.Add("unchecked   (" + SPRINKLERUNCHECK.Say(rule) + ")");

            if (side != null)
                says.Add("sidewall   (" + SPRINKLERUNCHECK.Say(side) + ")");

            _tryResult.Text = says.Count == 0
                ? "stays checked, pendent"
                : "→  " + string.Join(";  ", says);
        }

        private static UIElement Docked(UIElement element)
        {
            DockPanel.SetDock(element, Dock.Left);
            return element;
        }

        private static void Add(Grid grid, int row, UIElement element)
        {
            Grid.SetRow(element, row);
            grid.Children.Add(element);
        }
    }
}
