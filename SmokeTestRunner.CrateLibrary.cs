using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace lifeviz;

internal static partial class SmokeTestRunner
{
    private static int RunCrateLibrarySmokeTest(string? preview)
    {
        App.IsDiagnosticTestMode = true;
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var root = Directory.CreateTempSubdirectory("lifeviz-crate-library-").FullName;
        int result = 1;
        app.Startup += (_, _) =>
        {
            MainWindow? owner = null;
            CrateLibraryWindow? view = null;
            try
            {
                string path = Path.Combine(root, "catalog.json");
                var catalog = new CrateLibraryCatalog { Folder = root };
                var firstAddress = new Uri("https://example.org/shows/");
                var first = catalog.SaveHost(null, "Heavy House", firstAddress);
                Uri[] archives = [new(firstAddress, "DJ loops.zip"), new(firstAddress, "MilkDrop presets.zip"), new(firstAddress, "Room visuals.zip")];
                catalog.RecordDiscovery(first, archives);
                var secondAddress = new Uri("https://example.net/residents/");
                var second = catalog.SaveHost(null, "Residents", secondAddress);
                catalog.RecordDiscovery(second, [new(secondAddress, "Residents.zip")]);
                catalog.SelectedHost = first.Id;
                catalog.Save(path);
                Directory.CreateDirectory(Path.Combine(root, "Crates", RemoteCrateImport.ArchiveFolderName(archives[0])));

                owner = new MainWindow();
                new System.Windows.Interop.WindowInteropHelper(owner).EnsureHandle();
                view = new CrateLibraryWindow(owner, path)
                {
                    ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -10000, Top = -10000
                };
                view.Show();
                view.UpdateLayout();
                view.ValidateLibraryForSmoke(preview);
                Console.WriteLine("Crate Library smoke passed: saved hosts, cached rows, downloaded status, filters, checkboxes, host switching, and new host entry.");
                result = 0;
            }
            catch (Exception ex) { Console.WriteLine(ex); }
            finally
            {
                view?.Close();
                owner?.ShutdownResources();
                app.Shutdown(result);
            }
        };
        try { return app.Run(); }
        finally { Directory.Delete(root, recursive: true); }
    }
}

public partial class CrateLibraryWindow
{
    internal void ValidateLibraryForSmoke(string? preview)
    {
        Check(HostList.Items.Count == 2 && HostHeading.Text == "Heavy House" &&
            _rows.Length == 3 && _rows.Count(row => row.IsDownloaded) == 1, "The saved host or cached library was not shown.");
        SearchBox.Text = "MilkDrop";
        Check(_visible.Length == 1 && _visible[0].Name == "MilkDrop presets.zip", "Filtering did not narrow the host listing.");
        SelectVisibleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(PullButton.IsEnabled && SelectionSummary.Text == "1 selected", "Checking a filtered crate did not enable the pull.");
        SearchBox.Text = "";
        Check(_visible.Length == 3 && _rows.Count(row => row.Selected) == 1, "A filter reset changed the checked crates.");

        if (!string.IsNullOrWhiteSpace(preview) && Content is FrameworkElement root)
        {
            UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight),
                96, 96, PixelFormats.Pbgra32);
            var drawing = new DrawingVisual();
            using (var dc = drawing.RenderOpen())
            {
                dc.DrawRectangle(Background, null, new Rect(root.RenderSize));
                dc.DrawRectangle(new VisualBrush(root), null, new Rect(root.RenderSize));
            }
            bitmap.Render(drawing);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(preview);
            png.Save(file);
        }

        HostList.SelectedIndex = 1;
        Check(HostHeading.Text == "Residents" && _rows.Single().Name == "Residents.zip" && !PullButton.IsEnabled,
            "Switching hosts mixed the cached listings or their selections.");

        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            var dialog = Application.Current.Windows.OfType<Window>().Single(window => window.Owner == this && window.Title == "Add Host");
            var panel = (StackPanel)dialog.Content;
            var fields = panel.Children.OfType<TextBox>().ToArray();
            fields[0].Text = "https://example.com/show/guest.zip?session=only";
            fields[1].Text = "Guest";
            panel.Children.OfType<StackPanel>().Single().Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }));
        AddHostButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var frame = new DispatcherFrame();
        long deadline = Environment.TickCount64 + 5000;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        timer.Tick += (_, _) => frame.Continue = _active != null && Environment.TickCount64 < deadline;
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Check(_active == null && HostList.Items.Count == 3 && HostHeading.Text == "Guest" &&
            _rows.Single().Name == "guest.zip", "Adding a host did not save and browse the new address.");
        var saved = CrateLibraryCatalog.Load(_catalogPath);
        Check(saved.Hosts.Count == 3 && saved.Hosts.Last().CachedArchives().Single().Query == "",
            "The saved host list or query-free archive cache was incorrect.");

        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
