using System.IO;

namespace NitroBlocks.Nds.Code;

/// <summary>
/// The bytes of a program as they're stored in a game, unpacked, with a way to find the byte behind an address.
/// This is the writable side of <see cref="CodeProgram"/>.
/// </summary>
public sealed class ProgramImage
{
    readonly NdsRom _rom;
    readonly OverlayInfo? _overlay;
    readonly int _params = -1; // the table in the start-up code of games made with Nintendo's tools
    readonly List<(uint Address, int Offset, int Length, int Zero)> _parts = new();
    readonly bool _hasList;

    public string Key { get; }
    public string Title { get; }
    public bool Arm9 { get; }
    public uint Ram { get; }
    public byte[] Raw { get; private set; }
    public bool Packed { get; }
    /// <summary>The game was made with Nintendo's tools.</summary>
    public bool Official => _params >= 0;
    /// <summary>The parts of the fast code memory the start-up code fills.</summary>
    public List<(uint From, uint To)> ItcmParts { get; } = new();
    public const uint ItcmStart = 0x01FF8000, ItcmTop = 0x02000000;

    public ProgramImage(NdsRom rom, string key)
    {
        _rom = rom;
        Key = key;
        if (key is "arm9" or "arm7")
        {
            Arm9 = key == "arm9";
            Title = "the main program";
            if (!Arm9) Title = "the sound program";
            Ram = Arm9 ? rom.Arm9Ram : Bin.U32(rom.Data, 0x38);
            Raw = rom.ReadRegion(Arm9 ? RegionKind.Arm9 : RegionKind.Arm7);
            _params = CodeProgram.FindParams(Raw);
            if (_params >= 0)
            {
                uint end = Bin.U32(Raw, _params + 0x14);
                if (end > Ram && end - Ram <= Raw.Length)
                {
                    Raw = Blz.Decompress(Raw.AsSpan(0, (int)(end - Ram)));
                    Packed = true;
                }
                _hasList = ReadList();
            }
            if (!_hasList) _parts.Add((Ram, 0, Raw.Length, 0));
            return;
        }
        var o = rom.Overlays.FirstOrDefault(x => KeyOf(x) == key) ?? throw new InvalidDataException("That overlay isn't in this game.");
        _overlay = o;
        Arm9 = o.Arm9;
        Title = $"overlay {o.OverlayId}";
        Ram = o.RamAddress;
        Raw = rom.ReadFile(o.FileId);
        if (o.Compressed) { Raw = Blz.Decompress(Raw); Packed = true; }
        _parts.Add((Ram, 0, Raw.Length, 0));
    }

    public static string KeyOf(OverlayInfo o) => $"ov{(o.Arm9 ? 9 : 7)}_{o.OverlayId}";

    bool ReadList()
    {
        uint list = Bin.U32(Raw, _params), end = Bin.U32(Raw, _params + 4), from = Bin.U32(Raw, _params + 8);
        if (list < Ram || end < list || (end - list) % 12 != 0 || end - Ram > Raw.Length || from < Ram || from > list || end - list > 12 * 16) return false;
        var parts = new List<(uint, int, int, int)> { (Ram, 0, (int)(from - Ram), 0) };
        long at = from - Ram;
        for (int e = (int)(list - Ram); e < end - Ram; e += 12)
        {
            uint dest = Bin.U32(Raw, e), size = Bin.U32(Raw, e + 4), zero = Bin.U32(Raw, e + 8);
            if (at + size > Raw.Length || zero > 0x400000) return false;
            parts.Add((dest, (int)at, (int)size, (int)zero));
            if (dest < ItcmTop && dest >= 0x01000000) ItcmParts.Add((dest & 0x7FFF | ItcmStart, (dest & 0x7FFF | ItcmStart) + size + zero));
            at += size;
        }
        _parts.AddRange(parts);
        return true;
    }

    /// <summary>Where the byte for an address is in <see cref="Raw"/>, or -1.</summary>
    public int OffsetOf(uint address, int length = 1)
    {
        foreach (var (a, o, n, _) in _parts) if (address >= a && address - a + length <= n) return o + (int)(address - a);
        return -1;
    }

    /// <summary>For code the game copies somewhere by itself: finds the place it came from by what's in it. -1 if it isn't there exactly once.</summary>
    public int OffsetOf(ReadOnlySpan<byte> code)
    {
        int at = Raw.AsSpan().IndexOf(code);
        return at >= 0 && at % 4 == 0 && Raw.AsSpan(at + 1).IndexOf(code) < 0 ? at : -1;
    }

    /// <summary>The address after everything this overlay uses in memory.</summary>
    public static uint End(NdsRom rom, OverlayInfo o) => o.RamAddress + o.RamSize + Bin.U32(rom.Data, o.TableOffset + 12);

    /// <summary>
    /// Adds code that has to be at a place in memory when the game starts. Games made with Nintendo's tools have a list of such
    /// parts; other games get a little piece of code in front that copies it.
    /// </summary>
    public void AddPart(uint address, byte[] code)
    {
        if (code.Length % 4 != 0) Array.Resize(ref code, code.Length + 3 & ~3);
        if (_hasList)
        {
            int list = (int)(Bin.U32(Raw, _params) - Ram), end = (int)(Bin.U32(Raw, _params + 4) - Ram);
            var entry = new byte[12];
            Bin.SetU32(entry, 0, address);
            Bin.SetU32(entry, 4, (uint)code.Length);
            Raw = Raw[..list].Concat(code).Concat(Raw[list..end]).Concat(entry).Concat(Raw[end..]).ToArray();
            Bin.SetU32(Raw, _params, Ram + (uint)(list + code.Length));
            Bin.SetU32(Raw, _params + 4, Ram + (uint)(end + code.Length + 12));
            _parts.Add((address, list, code.Length, 0));
            return;
        }
        while (Raw.Length % 4 != 0) Raw = Raw.Append((byte)0).ToArray();
        var a = new Emu.ArmAsm(Ram + (uint)Raw.Length);
        var block = new Emu.Label("block");
        // Switch the fast code memory on, copy, and go on with the game.
        a.Mrc(15, 0, 0, 1, 0, 0);
        a.Orr(0, 0, 0x40000);
        a.Mcr(15, 0, 0, 1, 0, 0);
        a.Mov(0, 0x20);
        a.Mcr(15, 0, 0, 9, 1, 1);
        a.LoadAddress(0, block);
        a.LoadConst(1, address);
        a.LoadConst(2, address + (uint)code.Length);
        var again = a.Here();
        a.LdrPost(3, 0, 4);
        a.StrPost(3, 1, 4);
        a.Cmp(1, Emu.Op2.R(2));
        a.B(again, Emu.Cond.CC);
        a.LoadConst(12, _rom.Arm9Entry);
        a.Bx(12);
        a.Pool();
        a.Mark(block);
        a.Bytes(code);
        _entry = Ram + (uint)Raw.Length;
        Raw = Raw.Concat(a.ToArray()).ToArray();
    }
    uint? _entry;

    /// <summary>Puts the changed program back into the game.</summary>
    public void Write()
    {
        var d = Raw;
        bool packed = false;
        if (Packed)
        {
            // The start-up code and everything the game reads before unpacking stays as it is.
            if (_overlay == null) Bin.SetU32(Raw, _params + 0x14, 0);
            d = Blz.Compress(Raw, _overlay == null ? Math.Min(0x4000, Raw.Length) : 0);
            packed = d.Length < Raw.Length;
            if (packed && _overlay == null) Bin.SetU32(d, _params + 0x14, Ram + (uint)d.Length);
        }
        if (_overlay is { } o)
        {
            _rom.WriteFile(o.FileId, d);
            if (Packed) _rom.SetOverlayPacked(o, packed ? d.Length : 0);
        }
        else if (Arm9) _rom.WriteArm9(d, _entry);
        else _rom.WriteRegion(RegionKind.Arm7, d);
    }
}
