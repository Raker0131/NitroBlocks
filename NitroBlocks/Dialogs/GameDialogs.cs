using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NitroBlocks.Game;

namespace NitroBlocks.Dialogs;

/// <summary>A small dialog with OK and Cancel.</summary>
public abstract class SmallDialog : Window
{
    protected SmallDialog(Window owner, string title)
    {
        Theme.DressEarly(this);
        Owner = owner;
        Title = title;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 12;
    }

    protected virtual string? Problem() => null;

    protected void Body(params UIElement[] parts)
    {
        var stack = new StackPanel { Margin = new Thickness(14), MinWidth = 320 };
        foreach (var p in parts) stack.Children.Add(p);
        var ok = new Button { Content = "OK", Width = 80, IsDefault = true, Margin = new Thickness(0, 0, 6, 0) };
        ok.Click += (_, _) =>
        {
            if (Problem() is { } bad) MessageBox.Show(this, bad, Title, MessageBoxButton.OK, MessageBoxImage.Information);
            else DialogResult = true;
        };
        stack.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0),
            Children = { ok, new Button { Content = "Cancel", Width = 80, IsCancel = true } },
        });
        Content = stack;
    }

    protected static TextBlock Label(string text) => new() { Text = text, Margin = new Thickness(0, 8, 0, 4) };
}

public sealed class NewVariableDialog : SmallDialog
{
    readonly TextBox _name = new() { Padding = new Thickness(3) };
    readonly RadioButton _all = new() { Content = "For all sprites", IsChecked = true, Margin = new Thickness(0, 10, 0, 4) };
    readonly RadioButton _one = new();

    NewVariableDialog(Window owner, string? sprite) : base(owner, "New Variable")
    {
        _one.Content = $"For {sprite} only (every clone gets its own)";
        _one.Visibility = sprite == null ? Visibility.Collapsed : Visibility.Visible;
        Body(Label("Name of the variable:"), _name, _all, _one);
        Loaded += (_, _) => _name.Focus();
    }

    public static (string Name, bool OnlyHere)? Ask(Window owner, string? sprite)
    {
        var d = new NewVariableDialog(owner, sprite);
        return d.ShowDialog() == true ? (d._name.Text.Trim(), d._one.IsChecked == true) : null;
    }
}

/// <summary>Make or change a custom block: its name, its inputs, and whether it runs all at once.</summary>
public sealed class CustomBlockDialog : SmallDialog
{
    readonly TextBox _name = new() { Padding = new Thickness(3) };
    readonly StackPanel _inputs = new();
    readonly CheckBox _fast = new() { Content = "Run all at once, without waiting for the screen", Margin = new Thickness(0, 12, 0, 0) };
    readonly List<(TextBox Name, bool IsBool)> _rows = new();
    readonly HashSet<string> _taken;

    CustomBlockDialog(Window owner, CustomBlock? old, IEnumerable<string> taken) : base(owner, old == null ? "Make a Block" : "Edit Block")
    {
        _taken = new(taken, StringComparer.OrdinalIgnoreCase);
        var number = new Button { Content = "Add a number input", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 0) };
        var boolean = new Button { Content = "Add a yes/no input", Padding = new Thickness(8, 3, 8, 3) };
        number.Click += (_, _) => AddRow(GameProject.FreshName("number", _rows.Select(r => r.Name.Text)), false);
        boolean.Click += (_, _) => AddRow(GameProject.FreshName("yesno", _rows.Select(r => r.Name.Text)), true);
        _name.Text = old?.Name ?? "";
        _fast.IsChecked = old?.Fast == true;
        foreach (var i in old?.Inputs ?? new()) AddRow(i.Name, i.IsBool);
        Body(Label("What should the block be called?"), _name, Label("Inputs (values you give the block when you use it):"), _inputs,
            new StackPanel { Orientation = Orientation.Horizontal, Children = { number, boolean } }, _fast);
        Loaded += (_, _) => _name.Focus();
    }

    void AddRow(string name, bool isBool)
    {
        if (_rows.Count >= 8) return;
        var box = new TextBox { Text = name, Width = 180, Padding = new Thickness(3) };
        var row = (box, isBool);
        var remove = new Button { Content = "Remove", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(6, 2, 6, 2) };
        var line = new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5),
            Children = { box, new TextBlock { Text = isBool ? "yes/no" : "number", Width = 50, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.Tone(0x808080) }, remove },
        };
        remove.Click += (_, _) => { _inputs.Children.Remove(line); _rows.Remove(row); };
        _rows.Add(row);
        _inputs.Children.Add(line);
    }

    protected override string? Problem()
    {
        if (_name.Text.Trim().Length == 0) return "Give the block a name.";
        if (_taken.Contains(_name.Text.Trim())) return "This sprite already has a block with that name.";
        var names = _rows.Select(r => r.Name.Text.Trim()).ToList();
        if (names.Any(n => n.Length == 0)) return "Every input needs a name.";
        return names.Distinct(StringComparer.OrdinalIgnoreCase).Count() < names.Count ? "Two inputs have the same name." : null;
    }

    public static CustomBlock? Ask(Window owner, CustomBlock? old, IEnumerable<string> taken)
    {
        var d = new CustomBlockDialog(owner, old, taken);
        if (d.ShowDialog() != true) return null;
        return new CustomBlock
        {
            Name = d._name.Text.Trim(), Fast = d._fast.IsChecked == true,
            Inputs = d._rows.Select(r => new CustomInput { Name = r.Name.Text.Trim(), IsBool = r.IsBool }).ToList(),
        };
    }
}
