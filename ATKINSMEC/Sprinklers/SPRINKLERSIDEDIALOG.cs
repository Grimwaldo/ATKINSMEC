using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ATKINSMEC
{
    // SIDEWALL SETTINGS... - one sidewall family type's limits, its turn and
    // where its point goes, and whether the ceilings are combustible
    // (SPRINKLERSIDEWALL; the sidewall proposal, agreed 2026-12-15). Blank
    // limits = NFPA 13 standard sidewall by the room's hazard; an extended
    // coverage or residential head's are typed from its datasheet. Saved on
    // this PC, per family type.
    //
    // Built in code and REVIT-FREE, the look of the room rules window
    // (SPRINKLERUNCHECKDIALOG); opened from SPRINKLERForm with the form as
    // its owner. Cancel changes nothing.
    public class SPRINKLERSIDEDIALOG : Window
    {
        // Once OK is pressed - null for Cancel
        public SPRINKLERSIDEWALL.Settings Result { get; private set; }
        public bool Combustible { get; private set; }

        private readonly TextBox _along;
        private readonly TextBox _throw;
        private readonly TextBox _area;
        private readonly TextBox _below;
        private readonly TextBox _off;
        private readonly ComboBox _turn;
        private readonly CheckBox _ordinary;
        private readonly CheckBox _combustible;
        private readonly TextBlock _problem;

        private static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(0x1F, 0x29, 0x33));
        private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0x6B, 0x77, 0x85));
        private static readonly Brush Warn = new SolidColorBrush(Color.FromRgb(0xB0, 0x3A, 0x2E));

        private static readonly int[] Turns = { 0, 90, 180, 270 };

        public SPRINKLERSIDEDIALOG(string familyType, SPRINKLERSIDEWALL.Settings settings, bool combustible)
        {
            settings = settings ?? new SPRINKLERSIDEWALL.Settings();

            Title = "SPRINKLERS - sidewall settings";
            Width = 560;
            SizeToContent = SizeToContent.Height;
            MinWidth = 480;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            ShowInTaskbar = false;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 13;
            Background = new SolidColorBrush(Color.FromRgb(0xF4, 0xF6, 0xF8));
            UseLayoutRounding = true;

            var stack = new StackPanel { Margin = new Thickness(18) };

            stack.Children.Add(new TextBlock
            {
                Text = "Sidewall heads",
                FontWeight = FontWeights.SemiBold,
                Foreground = Ink
            });

            stack.Children.Add(new TextBlock
            {
                Text = familyType ?? string.Empty,
                Foreground = Muted,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 12)
            });

            // The limits
            stack.Children.Add(Section("Limits of this head"));

            stack.Children.Add(Hint("Blank = NFPA 13 standard sidewall, by the room's hazard. " +
                                    "For an extended coverage head, type its datasheet's."));

            var limits = Table();

            _along = Number(settings.AlongM);
            _throw = Number(settings.ThrowM);
            _area = Number(settings.AreaM2);

            Row(limits, 0, "Along the wall, max", _along, "m", "standard: 4.27 m light, 3.05 m ordinary");
            Row(limits, 1, "Throw across the room, max", _throw, "m", "standard: 4.27 m (3.66 combustible), 3.05 m ordinary");
            Row(limits, 2, "Area per head, max", _area, "m²", "standard: 18.2 m² (11.1), 9.3 m² (7.4) ordinary");

            stack.Children.Add(limits);

            _ordinary = new CheckBox
            {
                Content = new TextBlock { Text = "Listed for ordinary hazard" },
                IsChecked = settings.Ordinary,
                Margin = new Thickness(0, 8, 0, 0),
                ToolTip = "Without it, ordinary hazard rooms get no sidewall heads"
            };

            stack.Children.Add(_ordinary);

            // The head itself
            stack.Children.Add(Section("The head"));

            var head = Table();

            _turn = new ComboBox { Width = 80, HorizontalAlignment = HorizontalAlignment.Left };

            foreach (int t in Turns)
                _turn.Items.Add(t + "°");

            _turn.SelectedIndex = Array.IndexOf(Turns, SPRINKLERSIDEWALL.Quarter(settings.Turn));

            _below = Number(settings.BelowCeilingMm);
            _off = Number(settings.OffWallMm);

            Row(head, 0, "Turn", _turn, string.Empty, "if the heads come out facing the wrong way");
            Row(head, 1, "Below the ceiling", _below, "mm", "NFPA: 100 - 150 mm to the deflector");
            Row(head, 2, "Off the wall", _off, "mm", "from the wall's finish face");

            stack.Children.Add(head);

            // The building
            stack.Children.Add(Section("The ceilings"));

            _combustible = new CheckBox
            {
                Content = new TextBlock { Text = "Combustible ceiling (every sidewall room)" },
                IsChecked = combustible,
                ToolTip = "Light hazard: 12 ft throw, 120 ft² a head; ordinary: 80 ft² a head"
            };

            stack.Children.Add(_combustible);

            _problem = new TextBlock
            {
                Foreground = Warn,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 10, 0, 0)
            };

            stack.Children.Add(_problem);

            // OK / Cancel
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 14, 0, 0)
            };

            var ok = new Button { Content = "OK", Width = 90, Padding = new Thickness(0, 4, 0, 4), IsDefault = true };
            ok.Click += (s, e) => Accept();

            var cancel = new Button { Content = "Cancel", Width = 90, Padding = new Thickness(0, 4, 0, 4), Margin = new Thickness(8, 0, 0, 0), IsCancel = true };

            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            stack.Children.Add(buttons);

            Content = stack;
        }

        private void Accept()
        {
            double along, throwM, area, below, off;

            if (!Read(_along, out along) || !Read(_throw, out throwM) || !Read(_area, out area) ||
                !Read(_below, out below) || !Read(_off, out off))
            {
                _problem.Text = "Type a number of 0 or more, or leave a limit blank.";
                return;
            }

            Result = new SPRINKLERSIDEWALL.Settings
            {
                AlongM = along,
                ThrowM = throwM,
                AreaM2 = area,
                Turn = Turns[Math.Max(0, _turn.SelectedIndex)],
                Ordinary = _ordinary.IsChecked == true,
                BelowCeilingMm = _below.Text.Trim().Length == 0 ? 100 : below,
                OffWallMm = _off.Text.Trim().Length == 0 ? 100 : off
            };

            Combustible = _combustible.IsChecked == true;
            DialogResult = true;
        }

        // Blank = 0; a number in this PC's way of writing it or with a point
        private static bool Read(TextBox box, out double value)
        {
            string text = (box.Text ?? string.Empty).Trim();

            value = 0;

            if (text.Length == 0)
                return true;

            return (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
                    double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) &&
                   value >= 0;
        }

        private static TextBox Number(double value)
        {
            return new TextBox
            {
                Width = 80,
                Padding = new Thickness(4, 2, 4, 2),
                HorizontalAlignment = HorizontalAlignment.Left,
                Text = value > 0 ? value.ToString("0.###", CultureInfo.CurrentCulture) : string.Empty
            };
        }

        private static TextBlock Section(string text)
        {
            return new TextBlock
            {
                Text = text,
                Foreground = Ink,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 12, 0, 4)
            };
        }

        private static TextBlock Hint(string text)
        {
            return new TextBlock
            {
                Text = text,
                Foreground = Muted,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 6)
            };
        }

        // Label | box | unit | hint
        private static Grid Table()
        {
            var grid = new Grid();

            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            for (int i = 0; i < 3; i++)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            return grid;
        }

        private static void Row(Grid grid, int row, string label, FrameworkElement box, string unit, string hint)
        {
            var cells = new FrameworkElement[]
            {
                new TextBlock { Text = label, Foreground = Ink, VerticalAlignment = VerticalAlignment.Center },
                box,
                new TextBlock { Text = unit, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) },
                new TextBlock
                {
                    Text = hint,
                    Foreground = Muted,
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    ToolTip = hint
                }
            };

            for (int c = 0; c < cells.Length; c++)
            {
                cells[c].Margin = new Thickness(cells[c].Margin.Left, 3, cells[c].Margin.Right, 3);
                Grid.SetRow(cells[c], row);
                Grid.SetColumn(cells[c], c);
                grid.Children.Add(cells[c]);
            }
        }
    }
}
