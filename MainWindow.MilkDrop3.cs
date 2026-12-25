using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace lifeviz;

public partial class MainWindow
{
    private sealed partial class CaptureSource
    {
        public MilkDrop3Session? MilkDrop3 { get; set; }

        public static CaptureSource CreateMilkDrop3(string? name = null) =>
            new(SourceType.MilkDrop3, null, null, null,
                string.IsNullOrWhiteSpace(name) ? "MilkDrop 3 Live" : name, null, null)
            {
                BlendMode = BlendMode.Normal, FitMode = FitMode.Fill, AddedUtc = DateTime.UtcNow
            };

        public void DisconnectMilkDrop3()
        {
            MilkDrop3?.Dispose();
            MilkDrop3 = null;
            LastFrame = null;
            FirstFrameReceived = false;
        }
    }

    private MenuItem BuildAddMilkDrop3MenuItem(CaptureSource? parent)
    {
        var item = new MenuItem { Header = "Add MilkDrop 3 Live" };
        item.Click += (_, _) =>
        {
            AddMilkDrop3FromEditor(parent?.Id);
            NotifyLayerEditorSourcesChanged();
        };
        return item;
    }

    internal Guid? AddMilkDrop3FromEditor(Guid? parentId)
    {
        var list = ResolveTargetList(parentId);
        if (list == null) return null;
        var source = CaptureSource.CreateMilkDrop3();
        RunWithoutLayerEditorRefresh(() =>
        {
            list.Add(source);
            RenderFrame();
            SaveConfig();
            RebuildSourcesMenu();
        });
        return source.Id;
    }

    internal string MilkDrop3StatusText(Guid id)
    {
        var source = FindSourceById(id);
        if (source?.Type != CaptureSource.SourceType.MilkDrop3 || !IsSourceEffectivelyEnabled(id))
            return "Enable the layer and its parent groups to connect.";
        return source.MilkDrop3?.Status ?? MilkDrop3Session.Waiting;
    }

    private void AddMilkDrop3ContextControls(MenuItem menu, CaptureSource source)
    {
        menu.Items.Add(new MenuItem { Header = MilkDrop3StatusText(source.Id), IsEnabled = false });
        var open = new MenuItem { Header = "Open MilkDrop 3..." };
        open.Click += (_, _) => MilkDrop3Session.Open(this);
        menu.Items.Add(open);
        var load = new MenuItem { Header = "Load MilkDrop 3 Preset..." };
        load.Click += (_, _) => LoadMilkDrop3Preset(this, source.Id);
        menu.Items.Add(load);
    }

    internal void LoadMilkDrop3Preset(Window owner, Guid id)
    {
        var session = FindSourceById(id)?.MilkDrop3;
        if (session == null || !session.Connected)
        {
            MessageBox.Show(owner, MilkDrop3StatusText(id), "MilkDrop 3 Live");
            return;
        }
        session.ChoosePreset(owner);
    }

    private void ValidateMilkDrop3Bake()
    {
        if (EnumerateSources(_sources).Any(s => s.Type == CaptureSource.SourceType.MilkDrop3 && IsSourceEffectivelyEnabled(s.Id)))
            throw new InvalidOperationException("MilkDrop 3 Live requires real-time recording. Disable its layer or use MilkDrop / projectM for an offline bake.");
    }
}

public partial class LayerEditorWindow
{
    private void AddRootMilkDrop3_Click(object sender, RoutedEventArgs e) => AddMilkDrop3(null);

    private void AddChildMilkDrop3_Click(object sender, RoutedEventArgs e)
    {
        var parent = ResolveSelectedGroup(sender);
        if (parent != null) AddMilkDrop3(parent);
    }

    private void AddMilkDrop3(LayerEditorSource? parent)
    {
        if (!_viewModel.LiveMode)
            AddSource(parent, LayerEditorSourceKind.MilkDrop3);
        else if (_owner.AddMilkDrop3FromEditor(parent?.Id) is Guid addedId)
            RefreshFromSources(addedId);
    }

    private void OpenMilkDrop3_Click(object sender, RoutedEventArgs e) => MilkDrop3Session.Open(this);

    private void LoadMilkDrop3Preset_Click(object sender, RoutedEventArgs e)
    {
        if (ResolveSourceContext(sender) is { IsMilkDrop3: true } source)
            _owner.LoadMilkDrop3Preset(this, source.Id);
    }
}
