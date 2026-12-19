using System.Collections.Concurrent;

namespace NitroBlocks.Nds.Emu;

/// <summary>The air between emulated DSes: what one sends, the others nearby can hear.</summary>
public sealed class WirelessAir
{
    readonly List<NdsMachine> _near = new();
    readonly Random _chance = new(7);
    /// <summary>For tests: this part of all packets gets lost on the way to each DS (0 to 1).</summary>
    public double Loss;
    public long Sent, Lost;

    public void Join(NdsMachine m) { lock (_near) if (!_near.Contains(m)) _near.Add(m); m.Wifi.Air = this; }
    public void Leave(NdsMachine m) { lock (_near) _near.Remove(m); if (m.Wifi.Air == this) m.Wifi.Air = null; }

    /// <summary>A changed version of the same DS goes on.</summary>
    public void Replace(NdsMachine old, NdsMachine now)
    {
        lock (_near) { int i = _near.IndexOf(old); if (i >= 0) _near[i] = now; }
        old.Wifi.Air = null;
        now.Wifi.Air = this;
    }

    internal void Send(NdsMachine from, long channel, byte[] frame, int rate)
    {
        lock (_near)
        {
            Sent++;
            foreach (var m in _near)
            {
                if (m == from) continue;
                if (Loss > 0 && _chance.NextDouble() < Loss) { Lost++; continue; }
                m.Wifi.Arrive(channel, frame, rate);
            }
        }
    }
}

/// <summary>
/// The DS's wireless chip, as far as homebrew that sends plain packets needs it: registers, its 8 KB of memory, the radio's two
/// serial chips, sending from the three locations, and the ring of received packets. Like the real one it stays silent until it's set up in the right way.
/// Nintendo's own multiplayer protocol and access points aren't there.
/// </summary>
public sealed class Wifi
{
    readonly NdsMachine _m;
    readonly ushort[] _reg = new ushort[0x800];
    readonly byte[] _ram = new byte[0x2000];
    readonly byte[] _bb = new byte[0x100];
    readonly uint[] _rf = new uint[0x40];
    readonly ConcurrentQueue<(long Channel, byte[] Frame, int Rate)> _coming = new();
    ushort _if, _ie, _txStat, _bbRead;
    int _txReq, _txLeft, _txFrom, _random = 1, _sequence, _writeCursor;
    bool _awake, _bbReset;

    internal volatile WirelessAir? Air;
    public long PacketsIn, PacketsOut, PacketsDropped;

    public Wifi(NdsMachine m) { _m = m; _bb[1] = 0x9E; }

    bool On => (_m.PowCnt2 & 2) != 0;
    ushort Port(int a) => _reg[a >> 1];

    public ushort Read(uint address)
    {
        if (!On) return 0;
        int a = (int)(address & 0x7FFE);
        if (a is >= 0x4000 and < 0x6000) return NdsMachine.R16(_ram, a - 0x4000);
        if (a >= 0x1000) return 0;
        switch (a)
        {
            case 0x000: return 0xC340;
            case 0x010: return _if;
            case 0x012: return _ie;
            case 0x03C: return (ushort)((Port(0x3C) & 3) | (_awake ? 0 : 0x200));
            case 0x044: { int v = _random; _random = (_random & 1) ^ (((_random << 1) | (_random >> 10)) & 0x7FF); return (ushort)v; }
            case 0x054: return (ushort)_writeCursor;
            case 0x060:
            {
                int at = Port(0x58) & 0x1FFE;
                ushort v = NdsMachine.R16(_ram, at);
                at += 2;
                if (at == (Port(0x52) & 0x1FFE)) at = Port(0x50) & 0x1FFE;
                _reg[0x58 >> 1] = (ushort)(at & 0x1FFE);
                return v;
            }
            case 0x0B0: return (ushort)(_txReq | 0x10);
            case 0x0B6: return (ushort)(Waiting(0xA0, 1) | Waiting(0xA4, 4) | Waiting(0xA8, 8));
            case 0x0B8: return _txStat;
            case 0x0F8: case 0x0FA: case 0x0FC: case 0x0FE: return (ushort)((ulong)(_m.Time / 33.513982) >> ((a - 0xF8) * 8));
            case 0x15C: return _bbRead;
            case 0x15E: case 0x180: return 0;
            case 0x210: return (ushort)_sequence;
            default: return Port(a);
        }
    }

    int Waiting(int location, int bit) => (Port(location) & 0x8000) != 0 && (_txReq & bit) != 0 ? bit : 0;

    public void Write(uint address, ushort v)
    {
        if (!On) return;
        int a = (int)(address & 0x7FFE);
        if (a is >= 0x4000 and < 0x6000) { NdsMachine.W16(_ram, a - 0x4000, v); return; }
        if (a >= 0x1000) return;
        switch (a)
        {
            case 0x010: _if &= (ushort)~v; return;
            case 0x012: { bool was = (_if & _ie) != 0; _ie = v; if (!was && (_if & _ie) != 0) _m.Raise(_m.S7, 24); return; }
            case 0x030: if ((v & 1) != 0) _writeCursor = Port(0x56) & 0xFFF; _reg[a >> 1] = (ushort)(v & 0xFF0E); return;
            case 0x036: _reg[a >> 1] = (ushort)(v & 3); if ((v & 1) != 0) _awake = false; return;
            case 0x03C:
                _reg[a >> 1] = (ushort)(v & 3);
                if ((v & 2) != 0 && (Port(0x36) & 1) == 0 && (Port(0x04) & 1) != 0 && !_awake) { _awake = true; Ask(0x800); }
                return;
            case 0x040: if ((v & 0x8001) == 0x8001) { _awake = false; _txReq = 0; } return;
            case 0x0A0: case 0x0A4: case 0x0A8: _reg[a >> 1] = v; TrySend(); return;
            case 0x0AC: _txReq &= ~v; return;
            case 0x0AE: _txReq |= v & 15; TrySend(); return;
            case 0x0B4: foreach (var (bit, at) in new[] { (1, 0xA0), (4, 0xA4), (8, 0xA8) }) if ((v & bit) != 0) _reg[at >> 1] &= 0x7FFF; return;
            case 0x158:
                if (Port(0x168) != 0 || (Port(0x36) & 1) != 0) return; // asleep
                if (v >> 12 == 5) { byte was = _bb[v & 0xFF]; _bb[v & 0xFF] = (byte)Port(0x15A); if ((v & 0xFF) == 1) _bbReset = (was & 0x80) == 0 && (_bb[1] & 0x80) != 0 || _bbReset && (_bb[1] & 0x80) != 0; }
                if (v >> 12 == 6) _bbRead = (v & 0xFF) == 0 ? (ushort)0x6D : _bb[v & 0xFF];
                return;
            case 0x17C: _reg[a >> 1] = v; RadioWrite(v); return;
            case 0x21C: Ask(v); return;
            default: _reg[a >> 1] = v; return;
        }
    }

    bool OldRadio => _m.Firmware[0x40] != 3;

    void RadioWrite(int high)
    {
        int low = Port(0x17E), bits = Port(0x184) & 0x3F;
        if (OldRadio)
        {
            if (bits != 24 || (high & 0x80) != 0 || !_bbReset) return;
            _rf[high >> 2 & 31] = (uint)((high & 3) << 16 | low);
        }
        else if (bits == 20 && (high & 15) == 5) _rf[low >> 8 & 63] = (uint)(low & 0xFF);
    }

    /// <summary>The channel the radio is tuned to (1 to 14), or -1 if its settings aren't the ones this console needs.</summary>
    public int Channel()
    {
        var fw = _m.Firmware;
        if (!_awake || (Port(0x04) & 1) == 0 || Port(0x168) != 0) return -1;
        var free = new HashSet<int> { 0, 0x13, 0x35, 0x66 };
        bool Tuned(Func<int, bool> to, out int channel) { channel = Enumerable.Range(1, 14).FirstOrDefault(to, -1); return channel > 0; }
        int channel;
        if (OldRadio)
        {
            free.Add(0x1E);
            for (int i = 0; i < fw[0x42]; i++)
            {
                uint v = (uint)(fw[0xCE + i * 3] | fw[0xCF + i * 3] << 8 | fw[0xD0 + i * 3] << 16);
                if (v >> 18 is not (5 or 6 or 9) && _rf[v >> 18] != (v & 0x3FFFF)) return -1;
            }
            int Entry(int at) => (fw[at] | fw[at + 1] << 8 | fw[at + 2] << 16) & 0x3FFFF;
            if (!Tuned(ch => _rf[5] == Entry(0xF2 + (ch - 1) * 6) && _rf[6] == Entry(0xF5 + (ch - 1) * 6), out channel)) return -1;
            // The strength for this channel is in the radio or in the other chip.
            if ((_rf[9] & 0x10000) == 0 ? _bb[0x1E] != fw[0x145 + channel] : (_rf[9] & 0x8000) == 0 && (_rf[9] >> 10 & 31) != (fw[0x153 + channel] & 31)) return -1;
        }
        else
        {
            int at = 0xCE + fw[0x42];
            int n = fw[at++], radio = at + n * 15;
            var tuned = new HashSet<int>();
            for (int i = 0; i < n; i++) free.Add(fw[at + i * 15]);
            for (int i = 0; i < fw[0x43]; i++) tuned.Add(fw[radio + i * 15]);
            if (!Tuned(ch => Enumerable.Range(0, n).All(i => _bb[fw[at + i * 15]] == fw[at + i * 15 + ch]) && Enumerable.Range(0, fw[0x43]).All(i => _rf[fw[radio + i * 15]] == fw[radio + i * 15 + ch]), out channel)) return -1;
            for (int i = 0; i < fw[0x42]; i++) if (!tuned.Contains(i) && _rf[i] != fw[0xCE + i]) return -1;
        }
        for (int i = 0; i < 0x69; i++) if (!free.Contains(i) && _bb[i] != fw[0x64 + i]) return -1;
        foreach (var (port, at) in new[] { (0x146, 0x44), (0x148, 0x46), (0x14A, 0x48), (0x14C, 0x4A), (0x120, 0x4C), (0x122, 0x4E), (0x154, 0x50), (0x144, 0x52), (0x130, 0x54), (0x132, 0x56), (0x142, 0x5A), (0x124, 0x5E), (0x128, 0x60), (0x150, 0x62) })
            if (Port(port) != NdsMachine.R16(fw, at)) return -1;
        return channel;
    }

    void Ask(int bits)
    {
        bool was = (_if & _ie) != 0;
        _if |= (ushort)(bits & 0xFBFF);
        if (!was && (_if & _ie) != 0) _m.Raise(_m.S7, 24);
    }

    // ---------------------------------------------------------------- sending

    void TrySend()
    {
        if (_txLeft > 0 || !_awake || (Port(0x04) & 1) == 0) return;
        _txFrom = Waiting(0xA8, 8) != 0 ? 0xA8 : Waiting(0xA4, 4) != 0 ? 0xA4 : Waiting(0xA0, 1) != 0 ? 0xA0 : 0;
        if (_txFrom == 0) return;
        int at = (Port(_txFrom) & 0xFFF) * 2;
        int bytes = at + 12 <= _ram.Length ? NdsMachine.R16(_ram, at + 10) & 0x3FFF : 0;
        bool fast = at + 12 <= _ram.Length && _ram[at + 8] == 0x14;
        Ask(0x80);
        _txLeft = Math.Max(1, (int)((192 + bytes * (fast ? 4 : 8)) / 63.6)); // in lines
    }

    void Sent()
    {
        int at = (Port(_txFrom) & 0xFFF) * 2;
        _reg[_txFrom >> 1] &= 0x7FFF;
        int bytes = at + 12 <= _ram.Length ? (NdsMachine.R16(_ram, at + 10) & 0x3FFF) - 4 : 0;
        if (bytes >= 10 && at + 12 + bytes <= _ram.Length)
        {
            NdsMachine.W16(_ram, at, 1);
            _ram[at + 5] = 0;
            var frame = _ram.AsSpan(at + 12, bytes).ToArray();
            if ((Port(_txFrom) & 0x2000) == 0 && bytes >= 24) { _sequence = _sequence + 1 & 0xFFF; NdsMachine.W16(frame, 22, (ushort)(_sequence << 4)); }
            frame[0] &= 0xFC;
            frame[1] |= 0x10;
            PacketsOut++;
            if (Channel() is >= 0 and var channel) Air?.Send(_m, channel, frame, _ram[at + 8] == 0x14 ? 20 : 10);
        }
        _txStat = (ushort)(1 | (_txFrom == 0xA4 ? 0x1000 : _txFrom == 0xA8 ? 0x2000 : 0));
        Ask(2);
        TrySend();
    }

    // ---------------------------------------------------------------- receiving

    /// <summary>On the sender's thread.</summary>
    internal void Arrive(long channel, byte[] frame, int rate) { if (_coming.Count < 64) _coming.Enqueue((channel, frame, rate)); }

    /// <summary>Once every line of the screens.</summary>
    internal void Tick()
    {
        if (!On) { if (!_coming.IsEmpty) _coming.Clear(); return; }
        if (_txLeft > 0 && --_txLeft == 0) Sent();
        if (_coming.TryDequeue(out var c)) Receive(c.Channel, c.Frame, c.Rate);
    }

    void Receive(long channel, byte[] f, int rate)
    {
        if ((Port(0x30) & 0x8000) == 0 || Channel() != channel || f.Length < 24) return;
        bool Is(int at, int port) => NdsMachine.R16(f, at) == Port(port) && NdsMachine.R16(f, at + 2) == Port(port + 2) && NdsMachine.R16(f, at + 4) == Port(port + 4);
        int to = f[1] & 3, filter = Port(0xD0);
        bool group = Is(to == 1 ? 4 : to == 2 ? 10 : 16, 0x20);
        if (filter == 0 || !Is(4, 0x18) && ((f[4] & 1) == 0 || !group && (filter & 1) == 0)) return;
        if ((f[0] & 12) == 8 && (Port(0xE0) >> to & 1) != 0) return; // this kind of data isn't wanted
        int begin = (Port(0x50) & 0x1FFE) >> 1, end = (Port(0x52) & 0x1FFE) >> 1;
        int words = (12 + f.Length + 3 >> 2) * 2, size = end - begin; // in halfwords
        if (size <= 0 || _writeCursor < begin || _writeCursor >= end) return;
        int room = ((Port(0x5A) & 0xFFF) - _writeCursor - 1 + size) % size;
        if (words > room) { PacketsDropped++; return; }
        int at = _writeCursor;
        void Put(int v) { NdsMachine.W16(_ram, at * 2, (ushort)v); if (++at == end) at = begin; }
        Put(((f[0] & 12) == 8 ? 8 : 0) | 0x10 | (group ? 0x8000 : 0)); Put(0x40); Put(0); Put(rate); Put(f.Length); Put(0x5A7F);
        for (int i = 0; i < words * 2 - 12; i += 2) Put((i < f.Length ? f[i] : 0) | (i + 1 < f.Length ? f[i + 1] << 8 : 0));
        _writeCursor = at;
        PacketsIn++;
        Ask(1);
    }

    /// <summary>Goes on where another machine's chip is.</summary>
    internal void TakeFrom(Wifi o)
    {
        o._reg.CopyTo(_reg, 0); o._ram.CopyTo(_ram, 0); o._bb.CopyTo(_bb, 0); o._rf.CopyTo(_rf, 0);
        (_if, _ie, _txStat, _bbRead) = (o._if, o._ie, o._txStat, o._bbRead);
        (_txReq, _txLeft, _txFrom, _random, _sequence, _writeCursor) = (o._txReq, o._txLeft, o._txFrom, o._random, o._sequence, o._writeCursor);
        (_awake, _bbReset) = (o._awake, o._bbReset);
        (PacketsIn, PacketsOut, PacketsDropped) = (o.PacketsIn, o.PacketsOut, o.PacketsDropped);
        o.Air?.Replace(o._m, _m);
        while (o._coming.TryDequeue(out var c)) _coming.Enqueue(c);
    }
}

public sealed partial class NdsMachine
{
    Wifi? _wifi;
    public Wifi Wifi => _wifi ??= new Wifi(this);
    /// <summary>Which DS this is when several play together. It decides the DS's address and has to be set before Boot.</summary>
    public int PlayerId;
    public string Nickname = "NitroBlocks";
    /// <summary>For tests: the first DS's radio, which is set up in another way than the later ones.</summary>
    public bool OldRadio;

    internal void TakeWifiFrom(NdsMachine o)
    {
        PowCnt2 = o.PowCnt2;
        (PlayerId, Nickname, OldRadio, Firmware) = (o.PlayerId, o.Nickname, o.OldRadio, o.Firmware);
        Array.Copy(o.MainRam, 0x3FFC80, MainRam, 0x3FFC80, 0x70);
        Wifi.TakeFrom(o.Wifi);
    }

    /// <summary>Radio settings with made-up numbers: what matters is that a game puts each one in its place.</summary>
    static void AddRadioSettings(byte[] fw, int player, bool old)
    {
        W16(fw, 0x2C, 0x138);
        fw[0x2F] = (byte)(old ? 0 : 5);
        new byte[] { 0x00, 0x09, 0xBF, 0x4E, 0x42, (byte)(player + 1) }.CopyTo(fw, 0x36);
        W16(fw, 0x3C, 0x3FFE);
        W16(fw, 0x3E, 0xFFFF);
        fw[0x40] = (byte)(old ? 2 : 3); fw[0x41] = (byte)(old ? 0x18 : 0x94); fw[0x42] = (byte)(old ? 12 : 0x29); fw[0x43] = (byte)(old ? 1 : 2);
        ushort[] ports = { 0x0002, 0x0017, 0x0026, 0x1818, 0x0048, 0x4840, 0x0058, 0x0042, 0x0140, 0x8064, 0xE0E0, 0x2443, 0x000E, 0x0032, 0x01F4, 0x0101 };
        for (int i = 0; i < ports.Length; i++) W16(fw, 0x44 + i * 2, ports[i]);
        for (int i = 0; i < 0x69; i++) fw[0x64 + i] = (byte)(i * 37 + 11);
        fw[0x65] = 0x9E;
        if (old)
        {
            void Rf(int at, int index, int v) { int x = index << 18 | v; fw[at] = (byte)x; fw[at + 1] = (byte)(x >> 8); fw[at + 2] = (byte)(x >> 16); }
            int[] order = { 0, 4, 5, 6, 7, 8, 9, 10, 11, 1, 2, 3 };
            for (int i = 0; i < 12; i++) Rf(0xCE + i * 3, order[i], order[i] == 9 ? 0x03C20 : 0x1000 + i * 1234);
            for (int ch = 1; ch <= 14; ch++) { Rf(0xF2 + (ch - 1) * 6, 5, 0x2000 + ch * 77); Rf(0xF5 + (ch - 1) * 6, 6, 0x8000 + ch * 911); fw[0x145 + ch] = (byte)(0xB0 + ch); fw[0x153 + ch] = 0x10; }
        }
        else
        {
            for (int i = 0; i < 0x29; i++) fw[0xCE + i] = (byte)(i * 53 + 7);
            int at = 0xF7;
            fw[at++] = 2;
            foreach (int index in new[] { 0x1E, 0x1F, 0x0B, 0x0C }) { fw[at] = (byte)index; for (int ch = 1; ch <= 14; ch++) fw[at + ch] = (byte)(index * 3 + ch * 5); at += 15; }
        }
        W16(fw, 0x2A, Crc16Bios(0, fw, 0x2C, 0x138));
    }
}
