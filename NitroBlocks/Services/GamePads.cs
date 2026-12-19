using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace NitroBlocks.Services;

/// <summary>The buttons of a controller, by where they are. South is A on an Xbox controller and the cross on a PlayStation one.</summary>
public enum PadButton
{
    South, East, West, North, L1, R1, L2, R2, Back, Start, LeftStick, RightStick, Up, Down, Left, Right, StickUp, StickDown, StickLeft, StickRight, RightUp, RightDown, RightLeft, RightRight,
    Extra1, Extra2, Extra3, Extra4, Extra5, Extra6, Extra7, Extra8,
}

public enum PadKind { Xbox, PlayStation, Nintendo, Other }

/// <summary>A controller that's connected. <see cref="Pressed"/> has a bit for every <see cref="PadButton"/>.</summary>
public sealed class GamePad
{
    public required string Id { get; init; }
    public PadKind Kind { get; init; }
    public uint Pressed;
    internal bool Centered; // the stick has been in the middle
    public string Name => Kind switch { PadKind.Xbox => "Xbox controller", PadKind.PlayStation => "PlayStation controller", PadKind.Nintendo => "Nintendo controller", _ => "Controller" };

    public static string Says(PadButton b, PadKind kind)
    {
        int k = (int)kind;
        string Pick(params string[] n) => n[k];
        return b switch
        {
            PadButton.South => Pick("A", "Cross", "B", "Lower button"), PadButton.East => Pick("B", "Circle", "A", "Right button"), PadButton.West => Pick("X", "Square", "Y", "Left button"), PadButton.North => Pick("Y", "Triangle", "X", "Upper button"),
            PadButton.L1 => Pick("LB", "L1", "L", "L1"), PadButton.R1 => Pick("RB", "R1", "R", "R1"), PadButton.L2 => Pick("LT", "L2", "ZL", "L2"), PadButton.R2 => Pick("RT", "R2", "ZR", "R2"),
            PadButton.Back => Pick("View", "Share", "Minus", "Select"), PadButton.Start => Pick("Menu", "Options", "Plus", "Start"), PadButton.LeftStick => "Left stick, pressed", PadButton.RightStick => "Right stick, pressed",
            PadButton.Up => "D-pad up", PadButton.Down => "D-pad down", PadButton.Left => "D-pad left", PadButton.Right => "D-pad right",
            PadButton.StickUp => "Stick up", PadButton.StickDown => "Stick down", PadButton.StickLeft => "Stick left", PadButton.StickRight => "Stick right",
            PadButton.RightUp => "Right stick up", PadButton.RightDown => "Right stick down", PadButton.RightLeft => "Right stick left", PadButton.RightRight => "Right stick right",
            _ => "Extra button " + (b - PadButton.Extra1 + 1),
        };
    }
}

/// <summary>
/// Finds controllers and reads them, on a thread of its own, and only while a game runs or the settings show them. Xbox controllers
/// (and all that act like one) go through XInput, others through Windows' older joystick functions.
/// </summary>
public static class GamePads
{
    static volatile GamePad[] _pads = Array.Empty<GamePad>();
    static volatile bool _front = true;
    static int _users;
    static Thread? _thread;
    static readonly object Lock = new();
    static Dispatcher? _ui;

    /// <summary>All connected controllers. The first one plays on the first DS, the second one on the next player's DS.</summary>
    public static IReadOnlyList<GamePad> All => _pads;
    /// <summary>One was connected or taken away.</summary>
    public static event Action? Changed;

    /// <summary>The DS buttons that a player's controller holds down. Nothing while you're in another program.</summary>
    public static int Keys(int player) => _pads is var p && player < p.Length && _front ? PlayKeys.FromPad(Volatile.Read(ref p[player].Pressed)) : 0;

    /// <summary>For tests: these instead of real ones. Null: the real ones again.</summary>
    internal static void Pretend(params GamePad[]? pads) { _pretend = pads != null; _front = true; if (pads != null) { _pads = pads; Tell(); } }
    static volatile bool _pretend;

    public static void Need()
    {
        lock (Lock)
        {
            if (_ui == null && Application.Current is { } app)
            {
                _ui = app.Dispatcher;
                app.Activated += (_, _) => _front = true;
                app.Deactivated += (_, _) => _front = false;
            }
            if (++_users > 1 || _thread != null) return;
            _thread = new Thread(Loop) { IsBackground = true, Name = "Controllers" };
            _thread.Start();
        }
    }

    public static void Done() { lock (Lock) _users--; }

    static void Tell() { if (_ui != null) _ui.BeginInvoke(() => Changed?.Invoke()); else Changed?.Invoke(); }

    static void Loop()
    {
        long look = 0;
        int devices = -1;
        var found = new List<GamePad>();
        while (true)
        {
            lock (Lock) if (_users <= 0) { if (!_pretend) _pads = Array.Empty<GamePad>(); _thread = null; return; }
            if (_pretend) { Thread.Sleep(50); continue; }
            bool changed = found.RemoveAll(p => !Read(p)) > 0;
            if (Environment.TickCount64 >= look)
            {
                look = Environment.TickCount64 + 1500;
                changed |= Look(found, ref devices);
            }
            if (changed) { _pads = found.ToArray(); Tell(); }
            Thread.Sleep(found.Count > 0 ? 6 : 60);
        }
    }

    static bool Look(List<GamePad> found, ref int devices)
    {
        bool more = false;
        void Add(GamePad p) { if (found.All(f => f.Id != p.Id) && Read(p)) { found.Add(p); more = true; } }
        for (int i = 0; i < 4; i++) Add(new GamePad { Id = "x" + i, Kind = PadKind.Xbox });
        try
        {
            uint n = 0, size = (uint)Marshal.SizeOf<RawDevice>();
            GetRawInputDeviceList(null, ref n, size);
            if (n != devices) { if (devices >= 0) joyConfigChanged(0); devices = (int)n; } // Windows remembers what was connected before
            var xbox = new HashSet<(int, int)>();
            var list = new RawDevice[n];
            if (n > 0 && GetRawInputDeviceList(list, ref n, size) != uint.MaxValue)
                foreach (var d in list.Where(d => d.Type == 2))
                {
                    uint chars = 0;
                    GetRawInputDeviceInfo(d.Device, 0x20000007, null, ref chars);
                    if (chars is 0 or > 2000) continue;
                    var name = new char[chars + 1];
                    GetRawInputDeviceInfo(d.Device, 0x20000007, name, ref chars);
                    if (XboxIds(new string(name)) is { } ids) xbox.Add(ids);
                }
            for (uint i = 0; i < Math.Min(16, joyGetNumDevs()); i++)
                if (joyGetDevCaps(i, out var c, (uint)Marshal.SizeOf<JoyCaps>()) == 0 && !xbox.Contains((c.Mid, c.Pid)) && c.Buttons > 1)
                    Add(new GamePad { Id = $"j{i} {c.Mid:X4}{c.Pid:X4}", Kind = c.Mid switch { 0x054C => PadKind.PlayStation, 0x057E => PadKind.Nintendo, _ => PadKind.Other } });
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        return more;
    }

    /// <summary>Maker and model of a controller that XInput has already, from its name in Windows. With a cable: VID_045E&PID_028E&IG_00, with Bluetooth: VID&0002045e_PID&02e0&IG_00.</summary>
    internal static (int, int)? XboxIds(string name)
    {
        if (!name.Contains("IG_", StringComparison.OrdinalIgnoreCase)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(name, "VID(?:_|&[0-9A-F]{4})([0-9A-F]{4}).*?PID[_&]([0-9A-F]{4})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success ? (Convert.ToInt32(m.Groups[1].Value, 16), Convert.ToInt32(m.Groups[2].Value, 16)) : null;
    }

    static bool Read(GamePad p)
    {
        int n = p.Id[1] - '0';
        if (p.Id[0] == 'x')
        {
            try
            {
                if (XInputGetState(n, out var x) != 0) return false;
                Volatile.Write(ref p.Pressed, FromXInput(x.Buttons, x.LeftTrigger, x.RightTrigger, x.Lx, x.Ly, x.Rx, x.Ry));
                return true;
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
        }
        int id = int.Parse(p.Id.AsSpan(1, p.Id.IndexOf(' ') - 1));
        var j = new JoyInfo { Size = Marshal.SizeOf<JoyInfo>(), Flags = 0xFF };
        if (joyGetPosEx((uint)id, ref j) != 0) return false;
        Volatile.Write(ref p.Pressed, FromJoystick(p, j.Buttons, j.Pov, j.X, j.Y));
        return true;
    }

    static uint Bit(PadButton b, bool on = true) => on ? 1u << (int)b : 0;

    /// <summary>A stick (-1 to 1, up is plus) as four buttons. Slanted gives two of them.</summary>
    static uint Stick(double x, double y, PadButton up)
    {
        double l = Math.Sqrt(x * x + y * y);
        if (l < 0.45) return 0;
        (x, y) = (x / l, y / l);
        return Bit(up, y > 0.38) | Bit(up + 1, y < -0.38) | Bit(up + 2, x < -0.38) | Bit(up + 3, x > 0.38);
    }

    internal static uint FromXInput(int b, byte lt, byte rt, short lx, short ly, short rx, short ry) =>
        Bit(PadButton.Up, (b & 1) != 0) | Bit(PadButton.Down, (b & 2) != 0) | Bit(PadButton.Left, (b & 4) != 0) | Bit(PadButton.Right, (b & 8) != 0) | Bit(PadButton.Start, (b & 0x10) != 0) | Bit(PadButton.Back, (b & 0x20) != 0) |
        Bit(PadButton.LeftStick, (b & 0x40) != 0) | Bit(PadButton.RightStick, (b & 0x80) != 0) | Bit(PadButton.L1, (b & 0x100) != 0) | Bit(PadButton.R1, (b & 0x200) != 0) |
        Bit(PadButton.South, (b & 0x1000) != 0) | Bit(PadButton.East, (b & 0x2000) != 0) | Bit(PadButton.West, (b & 0x4000) != 0) | Bit(PadButton.North, (b & 0x8000) != 0) |
        Bit(PadButton.L2, lt > 60) | Bit(PadButton.R2, rt > 60) | Stick(lx / 32767.0, ly / 32767.0, PadButton.StickUp) | Stick(rx / 32767.0, ry / 32767.0, PadButton.RightUp);

    // In which order these controllers number their buttons. Most others do it like PlayStation's.
    static readonly PadButton[] Sony = { PadButton.West, PadButton.South, PadButton.East, PadButton.North, PadButton.L1, PadButton.R1, PadButton.L2, PadButton.R2, PadButton.Back, PadButton.Start, PadButton.LeftStick, PadButton.RightStick };
    static readonly PadButton[] Nintendo = { PadButton.South, PadButton.East, PadButton.West, PadButton.North, PadButton.L1, PadButton.R1, PadButton.L2, PadButton.R2, PadButton.Back, PadButton.Start, PadButton.LeftStick, PadButton.RightStick };

    internal static uint FromJoystick(GamePad p, uint buttons, uint pov, uint x, uint y)
    {
        uint r = 0;
        var order = p.Kind == PadKind.Nintendo ? Nintendo : Sony;
        for (int i = 0; i < 20; i++) if ((buttons & 1u << i) != 0) r |= Bit(i < order.Length ? order[i] : PadButton.Extra1 + (i - order.Length));
        if (pov < 36000) r |= Bit(PadButton.Up, pov is > 29200 or < 6800) | Bit(PadButton.Right, pov is > 2200 and < 15800) | Bit(PadButton.Down, pov is > 11200 and < 24800) | Bit(PadButton.Left, pov is > 20200 and < 33800);
        double dx = (x - 32767.5) / 32767.5, dy = -(y - 32767.5) / 32767.5;
        // Some things that Windows takes for a joystick have no stick, and say it's in a corner all the time.
        if (Math.Abs(dx) < 0.3 && Math.Abs(dy) < 0.3) p.Centered = true;
        return p.Centered ? r | Stick(dx, dy, PadButton.StickUp) : r;
    }

    // ================================================================ Windows

    [StructLayout(LayoutKind.Sequential)] struct XState { public uint Packet; public ushort Buttons; public byte LeftTrigger, RightTrigger; public short Lx, Ly, Rx, Ry; }
    [DllImport("xinput1_4.dll")] static extern int XInputGetState(int i, out XState s);
    [StructLayout(LayoutKind.Sequential)] struct JoyInfo { public int Size, Flags; public uint X, Y, Z, R, U, V, Buttons, Number, Pov, A, B; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct JoyCaps
    {
        public ushort Mid, Pid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        public uint XMin, XMax, YMin, YMax, ZMin, ZMax, Buttons, PeriodMin, PeriodMax, RMin, RMax, UMin, UMax, VMin, VMax, Caps, MaxAxes, Axes, MaxButtons;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string RegKey;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Oem;
    }
    [DllImport("winmm.dll")] static extern uint joyGetNumDevs();
    [DllImport("winmm.dll")] static extern int joyGetPosEx(uint id, ref JoyInfo info);
    [DllImport("winmm.dll")] static extern int joyConfigChanged(uint flags);
    [DllImport("winmm.dll", EntryPoint = "joyGetDevCapsW", CharSet = CharSet.Unicode)] static extern int joyGetDevCaps(nuint id, out JoyCaps caps, uint size);
    [StructLayout(LayoutKind.Sequential)] struct RawDevice { public IntPtr Device; public uint Type; }
    [DllImport("user32.dll")] static extern uint GetRawInputDeviceList([In, Out] RawDevice[]? list, ref uint n, uint size);
    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", CharSet = CharSet.Unicode)] static extern uint GetRawInputDeviceInfo(IntPtr device, uint what, [In, Out] char[]? data, ref uint size);
}
