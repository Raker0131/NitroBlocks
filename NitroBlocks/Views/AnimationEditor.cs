using System.Globalization;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using NitroBlocks.Converters;
using NitroBlocks.Dialogs;
using NitroBlocks.Documents;
using NitroBlocks.Game;

namespace NitroBlocks.Views;

/// <summary>
/// Next to a character in the Models tab: its animations, a timeline, and its bones. Turning a bone at a picture puts a key there;
/// between keys the bones turn smoothly. Animations from other FBX files (with the same bones) can be added too.
/// </summary>
public sealed class AnimationEditor : Border
{
    readonly GameTab _tab;
    readonly ModelViewer _view;
    readonly Action<Rig, Action?> _commit;
    Rig? _rig;
    Model3D? _model;
    int[] _used = Array.Empty<int>();

    readonly ComboBox _anims = new() { MinWidth = 150, ToolTip = "The animation to watch and change" };
    readonly CheckBox _loop = new() { Content = "Over and over", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), ToolTip = "After the last picture it goes back to the first, smoothly" };
    readonly TextBox _length = new() { Width = 46, Padding = new Thickness(3, 1, 3, 1), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "How many pictures long. 30 pictures are one second." };
    readonly Button _play = new();
    readonly TextBlock _at = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), Foreground = new SolidColorBrush(Color.FromRgb(0xA8, 0xA8, 0xA8)) };
    readonly TextBox _frameBox = new() { Width = 44 };
    readonly ListBox _bones = new() { Height = 130, FontSize = 11.5 };
    readonly CheckBox _showBones = new() { Content = "Show the bones", IsChecked = true, Margin = new Thickness(0, 6, 0, 0), ToolTip = "The bones over the model: click one to pick it, drag its rings to turn it" };
    readonly DopeSheet _sheet;
    readonly BoneLayer _layer;
    /// <summary>The timeline, under the model (the Models page puts it there).</summary>
    public readonly Border Timeline;
    readonly Slider[] _turn = new Slider[3];
    readonly TextBox[] _turnText = new TextBox[3];
    readonly TextBlock _keyInfo = new() { TextWrapping = TextWrapping.Wrap, Foreground = Theme.Tone(0x60667A), FontSize = 11, Margin = new Thickness(0, 4, 0, 0) };
    readonly StackPanel _boneTools = new();
    readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(600) };
    double _frame;
    bool _playing, _filling, _dirty;
    string? _keepAnim, _keepBone;

    readonly bool _dark;
    bool _pose = true;
    /// <summary>When a bone is picked (on the model, in the list, or from outside).</summary>
    public event Action<int>? BonePicked;
    public int PickedBone => Bone;
    public string PickedBoneName => Bone >= 0 && _rig != null ? _rig.Bones[Bone].Name : "";
    public int FrameNumber => (int)Math.Round(_frame) + 1;
    public void PickBoneFromOutside(int b) => PickBone(b);
    public void SaveNow() => Save();
    /// <summary>Pose Mode shows the bones and their rings; Object Mode doesn't.</summary>
    public bool PoseMode { get => _pose; set { _pose = value; _view.Redraw(); } }

    public AnimationEditor(GameTab tab, ModelViewer view, Action<Rig, Action?> commit, bool dark = false)
    {
        (_tab, _view, _commit, _dark) = (tab, view, commit, dark);
        if (dark) _keyInfo.Foreground = ModelEditWindow.Dim;
        Width = 300;
        Margin = new Thickness(12, 0, 0, 0);
        Visibility = Visibility.Collapsed;
        _save.Tick += (_, _) => Save();
        Unloaded += (_, _) => Save();

        Button Small(string text, string tip, Action act)
        {
            var b = new Button { Content = text, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 5, 5), ToolTip = tip, FontSize = 11.5 };
            b.Click += (_, _) => act();
            return b;
        }
        TextBlock Head(string t) => new() { Text = t, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 4) };

        // ---- which animation
        _anims.SelectionChanged += (_, _) => { if (!_filling) { _frame = 0; _playing = false; Fill(); } };
        var animRow = new WrapPanel { Children =
        {
            Small("New", "A new animation without keys. Turn bones at some pictures to make it move.", NewAnimation),
            Small("From an FBX file…", "Adds the animations of another FBX file with the same bones (like Mixamo animations of this character, \"Without Skin\" is fine).", FromFile),
            Small("Rename…", "Blocks that play it keep working", RenameAnimation),
            Small("Delete", "Deletes this animation", DeleteAnimation),
        } };
        _loop.Click += (_, _) => { if (Current is { } a) { a.Loop = _loop.IsChecked == true; Changed(); } };
        _length.LostFocus += (_, _) => SetLength();
        _length.KeyDown += (_, e) => { if (e.Key == Key.Enter) { SetLength(); e.Handled = true; } };
        var lengthRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0), Children = { _loop } };

        // ---- the timeline, like Blender's: buttons to play and jump, then the keys
        _sheet = new DopeSheet(() => (Current, _frame, Bone, Bone >= 0 && _rig != null ? _rig.Bones[Bone].Name : ""),
            f => { _frame = f; _playing = false; ShowTime(); },
            () => { _view.Redraw(); ShowBone(); },
            () => { Changed(); });
        _layer = new BoneLayer(_view, () => (_showBones.IsChecked == true && _pose ? _rig : null, Current, _frame, Bone), PickBone, RotateBone, () => { ShowBone(); Later(); });
        _showBones.Click += (_, _) => _view.Redraw();
        Button Dark(string text, string tip, Action act, double width = 30)
        {
            var b = new Button
            {
                Content = text, Width = width, Height = 24, Margin = new Thickness(0, 0, 2, 0), ToolTip = tip, FontFamily = new FontFamily("Segoe UI Symbol"), FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(0xE0, 0xE0, 0xE0)), Background = new SolidColorBrush(Color.FromRgb(0x48, 0x48, 0x48)), BorderBrush = new SolidColorBrush(Color.FromRgb(0x30, 0x30, 0x30)),
                BorderThickness = new Thickness(1), Template = Looks.Flat, Tag = new CornerRadius(3), Cursor = Cursors.Hand,
            };
            b.Click += (_, _) => { act(); _sheet.Focus(); };
            return b;
        }
        TextBlock Words(string t) => new() { Text = t, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 4, 0), Foreground = new SolidColorBrush(Color.FromRgb(0xB8, 0xB8, 0xB8)) };
        void DarkBox(TextBox b) { b.Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E)); b.Foreground = Brushes.White; b.CaretBrush = Brushes.White; b.BorderBrush = new SolidColorBrush(Color.FromRgb(0x50, 0x50, 0x50)); b.Padding = new Thickness(3, 1, 3, 1); b.TextAlignment = TextAlignment.Center; b.VerticalContentAlignment = VerticalAlignment.Center; b.Height = 24; b.Width = 44; }
        _play.Content = "▶";
        _play.Click += (_, _) => { Play(!_playing); _sheet.Focus(); };
        (_play.Width, _play.Height, _play.Margin, _play.FontFamily, _play.FontSize) = (36, 24, new Thickness(0, 0, 2, 0), new FontFamily("Segoe UI Symbol"), 12);
        (_play.Foreground, _play.Background, _play.BorderThickness, _play.Template, _play.Tag, _play.Cursor, _play.ToolTip) = (Brushes.White, new SolidColorBrush(Color.FromRgb(0x47, 0x72, 0xB3)), new Thickness(0), Looks.Flat, new CornerRadius(3), Cursors.Hand, "Play / pause (Space)");
        DarkBox(_frameBox); DarkBox(_length);
        _frameBox.ToolTip = "The picture you're at";
        _length.ToolTip = "The last picture: how long the animation is. 30 pictures are one second.";
        _frameBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            if (int.TryParse(_frameBox.Text.Trim(), out int f) && Current is { } a) { _frame = Math.Clamp(f - 1, 0, a.Length - 1); _playing = false; ShowTime(); }
            e.Handled = true;
        };
        var bar = new WrapPanel { Margin = new Thickness(8, 6, 8, 6), Children =
        {
            Dark("⏮", "To the first picture (Home)", () => Go(0)),
            Dark("◆◀", "To the key before (↓)", () => JumpKey(-1), 38),
            _play,
            Dark("▶◆", "To the next key (↑)", () => JumpKey(1), 38),
            Dark("⏭", "To the last picture (End)", () => Go(int.MaxValue)),
            Words("Picture"), _frameBox,
            Words("Start  1    End"), _length,
            new Border { Width = 14 },
            Dark("Insert key", "A key for the picked bone at this picture, the way it's turned now (I)", InsertKey, 74),
            Dark("Delete key", "Deletes the picked diamond, or the picked bone's key at this picture (X or Delete)", DeleteKey, 74),
        } };
        DockPanel.SetDock(bar, Dock.Top);
        Timeline = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x30, 0x30, 0x30)), BorderBrush = new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x1C)), BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed,
            Child = new DockPanel { Children = { bar, _sheet } },
        };
        Timeline.PreviewKeyDown += (_, e) => { if (!(e.OriginalSource is TextBox)) Keys(e); };
        _view.PreviewKeyDown += (_, e) => { if (Visibility == Visibility.Visible) Keys(e); };
        _view.Ticked += () =>
        {
            if (!_playing || Current is not { } a || !IsVisible) return;
            _frame += 1.5; // 30 pictures a second, drawn every 50 ms
            if (_frame >= a.Length) { if (a.Loop) _frame %= a.Length; else { _frame = a.Length - 1; Play(false); } }
            ShowTime(redraw: false);
        };

        // ---- bones
        _bones.SelectionChanged += (_, _) => { if (!_filling) { _keepBone = Bone >= 0 ? _rig!.Bones[Bone].Name : null; _sheet!.Picked = null; ShowBone(); Marks(); _view.Redraw(); BonePicked?.Invoke(Bone); } };
        string[] axis = { "X (nod)", "Y (shake)", "Z (lean)" };
        for (int k = 0; k < 3; k++)
        {
            int kk = k;
            var s = _turn[k] = new Slider { Minimum = -180, Maximum = 180, SmallChange = 1, LargeChange = 15, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Turns the bone. A key is made at this picture." };
            var t = _turnText[k] = new TextBox { Width = 46, Padding = new Thickness(3, 1, 3, 1), TextAlignment = TextAlignment.Right };
            s.ValueChanged += (_, _) => { if (!_filling) { t.Text = s.Value.ToString("0", CultureInfo.InvariantCulture); Turn(); } };
            t.KeyDown += (_, e) => { if (e.Key == Key.Enter && double.TryParse(t.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) { s.Value = Math.Clamp(v, -180, 180); e.Handled = true; } };
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var label = new TextBlock { Text = axis[k], Width = 64, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(label, Dock.Left);
            DockPanel.SetDock(t, Dock.Right);
            row.Children.Add(label); row.Children.Add(t); row.Children.Add(s);
            _boneTools.Children.Add(row);
        }
        _boneTools.Children.Add(new WrapPanel { Margin = new Thickness(0, 4, 0, 0), Children =
        {
            Small("Remove key", "Takes away this bone's key at this picture", () => { if (Current is { } a && Bone >= 0 && a.RemoveKey(Bone, (int)Math.Round(_frame))) Changed(); }),
            Small("Clear bone", "Takes away all keys of this bone in this animation: it stands still", () => { if (Current is { } a && Bone >= 0 && a.Tracks.Remove(Bone)) Changed(); }),
        } });
        _boneTools.Children.Add(_keyInfo);

        Child = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "Animations", FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 0, 0, 6) },
                    _anims, new Border { Height = 6 }, animRow, lengthRow,
                    Head("Bones"), new TextBlock { Text = "Click a bone on the model to pick it, then drag its rings to turn it. Red, green and blue turn it around its own lines, white around the way you look.", TextWrapping = TextWrapping.Wrap, FontSize = 11, Foreground = dark ? ModelEditWindow.Dim : Theme.Tone(0x60667A), Margin = new Thickness(0, 0, 0, 4) }, _bones, _showBones,
                    Head("Turn the picked bone"), _boneTools,
                },
            },
        };
        KeyDown += (_, e) => { if (e.Key == Key.Space && !(Keyboard.FocusedElement is TextBox)) { Play(!_playing); e.Handled = true; } };
    }

    Animation? Current => _rig != null && _anims.SelectedIndex > 0 ? _rig.Animations.ElementAtOrDefault(_anims.SelectedIndex - 1) : null;
    int Bone => _bones.SelectedItem is ListBoxItem { Tag: int b } ? b : -1;

    /// <summary>Shows a model's animations, or hides when it has no bones.</summary>
    public void ShowModel(Model3D? m)
    {
        if (_dirty) Save();
        _model = m;
        _rig = m?.Rig?.Copy();
        _playing = false;
        if (_rig == null)
        {
            Visibility = Visibility.Collapsed;
            Timeline.Visibility = Visibility.Collapsed;
            _view.Layer = null;
            _view.Pose = null;
            _view.Spin = true;
            return;
        }
        Visibility = Visibility.Visible;
        Timeline.Visibility = Visibility.Visible;
        _view.Layer = _layer;
        _used = m!.UsedBones;
        _view.Spin = false;
        _view.Pose = () => _rig?.Skin(Current, _frame);
        _filling = true;
        _anims.Items.Clear();
        _anims.Items.Add("(standing still)");
        foreach (var a in _rig.Animations) _anims.Items.Add(a.Name);
        int keep = _keepAnim == null ? -1 : _rig.Animations.FindIndex(a => a.Name == _keepAnim);
        _anims.SelectedIndex = keep >= 0 ? keep + 1 : _rig.Animations.Count > 0 ? 1 : 0;
        _bones.Items.Clear();
        for (int i = 0; i < _rig.Bones.Count; i++)
        {
            int depth = 0;
            for (int p = _rig.Bones[i].Parent; p >= 0 && depth < 40; p = _rig.Bones[p].Parent) depth++;
            bool moves = _used.Contains(i);
            _bones.Items.Add(new ListBoxItem
            {
                Content = new string(' ', depth * 2) + _rig.Bones[i].Name, Tag = i,
                Foreground = _dark ? (moves ? ModelEditWindow.Ink : ModelEditWindow.Dim) : moves ? Theme.Tone(0x30343F) : Theme.Tone(0x9097A6),
                ToolTip = moves ? null : "No corners follow this bone itself (the DS has room for 28), but the bones that hang on it still turn with it",
            });
        }
        int bone = _keepBone == null ? -1 : _rig.Find(_keepBone);
        _bones.SelectedIndex = bone >= 0 ? bone : _rig.Bones.Count > 0 ? 0 : -1;
        _filling = false;
        _frame = Math.Min(_frame, Math.Max(0, (Current?.Length ?? 1) - 1));
        Fill();
    }

    void Fill()
    {
        var a = Current;
        _keepAnim = a?.Name;
        _filling = true;
        _loop.IsEnabled = _length.IsEnabled = _frameBox.IsEnabled = _play.IsEnabled = a != null;
        _loop.IsChecked = a?.Loop ?? false;
        _length.Text = (a?.Length ?? 1).ToString(CultureInfo.InvariantCulture);
        _filling = false;
        ShowTime();
        Marks();
    }

    void ShowTime(bool redraw = true)
    {
        var a = Current;
        if (!_frameBox.IsKeyboardFocused) _frameBox.Text = (Math.Round(_frame) + 1).ToString(CultureInfo.InvariantCulture);
        _at.Text = a == null ? "standing still" : $"picture {Math.Round(_frame) + 1:0} of {a.Length} ({_frame / Animation.PerSecond:0.0} s)";
        _play.Content = _playing ? "⏸" : "▶";
        _sheet.InvalidateVisual();
        if (!_playing) ShowBone();
        if (redraw) _view.Redraw();
    }

    void ShowBone()
    {
        int b = Bone;
        _boneTools.IsEnabled = b >= 0;
        if (b < 0 || _rig == null) return;
        var (x, y, z) = _rig.Away(Current, b, _frame);
        _filling = true;
        foreach (var (k, v) in new[] { (0, x), (1, y), (2, z) }) { _turn[k].Value = v; _turnText[k].Text = v.ToString("0", CultureInfo.InvariantCulture); }
        _filling = false;
        var keys = Current is { } a && a.Tracks.TryGetValue(b, out var l) ? l.Select(k => k.Frame + 1).ToList() : new List<int>();
        bool here = Current != null && keys.Contains((int)Math.Round(_frame) + 1);
        _keyInfo.Text = Current == null ? "Pick or make an animation first. Turning a bone then makes a key at the picture you're at."
            : (here ? "This bone has a key at this picture. " : "No key here: the bone turns between its keys. Turning it makes one. ") +
              (keys.Count == 0 ? "It has no keys in this animation." : $"Keys at picture{(keys.Count == 1 ? "" : "s")} {string.Join(", ", keys.Take(12))}{(keys.Count > 12 ? "…" : "")}.");
    }

    /// <summary>The timeline draws the keys again.</summary>
    void Marks() => _sheet?.InvalidateVisual();

    void Go(int f)
    {
        if (Current is not { } a) return;
        _frame = Math.Clamp(f, 0, a.Length - 1);
        _playing = false;
        ShowTime();
    }

    /// <summary>To the picked bone's next or earlier key (all bones' keys if it has none).</summary>
    void JumpKey(int way)
    {
        if (Current is not { } a) return;
        var keys = (Bone >= 0 && a.Tracks.TryGetValue(Bone, out var mine) ? mine.Select(k => k.Frame) : a.KeyFrames).ToList();
        int now = (int)Math.Round(_frame);
        var to = way > 0 ? keys.Where(k => k > now).DefaultIfEmpty(-1).Min() : keys.Where(k => k < now).DefaultIfEmpty(-1).Max();
        if (to >= 0) Go(to);
    }

    void PickBone(int b)
    {
        _bones.SelectedIndex = b;
        _bones.ScrollIntoView(_bones.SelectedItem);
    }

    /// <summary>Turns the picked bone around a line (in the model's space) by an angle, and keys it at this picture.</summary>
    void RotateBone(System.Numerics.Vector3 axis, double angle)
    {
        if (_rig == null || Bone < 0) return;
        if (Current == null) NewAnimation(ask: false);
        var a = Current!;
        int b = Bone, f = (int)Math.Round(_frame);
        var (r, t) = _rig.At(a, b, f);
        var where = _rig.Globals(a, f)[b] * _rig.Space;
        System.Numerics.Matrix4x4.Invert(where, out var back);
        var own = System.Numerics.Vector3.TransformNormal(axis, back);
        if (own.LengthSquared() < 1e-12f) return;
        var turn = System.Numerics.Matrix4x4.CreateFromAxisAngle(System.Numerics.Vector3.Normalize(own), (float)angle) * System.Numerics.Matrix4x4.CreateFromQuaternion(System.Numerics.Quaternion.Normalize(r));
        a.SetKey(b, new BoneKey(f, System.Numerics.Quaternion.Normalize(System.Numerics.Quaternion.CreateFromRotationMatrix(turn)), t));
        _frame = f;
        _view.Redraw();
        Marks();
        _dirty = true;
    }

    void InsertKey()
    {
        if (_rig == null || Bone < 0) { _tab.Tell("Pick a bone first: click it on the model."); return; }
        if (Current == null) NewAnimation(ask: false);
        var a = Current!;
        int f = (int)Math.Round(_frame);
        var (r, t) = _rig.At(a, Bone, f);
        a.SetKey(Bone, new BoneKey(f, r, t));
        _sheet.Picked = (1, f);
        Changed();
    }

    void DeleteKey()
    {
        if (Current is not { } a) return;
        bool any = false;
        if (_sheet.Picked is { } p)
        {
            if (p.Row == 0) foreach (var b in a.Tracks.Keys.ToList()) any |= a.RemoveKey(b, p.Frame);
            else if (Bone >= 0) any = a.RemoveKey(Bone, p.Frame);
        }
        else if (Bone >= 0) any = a.RemoveKey(Bone, (int)Math.Round(_frame));
        _sheet.Picked = null;
        if (any) Changed();
    }

    /// <summary>Keys like Blender's: Space plays, I puts a key in, X or Delete takes it out, the arrows go a picture or a key on.</summary>
    void Keys(KeyEventArgs e)
    {
        if (!HandleKey(e.Key)) return;
        e.Handled = true;
    }

    bool HandleKey(Key k)
    {
        switch (k)
        {
            case Key.Space: Play(!_playing); break;
            case Key.I: InsertKey(); break;
            case Key.X or Key.Delete: DeleteKey(); break;
            case Key.Left: Go((int)Math.Round(_frame) - 1); break;
            case Key.Right: Go((int)Math.Round(_frame) + 1); break;
            case Key.Up: JumpKey(1); break;
            case Key.Down: JumpKey(-1); break;
            case Key.Home: Go(0); break;
            case Key.End: Go(int.MaxValue); break;
            default: return false;
        }
        return true;
    }

    void Play(bool on)
    {
        if (Current == null) on = false;
        if (on && Current is { } a && !a.Loop && _frame >= a.Length - 1) _frame = 0;
        _playing = on;
        ShowTime();
    }

    void Turn()
    {
        if (_rig == null || Bone < 0) return;
        if (Current == null) NewAnimation(ask: false);
        var a = Current!;
        int b = Bone, f = (int)Math.Round(_frame);
        var (_, t) = _rig.At(a, b, f);
        a.SetKey(b, new BoneKey(f, _rig.Turned(b, _turn[0].Value, _turn[1].Value, _turn[2].Value), t));
        _frame = f;
        _view.Redraw();
        Marks();
        _keyInfo.Text = "Key made at picture " + (f + 1) + ".";
        Later();
    }

    void Changed()
    {
        Fill();
        _view.Redraw();
        Later();
    }

    void Later() { _dirty = true; _save.Stop(); _save.Start(); }

    /// <summary>Puts the changes into the game (one step for Undo).</summary>
    void Save(Action? also = null)
    {
        _save.Stop();
        if ((!_dirty && also == null) || _rig == null) return;
        _dirty = false;
        _commit(_rig, also);
    }

    void SetLength()
    {
        if (Current is not { } a || !int.TryParse(_length.Text.Trim(), out int n)) { Fill(); return; }
        n = Math.Clamp(n, 1, 60 * Animation.PerSecond);
        if (n == a.Length) return;
        a.Length = n;
        foreach (var b in a.Tracks.Keys.ToList()) { a.Tracks[b].RemoveAll(k => k.Frame >= n); if (a.Tracks[b].Count == 0) a.Tracks.Remove(b); }
        _frame = Math.Min(_frame, n - 1);
        Changed();
    }

    string Fresh(string name)
    {
        name = name.Trim().Length == 0 ? "animation" : name.Trim();
        var n = name; int i = 2;
        while (_rig!.Animations.Any(a => a.Name == n)) n = $"{name} {i++}";
        return n;
    }

    void Select(Animation a)
    {
        _filling = true;
        _anims.Items.Clear();
        _anims.Items.Add("(standing still)");
        foreach (var x in _rig!.Animations) _anims.Items.Add(x.Name);
        _anims.SelectedIndex = _rig.Animations.IndexOf(a) + 1;
        _filling = false;
        _frame = 0;
        Fill();
    }

    void NewAnimation() => NewAnimation(true);

    void NewAnimation(bool ask)
    {
        if (_rig == null) return;
        string name = Fresh("animation");
        if (ask)
        {
            if (InputDialog.Ask(Window.GetWindow(this)!, "New Animation", "Name:", name) is not { } n) return;
            name = Fresh(n);
        }
        var a = new Animation { Name = name, Length = Animation.PerSecond };
        _rig.Animations.Add(a);
        Select(a);
        _dirty = true;
        Save();
    }

    void RenameAnimation()
    {
        if (Current is not { } a || InputDialog.Ask(Window.GetWindow(this)!, "Rename Animation", "New name:", a.Name) is not { } n || n.Trim() == a.Name) return;
        var old = a.Name;
        a.Name = Fresh(n);
        _keepAnim = a.Name;
        Select(a);
        _dirty = true;
        Save(() => _tab.Project.RenameInBlocks(old, a.Name, new[] { "anim" }));
    }

    void DeleteAnimation()
    {
        if (Current is not { } a) return;
        int uses = _tab.Project.Sprites.SelectMany(s => s.AllBlocks()).Count(b => b.Inputs.Any(i => i.Value == a.Name) && b.Def.Slots.Any(s => s.Menu == "anim"));
        if (MessageBox.Show(Window.GetWindow(this)!, $"Delete the animation \"{a.Name}\"?" + (uses > 0 ? $" {uses} block(s) play it." : "") + "\n\nUndo (Ctrl+Z) brings it back.", "Delete Animation", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _rig!.Animations.Remove(a);
        _keepAnim = null;
        _filling = true;
        _anims.Items.Clear();
        _anims.Items.Add("(standing still)");
        foreach (var x in _rig.Animations) _anims.Items.Add(x.Name);
        _anims.SelectedIndex = _rig.Animations.Count > 0 ? 1 : 0;
        _filling = false;
        _frame = 0;
        Fill();
        _dirty = true;
        Save();
    }

    void FromFile()
    {
        var d = new OpenFileDialog { Filter = "FBX files (*.fbx)|*.fbx" };
        if (d.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            if (new FileInfo(d.FileName).Length > 400L << 20) throw new InvalidDataException("This file is bigger than 400 MB.");
            var (added, missing) = AddFrom(ModelLoader.FbxAnimations(File.ReadAllBytes(d.FileName)), System.IO.Path.GetFileNameWithoutExtension(d.FileName));
            if (added.Count == 0) { _tab.Tell("None of the bones in that file have the same names as this character's bones, so its animations don't fit."); return; }
            _tab.Tell($"Added {string.Join(", ", added.Select(a => $"\"{a}\""))}." + (missing > 0 ? $" {missing} bone(s) of that file aren't in this character and were left out." : ""));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { _tab.Tell("That file's animations couldn't be used: " + ex.Message); }
    }

    /// <summary>
    /// Adds another skeleton's animations, going by the bones' names. Bones keep their own lengths; only the first bone
    /// (the hips) moves around, as far as it would in its own size.
    /// </summary>
    internal (List<string> Added, int Missing) AddFrom(Rig from, string fileName)
    {
        var added = new List<string>();
        int missing = 0;
        if (_rig == null) return (added, 0);
        var map = new Dictionary<int, int>();
        static string Plain(string n) { int c = n.LastIndexOf(':'); return (c >= 0 ? n[(c + 1)..] : n).ToLowerInvariant(); }
        for (int i = 0; i < from.Bones.Count; i++)
        {
            int to = _rig.Find(from.Bones[i].Name);
            if (to < 0) to = _rig.Bones.FindIndex(b => Plain(b.Name) == Plain(from.Bones[i].Name));
            if (to >= 0) map[i] = to; else missing++;
        }
        if (map.Count == 0) return (added, missing);
        foreach (var a in from.Animations)
        {
            var n = new Animation { Name = Fresh(a.Name == "animation" ? fileName : a.Name), Length = a.Length, Loop = a.Loop };
            foreach (var (b, keys) in a.Tracks)
            {
                if (!map.TryGetValue(b, out int to)) continue;
                var mine = _rig.Bones[to];
                var theirs = from.Bones[b];
                bool root = mine.Parent < 0 || !map.ContainsValue(mine.Parent);
                float scale = theirs.T.Length() > 1e-5f ? mine.T.Length() / theirs.T.Length() : 1;
                n.Tracks[to] = keys.Select(k => k with { T = root ? mine.T + (k.T - theirs.T) * scale : mine.T }).ToList();
            }
            if (n.Tracks.Count == 0) continue;
            _rig.Animations.Add(n);
            added.Add(n.Name);
        }
        if (added.Count > 0) { Select(_rig.Animations.First(x => x.Name == added[0])); _dirty = true; Save(); }
        return (added, missing);
    }

    // ---- for the tests
    internal void PickForTest(string anim) { int i = _rig?.Animations.FindIndex(a => a.Name == anim) ?? -1; _anims.SelectedIndex = i + 1; }
    internal void FrameForTest(double f) { _frame = f; _playing = false; ShowTime(); }
    internal BoneLayer BonesForTest => _layer;
    internal DopeSheet SheetForTest => _sheet;
    internal void KeyForTest(Key k) => HandleKey(k);
    internal int PickedBoneForTest => Bone;
    internal void BoneForTest(int b) { _bones.SelectedIndex = b; }
    internal void TurnForTest(double x, double y, double z) { _turn[0].Value = x; _turn[1].Value = y; _turn[2].Value = z; }
    internal void NewForTest() => NewAnimation(false);
    internal void SaveNowForTest() => Save();
    internal Rig? RigForTest => _rig;
    internal (string Anim, double Frame, int Keys, string At) StateForTest => (Current?.Name ?? "", _frame, Current?.Tracks.Values.Sum(k => k.Count) ?? 0, _at.Text);
}
