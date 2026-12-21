using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace ATKINSMEC
{
    // THE 3D WINDOW (user, 2026-12-21: "a UI interface that shows the
    // equipments or pipe accessories selected that are about to be changed
    // in a 3d viewer (not a revit 3d view) and the user can select the pipe
    // accessory or the equipment and select from the list that is attached
    // next to the 3d viewer in the same window the family type"; "each item
    // gets its own type yes").
    //
    // Left, our own viewer (WPF's Viewport3D - no library): the picked
    // items, the pipework and ductwork round them in grey, and once types
    // are chosen, the plan in colour - what follows the new size, other
    // valves swapped, where it stops. Right, the picked items (click one
    // here or in the view; Ctrl adds) and the types of their family. OK
    // changes them all, each to its own type: this window IS the confirm.
    //
    // REVIT-FREE: it is handed the items, the types, the shapes and a
    // callback that works out a plan for the choices so far (the command
    // reads the model there - a modal window inside the command's own API
    // context). Revit's own PreviewControl was not used: nothing in it can
    // be clicked.
    public class EQUIPVIEW : Window
    {
        // Each item to change and its new type, once OK is pressed
        public Dictionary<long, long> Wanted { get; private set; }

        private readonly List<EQUIPITEM> _items;
        private readonly List<EQUIPCHOICE> _choices;
        private readonly Func<List<EQUIPITEM>, EQUIPPREVIEW> _preview;
        private readonly bool _pipes;
        private readonly bool _manyFamilies;

        // ---- the viewer ----
        private readonly Viewport3D _viewport = new Viewport3D();
        private readonly PerspectiveCamera _camera = new PerspectiveCamera();
        private readonly EQUIPCAMERA _eye = new EQUIPCAMERA();
        private readonly Model3DGroup _scene = new Model3DGroup();
        private readonly Border _surface;

        private readonly Dictionary<long, GeometryModel3D> _models = new Dictionary<long, GeometryModel3D>();
        private readonly Dictionary<GeometryModel3D, long> _ids = new Dictionary<GeometryModel3D, long>();
        private readonly Dictionary<long, string> _names = new Dictionary<long, string>();
        private readonly Dictionary<long, double[]> _boxes = new Dictionary<long, double[]>();

        // A few of each shape's points (moved), for Fit all to fit the
        // shapes and not their boxes
        private readonly Dictionary<long, double[]> _samples = new Dictionary<long, double[]>();

        // Points kept per shape for that
        private const int SamplesPerShape = 160;

        // Model coordinates are thousands of feet from the origin; WPF
        // draws in single precision, so everything is moved near it first
        private double[] _origin;
        private double[] _bounds;

        private EQUIPPREVIEW _last = new EQUIPPREVIEW();

        // The surroundings drawn see-through (on), or solid
        private bool _ghost = true;

        // ---- the mouse ----
        private Point _down;
        private Point _was;
        private MouseButton? _button;
        private bool _dragging;

        // ---- the lists ----
        private readonly ListBox _list = new ListBox();
        private readonly ListBox _types = new ListBox();
        private readonly Dictionary<long, ListBoxItem> _rows = new Dictionary<long, ListBoxItem>();
        private readonly TextBlock _pickedHeading = new TextBlock();
        private readonly TextBlock _typesHeading = new TextBlock();
        private readonly TextBlock _typesHint = new TextBlock();
        private readonly TextBlock _headline = new TextBlock();
        private readonly StackPanel _lines = new StackPanel();
        private readonly TextBlock _hover = new TextBlock();
        private readonly Button _ok = new Button();

        // Set while the lists are being filled or selected from code, so
        // their own events do not answer it
        private bool _syncing;

        // ---- colours ----
        private static readonly Brush Ink = Solid(0x1F, 0x29, 0x33);
        private static readonly Brush Muted = Solid(0x6B, 0x77, 0x85);
        private static readonly Brush Warn = Solid(0xB0, 0x3A, 0x2E);
        private static readonly Brush Paper = Solid(0xF4, 0xF6, 0xF8);
        private static readonly Brush Line = Solid(0xD4, 0xD9, 0xDF);
        private static readonly Brush Chosen = Solid(0x1E, 0x5A, 0xC8);

        private static readonly Color AroundColour = Color.FromRgb(0xC9, 0xCE, 0xD4);

        // The surroundings SEE-THROUGH (first render on the user's PC: the
        // duct over the pump branches hid both valves in every picture).
        // Fainter after the second: the duct washed the valves behind it
        // pale (orange read as tan).
        private static readonly Color GhostColour = Color.FromArgb(0x48, 0xB4, 0xBB, 0xC4);
        private static readonly Color PickedColour = Color.FromRgb(0x4A, 0x7F, 0xE0);
        private static readonly Color SelectedColour = Color.FromRgb(0xF5, 0x9E, 0x0B);
        private static readonly Color ResizedColour = Color.FromRgb(0x3C, 0xA5, 0x4E);
        private static readonly Color SwappedColour = Color.FromRgb(0x8E, 0x5C, 0xC9);
        private static readonly Color StopColour = Color.FromRgb(0xE0, 0x46, 0x3C);
        // Not maroon: beside the red of a stop it read as the same thing
        private static readonly Color RefusedColour = Color.FromRgb(0x2E, 0x3A, 0x46);

        private static readonly Brush RowPicked = Solid(0xCC, 0xE3, 0xFF);
        private static readonly Brush RowHover = Solid(0xEA, 0xF3, 0xFF);

        private readonly Dictionary<Color, Material> _paints = new Dictionary<Color, Material>();

        public EQUIPVIEW(
            string said,
            List<EQUIPITEM> items,
            List<EQUIPCHOICE> choices,
            List<EQUIPMESH> meshes,
            Func<List<EQUIPITEM>, EQUIPPREVIEW> preview,
            bool pipes)
        {
            _items = items ?? new List<EQUIPITEM>();
            _choices = choices ?? new List<EQUIPCHOICE>();
            _preview = preview;
            _pipes = pipes;
            _manyFamilies = _items.Select(i => i.FamilyId).Distinct().Count() > 1;

            Wanted = new Dictionary<long, long>();

            Title = "Atkins MEP Toolkit - Equipment Changer";
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 13;
            Background = Paper;
            UseLayoutRounding = true;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            ShowInTaskbar = false;

            // Fits a 1080p laptop at 150 % (as AUTOVENT's VENTFIT)
            Rect work = SystemParameters.WorkArea;

            Width = Math.Min(1280, work.Width * 0.94);
            Height = Math.Min(800, work.Height * 0.94);
            MinWidth = Math.Min(820, work.Width);
            MinHeight = Math.Min(500, work.Height);

            var root = new Grid();

            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 320 });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(390), MinWidth = 300 });

            _surface = Viewer();
            Grid.SetColumn(_surface, 0);
            root.Children.Add(_surface);

            var splitter = new GridSplitter
            {
                Width = 6,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                Background = Brushes.Transparent,
                ShowsPreview = false
            };

            Grid.SetColumn(splitter, 1);
            root.Children.Add(splitter);

            FrameworkElement side = Side(said);
            Grid.SetColumn(side, 2);
            root.Children.Add(side);

            Content = root;

            foreach (EQUIPMESH mesh in meshes ?? new List<EQUIPMESH>())
                Add(mesh);

            FillItems();

            Loaded += delegate
            {
                FitAll();

                // Everything picked to start with: one type for all of
                // them is one click, as the old list was
                _syncing = true;
                _list.SelectAll();
                _syncing = false;

                Picked();
                Summary();
            };
        }

        // ==================================================
        // Building it
        // ==================================================

        private Border Viewer()
        {
            _camera.FieldOfView = _eye.FieldOfView;

            _viewport.Camera = _camera;
            _viewport.ClipToBounds = true;

            var lights = new Model3DGroup();

            lights.Children.Add(new AmbientLight(Color.FromRgb(0x6E, 0x6E, 0x6E)));
            lights.Children.Add(new DirectionalLight(Color.FromRgb(0xA8, 0xA8, 0xA8), new Vector3D(-0.45, -0.7, -1)));
            lights.Children.Add(new DirectionalLight(Color.FromRgb(0x46, 0x46, 0x46), new Vector3D(0.6, 0.5, 0.45)));

            _viewport.Children.Add(new ModelVisual3D { Content = lights });
            _viewport.Children.Add(new ModelVisual3D { Content = _scene });

            var overlay = new Grid();

            overlay.Children.Add(_viewport);

            // Top left: where to look
            var tools = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(10)
            };

            tools.Children.Add(Tool("Fit all", "Everything drawn in view (or double-click the wheel)", delegate { FitAll(); }));
            tools.Children.Add(Tool("Zoom to selected", "The items selected on the right", delegate { FitTo(SelectedBounds()); }));
            tools.Children.Add(Tool("Top", "Look straight down", delegate { _eye.Top(); FitAll(); }));
            tools.Children.Add(Tool("3D", "Look from a corner", delegate { _eye.Corner(); FitAll(); }));

            var ghost = new System.Windows.Controls.Primitives.ToggleButton
            {
                Content = new TextBlock { Text = "See-through" },
                ToolTip = "What is round the picked items drawn see-through, or solid",
                IsChecked = true,
                Padding = new Thickness(9, 3, 9, 3),
                Margin = new Thickness(6, 0, 5, 0),
                Foreground = Ink,
                BorderBrush = Solid(0xC2, 0xC9, 0xD1),
                Focusable = false
            };

            ghost.Checked += delegate { _ghost = true; Recolour(); };
            ghost.Unchecked += delegate { _ghost = false; Recolour(); };

            tools.Children.Add(ghost);

            overlay.Children.Add(tools);

            // Top right: what is under the cursor
            _hover.HorizontalAlignment = HorizontalAlignment.Right;
            _hover.VerticalAlignment = VerticalAlignment.Top;
            _hover.Margin = new Thickness(10, 14, 12, 10);
            _hover.Foreground = Ink;
            _hover.TextTrimming = TextTrimming.CharacterEllipsis;
            _hover.MaxWidth = 380;
            _hover.IsHitTestVisible = false;

            overlay.Children.Add(_hover);

            // Bottom left: what the colours mean
            overlay.Children.Add(Legend());

            // Bottom right: the mouse
            overlay.Children.Add(new TextBlock
            {
                Text = "Click: pick \u00B7 drag: orbit \u00B7 right-drag: pan \u00B7 wheel: zoom",
                Foreground = Muted,
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(10, 10, 14, 10),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 420,
                IsHitTestVisible = false
            });

            var surface = new Border
            {
                Child = overlay,
                ClipToBounds = true,
                BorderBrush = Line,
                BorderThickness = new Thickness(0, 0, 1, 0),
                Background = new LinearGradientBrush(
                    Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xDD, 0xE2, 0xE8), 90),
                Focusable = true,
                Cursor = Cursors.Arrow
            };

            surface.MouseDown += Surface_MouseDown;
            surface.MouseMove += Surface_MouseMove;
            surface.MouseUp += Surface_MouseUp;
            surface.MouseWheel += Surface_MouseWheel;
            surface.LostMouseCapture += delegate { _button = null; _dragging = false; };
            surface.MouseLeave += delegate { if (_button == null) _hover.Text = string.Empty; };

            return surface;
        }

        private Button Tool(string text, string tip, RoutedEventHandler click)
        {
            var button = new Button
            {
                Content = new TextBlock { Text = text },
                ToolTip = tip,
                Padding = new Thickness(9, 3, 9, 3),
                Margin = new Thickness(0, 0, 5, 0),
                Background = new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)),
                BorderBrush = Solid(0xC2, 0xC9, 0xD1),
                Foreground = Ink,
                Focusable = false
            };

            button.Click += click;

            return button;
        }

        private FrameworkElement Legend()
        {
            var panel = new WrapPanel
            {
                MaxWidth = 460,
                IsHitTestVisible = false
            };

            panel.Children.Add(Swatch(PickedColour, "Picked"));
            panel.Children.Add(Swatch(SelectedColour, "Selected"));
            panel.Children.Add(Swatch(ResizedColour, "Follows the new size"));

            if (_pipes)
                panel.Children.Add(Swatch(SwappedColour, "Other valve to its own type"));

            panel.Children.Add(Swatch(StopColour, "Stops here"));
            panel.Children.Add(Swatch(RefusedColour, "Can't change (see the summary)"));
            panel.Children.Add(Swatch(AroundColour, "Not changing"));

            return new Border
            {
                Child = panel,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(10),
                Padding = new Thickness(8, 5, 4, 3),
                Background = new SolidColorBrush(Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF)),
                CornerRadius = new CornerRadius(3),
                IsHitTestVisible = false
            };
        }

        private static FrameworkElement Swatch(Color colour, string text)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 3) };

            row.Children.Add(new Border
            {
                Width = 12,
                Height = 12,
                Background = new SolidColorBrush(colour),
                CornerRadius = new CornerRadius(2),
                Margin = new Thickness(0, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center
            });

            row.Children.Add(new TextBlock { Text = text, FontSize = 11.5, Foreground = Ink });

            return row;
        }

        private FrameworkElement Side(string said)
        {
            var grid = new Grid { Margin = new Thickness(12, 12, 14, 12) };

            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 90 });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.3, GridUnitType.Star), MinHeight = 110 });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _pickedHeading.FontWeight = FontWeights.SemiBold;
            _pickedHeading.Foreground = Ink;
            Put(grid, _pickedHeading, 0);

            Put(grid, new TextBlock
            {
                Text = said,
                Foreground = Muted,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 6)
            }, 1);

            _list.SelectionMode = SelectionMode.Extended;
            _list.ItemContainerStyle = RowStyle();
            _list.BorderBrush = Line;
            _list.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
            _list.SelectionChanged += delegate { if (!_syncing) Picked(); };
            _list.MouseDoubleClick += delegate { FitTo(SelectedBounds()); };
            Put(grid, _list, 2);

            _typesHeading.FontWeight = FontWeights.SemiBold;
            _typesHeading.Foreground = Ink;
            _typesHeading.Margin = new Thickness(0, 12, 0, 0);
            _typesHeading.TextTrimming = TextTrimming.CharacterEllipsis;
            Put(grid, _typesHeading, 3);

            _typesHint.Foreground = Muted;
            _typesHint.FontSize = 12;
            _typesHint.TextWrapping = TextWrapping.Wrap;
            _typesHint.Margin = new Thickness(0, 2, 0, 6);
            Put(grid, _typesHint, 4);

            _types.SelectionMode = SelectionMode.Single;
            _types.ItemContainerStyle = RowStyle();
            _types.BorderBrush = Line;
            _types.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            ScrollViewer.SetHorizontalScrollBarVisibility(_types, ScrollBarVisibility.Disabled);
            _types.SelectionChanged += delegate { if (!_syncing) TypePicked(); };
            Put(grid, _types, 5);

            // What it would do
            _headline.FontWeight = FontWeights.SemiBold;
            _headline.Foreground = Ink;
            _headline.TextWrapping = TextWrapping.Wrap;

            var summary = new StackPanel();
            summary.Children.Add(_headline);
            summary.Children.Add(_lines);

            Put(grid, new Border
            {
                Child = new ScrollViewer
                {
                    Content = summary,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    MaxHeight = 190
                },
                Margin = new Thickness(0, 12, 0, 0),
                Padding = new Thickness(10, 8, 10, 8),
                Background = Brushes.White,
                BorderBrush = Line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3)
            }, 6);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };

            _ok.Content = new TextBlock { Text = "OK" };
            _ok.MinWidth = 88;
            _ok.Padding = new Thickness(12, 4, 12, 4);
            _ok.IsEnabled = false;
            _ok.Click += delegate
            {
                Wanted = EQUIPCHOOSE.Wanted(_items);
                DialogResult = true;
            };

            var cancel = new Button
            {
                Content = new TextBlock { Text = "Cancel" },
                MinWidth = 88,
                Padding = new Thickness(12, 4, 12, 4),
                Margin = new Thickness(8, 0, 0, 0),
                IsCancel = true
            };

            buttons.Children.Add(_ok);
            buttons.Children.Add(cancel);

            Put(grid, buttons, 7);

            return grid;
        }

        // A row that shows it is selected: light blue, not the theme's faint
        // grey (first render: "hard to see which type is chosen")
        private static Style RowStyle()
        {
            var back = new FrameworkElementFactory(typeof(Border), "Back");

            back.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            back.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));

            // A white line under each row: two selected rows side by side
            // read as one blue block (second render)
            back.SetValue(Border.BorderBrushProperty, Brushes.White);
            back.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 0, 1));

            var content = new FrameworkElementFactory(typeof(ContentPresenter));

            content.SetValue(FrameworkElement.HorizontalAlignmentProperty,
                new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));

            back.AppendChild(content);

            var template = new ControlTemplate(typeof(ListBoxItem)) { VisualTree = back };

            var hover = new MultiTrigger();
            hover.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, true));
            hover.Conditions.Add(new Condition(UIElement.IsEnabledProperty, true));
            hover.Setters.Add(new Setter(Border.BackgroundProperty, RowHover, "Back"));

            // After the hover, so a selected row stays blue under the mouse
            var picked = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            picked.Setters.Add(new Setter(Border.BackgroundProperty, RowPicked, "Back"));

            template.Triggers.Add(hover);
            template.Triggers.Add(picked);

            var style = new Style(typeof(ListBoxItem));

            style.Setters.Add(new Setter(Control.TemplateProperty, template));
            style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 3, 6, 3)));

            return style;
        }

        private static void Put(Grid grid, UIElement element, int row)
        {
            Grid.SetRow(element, row);
            grid.Children.Add(element);
        }

        // ==================================================
        // The shapes
        // ==================================================

        private void Add(EQUIPMESH mesh)
        {
            if (mesh == null || mesh.Empty || _models.ContainsKey(mesh.Id))
                return;

            double[] box = mesh.Bounds();

            if (box == null)
                return;

            if (_origin == null)
                _origin = new[] { (box[0] + box[3]) / 2, (box[1] + box[4]) / 2, (box[2] + box[5]) / 2 };

            var points = new Point3DCollection(mesh.PointCount);

            for (int i = 0; i + 2 < mesh.Points.Count; i += 3)
            {
                points.Add(new Point3D(
                    mesh.Points[i] - _origin[0],
                    mesh.Points[i + 1] - _origin[1],
                    mesh.Points[i + 2] - _origin[2]));
            }

            var geometry = new MeshGeometry3D
            {
                Positions = points,
                TriangleIndices = new Int32Collection(mesh.Triangles)
            };

            geometry.Freeze();

            Material paint = Paint(Is(mesh.Id) ? PickedColour : AroundColour);

            var model = new GeometryModel3D(geometry, paint) { BackMaterial = paint };

            _scene.Children.Add(model);

            _models[mesh.Id] = model;
            _ids[model] = mesh.Id;
            _names[mesh.Id] = mesh.Name;

            var moved = new[]
            {
                box[0] - _origin[0], box[1] - _origin[1], box[2] - _origin[2],
                box[3] - _origin[0], box[4] - _origin[1], box[5] - _origin[2]
            };

            _boxes[mesh.Id] = moved;
            _bounds = EQUIPMESH.Union(_bounds, moved);

            // Every point of a small shape, an even spread of a big one
            int count = mesh.Points.Count / 3;
            int step = Math.Max(1, (count + SamplesPerShape - 1) / SamplesPerShape);

            var samples = new List<double>();

            for (int i = 0; i < count; i += step)
            {
                samples.Add(mesh.Points[i * 3] - _origin[0]);
                samples.Add(mesh.Points[i * 3 + 1] - _origin[1]);
                samples.Add(mesh.Points[i * 3 + 2] - _origin[2]);
            }

            _samples[mesh.Id] = samples.ToArray();
        }

        private Material Paint(Color colour)
        {
            Material paint;

            if (_paints.TryGetValue(colour, out paint))
                return paint;

            var diffuse = new DiffuseMaterial(new SolidColorBrush(colour));

            diffuse.Freeze();

            _paints[colour] = diffuse;

            return diffuse;
        }

        private bool Is(long id)
        {
            return _items.Exists(i => i.Id == id);
        }

        // Every shape coloured for what it is in the plan, and the picked
        // items selected on the right in orange. What is only round them is
        // drawn see-through, AFTER everything solid: WPF blends a
        // see-through shape with what was drawn before it, so a valve
        // behind a duct still shows.
        private void Recolour()
        {
            var selected = new HashSet<long>(Selected().Select(i => i.Id));

            var solid = new List<GeometryModel3D>();
            var ghosts = new List<GeometryModel3D>();

            foreach (KeyValuePair<long, GeometryModel3D> pair in _models)
            {
                Color colour;

                bool ghost = false;

                EQUIPROLE role;

                if (!_last.Roles.TryGetValue(pair.Key, out role))
                    role = Is(pair.Key) ? EQUIPROLE.Picked : EQUIPROLE.Around;

                // Can't change wins over selected (second render: the
                // refused valve, selected, was drawn orange, so its colour
                // never showed while it was being looked at); its row on
                // the right still shows it selected
                if (selected.Contains(pair.Key) && role != EQUIPROLE.Refused)
                    colour = SelectedColour;
                else
                {
                    ghost = role == EQUIPROLE.Around && _ghost;

                    colour = ghost ? GhostColour : ColourOf(role);
                }

                Material paint = Paint(colour);

                if (pair.Value.Material != paint)
                {
                    pair.Value.Material = paint;
                    pair.Value.BackMaterial = paint;
                }

                (ghost ? ghosts : solid).Add(pair.Value);
            }

            // Solid first, then the see-through: only when the order is
            // not that already
            int at = 0;
            bool inOrder = _scene.Children.Count == solid.Count + ghosts.Count;

            foreach (GeometryModel3D model in solid.Concat(ghosts))
            {
                if (!inOrder)
                    break;

                inOrder = ReferenceEquals(_scene.Children[at++], model);
            }

            if (!inOrder)
            {
                _scene.Children.Clear();

                foreach (GeometryModel3D model in solid.Concat(ghosts))
                    _scene.Children.Add(model);
            }
        }

        private static Color ColourOf(EQUIPROLE role)
        {
            switch (role)
            {
                case EQUIPROLE.Picked:
                    return PickedColour;
                case EQUIPROLE.Resized:
                    return ResizedColour;
                case EQUIPROLE.Swapped:
                    return SwappedColour;
                case EQUIPROLE.Stop:
                    return StopColour;
                case EQUIPROLE.Refused:
                    return RefusedColour;
                default:
                    return AroundColour;
            }
        }

        // ==================================================
        // The camera
        // ==================================================

        private void Place()
        {
            double[] position = _eye.Position();
            double[] look = EQUIPSHAPES.Scale(_eye.Look(), _eye.Distance);
            double[] up = _eye.Up();

            _camera.Position = new Point3D(position[0], position[1], position[2]);
            _camera.LookDirection = new Vector3D(look[0], look[1], look[2]);
            _camera.UpDirection = new Vector3D(up[0], up[1], up[2]);

            double radius = _bounds == null
                ? 100
                : EQUIPSHAPES.Length(new[] { _bounds[3] - _bounds[0], _bounds[4] - _bounds[1], _bounds[5] - _bounds[2] });

            _camera.NearPlaneDistance = Math.Max(0.02, _eye.Distance * 0.01);
            _camera.FarPlaneDistance = _eye.Distance + EQUIPSHAPES.Length(_eye.Target) + radius * 2 + 50;
        }

        // Everything drawn, fitted to the shapes themselves
        private void FitAll()
        {
            if (_samples.Count == 0)
            {
                FitTo(_bounds);

                return;
            }

            var points = new List<double>();

            foreach (double[] samples in _samples.Values)
                points.AddRange(samples);

            double width = Math.Max(1, _surface.ActualWidth);
            double height = Math.Max(1, _surface.ActualHeight);

            _eye.Fit(points, width / height);

            Place();
        }

        // A box in view (Zoom to selected: the items and some room round them)
        private void FitTo(double[] bounds)
        {
            if (bounds == null)
                bounds = _bounds;

            if (bounds == null)
                return;

            double width = Math.Max(1, _surface.ActualWidth);
            double height = Math.Max(1, _surface.ActualHeight);

            _eye.Fit(bounds, width / height);

            Place();
        }

        private double[] SelectedBounds()
        {
            double[] bounds = null;

            foreach (EQUIPITEM item in Selected())
            {
                double[] box;

                if (_boxes.TryGetValue(item.Id, out box))
                    bounds = EQUIPMESH.Union(bounds, box);
            }

            if (bounds == null)
                return null;

            // Some room round it: what it is connected to
            double grow = Math.Max(3, EQUIPSHAPES.Length(new[]
            {
                bounds[3] - bounds[0], bounds[4] - bounds[1], bounds[5] - bounds[2]
            }));

            return new[]
            {
                bounds[0] - grow, bounds[1] - grow, bounds[2] - grow,
                bounds[3] + grow, bounds[4] + grow, bounds[5] + grow
            };
        }

        // ==================================================
        // The mouse
        // ==================================================

        private void Surface_MouseDown(object sender, MouseButtonEventArgs e)
        {
            _surface.Focus();

            if (e.ChangedButton == MouseButton.Middle && e.ClickCount == 2)
            {
                FitAll();

                e.Handled = true;

                return;
            }

            if (_button != null)
                return;

            _button = e.ChangedButton;
            _down = e.GetPosition(_surface);
            _was = _down;
            _dragging = false;

            _surface.CaptureMouse();

            e.Handled = true;
        }

        private void Surface_MouseMove(object sender, MouseEventArgs e)
        {
            Point at = e.GetPosition(_surface);

            if (_button == null)
            {
                long id = HitId(at);

                string name;

                _hover.Text = id != 0 && _names.TryGetValue(id, out name) ? name : string.Empty;

                return;
            }

            if (!_dragging && (Math.Abs(at.X - _down.X) > 4 || Math.Abs(at.Y - _down.Y) > 4))
                _dragging = true;

            if (_dragging)
            {
                double dx = at.X - _was.X;
                double dy = at.Y - _was.Y;

                bool orbit = _button == MouseButton.Left ||
                             (_button == MouseButton.Middle && (Keyboard.Modifiers & ModifierKeys.Shift) != 0);

                if (orbit)
                    _eye.Orbit(dx, dy);
                else
                    _eye.Pan(dx, dy, _surface.ActualWidth, _surface.ActualHeight);

                Place();
            }

            _was = at;
        }

        private void Surface_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_button == null || e.ChangedButton != _button.Value)
                return;

            bool click = !_dragging && _button == MouseButton.Left;

            _button = null;
            _dragging = false;

            _surface.ReleaseMouseCapture();

            if (click)
                Click(e.GetPosition(_surface), (Keyboard.Modifiers & ModifierKeys.Control) != 0);

            e.Handled = true;
        }

        private void Surface_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            Point3D? hit = HitPoint(e.GetPosition(_surface));

            _eye.Zoom(e.Delta / 120.0, hit.HasValue ? new[] { hit.Value.X, hit.Value.Y, hit.Value.Z } : null);

            Place();

            e.Handled = true;
        }

        // A click in the view picks the item under it on the right; Ctrl
        // adds or takes away. On nothing picked = none selected.
        private void Click(Point at, bool add)
        {
            long id = HitId(at);

            ListBoxItem row;

            if (id != 0 && _rows.TryGetValue(id, out row))
            {
                if (add)
                    row.IsSelected = !row.IsSelected;
                else
                {
                    _list.SelectedItems.Clear();
                    row.IsSelected = true;
                }

                _list.ScrollIntoView(row);
            }
            else if (!add)
                _list.SelectedItems.Clear();
        }

        // Everything under the cursor, nearest first
        private List<RayMeshGeometry3DHitTestResult> Hits(Point at)
        {
            var hits = new List<RayMeshGeometry3DHitTestResult>();

            try
            {
                Point inside = _surface.TranslatePoint(at, _viewport);

                VisualTreeHelper.HitTest(
                    _viewport,
                    null,
                    delegate (HitTestResult result)
                    {
                        var hit = result as RayMeshGeometry3DHitTestResult;

                        if (hit != null)
                            hits.Add(hit);

                        return HitTestResultBehavior.Continue;
                    },
                    new PointHitTestParameters(inside));
            }
            catch
            {
            }

            hits.Sort((a, b) => a.DistanceToRayOrigin.CompareTo(b.DistanceToRayOrigin));

            return hits;
        }

        private long IdOf(RayMeshGeometry3DHitTestResult hit)
        {
            long id;

            return hit != null && hit.ModelHit is GeometryModel3D &&
                   _ids.TryGetValue((GeometryModel3D)hit.ModelHit, out id)
                ? id
                : 0;
        }

        // What a click or the cursor means: a picked item anywhere under it
        // while the surroundings are see-through (they are drawn over it),
        // else the nearest thing
        private long HitId(Point at)
        {
            List<RayMeshGeometry3DHitTestResult> hits = Hits(at);

            if (_ghost)
            {
                foreach (RayMeshGeometry3DHitTestResult hit in hits)
                {
                    long id = IdOf(hit);

                    if (id != 0 && Is(id))
                        return id;
                }
            }

            return hits.Count == 0 ? 0 : IdOf(hits[0]);
        }

        private Point3D? HitPoint(Point at)
        {
            List<RayMeshGeometry3DHitTestResult> hits = Hits(at);

            return hits.Count == 0 ? (Point3D?)null : hits[0].PointHit;
        }

        // ==================================================
        // The lists
        // ==================================================

        private List<EQUIPITEM> Selected()
        {
            var selected = new List<EQUIPITEM>();

            foreach (object row in _list.SelectedItems)
            {
                var item = (row as ListBoxItem)?.Tag as EQUIPITEM;

                if (item != null)
                    selected.Add(item);
            }

            return selected;
        }

        private void FillItems()
        {
            _syncing = true;

            _list.Items.Clear();
            _rows.Clear();

            foreach (EQUIPITEM item in _items)
            {
                var row = new ListBoxItem { Tag = item, Padding = new Thickness(6, 3, 6, 3) };

                _rows[item.Id] = row;
                _list.Items.Add(row);
            }

            _syncing = false;

            Rows();
        }

        // Each picked item: its name, and the type it has -> the type
        // chosen
        private void Rows()
        {
            int changing = 0;

            foreach (EQUIPITEM item in _items)
            {
                ListBoxItem row;

                if (!_rows.TryGetValue(item.Id, out row))
                    continue;

                if (item.Changing)
                    changing++;

                EQUIPROLE role;

                bool refused = _last.Roles.TryGetValue(item.Id, out role) && role == EQUIPROLE.Refused;

                var stack = new StackPanel();

                stack.Children.Add(new TextBlock
                {
                    Text = item.Name,
                    Foreground = Ink,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });

                stack.Children.Add(new TextBlock
                {
                    Text = (_manyFamilies ? item.Family + " : " : string.Empty) +
                           EQUIPCHOOSE.TypeLine(item, _choices) +
                           (refused ? "   - not changed" : string.Empty),
                    Foreground = refused ? Warn : item.Changing ? Chosen : Muted,
                    FontWeight = item.Changing ? FontWeights.SemiBold : FontWeights.Normal,
                    FontSize = 12,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });

                var line = new DockPanel();

                var mark = new Border
                {
                    Width = 4,
                    Margin = new Thickness(0, 1, 8, 1),
                    CornerRadius = new CornerRadius(2),
                    Background = refused ? Warn : item.Changing ? Chosen : Brushes.Transparent
                };

                DockPanel.SetDock(mark, Dock.Left);

                line.Children.Add(mark);
                line.Children.Add(stack);

                row.Content = line;
                row.ToolTip = item.Name + "\n" + EQUIPCHOOSE.TypeLine(item, _choices);
            }

            _pickedHeading.Text = "Picked (" + _items.Count + ")" +
                                  (changing > 0 ? " - " + changing + " to change" : string.Empty);
        }

        // The selection changed, in the view or the list
        private void Picked()
        {
            Recolour();
            FillTypes();
        }

        // The types the selected items' families have; the one they are all
        // going to, selected
        private void FillTypes()
        {
            List<EQUIPITEM> selected = Selected();

            List<EQUIPCHOICE> offered = EQUIPCHOOSE.Offered(selected, _choices);

            _syncing = true;

            _types.Items.Clear();

            if (selected.Count == 0)
            {
                _typesHeading.Text = "Type";
                _typesHint.Text = "Pick one or more items, in the view or the list above.";
                _syncing = false;

                return;
            }

            _typesHeading.Text = selected.Count == 1
                ? "Type for " + selected[0].Name
                : "Type for the " + selected.Count + " selected";

            bool families = offered.Select(c => c.FamilyId).Distinct().Count() > 1;

            _typesHint.Text = families
                ? "Each type goes only to the selected items of its own family."
                : _pipes
                    ? "The pipes on them follow the type's size."
                    : "The ductwork on them follows the new connections.";

            var keep = new ListBoxItem
            {
                Tag = null,
                Padding = new Thickness(6, 3, 6, 3),
                Content = new TextBlock { Text = "Keep as it is", Foreground = Muted, FontStyle = FontStyles.Italic }
            };

            _types.Items.Add(keep);

            var now = new HashSet<long>(selected.Select(i => i.TypeId));

            long common = EQUIPCHOOSE.Common(selected);

            ListBoxItem pick = common == 0 ? keep : null;

            long family = long.MinValue;

            foreach (EQUIPCHOICE choice in offered)
            {
                if (families && choice.FamilyId != family)
                {
                    family = choice.FamilyId;

                    _types.Items.Add(new ListBoxItem
                    {
                        IsEnabled = false,
                        Focusable = false,
                        Padding = new Thickness(6, 6, 6, 1),
                        Content = new TextBlock
                        {
                            Text = choice.Family,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = Ink
                        }
                    });
                }

                var row = new ListBoxItem { Tag = choice, Padding = new Thickness(families ? 16 : 6, 3, 6, 3) };

                var line = new DockPanel();

                var size = new TextBlock
                {
                    Text = choice.Size + (now.Contains(choice.Id) ? (choice.Size.Length > 0 ? "   " : string.Empty) + "now" : string.Empty),
                    Foreground = Muted,
                    Margin = new Thickness(10, 0, 0, 0)
                };

                DockPanel.SetDock(size, Dock.Right);

                line.Children.Add(size);
                line.Children.Add(new TextBlock
                {
                    Text = choice.Name,
                    Foreground = Ink,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });

                row.Content = line;
                row.ToolTip = choice.Label(true) + (choice.Size.Length > 0 ? " - " + choice.Size : string.Empty);

                _types.Items.Add(row);

                if (common > 0 && choice.Id == common)
                    pick = row;
            }

            if (pick != null)
            {
                _types.SelectedItem = pick;
                _types.ScrollIntoView(pick);
            }

            _syncing = false;
        }

        // A type picked for the selected items
        private void TypePicked()
        {
            var row = _types.SelectedItem as ListBoxItem;

            if (row == null)
                return;

            if (EQUIPCHOOSE.Apply(Selected(), row.Tag as EQUIPCHOICE) == 0)
                return;

            Work();
        }

        // ==================================================
        // What the choices would do
        // ==================================================

        private void Work()
        {
            EQUIPPREVIEW plan;

            // At once - a plain Cursor waits for the next mouse message
            Mouse.OverrideCursor = Cursors.Wait;

            try
            {
                plan = _preview == null ? new EQUIPPREVIEW() : _preview(_items) ?? new EQUIPPREVIEW();
            }
            catch (Exception ex)
            {
                plan = new EQUIPPREVIEW { Trouble = ex.Message };
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }

            foreach (EQUIPMESH mesh in plan.More)
                Add(mesh);

            _last = plan;

            Rows();
            Recolour();
            Summary();

            _ok.IsEnabled = plan.CanRun && plan.Trouble.Length == 0 &&
                            EQUIPCHOOSE.Wanted(_items).Count > 0;
        }

        private void Summary()
        {
            _lines.Children.Clear();

            if (_last.Trouble.Length > 0)
            {
                _headline.Text = "Could not work it out";
                _lines.Children.Add(Said(_last.Trouble, Warn));

                return;
            }

            _headline.Text = _last.Headline.Length > 0
                ? _last.Headline
                : EQUIPCHOOSE.Wanted(_items).Count == 0
                    ? "Nothing chosen yet"
                    : string.Empty;

            foreach (string line in _last.Lines)
                _lines.Children.Add(Said(line, line.IndexOf("NOT ", StringComparison.Ordinal) >= 0 ? Warn : Ink));
        }

        private static TextBlock Said(string text, Brush brush)
        {
            return new TextBlock
            {
                Text = text,
                Foreground = brush,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            };
        }

        private static SolidColorBrush Solid(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));

            brush.Freeze();

            return brush;
        }
    }
}
