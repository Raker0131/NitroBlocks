using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using NitroBlocks.Converters;
using NitroBlocks.Documents;
using NitroBlocks.Game;
using NitroBlocks.Images;
using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Views;

/// <summary>A model turning around, drawn by the emulator's own 3D chip. Drag to turn it, wheel to zoom.</summary>
/// <summary>Something drawn over a <see cref="ModelViewer"/>'s picture that the mouse can grab (the bones of a character), in the picture's 256 × 192 points.</summary>
public interface IViewLayer
{
    /// <summary>True if the press is on something of the layer: then the drag goes to it, not to turning the view.</summary>
    bool Press(Point p);
    void Drag(Point p);
    void Release();
    bool Over(Point p);
}

public sealed class ModelViewer : Border
{
    readonly Image _image = new() { Stretch = Stretch.Fill };
    readonly Grid _picture = new() { Width = 256, Height = 192 };
    FrameworkElement? _layer, _under;
    bool _layerDrag;
    /// <summary>After the view turned, zoomed or drew again.</summary>
    public event Action? Turned;
    public void SetView(double turn, double tilt) { _turn = turn; _tilt = Math.Clamp(tilt, -89, 89); Draw(); }
    /// <summary>Drawn under the model (a grid floor), 256 × 192 points.</summary>
    public FrameworkElement? Under
    {
        get => _under;
        set
        {
            if (_under != null) _picture.Children.Remove(_under);
            _under = value;
            if (value != null) { value.IsHitTestVisible = false; _picture.Children.Insert(0, value); }
        }
    }
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    ModelRenderer? _renderer;
    double _turn = 150, _tilt = 20, _zoom = 1;
    Point? _drag;

    public ModelViewer()
    {
        Background = BlockArt.Tone(0x46566E);
        ClipToBounds = true;
        Cursor = Cursors.SizeAll;
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.NearestNeighbor);
        _picture.Children.Add(_image);
        Child = new Viewbox { Stretch = Stretch.Uniform, Child = _picture };
        Focusable = true;
        FocusVisualStyle = null;
        _timer.Tick += (_, _) =>
        {
            Ticked?.Invoke();
            if (_drag == null && Spin) _turn = (_turn + 1.5) % 360;
            if ((_drag == null && Spin) || Ticked != null) Draw();
        };
        IsVisibleChanged += (_, _) => { if (IsVisible) _timer.Start(); else _timer.Stop(); };
        Unloaded += (_, _) => _timer.Stop();
        MouseLeftButtonDown += (_, e) =>
        {
            Focus();
            if (_layer is IViewLayer l && _layer.IsVisible && l.Press(e.GetPosition(_picture))) { _layerDrag = true; CaptureMouse(); e.Handled = true; return; }
            _drag = e.GetPosition(this);
            CaptureMouse();
        };
        MouseMove += (_, e) =>
        {
            if (_layerDrag && _layer is IViewLayer dl) { dl.Drag(e.GetPosition(_picture)); return; }
            if (_drag == null) Cursor = _layer is IViewLayer hl && _layer.IsVisible && hl.Over(e.GetPosition(_picture)) ? Cursors.Hand : Cursors.SizeAll;
            if (_drag is not { } was) return;
            var p = e.GetPosition(this);
            _turn = (_turn + (p.X - was.X) * 0.7) % 360;
            _tilt = Math.Clamp(_tilt + (p.Y - was.Y) * 0.5, -89, 89);
            _drag = p;
            Draw();
        };
        MouseLeftButtonUp += (_, _) =>
        {
            if (_layerDrag && _layer is IViewLayer l) { _layerDrag = false; l.Release(); }
            _drag = null;
            ReleaseMouseCapture();
        };
        LostMouseCapture += (_, _) => { if (_layerDrag && _layer is IViewLayer l) { _layerDrag = false; l.Release(); } _drag = null; };
        MouseWheel += (_, e) => { _zoom = Math.Clamp(_zoom * (e.Delta > 0 ? 1.15 : 1 / 1.15), 0.5, 4); Draw(); e.Handled = true; };
    }

    /// <summary>Turns by itself. Off while animating, so it holds still.</summary>
    public bool Spin { get; set; } = true;
    /// <summary>Characters: how the bones are now (see <see cref="Rig.Skin"/>), asked for every time it draws.</summary>
    public Func<System.Numerics.Matrix4x4[]?>? Pose { get; set; }
    /// <summary>Every 50 ms while it's shown, before drawing: for playing an animation.</summary>
    public event Action? Ticked;
    public void Redraw() => Draw();
    public double Turn => _turn;
    public double Tilt => _tilt;
    public double Zoom => _zoom;
    public Model3D? Shown { get; private set; }

    /// <summary>Drawn over the picture, 256 × 192 points; if it's an <see cref="IViewLayer"/> the mouse can grab it.</summary>
    public FrameworkElement? Layer
    {
        get => _layer;
        set
        {
            if (_layer != null) _picture.Children.Remove(_layer);
            _layer = value;
            if (value != null) { value.IsHitTestVisible = false; _picture.Children.Add(value); }
        }
    }
    /// <summary>For the tests: the mouse pressed, dragged and let go at points of the 256 × 192 picture.</summary>
    internal bool DragForTest(Point from, Point to)
    {
        if (_layer is not IViewLayer l || !l.Press(from)) return false;
        for (int i = 1; i <= 8; i++) l.Drag(new Point(from.X + (to.X - from.X) * i / 8, from.Y + (to.Y - from.Y) * i / 8));
        l.Release();
        return true;
    }

    /// <summary>Looks more from above, to see a level better.</summary>
    public void LookDown(bool on) => _tilt = on ? 45 : 20;

    public void Show(Model3D? m, bool unlimited = false)
    {
        _renderer = m == null ? null : new ModelRenderer(m, unlimited);
        Shown = m;
        Draw();
    }

    void Draw()
    {
        _image.Source = _renderer == null ? null : ImageRenderer.ToBitmap(_renderer.Draw(_turn, _tilt, _zoom, null, Pose?.Invoke()));
        _layer?.InvalidateVisual();
        _under?.InvalidateVisual();
        Turned?.Invoke();
    }
    internal NitroBlocks.Nds.Img? PictureForTest => _renderer?.Draw(_turn, _tilt, _zoom, null, Pose?.Invoke());
}

/// <summary>The Models page: the 3D models uploaded into this game.</summary>
public sealed class ModelsPanel : AssetPanel
{
    readonly ModelViewer _view = new();
    readonly TextBlock _info = new() { TextWrapping = TextWrapping.Wrap, Foreground = Theme.Tone(0x50566A), Margin = new Thickness(0, 0, 0, 8) };
    readonly DockPanel _body = new() { Margin = new Thickness(14) };
    readonly TextBlock _none = new()
    {
        Text = "Upload a 3D model (.fbx, .glb, .gltf, .obj or .stl) and NitroBlocks makes it small enough for the DS.\n\nOr pick one of the built-in models.", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
        MaxWidth = 380, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.Tone(0x808080), FontSize = 14,
    };
    GameModel? _shown;
    bool _filling;
    /// <summary>The Blender-like editor, while it's open.</summary>
    internal ModelEditWindow? Editor { get; private set; }
    internal GameModel? Picked => Index >= 0 && Index < L.Count ? L[Index] : null;
    internal ModelViewer ViewForTest => _view;

    /// <summary>The animation editor changed the bones or animations: a new version of the model goes into the game (and can be undone).</summary>
    void CommitRig(Rig rig, Action? also)
    {
        int i = Index;
        if (i < 0) return;
        var old = L[i];
        var m = old.Model;
        var c = new Model3D { Name = m.Name, Color = m.Color, Solid = m.Solid, BothSides = m.BothSides, Rig = rig.Copy() };
        c.Faces.AddRange(m.Faces);
        c.Textures.AddRange(m.Textures);
        var made = GameModel.From(c, old.Name, old.SourceTriangles);
        _shown = made; // the editor already shows it
        Tab.Edit(() => { L[i] = made; also?.Invoke(); });
        Info(made);
    }

    /// <summary>In the order of <see cref="SolidShape"/>.</summary>
    public static readonly string[] Shapes = { "A box", "Something round", "A ramp", "Its exact shape (for levels)" };

    protected override string AddGlyph => "\uF158";

    public ModelsPanel(GameTab tab) : base(tab)
    {
        AddWay("Upload a 3D model…", () => AskUpload(ModelLoader.Filter), "FBX, GLB, glTF, OBJ or STL. Made smaller for the DS.");
        AddWay("Built-in models…", () => PickBuiltIn(sprite: false), "Models that come with NitroBlocks. Pick one to put it in the game; then the blocks can use it.");
        var give = new Button { Content = "Make a sprite with it", Padding = new Thickness(12, 5, 12, 5), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0), ToolTip = "Adds a sprite with blocks that turn it into this model" };
        give.Click += (_, _) => { if (Index >= 0) MakeSprite(L[Index].Name, L[Index].Model); };
        // The model on the left; on the right, Edit opens it in the Blender-like editor.
        var edit = new Button
        {
            Height = 46, Margin = new Thickness(0, 0, 0, 12), Background = Theme.Main, Foreground = Theme.OnMain, BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
            Template = Looks.Flat, Tag = new CornerRadius(6), ToolTip = "Opens the model in a big editor like Blender's: bones and animation, size, polygons, picture, and how it bumps",
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children =
            {
                new TextBlock { Text = "\uE70F", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) },
                new TextBlock { Text = "Edit", FontSize = 16, FontWeight = FontWeights.SemiBold },
            } },
        };
        edit.Click += (_, _) => OpenEditor();
        _editButton = edit;
        give.HorizontalAlignment = HorizontalAlignment.Stretch;
        _info.Margin = new Thickness(0, 0, 0, 4);
        var right = new StackPanel { Width = 250, Margin = new Thickness(16, 0, 0, 0), Children = { edit, _info, give } };
        DockPanel.SetDock(right, Dock.Right);
        _body.Children.Add(right);
        _body.Children.Add(_view);
        Right.Children.Add(new Grid { Children = { _none, _body } });
    }

    static Model3D WithShape(Model3D m, SolidShape shape)
    {
        var c = new Model3D { Name = m.Name, Color = m.Color, Solid = shape, BothSides = m.BothSides, Rig = m.Rig };
        c.Faces.AddRange(m.Faces);
        c.Textures.AddRange(m.Textures);
        return c;
    }

    List<GameModel> L => Tab.Project.Models;
    protected override bool HasSections => true;
    protected override string? SectionOf(int i) => i < L.Count ? L[i].Section : null;
    protected override void PutInSection(int i, string? section) => Tab.Edit(() => L[i] = L[i].InSection(section));
    string Fresh(string name, GameModel? not = null) => GameProject.FreshName(name, L.Where(m => m != not).Select(m => m.Name).Concat(Models3D.Names));

    protected override IEnumerable<(string, string, ImageSource?)> Items() => L.Select(m => (m.Name, RoomPicker.Words(m.GameBytes), (ImageSource?)ImageRenderer.ToBitmap(ModelRenderer.Icon(m.Model))));

    protected override void ShowPicked()
    {
        var g = Index >= 0 && Index < L.Count ? L[Index] : null;
        _body.Visibility = g == null ? Visibility.Hidden : Visibility.Visible;
        _none.Visibility = g == null ? Visibility.Visible : Visibility.Hidden;
        if (g == _shown) return;
        _shown = g;
        _view.LookDown(g?.Model.Solid == SolidShape.Exact);
        _view.Show(g?.Model);
        Editor?.ShowModel(g);
        if (g == null) return;
        Info(g);
    }

    void Info(GameModel g)
    {
        var m = g.Model;
        _info.Text = $"{Describe(m)}" + (g.SourceTriangles > 0 ? $" Made from {g.SourceTriangles:N0} triangles." : "") +
            (m.Rig is { } rig ? $"\nA character: {rig.Bones.Count} bones ({m.UsedBones.Length} move corners), {rig.Animations.Count} animation{(rig.Animations.Count == 1 ? "" : "s")}." : "") +
            "\nOnly models that a block uses are put in the game.";
    }

    public static string Describe(Model3D m)
    {
        var pack = new TexturePack();
        int list = m.DrawingList(out _, i => pack.Add(m.Textures[i]), out _).Length + (m.Solid == SolidShape.Exact ? CollisionMesh.Build(m).Length * 4 : 0);
        return string.Create(CultureInfo.InvariantCulture, $"{m.Faces.Count:N0} of 2,048 polygons, {m.VertexCount:N0} of 6,144 corners. {m.HalfX * 2:0} × {m.HalfY * 2:0} × {m.HalfZ * 2:0} steps. {Kb(list)} of memory") +
            (pack.Pixels.Count > 0 ? $", {Kb(pack.Pixels.Count)} of pictures." : ".");
    }

    public static string Kb(int bytes) => bytes < 1024 ? $"{bytes} bytes" : $"{(bytes + 512) / 1024:N0} KB";

    protected override void Rename(int i, string name) => Tab.Edit(() =>
    {
        var old = L[i];
        name = Fresh(name, old);
        Tab.Project.RenameInBlocks(old.Name, name, new[] { "model" });
        L[i] = new GameModel { Name = name, Data = old.Data, SourceTriangles = old.SourceTriangles, Section = old.Section };
    });

    protected override void Duplicate(int i)
    {
        Tab.Edit(() => L.Add(new GameModel { Name = Fresh(L[i].Name), Data = L[i].Data, SourceTriangles = L[i].SourceTriangles, Section = L[i].Section }));
        Refresh(L.Count - 1);
    }

    protected override void Delete(int i)
    {
        int uses = Tab.Project.Sprites.SelectMany(s => s.AllBlocks()).Count(b => b.Op == "tomodel" && b.Inputs[0].Value == L[i].Name);
        if (uses > 0 && MessageBox.Show(Window.GetWindow(this)!, $"\"{L[i].Name}\" is used in {uses} block(s). Delete it anyway?", "Delete Model", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Tab.Edit(() => L.RemoveAt(i));
    }

    protected override void Move(int i, int to) => Tab.Edit(() => Swap(L, i, to));

    /// <summary>A game doesn't need 3D models: the last one can go too.</summary>
    protected override bool KeepsOne => false;

    protected override void Export(int i)
    {
        var d = new SaveFileDialog { FileName = string.Concat(L[i].Name.Split(Path.GetInvalidFileNameChars())) + ".obj", Filter = "OBJ model|*.obj" };
        if (d.ShowDialog(Window.GetWindow(this)) != true) return;
        try { ModelConverter.SaveObj(L[i].Model, d.FileName); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Tab.Tell("Couldn't save the model: " + ex.Message); }
    }

    protected override void Upload(IEnumerable<string> files)
    {
        foreach (var f in files)
        {
            if (ModelImportDialog.Ask(Window.GetWindow(this)!, f, RoomPicker.Memory(Tab.Project)) is not { } r) continue;
            Add(r.Model, Path.GetFileNameWithoutExtension(f), r.Triangles, r.Sprite);
        }
    }

    Button? _editButton;

    void OpenEditor()
    {
        if (Picked == null) return;
        Editor = new ModelEditWindow(this, Tab, Window.GetWindow(this));
        try { Editor.ShowDialog(); }
        finally { Editor = null; }
    }

    /// <summary>For the tests: the editor, open without waiting for it to close.</summary>
    internal ModelEditWindow OpenEditorForTest()
    {
        Editor = new ModelEditWindow(this, Tab, null) { Left = -4000, Top = -4000, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false };
        Editor.Closed += (_, _) => Editor = null;
        Editor.Show();
        return Editor;
    }

    /// <summary>The animation editor in the edit window changed the bones or animations.</summary>
    internal void CommitRigFromEditor(Rig rig, Action? also)
    {
        CommitRig(rig, also);
        if (Picked is { } g) Editor?.Track(g);
    }

    internal void SetSolid(int shape)
    {
        int i = Index;
        if (i < 0 || (int)L[i].Model.Solid == shape) return;
        var old = L[i];
        var m = WithShape(old.Model, (SolidShape)shape);
        Tab.Edit(() => L[i] = GameModel.From(m, old.Name, old.SourceTriangles));
    }

    internal void MakeSpriteOfPicked() { if (Picked is { } g) MakeSprite(g.Name, g.Model); }

    internal void Adjust(Window? owner = null)
    {
        int i = Index;
        if (i < 0) return;
        var old = L[i];
        var d = new ModelImportDialog(owner ?? Window.GetWindow(this), ModelConverter.Back(old.Model), old.Name, old.Model, RoomPicker.Memory(Tab.Project) + old.GameBytes);
        if (d.ShowDialog() == true && d.Model is { } m) Tab.Edit(() => L[i] = GameModel.From(m, old.Name, old.SourceTriangles));
    }

    /// <summary>Puts a converted model in the game, with a sprite that shows it if wanted.</summary>
    public void Add(Model3D model, string name, int triangles, bool sprite)
    {
        name = Fresh(name);
        Tab.Edit(() => L.Add(GameModel.From(model, name, triangles)));
        if (sprite) MakeSprite(name, model);
        Refresh(L.Count - 1);
    }

    void MakeSprite(string name, Model3D model)
    {
        Block B(string op, params string[] v)
        {
            var b = Block.Create(op);
            for (int i = 0; i < v.Length && i < b.Inputs.Count; i++) b.Inputs[i].Value = v[i];
            return b;
        }
        var blocks = new List<Block> { B("start"), B("tomodel", name), B("goto3", "0", "0", "0") };
        if (model.Solid == SolidShape.Exact) blocks.Add(B("solid", "on"));
        Tab.AddSprite(new Sprite { Name = name, Costumes = { Costume.From("costume", CostumesPanel.Blank(32, 32)) }, Scripts = { new Script { X = 30, Y = 30, Blocks = blocks } } });
        Tab.Tell($"Added the sprite \"{Tab.Sprite.Name}\". Its blocks turn it into the model; press Run to see it.");
    }

    /// <summary>Puts a built-in model in the game's Models (once), and makes a sprite with it if wanted.</summary>
    internal void AddBuiltIn(string n, bool sprite)
    {
        var m = Models3D.Find(n)!;
        int at = L.FindIndex(x => x.Name == n);
        if (at < 0) { Tab.Edit(() => L.Add(GameModel.From(m, n, m.Faces.Count))); at = L.Count - 1; }
        if (sprite) MakeSprite(n, m);
        else { Refresh(at); Tab.Tell($"\"{n}\" is in the game's models now. Pick it in a \"turn into 3D\" block, or press \"Make a sprite with it\"."); }
    }

    internal void PickBuiltIn(bool sprite)
    {
        var wrap = new WrapPanel { Margin = new Thickness(8) };
        var w = new Window { Owner = Window.GetWindow(this), Title = "Built-in Models", Width = 640, Height = 520, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, FontFamily = new FontFamily("Segoe UI"), FontSize = 12, Content = new ScrollViewer { Content = wrap } };
        Theme.DressEarly(w);
        foreach (var n in Models3D.Names)
        {
            var m = Models3D.Find(n)!;
            var b = new Button
            {
                Width = 112, Height = 116, Margin = new Thickness(4), Background = Theme.Tone(0xFFFFFF), ToolTip = sprite ? "Put this model in the game and make a sprite with it" : "Put this model in the game",
                Content = new StackPanel { Children = { new Image { Source = ImageRenderer.ToBitmap(ModelRenderer.Icon(m)), Width = 76, Height = 76 }, new TextBlock { Text = n, HorizontalAlignment = HorizontalAlignment.Center }, new TextBlock { Text = $"{m.Faces.Count} polygons", FontSize = 10, Foreground = Theme.Tone(0x808080), HorizontalAlignment = HorizontalAlignment.Center } } },
            };
            b.Click += (_, _) => { w.Close(); AddBuiltIn(n, sprite); };
            wrap.Children.Add(b);
        }
        w.ShowDialog();
    }
}

/// <summary>Shows an uploaded model before and after, with everything that can be changed about it.</summary>
public sealed class ModelImportDialog : Window
{
    readonly SourceModel _src;
    readonly int _triangles;
    readonly ModelViewer _view = new() { MinHeight = 300 };
    readonly Slider _polygons = new() { Minimum = 20, Maximum = 1500, IsSnapToTickEnabled = true, TickFrequency = 1 };
    readonly RoomPicker _takes = new();
    readonly int? _room;
    public RoomPicker Takes => _takes;
    int? _goal; // it has to fit into this many bytes
    (SolidShape For, int Least, int Most)? _range;
    readonly TextBox _size = new() { Width = 60, Padding = new Thickness(3, 1, 3, 1), HorizontalAlignment = HorizontalAlignment.Left };
    readonly ComboBox _texture = new() { ItemsSource = new[] { "16 × 16", "32 × 32", "64 × 64", "128 × 128" }, SelectedIndex = 2 };
    readonly ComboBox _solid = new() { ItemsSource = ModelsPanel.Shapes };
    readonly ComboBox _part = new() { MinWidth = 130, Margin = new Thickness(0, 6, 6, 0) };
    readonly Button _putPicture = new() { Content = "Put a picture on it…", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 6, 0, 0), ToolTip = "A .png, .jpg or .bmp picture: the model's texture. It goes where the model's file says (its UV map)." };
    readonly TextBlock _pictureNote = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11, Foreground = Theme.Tone(0x70768A), Margin = new Thickness(0, 4, 0, 0) };
    readonly RadioButton _thing = new() { Content = "A character or a thing", GroupName = "kind" };
    readonly RadioButton _level = new() { Content = "A level to walk on", GroupName = "kind", Margin = new Thickness(0, 4, 0, 0) };
    readonly CheckBox _flat = new() { Content = "Hard edges (low-poly look)", Margin = new Thickness(0, 10, 0, 0) };
    readonly CheckBox _both = new() { Content = "Show the back of surfaces too", Margin = new Thickness(0, 5, 0, 0), ToolTip = "Turn this on if parts are missing" };
    readonly CheckBox _before = new() { Content = "Show how it was before" };
    readonly CheckBox _sprite = new() { Content = "Make a sprite with it", IsChecked = true, Margin = new Thickness(0, 10, 0, 0) };
    readonly TextBlock _count = new() { FontWeight = FontWeights.SemiBold }, _stats = new() { TextWrapping = TextWrapping.Wrap, Foreground = Theme.Tone(0x50566A), Margin = new Thickness(0, 8, 0, 0), MinHeight = 48 };
    readonly Button _ok = new() { Content = "Add to my game", Padding = new Thickness(14, 5, 14, 5), IsDefault = true, IsEnabled = false };
    readonly DispatcherTimer _later = new() { Interval = TimeSpan.FromMilliseconds(250) };
    int _job;
    System.Numerics.Matrix4x4 _stand, _first; // how it was turned, and how it came
    bool _ready, _filling;
    Model3D? _model, _original;

    public Model3D? Model => _model;
    public bool Busy { get; private set; }

    public ModelImportDialog(Window? owner, SourceModel src, string name, Model3D? again = null, int? room = null)
    {
        Theme.DressEarly(this);
        _room = room;
        _triangles = src.Tris.Count;
        _src = src;
        if (owner?.IsVisible == true) Owner = owner;
        Title = "Add a 3D Model: " + name;
        Width = 900; Height = 640; MinWidth = 720; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 12;

        _first = _stand = src.ZUp ? ModelConverter.Quarter(System.Numerics.Matrix4x4.Identity, 1) : System.Numerics.Matrix4x4.Identity;
        Button Act(string text, string tip, Action act)
        {
            var b = new Button { Content = text, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 6), ToolTip = tip };
            b.Click += (_, _) => { act(); Changed(); };
            return b;
        }
        TextBlock L(string t) => new() { Text = t, Margin = new Thickness(0, 12, 0, 4) };
        var options = new StackPanel
        {
            Width = 270, Margin = new Thickness(14),
            Children =
            {
                new TextBlock { Text = "What is it?", Margin = new Thickness(0, 0, 0, 4) }, _thing, _level,
                _takes,
                L("Polygons, at most"), _count, _polygons,
                L("Longest side, in steps (a cube is 20)"), _size,
                L("Pictures on it"), _texture, new WrapPanel { Children = { _part, _putPicture } }, _pictureNote,
                L("When it's solid, others bump into"), _solid,
                L("Which way it stands"), new WrapPanel
                {
                    Children =
                    {
                        Act("↻ Turn", "Spin it around by a quarter, so it looks another way", () => Rotate(0)),
                        Act("↓ Tip over", "Tip it forward by a quarter. Stands up a model that's lying on its back.", () => Rotate(1)),
                        Act("→ Roll", "Roll it over sideways by a quarter. Stands up a model that's lying on its side.", () => Rotate(2)),
                        Act("Reset", "Back to how it was at first", () => _stand = _first),
                    },
                },
                _flat, _both, _sprite, _stats,
            },
        };
        _texture.IsEnabled = src.Materials.Any(m => m.Image != null);
        FillParts();
        _putPicture.Click += (_, _) =>
        {
            var d = new Microsoft.Win32.OpenFileDialog { Title = "A picture for the model", Filter = ImageLoader.Filter };
            if (d.ShowDialog(this) != true) return;
            try { PutPicture(ImageLoader.Load(d.FileName)[0].Image, _part.SelectedIndex); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or ArgumentException or UnauthorizedAccessException) { _pictureNote.Text = "That picture couldn't be opened: " + ex.Message; }
        };
        var cancel = new Button { Content = "Cancel", Padding = new Thickness(14, 5, 14, 5), IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        _ok.Click += (_, _) => DialogResult = true;
        var bar = new DockPanel { Margin = new Thickness(14, 8, 14, 12), LastChildFill = false };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Children = { _ok, cancel } };
        DockPanel.SetDock(right, Dock.Right);
        _before.VerticalAlignment = VerticalAlignment.Center;
        _before.IsEnabled = _triangles <= 60000;
        _before.ToolTip = _before.IsEnabled ? null : "This model is too big to show the way it was.";
        bar.Children.Add(right);
        bar.Children.Add(_before);
        DockPanel.SetDock(bar, Dock.Bottom);
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = options };
        DockPanel.SetDock(scroll, Dock.Right);
        var dock = new DockPanel { Background = Theme.Tone(0xFFFFFF), Children = { bar, scroll } };
        if (src.Warnings.Count > 0)
        {
            var warn = new Border { Background = Theme.Tone(0xFFF7E0), Padding = new Thickness(10, 6, 10, 6), Child = new TextBlock { Text = string.Join("\n", src.Warnings.Distinct().Take(4)), TextWrapping = TextWrapping.Wrap, Foreground = Theme.Tone(0x7A5A00) } };
            DockPanel.SetDock(warn, Dock.Top);
            dock.Children.Add(warn);
        }
        dock.Children.Add(_view);
        Content = dock;

        // Wide and flat things are probably levels.
        var p = src.Tris.Select(t => src.Positions[t.A]).ToList();
        var ext = p.Aggregate(System.Numerics.Vector3.Max) - p.Aggregate(System.Numerics.Vector3.Min);
        float up = src.ZUp ? ext.Z : ext.Y, wide = Math.Min(ext.X, src.ZUp ? ext.Y : ext.Z);
        void Preset(bool level)
        {
            _polygons.Value = level ? 600 : 300;
            _size.Text = level ? "400" : "40";
            _solid.SelectedIndex = level ? 3 : 0;
            _view.LookDown(level);
            Changed();
        }
        _level.Checked += (_, _) => Preset(true);
        _thing.Checked += (_, _) => Preset(false);
        (up < wide * 0.3 ? _level : _thing).IsChecked = true;

        if (again != null)
        {
            // It's in the game already: everything starts the way it is.
            Title = "3D Model: " + name;
            _ok.Content = "Use it";
            (again.Solid == SolidShape.Exact ? _level : _thing).IsChecked = true;
            _polygons.Maximum = Math.Clamp(again.Faces.Count, 21, 1500);
            _polygons.Value = again.Faces.Count;
            _size.Text = (Math.Max(again.HalfX, Math.Max(again.HalfY, again.HalfZ)) * 2).ToString("0.##", CultureInfo.InvariantCulture);
            _solid.SelectedIndex = (int)again.Solid;
            _both.IsChecked = again.BothSides;
            if (again.Textures.Count > 0) _texture.SelectedIndex = Math.Clamp((int)Math.Ceiling(Math.Log2(again.Textures.Max(t => Math.Max(t.Width, t.Height)) / 16.0)), 0, 3);
            _sprite.IsChecked = false;
            _sprite.Visibility = Visibility.Collapsed;
        }
        _takes.Asked += b => { _goal = b; Changed(); };
        _polygons.ValueChanged += (_, _) => { if (_filling) return; _goal = null; Changed(); };
        _size.TextChanged += (_, _) => Changed();
        _texture.SelectionChanged += (_, _) => { if (_filling) return; _goal = null; Changed(); };
        _solid.SelectionChanged += (_, _) => Changed();
        _flat.Click += (_, _) => Changed();
        _both.Click += (_, _) => Changed();
        _before.Click += (_, _) => ShowIt();
        _later.Tick += (_, _) => { _later.Stop(); _ = Convert(); };
        Closed += (_, _) => { _later.Stop(); _job++; };
        _ready = true;
        Changed();
    }

    /// <summary>Does the model say where a picture goes on it (a UV map)?</summary>
    bool HasPlaces => _src.Tris.Any(t => t.Ta != t.Tb || t.Tb != t.Tc);

    /// <summary>The parts (materials) a picture can go on: all of them, or one.</summary>
    void FillParts()
    {
        var names = new List<string> { "All parts" };
        for (int i = 0; i < _src.Materials.Count; i++)
        {
            var m = _src.Materials[i];
            string n = m.Name.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(m.Name, "^m\\d+$") ? m.Name : $"Part {i + 1}";
            names.Add(n + (m.Image != null ? " (has a picture)" : ""));
        }
        int was = Math.Max(0, _part.SelectedIndex);
        _part.ItemsSource = names;
        _part.SelectedIndex = Math.Min(was, names.Count - 1);
        _part.Visibility = _src.Materials.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _part.IsEnabled = _putPicture.IsEnabled = HasPlaces;
        _pictureNote.Text = HasPlaces
            ? _src.Materials.Any(m => m.Image != null) ? "Pick a part and put another picture on it, or change the size above." : "The model's file has no picture. Put one on it, like the .png that came with the model."
            : "This model doesn't say where a picture goes (it has no UV map), so it can only have colors. Make one in a 3D program like Blender.";
    }

    /// <summary>Puts a picture on part n (0: on all parts), and makes the model again.</summary>
    void PutPicture(NitroBlocks.Nds.Img picture, int part)
    {
        for (int i = 0; i < _src.Materials.Count; i++)
            if (part == 0 || part == i + 1) { _src.Materials[i].Image = picture; _src.Materials[i].Color = 0xFFFFFF; }
        _texture.IsEnabled = true;
        _goal = null;
        FillParts();
        Changed();
    }
    internal void PutPictureForTest(NitroBlocks.Nds.Img picture, int part = 0) => PutPicture(picture, part);
    internal (bool Places, string Note) PictureForTest => (HasPlaces && _putPicture.IsEnabled, _pictureNote.Text);

    /// <summary>A quarter turn: 0 around, 1 forward, 2 sideways.</summary>
    void Rotate(int way) => _stand = ModelConverter.Quarter(_stand, way);
    internal void RotateForTest(int way) { Rotate(way); Changed(); }

    ModelOptions? Options()
    {
        if (!double.TryParse(_size.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var size) || !(size >= 1 && size <= 800)) return null;
        return new ModelOptions { Polygons = (int)_polygons.Value, Size = size, Stand = _stand, Flat = _flat.IsChecked == true, BothSides = _both.IsChecked == true, TextureSize = 16 << Math.Max(0, _texture.SelectedIndex), Solid = (SolidShape)Math.Max(0, _solid.SelectedIndex) };
    }

    void Changed()
    {
        if (!_ready) return;
        _count.Text = $"{(int)_polygons.Value} (the DS shows 2,048 at once, for everything)";
        _ok.IsEnabled = false;
        Busy = true;
        _later.Stop();
        _later.Start();
    }

    SourceModel? _lighter;

    /// <summary>About the least and the most room this model can take.</summary>
    static (SolidShape For, int Least, int Most) Ends(SourceModel s, ModelOptions o) => (o.Solid, GameModel.BytesOf(ModelConverter.Convert(s, o with { Polygons = 20, TextureSize = 16 })), GameModel.BytesOf(ModelConverter.Convert(s, o with { Polygons = 1500, TextureSize = 128 })));

    public async Task Convert()
    {
        _later.Stop();
        int job = ++_job;
        if (Options() is not { } o) { _stats.Text = "Type a size from 1 to 800 steps."; Busy = false; return; }
        _stats.Text = "Working…";
        try
        {
            int? goal = _goal;
            var (m, orig, light, used, range) = await Task.Run(() =>
            {
                // Huge models get one quick pass first, so changing an option doesn't take long every time.
                var s = _lighter ?? ModelConverter.Lighter(_src, 60000);
                var range = _range is { } r && r.For == o.Solid ? r : Ends(s, o);
                var (made, with) = goal is { } g ? ModelConverter.FitInto(s, o, g) : (ModelConverter.Convert(s, o), o);
                return (made, _triangles <= 60000 ? ModelConverter.Convert(s, o with { Everything = true, TextureSize = 128 }) : null, s, with, range);
            });
            if (job != _job || _later.IsEnabled) return; // something else was picked meanwhile
            _lighter = light;
            _range = range;
            _filling = true;
            _polygons.Value = used.Polygons;
            _texture.SelectedIndex = System.Numerics.BitOperations.Log2((uint)used.TextureSize) - 4;
            _filling = false;
            _count.Text = $"{(int)_polygons.Value} (the DS shows 2,048 at once, for everything)";
            int bytes = GameModel.BytesOf(m);
            _takes.Show(bytes, Math.Min(bytes, range.Least), Math.Max(bytes, range.Most), $"{m.Faces.Count:N0} polygons" + (m.Textures.Count > 0 ? $", pictures up to {used.TextureSize} × {used.TextureSize}" : ""), _room);
            _model = m;
            _original = orig;
            _stats.Text = $"{_triangles:N0} triangles became {m.Faces.Count:N0} polygons.\n{ModelsPanel.Describe(m)}";
            _ok.IsEnabled = true;
            ShowIt();
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException)
        {
            if (job == _job) _stats.Text = "This didn't work: " + ex.Message;
        }
        finally { if (job == _job && !_later.IsEnabled) Busy = false; }
    }

    void ShowIt() => _view.Show(_before.IsChecked == true && _original != null ? _original : _model, _before.IsChecked == true);

    public static (Model3D Model, int Triangles, bool Sprite)? Ask(Window owner, string path, int? room = null)
    {
        SourceModel src;
        Mouse.OverrideCursor = Cursors.Wait;
        try { src = ModelLoader.Load(path); }
        finally { Mouse.OverrideCursor = null; }
        var d = new ModelImportDialog(owner, src, Path.GetFileName(path), room: room);
        return d.ShowDialog() == true && d._model != null ? (d._model, d._triangles, d._sprite.IsChecked == true) : null;
    }
}

/// <summary>The Budget page: how much of the DS the game uses, live while it runs.</summary>
public sealed class BudgetPanel : UserControl
{
    sealed class Meter
    {
        readonly TextBlock _value = new() { HorizontalAlignment = HorizontalAlignment.Right, Foreground = Theme.Tone(0x50566A) };
        public string Text => _value.Text;
        readonly Border _fill = new() { HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(4) };
        readonly Grid _track;
        readonly TextBlock _note;
        double _part;
        public readonly StackPanel View;

        public Meter(string name, string note)
        {
            _track = new Grid { Height = 12, Margin = new Thickness(0, 4, 0, 3), Children = { new Border { Background = Theme.Tone(0xE4E8F0), CornerRadius = new CornerRadius(4) }, _fill } };
            _track.SizeChanged += (_, _) => Fill();
            _note = new TextBlock { Text = note, FontSize = 11, Foreground = Theme.Tone(0x808080), TextWrapping = TextWrapping.Wrap };
            View = new StackPanel { Margin = new Thickness(0, 0, 0, 16), Children = { new Grid { Children = { new TextBlock { Text = name, FontWeight = FontWeights.SemiBold }, _value } }, _track, _note } };
        }

        void Fill() => _fill.Width = Math.Max(0, _track.ActualWidth * Math.Clamp(_part, 0, 1));

        public void Set(string value, double part)
        {
            _value.Text = value + (part > 1 ? "  too much" : part > 0.85 ? "  nearly full" : "");
            _part = part;
            _fill.Background = BlockArt.Tone(part > 1 ? 0xD64545u : part > 0.85 ? 0xE59A1Cu : 0x3E9B5Fu);
            Fill();
        }
    }

    readonly GameTab _tab;
    readonly Meter _polygons = new("Polygons on the screen", "Everything 3D that's in view. Whatever doesn't fit isn't drawn."), _corners = new("Corners on the screen", "Triangles use 3 and squares use 4."),
        _pictures = new("Pictures on 3D models", "Pictures that came with models, and costumes wrapped around them."), _colors = new("Colors of those pictures", "Up to 256 for each picture."),
        _costumes = new("Costumes", "All costumes of all sprites."), _memory = new("Game memory", "Blocks, models, backdrops and sounds."),
        _busy = new("DS busy", "How much of every picture the DS spends working. At 100 % the game gets slower."),
        _loaded = new("Loaded from the game file", "Sections and models that blocks loaded into memory."),
        _inUse = new("Memory in use now", "The game itself and what's loaded now.");
    readonly TextBlock _loadedList = new() { FontSize = 11, Foreground = Theme.Tone(0x50566A), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, -10, 0, 16) };
    readonly TextBlock _shown = new() { FontSize = 11, Foreground = Theme.Tone(0x50566A), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) };
    BuildResult? _built;
    bool _matches;
    /// <summary>For tests: a game running without the emulator window.</summary>
    internal NdsMachine? TestMachine;
    internal void LiveForTest() => Live();
    internal string LiveTextForTest => string.Join(" | ", _busy.Text, _inUse.Text, _loaded.Text, _loadedList.Text.Replace("\n", "; "), _shown.Text);
    double _busyAverage, _busyMost;
    readonly TextBlock _live = new() { Foreground = Theme.Tone(0x808080), Margin = new Thickness(0, 0, 0, 12), TextWrapping = TextWrapping.Wrap };
    readonly StackPanel _items = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly TextBlock _problem = new() { TextWrapping = TextWrapping.Wrap, Foreground = Theme.Tone(0xB03030), Margin = new Thickness(0, 0, 0, 12), Visibility = Visibility.Collapsed };
    int _most;
    NdsMachine? _seen;

    public BudgetPanel(GameTab tab)
    {
        _tab = tab;
        TextBlock Head(string t) => new() { Text = t, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
        var left = new StackPanel { Margin = new Thickness(20, 16, 20, 10), Children = { Head("Right now"), _live, _busy.View, _inUse.View, _loaded.View, _loadedList, _shown, _polygons.View, _corners.View, Head("In the game file"), _problem, _memory.View, _costumes.View, _pictures.View, _colors.View } };
        var right = new StackPanel { Margin = new Thickness(10, 16, 20, 10), Children = { Head("What takes the most room"), _items } };
        var g = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } }, Children = { left, right } };
        Grid.SetColumn(right, 1);
        Content = new ScrollViewer { Background = Theme.Tone(0xFFFFFF), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = g };
        _timer.Tick += (_, _) => Live();
        IsVisibleChanged += (_, _) => { if (IsVisible) { _timer.Start(); Live(); } else _timer.Stop(); };
    }

    void Live()
    {
        var m = TestMachine ?? _tab.RunningGame?.Invoke();
        if (m != _seen) { _seen = m; _most = 0; _busyAverage = _busyMost = 0; _matches = m != null && _built != null && m.Rom.AsSpan().SequenceEqual(_built.Rom); }
        LiveMemory(m);
        int p = m?.Gpu3D.PolygonCount ?? 0, v = m?.Gpu3D.DrawnVertices ?? 0;
        _most = Math.Max(_most, p);
        _polygons.Set($"{p:N0} of 2,048", p / 2048.0);
        _corners.Set($"{v:N0} of 6,144", v / 6144.0);
        _live.Text = m == null ? "Press Run to see how much the game shows on the screen." : p == 0 && _most == 0 ? "This game isn't showing anything in 3D." : $"Live from the emulator. The most so far: {_most:N0} polygons.";
    }

    /// <summary>How busy the DS is, and what the game has loaded from its file, read from the running game's memory.</summary>
    void LiveMemory(NdsMachine? m)
    {
        double b = m?.Busy9 ?? 0;
        _busyAverage = m == null ? 0 : _busyAverage == 0 ? b : _busyAverage * 0.7 + b * 0.3;
        _busyMost = Math.Max(_busyMost, b);
        _busy.Set(m == null ? "" : $"{_busyAverage * 100:0} %  (most {_busyMost * 100:0} %)", _busyAverage);
        int game = _built?.MemoryBytes ?? 0;
        var live = _matches ? _built?.Symbols?.Live?.Map : null;
        uint Read(uint a) => m == null ? 0 : NdsMachine.R32(m.MainRam, (int)((a - 0x02000000) & (uint)(m.MainRam.Length - 1)));
        if (m == null || live == null || _built!.Streams.Count == 0 || !live.Variables.TryGetValue("heapstart", out var hs) || !live.Data.TryGetValue("streams", out var st))
        {
            _loaded.View.Visibility = _loadedList.Visibility = Visibility.Collapsed;
            _inUse.Set(m == null ? "" : $"{game / 1048576.0:0.00} MB", game / (3.0 * 1048576));
            _shown.Text = ShownText(m, live, Read);
            return;
        }
        _loaded.View.Visibility = _loadedList.Visibility = Visibility.Visible;
        int heap = (int)(Read(live.Variables["heapend"].Address) - Read(hs.Address));
        long bytes = 0;
        var names = new List<string>();
        for (int i = 0; i < _built.Streams.Count; i++)
        {
            uint e = st.Address + (uint)(i * 56 * 4);
            int state = (int)Read(e + 8), size = (int)Read(e + 16), done = (int)Read(e + 20);
            if (state == 0) continue;
            var (name, sizes) = _built.Streams[i];
            int b2 = sizes[Math.Clamp(size, 0, sizes.Length - 1)];
            bytes += b2;
            string how = sizes.Length > 1 ? (size == 0 ? " whole" : $" size {size + 1} of {sizes.Length}") : "";
            names.Add($"{name}{how}: {ModelsPanel.Kb(b2)}" + (state == 1 ? $" (coming in, {done * 100L / Math.Max(1, b2)} %)" : ""));
        }
        _loaded.Set($"{ModelsPanel.Kb((int)bytes)} of {ModelsPanel.Kb(Math.Max(1, heap))}", bytes / (double)Math.Max(1, heap));
        _loadedList.Text = names.Count == 0 ? "Nothing is loaded right now." : string.Join("\n", names);
        _inUse.Set($"{(game + bytes) / 1048576.0:0.00} of {(3.0 * 1048576 + heap) / 1048576.0:0.0} MB", (game + bytes) / (3.0 * 1048576 + heap));
        _shown.Text = ShownText(m, live, Read);
    }

    /// <summary>Which backdrops are on the screens, and what they take.</summary>
    string ShownText(NdsMachine? m, NitroBlocks.Nds.Code.CodeMap? live, Func<uint, uint> read)
    {
        if (m == null || live == null || !live.Variables.TryGetValue("backnow", out var bn)) return "";
        var list = _tab.Project.Backdrops;
        string One(int s)
        {
            int n = (int)read(bn.Address + (uint)s * 4);
            if (n < 0 || n >= list.Count) return "?";
            var b = list[n];
            return b.Name + (b.GameBytes > 0 ? $" ({ModelsPanel.Kb(b.GameBytes)}" + (b.Section != null ? $", in {b.Section})" : ")") : " (plain color)");
        }
        return $"On the screens now: top {One(0)}, bottom {One(1)}.";
    }

    /// <summary>Measures the game by building it.</summary>
    public void Refresh()
    {
        Live();
        _items.Children.Clear();
        BuildResult? b = null;
        string? problem = null;
        try { b = GameBuilder.Build(_tab.Project); _built = b; _seen = null; }
        catch (Exception ex) when (ex is BuildError or InvalidDataException) { problem = ex.Message; }
        _problem.Text = problem;
        _problem.Visibility = problem == null ? Visibility.Collapsed : Visibility.Visible;
        _memory.Set(b == null ? "" : $"{b.MemoryBytes / 1048576.0:0.00} of 3 MB", (b?.MemoryBytes ?? 0) / (3.0 * 1048576));
        _costumes.Set(b == null ? "" : $"{ModelsPanel.Kb(b.CostumeBytes)} of 128 KB", (b?.CostumeBytes ?? 0) / 131072.0);
        _pictures.Set(b == null ? "" : $"{ModelsPanel.Kb(b.TextureBytes)} of 128 KB", (b?.TextureBytes ?? 0) / (double)TexturePack.PixelLimit);
        _colors.Set(b == null ? "" : $"{ModelsPanel.Kb(b.TextureColorBytes)} of 32 KB", (b?.TextureColorBytes ?? 0) / (double)TexturePack.ColorLimit);
        if (b == null) return;
        foreach (var i in b.Items.Where(i => i.Name != Models3D.Shadow.Name).Take(40))
        {
            var size = new TextBlock { Text = ModelsPanel.Kb(i.Bytes), Foreground = Theme.Tone(0x50566A) };
            DockPanel.SetDock(size, Dock.Right);
            _items.Children.Add(new Border
            {
                BorderBrush = Theme.Tone(0xE8EBF2), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 5, 0, 5),
                Child = new DockPanel { Children = { size, new TextBlock { Text = $"{i.Kind}: {i.Name}" + (i.Polygons > 0 ? $" ({i.Polygons:N0} polygons)" : ""), TextTrimming = TextTrimming.CharacterEllipsis } } },
            });
        }
        if (b.Items.Count == 0) _items.Children.Add(new TextBlock { Text = "Nothing big yet.", Foreground = Theme.Tone(0x808080) });
    }
}
