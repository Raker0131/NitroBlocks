using NitroBlocks.Nds;
using NitroBlocks.Nds.Code;
using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Game;

/// <summary>Puts changed mod blocks into the modded game while it runs.</summary>
public static class ModLive
{
    /// <summary>The change is one the running game can take. Overlays come from the game card again and again, so changes there need a new start.</summary>
    public static bool Can(ModResult old, ModResult now)
    {
        static IEnumerable<(string, uint, string)> Loaded(ModResult r) => r.Sites.Where(s => s.Program is not "arm9").Select(s => (s.Program, s.Address, Convert.ToHexString(s.New))).OrderBy(x => x);
        return old.Block.Length > 0 && now.Block.Length > 0 && Loaded(old).SequenceEqual(Loaded(now));
    }

    /// <summary>Between two frames. False: the game is inside the mod's code right now, so try again after the next one.</summary>
    public static bool Change(NdsMachine m, ModResult old, ModResult now)
    {
        bool In(uint a) => a >= old.Base && a < ProgramImage.ItcmTop;
        if (In(m.Arm9.Pc) || m.Arm9.Mode == ArmCpu.ModeIrq) return false;
        var bus = m.Arm9.Bus;
        // The game may also be on its way back into the mod, after a block that ran one of the game's functions.
        bool Back(uint a) => (a & 3) == 0 && In(a - 4) && bus.Read32(a - 4) is var w && ((w & 0x0F000000) == 0x0B000000 || (w & 0x0FFFFFF0) == 0x012FFF30);
        if (Back(m.Arm9.R[14])) return false;
        for (uint i = 0, sp = m.Arm9.R[13] & ~3u; i < 512 && sp + i * 4 is >= 0x02000000 and < 0x03000000; i++) if (Back(bus.Read32(sp + i * 4))) return false;
        byte[] Read(uint at, int n) { var d = new byte[n]; for (int i = 0; i < n; i++) d[i] = bus.Read8(at + (uint)i); return d; }
        void Write(uint at, byte[] d) { for (int i = 0; i < d.Length; i++) bus.Write8(at + (uint)i, d[i]); }

        var kept = old.Variables.ToDictionary(v => v.Key, v => Read(v.Value.Address, v.Value.Bytes));
        foreach (var s in old.Sites) if (s.Program == "arm9" && Read(s.Address, s.New.Length).AsSpan().SequenceEqual(s.New)) Write(s.Address, s.Old);
        for (uint a = old.Base; a < old.Base + old.Block.Length; a++) bus.Write8(a, 0);
        Write(now.Base, now.Block);
        foreach (var (name, v) in now.Variables) if (kept.TryGetValue(name, out var d) && d.Length == v.Bytes) Write(v.Address, d);
        foreach (var s in now.Sites) if (s.Program == "arm9" && Read(s.Address, s.Old.Length).AsSpan().SequenceEqual(s.Old)) Write(s.Address, s.New);
        return true;
    }
}
