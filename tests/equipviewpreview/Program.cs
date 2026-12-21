using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ATKINSMEC;

namespace equipviewpreview
{
    // The EQUIPMENT CHANGER's 3D window (EQUIPVIEW) on made-up pipework,
    // with no Revit: a 400 header with two pump branches, a butterfly
    // valve on each, a duct overhead.
    //
    //   equipviewpreview                 the window, to try with the mouse
    //   equipviewpreview <folder> [1.5]  PNGs: as it opens, after a type is
    //                                    chosen, one valve its own type, one
    //                                    refused, and laptop-sized (1280 x 690)
    //
    // Windows only (WPF). LOOK at the pictures: nothing here checks them.
    internal static class Program
    {
        private const double Mm = 1 / 304.8;

        [STAThread]
        private static int Main(string[] args)
        {
            string folder = args.Length > 0 ? args[0] : null;

            double scale = args.Length > 1
                ? double.Parse(args[1], CultureInfo.InvariantCulture)
                : 1;

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };

            if (folder == null)
            {
                Make().ShowDialog();

                return 0;
            }

            Directory.CreateDirectory(folder);

            string tag = scale == 1 ? string.Empty : "-" + scale.ToString(CultureInfo.InvariantCulture) + "x";

            // As it opens: everything picked, nothing chosen
            EQUIPVIEW window = Make();

            window.Width = 1280;
            window.Height = 800;
            window.Show();

            Shoot(window, Path.Combine(folder, "equipview-open" + tag + ".png"), scale);

            // A type chosen for both valves: the plan in colour
            Choose(window, "BV 300");

            Shoot(window, Path.Combine(folder, "equipview-chosen" + tag + ".png"), scale);

            // One valve picked in the view's list, another type for it
            Pick(window, 1);
            Choose(window, "BV 350");

            Shoot(window, Path.Combine(folder, "equipview-each" + tag + ".png"), scale);

            // A size the pipe type cannot take: that valve is not changed
            Choose(window, "BV 1000");

            Shoot(window, Path.Combine(folder, "equipview-refused" + tag + ".png"), scale);

            window.Close();

            // A 1080p laptop at 150 %: 1280 x 720 DIPs, less the taskbar
            EQUIPVIEW laptop = Make();

            laptop.Width = 1280;
            laptop.Height = 690;
            laptop.Show();

            Choose(laptop, "BV 300");

            Shoot(laptop, Path.Combine(folder, "equipview-laptop" + tag + ".png"), scale);

            laptop.Close();

            Console.WriteLine("Pictures in " + folder);

            return 0;
        }

        // ==================================================
        // The made-up model
        // ==================================================

        private static EQUIPVIEW Make()
        {
            var meshes = new List<EQUIPMESH>();

            // The header: 400 along X at 3 m, tees at 3 m and 8 m
            // (open where joined, as EQUIPGEOMETRY draws them; the two far
            // ends closed)
            meshes.Add(Pipe(101, "Pipes 101 - 400 mm", 0, 0, 10, 9.0, 0, 10, 400, true, false));
            meshes.Add(Pipe(102, "Pipes 102 - 400 mm", 11.0, 0, 10, 25.0, 0, 10, 400));
            meshes.Add(Pipe(103, "Pipes 103 - 400 mm", 27.0, 0, 10, 40, 0, 10, 400, false, true));
            meshes.Add(Tee(201, "Pipe Fittings 201 - Tee", 10, 0, 10, 400));
            meshes.Add(Tee(202, "Pipe Fittings 202 - Tee", 26, 0, 10, 400));

            // Two branches: 250 pipe, valve, 250 pipe, pump
            meshes.Add(Pipe(111, "Pipes 111 - 250 mm", 10, 1.0, 10, 10, 3.2, 10, 250));
            meshes.Add(Valve(5, "Pipe Accessories GV-01 - Gate Valve 250", 10, 4.0, 10));
            meshes.Add(Pipe(113, "Pipes 113 - 250 mm", 10, 4.8, 10, 10, 6, 10, 250));
            meshes.Add(Valve(1, "Pipe Accessories BV-01 - BV 250", 10, 6.8, 10));
            meshes.Add(Pipe(112, "Pipes 112 - 250 mm", 10, 7.6, 10, 10, 13, 10, 250));
            meshes.Add(Box(301, "Mechanical Equipment P-01 - Pump", 8.5, 13, 8, 11.5, 17, 11.5));

            meshes.Add(Pipe(121, "Pipes 121 - 250 mm", 26, 1.0, 10, 26, 6, 10, 250));
            meshes.Add(Valve(2, "Pipe Accessories BV-02 - BV 250", 26, 6.8, 10));
            meshes.Add(Pipe(122, "Pipes 122 - 250 mm", 26, 7.6, 10, 26, 13, 10, 250));
            meshes.Add(Box(302, "Mechanical Equipment P-02 - Pump", 24.5, 13, 8, 27.5, 17, 11.5));

            // A duct overhead, for what is round them
            var duct = new EQUIPMESH { Id = 401, Name = "Ducts 401 - 800 x 400 mm" };
            EQUIPSHAPES.Along(duct, new[] { -2.0, 4, 14 }, new[] { 42.0, 4, 14 }, new[] { 0.0, 1, 0 }, 800 * Mm, 400 * Mm);
            meshes.Add(duct);

            var items = new List<EQUIPITEM>
            {
                new EQUIPITEM { Id = 1, Name = "Pipe Accessories BV-01", FamilyId = 9, Family = "Butterfly Valve", TypeId = 50, TypeName = "BV 250" },
                new EQUIPITEM { Id = 2, Name = "Pipe Accessories BV-02", FamilyId = 9, Family = "Butterfly Valve", TypeId = 50, TypeName = "BV 250" }
            };

            var choices = new List<EQUIPCHOICE>
            {
                new EQUIPCHOICE { Id = 49, FamilyId = 9, Family = "Butterfly Valve", Name = "BV 200", Size = "200 mm" },
                new EQUIPCHOICE { Id = 50, FamilyId = 9, Family = "Butterfly Valve", Name = "BV 250", Size = "250 mm" },
                new EQUIPCHOICE { Id = 51, FamilyId = 9, Family = "Butterfly Valve", Name = "BV 300", Size = "300 mm" },
                new EQUIPCHOICE { Id = 52, FamilyId = 9, Family = "Butterfly Valve", Name = "BV 350", Size = "350 mm" },
                new EQUIPCHOICE { Id = 53, FamilyId = 9, Family = "Butterfly Valve", Name = "BV 1000", Size = "1000 mm" }
            };

            return new EQUIPVIEW(
                "2 pipe accessories picked. The pipes on each follow its new type's size.",
                items, choices, meshes, now => Plan(now, choices), true);
        }

        // What the command would say: each valve's branch follows (the gate
        // valve on BV-01's branch to its own type), the pump gets a reducer,
        // the header stays (400 is bigger); 1000 mm is not in the pipe
        // type's routing preferences, so that valve is not changed
        private static EQUIPPREVIEW Plan(List<EQUIPITEM> items, List<EQUIPCHOICE> choices)
        {
            var plan = new EQUIPPREVIEW();

            int pipes = 0, accessories = 0;

            var sizes = new HashSet<string>();

            foreach (EQUIPITEM item in items.Where(i => i.Changing))
            {
                EQUIPCHOICE choice = EQUIPCHOOSE.Find(choices, item.Chosen);

                if (choice.Size == "1000 mm")
                {
                    plan.Set(item.Id, EQUIPROLE.Refused);
                    plan.Lines.Add(item.Name + ": NOT changed - the pipe type has no 1000 mm in its routing preferences.");

                    continue;
                }

                plan.Set(item.Id, EQUIPROLE.Picked);

                long[] branch = item.Id == 1 ? new long[] { 111, 113, 112 } : new long[] { 121, 122 };

                foreach (long id in branch)
                    plan.Set(id, EQUIPROLE.Resized);

                if (item.Id == 1)
                {
                    plan.Set(5, EQUIPROLE.Swapped);
                    accessories++;
                }

                plan.Set(item.Id == 1 ? 201 : 202, EQUIPROLE.Stop);
                plan.Set(item.Id == 1 ? 301 : 302, EQUIPROLE.Stop);

                pipes += branch.Length;
                accessories++;

                sizes.Add(choice.Size);

                plan.Lines.Add(item.Name + " (" + choice.Size + "): " + branch.Length + " pipes" +
                               (item.Id == 1 ? ", 2 accessories" : string.Empty) +
                               "; stops at a header already big enough, " +
                               "Mechanical Equipment P-0" + item.Id + " (a reducer goes in).");

                if (item.Id == 1)
                    plan.Lines.Add("   Pipe Accessories GV-01: to Gate Valve " + choice.Size.Replace(" mm", string.Empty));

                plan.Lines.Add("   Pipe Fittings " + (item.Id == 1 ? 201 : 202) + ": the header is already 400 mm, kept");

                plan.CanRun = true;
            }

            if (plan.CanRun)
                plan.Headline = "Change " + accessories + " accessories, " + pipes +
                                " pipes and 0 fittings" + (sizes.Count == 1 ? " to " + sizes.First() : string.Empty);
            else if (items.Any(i => i.Changing))
                plan.Headline = "Nothing can be changed as chosen";

            return plan;
        }

        private static EQUIPMESH Pipe(long id, string name, double x0, double y0, double z0,
            double x1, double y1, double z1, double mm, bool capA = false, bool capB = false)
        {
            var mesh = new EQUIPMESH { Id = id, Name = name };

            EQUIPSHAPES.Cylinder(mesh, new[] { x0, y0, z0 }, new[] { x1, y1, z1 }, mm * Mm / 2, 14, capA, capB);

            return mesh;
        }

        private static EQUIPMESH Tee(long id, string name, double x, double y, double z, double mm)
        {
            var mesh = new EQUIPMESH { Id = id, Name = name };

            double r = mm * Mm / 2 * 1.15;

            EQUIPSHAPES.Cylinder(mesh, new[] { x - 1, y, z }, new[] { x + 1, y, z }, r, 14);
            EQUIPSHAPES.Cylinder(mesh, new[] { x, y, z }, new[] { x, y + 1, z }, r * 0.8, 14);

            return mesh;
        }

        private static EQUIPMESH Valve(long id, string name, double x, double y, double z)
        {
            var mesh = new EQUIPMESH { Id = id, Name = name };

            EQUIPSHAPES.Cylinder(mesh, new[] { x, y - 0.8, z }, new[] { x, y + 0.8, z }, 0.75, 18);
            EQUIPSHAPES.Cylinder(mesh, new[] { x, y, z }, new[] { x, y, z + 1.6 }, 0.12, 8);
            EQUIPSHAPES.Box(mesh, new[] { x - 0.35, y - 0.25, z + 1.6 }, new[] { x + 0.35, y + 0.25, z + 2.0 });

            return mesh;
        }

        private static EQUIPMESH Box(long id, string name, double x0, double y0, double z0,
            double x1, double y1, double z1)
        {
            var mesh = new EQUIPMESH { Id = id, Name = name };

            EQUIPSHAPES.Box(mesh, new[] { x0, y0, z0 }, new[] { x1, y1, z1 });

            return mesh;
        }

        // ==================================================
        // Driving it as a person would
        // ==================================================

        // A type clicked in the type list
        private static void Choose(Window window, string type)
        {
            Settle(window);

            ListBox types = Lists(window)[1];

            foreach (object row in types.Items)
            {
                var item = row as ListBoxItem;

                if (item != null && item.Tag is EQUIPCHOICE && ((EQUIPCHOICE)item.Tag).Name == type)
                {
                    types.SelectedItem = item;

                    break;
                }
            }

            Settle(window);
        }

        // One row of the picked list, alone
        private static void Pick(Window window, int index)
        {
            Settle(window);

            ListBox picked = Lists(window)[0];

            picked.SelectedItems.Clear();
            ((ListBoxItem)picked.Items[index]).IsSelected = true;

            Settle(window);
        }

        private static List<ListBox> Lists(DependencyObject from)
        {
            var found = new List<ListBox>();

            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(from); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(from, i);

                if (child is ListBox)
                    found.Add((ListBox)child);
                else
                    found.AddRange(Lists(child));
            }

            return found;
        }

        private static void Settle(Window window)
        {
            window.Dispatcher.Invoke(
                new Action(delegate { }),
                System.Windows.Threading.DispatcherPriority.ContextIdle);
        }

        // The window's inside: its outer size has the frame, which a
        // RenderTargetBitmap leaves empty
        private static void Shoot(Window window, string path, double scale)
        {
            Settle(window);

            var inside = (FrameworkElement)window.Content;

            var bitmap = new RenderTargetBitmap(
                (int)(inside.ActualWidth * scale), (int)(inside.ActualHeight * scale),
                96 * scale, 96 * scale, PixelFormats.Pbgra32);

            bitmap.Render(inside);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));

            using (FileStream file = File.Create(path))
                encoder.Save(file);

            Console.WriteLine("   " + path);
        }
    }
}
