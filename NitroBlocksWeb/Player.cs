using System.Runtime.InteropServices.JavaScript;
using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Web;

/// <summary>
/// The bridge between the web page (wwwroot/player.js) and the DS emulator.
/// The page calls these methods; everything is done on the page's own thread, one picture at a time.
/// </summary>
public static partial class Player
{
    static NdsMachine? _m;
    static readonly byte[] _pixels = new byte[256 * 192 * 2 * 4];   // both screens, red-green-blue-alpha, top screen first
    static readonly short[] _sound = new short[8192];                // left, right, left, right…
    static readonly byte[] _soundBytes = new byte[8192 * 2];

    public static void Main() { }

    /// <summary>Starts a .nds game. Returns "" when it worked, otherwise what went wrong.</summary>
    [JSExport]
    public static string Load(byte[] rom, byte[]? save)
    {
        try
        {
            var m = new NdsMachine();
            m.Boot(rom, save is { Length: > 0 } ? save : null);
            _m = m;
            return "";
        }
        catch (Exception e) { _m = null; return e.Message; }
    }

    /// <summary>Runs one picture's worth of the game (1/60 of a second) with these buttons held and this touch.</summary>
    [JSExport]
    public static void RunFrame(int buttons, bool touching, int x, int y)
    {
        var m = _m;
        if (m == null) return;
        if (m.Buttons != buttons) m.Buttons = buttons;
        m.TouchDown = touching;
        m.TouchX = Math.Clamp(x, 0, 255);
        m.TouchY = Math.Clamp(y, 0, 191);
        m.RunFrame();
    }

    /// <summary>The newest picture of both screens, as red-green-blue-alpha bytes (256 x 384).</summary>
    [JSExport]
    [return: JSMarshalAs<JSType.MemoryView>]
    public static ArraySegment<byte> Picture()
    {
        var m = _m;
        if (m == null) return new ArraySegment<byte>(_pixels);
        lock (m.Screens)
        {
            var s = m.Screens;
            for (int i = 0, o = 0; i < s.Length; i++, o += 4)
            {
                uint c = s[i];                              // 0xAARRGGBB
                _pixels[o] = (byte)(c >> 16);
                _pixels[o + 1] = (byte)(c >> 8);
                _pixels[o + 2] = (byte)c;
                _pixels[o + 3] = 255;
            }
        }
        return new ArraySegment<byte>(_pixels);
    }

    /// <summary>The sound made since the last call: stereo 16-bit samples at 32768 per second, as bytes (the page reads them as an Int16Array).</summary>
    [JSExport]
    [return: JSMarshalAs<JSType.MemoryView>]
    public static ArraySegment<byte> Sound()
    {
        var m = _m;
        if (m == null) return new ArraySegment<byte>(_soundBytes, 0, 0);
        int n = m.TakeAudio(_sound);
        Buffer.BlockCopy(_sound, 0, _soundBytes, 0, n * 2);
        return new ArraySegment<byte>(_soundBytes, 0, n * 2);
    }

    /// <summary>The game's save memory, to keep in the browser. Empty when the game never wrote to it.</summary>
    [JSExport]
    public static byte[] SaveData() => _m?.Save ?? Array.Empty<byte>();

    /// <summary>How busy the last picture kept the game's main processor (0 to 1).</summary>
    [JSExport]
    public static double Busy() => _m?.Busy9 ?? 0;
}
