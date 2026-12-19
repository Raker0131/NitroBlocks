using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Input;
using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Services;

/// <summary>Which keys and which controller buttons are which DS button. Kept in the settings; what isn't there is how it was at first.</summary>
public static class PlayKeys
{
    /// <summary>The DS's buttons, in the order the settings show them.</summary>
    public static readonly (string Name, string Says, int Bit)[] Buttons =
    {
        ("Up", "D-pad up", NdsMachine.KeyUp), ("Down", "D-pad down", NdsMachine.KeyDown), ("Left", "D-pad left", NdsMachine.KeyLeft), ("Right", "D-pad right", NdsMachine.KeyRight),
        ("A", "A", NdsMachine.KeyA), ("B", "B", NdsMachine.KeyB), ("X", "X", NdsMachine.KeyX), ("Y", "Y", NdsMachine.KeyY),
        ("L", "L", NdsMachine.KeyL), ("R", "R", NdsMachine.KeyR), ("Start", "Start", NdsMachine.KeyStart), ("Select", "Select", NdsMachine.KeySelect),
    };

    static readonly Dictionary<string, string> First = new()
    {
        ["1Up"] = "Up", ["1Down"] = "Down", ["1Left"] = "Left", ["1Right"] = "Right", ["1A"] = "Z", ["1B"] = "X", ["1X"] = "S", ["1Y"] = "A", ["1L"] = "Q", ["1R"] = "W", ["1Start"] = "Return", ["1Select"] = "Back,RightShift",
        ["2Up"] = "I", ["2Down"] = "K", ["2Left"] = "J", ["2Right"] = "L", ["2A"] = "U", ["2B"] = "O", ["2X"] = "Y", ["2Y"] = "P", ["2L"] = "", ["2R"] = "", ["2Start"] = "", ["2Select"] = "",
    };

    static readonly Dictionary<string, string> FirstPad = new()
    {
        // By where they are: on a DS, A is the button on the right.
        ["Up"] = "Up", ["Down"] = "Down", ["Left"] = "Left", ["Right"] = "Right", ["A"] = "East", ["B"] = "South", ["X"] = "North", ["Y"] = "West", ["L"] = "L1,L2", ["R"] = "R1,R2", ["Start"] = "Start", ["Select"] = "Back",
    };

    static readonly HashSet<Key> Never = new()
    {
        Key.None, Key.Escape, Key.Tab, Key.LWin, Key.RWin, Key.Apps, Key.LeftCtrl, Key.RightCtrl, Key.LeftAlt, Key.RightAlt, Key.System, Key.CapsLock, Key.NumLock, Key.Scroll, Key.ImeProcessed, Key.DeadCharProcessed, Key.PrintScreen,
    };

    /// <summary>Keys that NitroBlocks or Windows needs.</summary>
    public static bool Allowed(Key k) => !Never.Contains(k) && k is < Key.F1 or > Key.F24;

    // Read by the game's thread, so they're always replaced as a whole.
    static volatile Dictionary<Key, (int Player, int Bit)> _keys = new();
    static volatile (uint Mask, int Bit)[] _pad = Array.Empty<(uint, int)>();

    static PlayKeys() => Use(AppSettings.Current);

    public static void Use(AppSettings s)
    {
        var keys = new Dictionary<Key, (int, int)>();
        foreach (int p in new[] { 1, 2 }) foreach (var b in Buttons) foreach (var k in KeysOf(s, p, b.Name)) keys.TryAdd(k, (p, b.Bit));
        _keys = keys;
        var pad = new List<(uint, int)>();
        uint used = 0;
        foreach (var b in Buttons) { uint m = PadOf(s, b.Name).Aggregate(0u, (m, x) => m | 1u << (int)x); used |= m; if (m != 0) pad.Add((m, b.Bit)); }
        // The stick works like the D-pad, unless it's used for something else.
        foreach (var (stick, bit) in new[] { (PadButton.StickUp, NdsMachine.KeyUp), (PadButton.StickDown, NdsMachine.KeyDown), (PadButton.StickLeft, NdsMachine.KeyLeft), (PadButton.StickRight, NdsMachine.KeyRight) })
            if ((used & 1u << (int)stick) == 0) pad.Add((1u << (int)stick, bit));
        _pad = pad.ToArray();
    }

    /// <summary>The DS button for a key, or -1.</summary>
    public static int Bit(Key k, int player) => _keys.TryGetValue(k, out var b) && b.Player == player ? b.Bit : -1;

    /// <summary>What a controller presses, as DS buttons.</summary>
    public static int FromPad(uint pressed)
    {
        int keys = 0;
        foreach (var (mask, bit) in _pad) if ((pressed & mask) != 0) keys |= 1 << bit;
        return keys;
    }

    // ================================================================ reading and changing the settings

    public static Key[] KeysOf(AppSettings s, int player, string button) =>
        (s.PlayKeys.TryGetValue(player + button, out var t) && t != null ? t : First[player + button]).Split(',').Select(x => Enum.TryParse<Key>(x, out var k) && Enum.IsDefined(k) && Allowed(k) ? k : Key.None).Where(k => k != Key.None).ToArray();

    public static PadButton[] PadOf(AppSettings s, string button) =>
        (s.PlayPad.TryGetValue(button, out var t) && t != null ? t : FirstPad[button]).Split(',').Select(x => Enum.TryParse<PadButton>(x, out var k) && Enum.IsDefined(k) ? k : (PadButton?)null).OfType<PadButton>().ToArray();

    /// <summary>One key is one button. If another button had this key, the two swap.</summary>
    public static void SetKey(AppSettings s, int player, string button, Key key)
    {
        var old = KeysOf(s, player, button);
        if (old.Contains(key)) { s.PlayKeys[player + button] = key.ToString(); return; }
        foreach (int p in new[] { 1, 2 })
            foreach (var b in Buttons)
            {
                var has = KeysOf(s, p, b.Name);
                if (!has.Contains(key)) continue;
                var left = has.Where(k => k != key).ToList();
                if (left.Count == 0 && old.Length > 0) left.Add(old[0]);
                s.PlayKeys[p + b.Name] = string.Join(",", left);
            }
        s.PlayKeys[player + button] = key.ToString();
    }

    public static void SetPad(AppSettings s, string button, PadButton press)
    {
        var old = PadOf(s, button);
        if (!old.Contains(press))
            foreach (var b in Buttons)
            {
                var has = PadOf(s, b.Name);
                if (!has.Contains(press)) continue;
                var left = has.Where(k => k != press).ToList();
                if (left.Count == 0 && old.Length > 0) left.Add(old[0]);
                s.PlayPad[b.Name] = string.Join(",", left);
            }
        s.PlayPad[button] = press.ToString();
    }

    /// <summary>The button with an A on it is A, wherever it is. On Nintendo's own controllers that's how it is anyway.</summary>
    public static void SameLetters(AppSettings s)
    {
        s.PlayPad.Clear();
        foreach (var (b, p) in new[] { ("A", "South"), ("B", "East"), ("X", "West"), ("Y", "North") }) s.PlayPad[b] = p;
    }

    // ================================================================ names

    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint how);

    public static string Name(Key k)
    {
        switch (k)
        {
            case Key.Up: return "Arrow up"; case Key.Down: return "Arrow down"; case Key.Left: return "Arrow left"; case Key.Right: return "Arrow right";
            case Key.Return: return "Enter"; case Key.Back: return "Backspace"; case Key.Space: return "Space"; case Key.LeftShift: return "Left Shift"; case Key.RightShift: return "Right Shift";
            case Key.Delete: return "Delete"; case Key.Insert: return "Insert"; case Key.Home: return "Home"; case Key.End: return "End"; case Key.PageUp: return "Page up"; case Key.PageDown: return "Page down";
        }
        if (k is >= Key.NumPad0 and <= Key.NumPad9) return "Number pad " + (k - Key.NumPad0);
        if (k is Key.Add or Key.Subtract or Key.Multiply or Key.Divide or Key.Decimal) return "Number pad " + (k switch { Key.Add => "+", Key.Subtract => "-", Key.Multiply => "*", Key.Divide => "/", _ => "." });
        // What's printed on it depends on the keyboard's country.
        uint c = MapVirtualKey((uint)KeyInterop.VirtualKeyFromKey(k), 2) & 0xFFFF;
        return c > 32 ? char.ToUpper((char)c).ToString() : k.ToString();
    }

    public static string Names(AppSettings s, int player, string button) => KeysOf(s, player, button) is { Length: > 0 } k ? string.Join(" or ", k.Select(Name)) : "";

    /// <summary>One line with all the keys, for under the emulator.</summary>
    public static string Help(AppSettings s, int player)
    {
        string One(string b) => KeysOf(s, player, b) is { Length: > 0 } k ? Name(k[0]) : "";
        var pad = new[] { "Up", "Left", "Down", "Right" }.Select(One).ToArray();
        var parts = new List<string> { (pad.SequenceEqual(new[] { "Arrow up", "Arrow left", "Arrow down", "Arrow right" }) ? "Arrows" : string.Join(" ", pad.Where(x => x.Length > 0))) + " = D-pad" };
        foreach (var b in Buttons.Skip(4)) if (One(b.Name) is { Length: > 0 } k) parts.Add($"{k} = {b.Name}");
        return string.Join(" · ", parts);
    }
}
