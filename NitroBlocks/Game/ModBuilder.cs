using System.IO;
using NitroBlocks.Nds;
using NitroBlocks.Nds.Code;
using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Game;

/// <summary>A place where the game's own bytes were replaced.</summary>
public sealed record ModSite(string Program, uint Address, byte[] Old, byte[] New);

/// <summary>A modded game, and what's needed to change the mod while it runs.</summary>
public sealed record ModResult(byte[] Rom, List<string> Warnings, string Source, uint Base, byte[] Block, Dictionary<string, (uint Address, int Bytes)> Variables, List<ModSite> Sites)
{
    public int CodeBytes => Block.Length;
}

/// <summary>Where a game can be asked to do something every frame. Found by playing it for a moment where nobody sees it.</summary>
public sealed record FramePlace(uint Address, bool Thumb, bool Interrupt, byte[] Code);

/// <summary>Puts a mod's blocks into a game.</summary>
public static class ModBuilder
{
    const uint Top = ProgramImage.ItcmTop;
    const int StackWords = 256;

    public static ModResult Build(NdsRom game, GameProject p)
    {
        var rom = new NdsRom((byte[])game.Data.Clone());
        var mc = new ModCompiler(p);
        var source = mc.Compile();
        var warnings = mc.Warnings;

        var images = new Dictionary<string, ProgramImage>();
        ProgramImage Image(string key)
        {
            if (images.TryGetValue(key, out var i)) return i;
            try { return images[key] = new ProgramImage(rom, key); }
            catch (InvalidDataException ex) { throw new BuildError($"The {ModInfo.LabelOf(key)} of this game can't be changed. {ex.Message}"); }
        }
        var main = Image("arm9");

        var sites = new List<ModSite>();
        var offsets = new List<int>();
        void Replace(string program, uint address, int offset, byte[] now)
        {
            if (sites.FirstOrDefault(s => s.Program == program && s.Address < address + now.Length && s.Address + s.New.Length > address) is { } other)
                throw new BuildError($"Two blocks change the same place in the game's code: {address:X8} and {other.Address:X8}. They need to be at least 10 bytes apart.");
            sites.Add(new(program, address, Image(program).Raw.AsSpan(offset, now.Length).ToArray(), now));
            offsets.Add(offset);
        }

        // ---- bytes that are just different
        foreach (var c in mc.Changes)
        {
            var image = Image(c.Program);
            bool code = c.Op != "patchput";
            uint at = c.Address & (code ? ~1u : ~0u);
            int offset = Find(rom, image, c.Program, at, Image);
            bool thumb = code && IsThumb(image.Raw, offset, c.Address);
            byte[] now;
            if (c.Op == "patchput") now = BitConverter.GetBytes((uint)c.Value)[..(c.Size.StartsWith("Small") ? 1 : c.Size.StartsWith("Medium") ? 2 : 4)];
            else if (c.Op == "patchskip") now = thumb ? IsLong(image.Raw, offset) ? new byte[] { 0xC0, 0x46, 0xC0, 0x46 } : new byte[] { 0xC0, 0x46 } : new byte[] { 0, 0, 0xA0, 0xE1 };
            else
            {
                now = Return(at, thumb, (uint)c.Value);
                if (LeavesBefore(image.Raw, offset, thumb, now.Length)) throw new BuildError($"The function at {at:X8} is too short to change what it gives back. Change the places that use it instead.");
            }
            if (offset + now.Length > image.Raw.Length) throw new BuildError($"{c.Address:X8} is at the very end of {image.Title}.");
            Replace(c.Program, at, offset, now);
        }

        // ---- the code made from blocks
        byte[] block = Array.Empty<byte>();
        uint start = Top;
        var variables = new Dictionary<string, (uint, int)>();
        if (mc.EveryFrame || mc.Hooks.Count > 0)
        {
            var hooks = new List<Hook>();
            for (int i = 0; i < mc.Hooks.Count; i++)
            {
                var h = mc.Hooks[i];
                var image = Image(h.Program);
                if (!image.Arm9) throw new BuildError("Blocks can only run in the main program and its overlays, not in the sound program.");
                uint at = h.Address & ~1u;
                int offset = Find(rom, image, h.Program, at, Image);
                hooks.Add(new(image, offset, at, IsThumb(image.Raw, offset, h.Address), "modhook" + i, false, false));
            }
            var trial = Try(game);
            if (mc.EveryFrame)
            {
                var place = trial.Frame ?? throw new BuildError("NitroBlocks tried this game for a moment, but couldn't find the place where it gets ready for the next picture. So \"every frame\", \"when the game has started\" and \"when button pressed\" don't work in it. \"When the game runs the code at\" still does.");
                int offset = main.OffsetOf(place.Address, 4);
                if (offset < 0) offset = main.OffsetOf(place.Code);
                if (offset < 0) throw new BuildError("This game makes its own frame code while it runs, so \"every frame\" blocks don't work in it. \"When the game runs the code at\" still does.");
                hooks.Add(new(main, offset, place.Address, place.Thumb, "modframe", true, place.Interrupt));
            }
            if (mc.UsesXY && !main.Official) warnings.Add("This game wasn't made with Nintendo's tools, so NitroBlocks doesn't know where it keeps the X and Y buttons. Pick another button.");

            (NitroC Code, byte[] Bytes, List<uint> Stubs) Compile(uint from)
            {
                var cc = new NitroC(true, from);
                cc.Const("HASXY", main.Official ? 1 : 0);
                cc.Add(GameBuilder.Resource("Engine.mod.nc"));
                cc.Add($"int framestack[{StackWords}];");
                cc.Add(source);
                cc.Asm("__div", 2, SoftDivide);
                var stubs = new List<Label>();
                var bytes = cc.CompileParts(cc.BssEnd, (a, find) =>
                {
                    foreach (var h in hooks) stubs.Add(Stub(a, h, find(h.Function), cc));
                });
                return (cc, bytes, stubs.Select(l => cc.BssEnd + (uint)l.Offset).ToList());
            }
            try
            {
                // How big it is decides where it starts: as close to the end of the fast code memory as it goes.
                var (cc, bytes, _) = Compile(Top - 0x4000);
                int size = (int)(cc.BssEnd - cc.BssStart) + bytes.Length + 64;
                start = Room(rom, main, trial.Itcm, size, out int free);
                if (start == 0) throw new BuildError($"There's no room for this mod. It needs {size / 1024.0:0.0} KB of the DS's fast code memory, and this game leaves {free / 1024.0:0.0} KB free. Make the mod smaller.");
                (cc, bytes, var stubs) = Compile(start);
                block = new byte[cc.BssEnd - start].Concat(bytes).ToArray();
                foreach (var (name, v) in cc.Map().Variables) variables[name] = v;
                for (int i = 0; i < hooks.Count; i++)
                {
                    var h = hooks[i];
                    Replace(h.Image.Key, h.Address, h.Offset, Jump(h.Address, h.Thumb, stubs[i]));
                }
            }
            catch (CodeError ex) { throw new BuildError("The blocks made code that doesn't work: " + ex.Message); }
        }

        for (int i = 0; i < sites.Count; i++) sites[i].New.CopyTo(Image(sites[i].Program).Raw, offsets[i]);
        if (block.Length > 0) main.AddPart(start, block);
        foreach (var program in sites.Select(s => s.Program).Append(block.Length > 0 ? "arm9" : "").Distinct().Where(k => k.Length > 0)) images[program].Write();
        if (rom.Arm9Size > 0x3BFE00) throw new BuildError("The main program is too big for the DS with this mod in it.");
        return new ModResult(rom.Data, warnings, source, start, block, variables, sites);
    }

    /// <summary>The highest free place in the fast code memory, or 0. <paramref name="free"/> is the biggest one.</summary>
    static uint Room(NdsRom rom, ProgramImage main, byte[]? seen, int size, out int free)
    {
        const int Step = 1024;
        var taken = new bool[0x8000 / Step];
        void Take(uint from, uint to) { for (uint a = Math.Max(from, ProgramImage.ItcmStart); a < Math.Min(to, Top); a = (a & ~(Step - 1u)) + Step) taken[(a - ProgramImage.ItcmStart) / Step] = true; }
        foreach (var (from, to) in main.ItcmParts) Take(from, to);
        foreach (var o in rom.Overlays.Where(o => o.Arm9 && o.RamAddress is >= 0x01000000 and < Top)) Take(o.RamAddress & 0x7FFF | ProgramImage.ItcmStart, (o.RamAddress & 0x7FFF | ProgramImage.ItcmStart) + ProgramImage.End(rom, o) - o.RamAddress);
        for (int i = 0; seen != null && i < seen.Length; i++) if (seen[i] != 0) taken[i / Step] = true;
        taken[0] = true; // some games keep their jumps for errors here
        int need = (size + Step - 1) / Step, run = 0, best = 0;
        uint found = 0;
        for (int i = taken.Length - 1; i >= 0; i--)
        {
            run = taken[i] ? 0 : run + 1;
            best = Math.Max(best, run);
            if (run == need && found == 0) found = ProgramImage.ItcmStart + (uint)(i * Step);
        }
        free = best * Step;
        return found;
    }

    /// <summary>An empty mod for a game.</summary>
    public static GameProject NewProject(NdsRom rom)
    {
        var info = ModInfo.For(rom);
        return new GameProject { BlockSize = 1, Title = info.Game + " mod", Mod = info, Sprites = { new Sprite { Name = "Mod" } }, Backdrops = { new Backdrop { Name = "backdrop1" } } };
    }

    static int Find(NdsRom rom, ProgramImage image, string program, uint address, Func<string, ProgramImage> load)
    {
        int at = image.OffsetOf(address, 4);
        if (at < 0) at = image.OffsetOf(address);
        if (at >= 0) return at;
        // Maybe it's in another program.
        var others = rom.Overlays.Where(o => address >= o.RamAddress && address < o.RamAddress + o.RamSize && ProgramImage.KeyOf(o) != program).Select(o => ModInfo.LabelOf(ProgramImage.KeyOf(o))).ToList();
        if (program != "arm9" && load("arm9").OffsetOf(address) >= 0) others.Insert(0, "main program");
        throw new BuildError($"The address {address:X8} isn't in the {ModInfo.LabelOf(program)}." + (others.Count == 0 ? " Find a place in the Code Viewer: right-click a line, then Make a mod block."
            : $" It's in the {string.Join(" or the ", others.Take(4))}{(others.Count > 4 ? " (or another overlay)" : "")}. Pick that in the block."));
    }

    // ================================================================ ARM or Thumb

    static uint Word(byte[] d, int at) => at >= 0 && at + 4 <= d.Length ? Bin.U32(d, at) : 0;
    static ushort Half(byte[] d, int at) => at >= 0 && at + 2 <= d.Length ? Bin.U16(d, at) : (ushort)0;

    /// <summary>Short (Thumb) or long (ARM) instructions? Addresses that end in an odd number say it themselves; otherwise the code shows it.</summary>
    public static bool IsThumb(byte[] d, int offset, uint address)
    {
        if ((address & 1) != 0 || (address & 2) != 0) return true;
        // Nearly every ARM instruction starts with an E. In Thumb code that's a rare kind of jump.
        int arm = 0, seen = 0;
        for (int i = 0; i < 12 && offset + i * 4 + 4 <= d.Length; i++)
        {
            uint w = Word(d, offset + i * 4);
            seen++;
            if (w >> 28 == 0xE) arm++;
            if ((w & 0x0FFFFFF0) == 0x012FFF10 || (w & 0x0FFF8000) == 0x08BD8000 || w >> 24 == 0xEA) break; // the end of a function; numbers may follow
        }
        return arm * 2 < seen;
    }

    /// <summary>A Thumb call takes two halves.</summary>
    static bool IsLong(byte[] d, int offset) => Half(d, offset) >> 11 == 0x1E;

    static bool Leaves(byte[] d, int offset, bool thumb)
    {
        if (!thumb) return Word(d, offset) is var w && ((w & 0xFFFFFFF0) == 0xE12FFF10 || (w & 0xFFFF8000) == 0xE8BD8000 || w >> 24 == 0xEA);
        ushort h = Half(d, offset);
        return (h & 0xFF87) == 0x4700 || h >> 8 == 0xBD || h >> 11 == 0x1C;
    }

    /// <summary>The function is over before this many bytes.</summary>
    static bool LeavesBefore(byte[] d, int offset, bool thumb, int length)
    {
        int step = thumb ? 2 : 4;
        for (int i = 0; i + step < length; i += step) if (Leaves(d, offset + i, thumb)) return true;
        return false;
    }

    /// <summary>A function that only gives back a number.</summary>
    static byte[] Return(uint address, bool thumb, uint value)
    {
        var o = new List<byte>();
        void H(int h) => o.AddRange(BitConverter.GetBytes((ushort)h));
        void W(uint w) => o.AddRange(BitConverter.GetBytes(w));
        if (thumb)
        {
            if (value < 256) { H(0x2000 | (int)value); H(0x4770); return o.ToArray(); }
            if ((address & 3) == 0) { H(0x4800); H(0x4770); } else { H(0x4801); H(0x4770); H(0x46C0); }
            W(value);
            return o.ToArray();
        }
        if (ArmAsm.TryImm(value, out uint enc)) { W(0xE3A00000 | enc); W(0xE12FFF1E); }
        else if (ArmAsm.TryImm(~value, out enc)) { W(0xE3E00000 | enc); W(0xE12FFF1E); }
        else { W(0xE59F0000); W(0xE12FFF1E); W(value); }
        return o.ToArray();
    }

    // ================================================================ going from the game's code to the blocks and back

    sealed record Hook(ProgramImage Image, int Offset, uint Address, bool Thumb, string Function, bool Frame, bool Interrupt);

    /// <summary>What's put over the game's code: a jump to the stub.</summary>
    static byte[] Jump(uint from, bool thumb, uint stub)
    {
        var o = new List<byte>();
        uint at = from;
        if (thumb)
        {
            // The stub is too far for a Thumb jump, so change to ARM first. That only works at every second place.
            if ((from & 2) != 0) { o.AddRange(BitConverter.GetBytes((ushort)0x46C0)); at += 2; }
            o.AddRange(BitConverter.GetBytes((ushort)0x4778)); // bx pc
            o.AddRange(BitConverter.GetBytes((ushort)0x46C0));
            at += 4;
        }
        long off = (long)stub - (at + 8);
        if (off is < -0x2000000 or >= 0x2000000) throw new BuildError($"{from:X8} is too far away from the mod's code.");
        o.AddRange(BitConverter.GetBytes(0xEA000000 | (uint)(off >> 2) & 0xFFFFFF));
        return o.ToArray();
    }

    static int JumpSize(Hook h) => !h.Thumb ? 4 : (h.Address & 2) != 0 ? 10 : 8;

    static Label Stub(ArmAsm a, Hook h, Label function, NitroC cc)
    {
        const int SP = ArmAsm.SP, LR = ArmAsm.LR;
        var d = h.Image.Raw;
        int size = JumpSize(h);
        // Never cut a Thumb call in half.
        int moved = h.Thumb && IsLong(d, h.Offset + size - 2) && !SecondHalf(d, h.Offset, h.Offset + size - 2) ? size + 2 : size;
        if (h.Offset + moved > d.Length) throw new BuildError($"{h.Address:X8} is at the very end of {h.Image.Title}. Pick a place before it.");
        if (LeavesBefore(d, h.Offset, h.Thumb, size)) throw new BuildError($"The code at {h.Address:X8} is too short for blocks: the function is over right after it. Pick a place a little before it, or the function that uses it.");
        if (h.Thumb && JumpsInto(d, h.Offset, size)) throw new BuildError($"The game jumps into the middle of the code at {h.Address:X8}, so blocks can't run there. Pick a place a little before or after it.");

        a.Align(4);
        var stub = a.Here("stub");
        a.Push(0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, LR);
        a.Mrs(1);
        a.Push(1, 2);
        var done = new Label("done");
        if (h.Frame)
        {
            if (h.Interrupt)
            {
                // Interrupts also come from timers and other things: only the screen's counts.
                a.LoadConst(2, 0x04000210);
                a.Ldr(3, 2);
                a.Ldr(2, 2, 4);
                a.And(2, 2, Op2.R(3));
                a.Tst(2, 1);
                a.B(done, Cond.EQ);
            }
            // The game's stack for interrupts is tiny, so this has its own. It can also come in the middle of a block
            // with many inputs, so those are put back afterwards.
            a.Mov(10, Op2.R(SP));
            a.LoadConst(SP, cc.AddressOf("framestack")!.Value + StackWords * 4);
            a.LoadConst(11, cc.AddressOf("__xarg")!.Value);
            a.Ldmia(11, false, 0, 1, 2, 3, 4, 5, 6, 7);
            a.Push(0, 1, 2, 3, 4, 5, 6, 7, 10, 11);
            a.Bl(function);
            a.Pop(0, 1, 2, 3, 4, 5, 6, 7, 10, 11);
            a.Stmia(11, false, 0, 1, 2, 3, 4, 5, 6, 7);
            a.Mov(SP, Op2.R(10));
        }
        else
        {
            a.Add(0, SP, 8);
            a.Bl(function);
            a.Cmp(0, 0);
            a.B(done, Cond.EQ);
            a.Pop(1, 2);
            a.Msr(1, 0b1000);
            a.Pop(0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, LR);
            a.Ret();
        }
        a.Mark(done);
        a.Pop(1, 2);
        a.Msr(1, 0b1000);
        a.Pop(0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, LR);
        // Now the game's instructions that the jump was put over, and back.
        if (h.Thumb) MoveThumb(a, d, h.Offset, moved, h.Address); else MoveArm(a, Word(d, h.Offset), d, h.Offset, h.Address);
        a.Pool();
        return stub;
    }

    static bool SecondHalf(byte[] d, int from, int at)
    {
        int i = from;
        while (i < at) i += IsLong(d, i) ? 4 : 2;
        return i > at;
    }

    /// <summary>A jump nearby goes to an instruction that won't be there any more.</summary>
    static bool JumpsInto(byte[] d, int offset, int size)
    {
        // Only look inside this function: from where one starts (push {.., lr}) to the next one. Long (ARM) code next to
        // it would look like jumps.
        bool Long(int i) { i &= ~3; return Word(d, i) >> 28 == 0xE && Word(d, i + 4) >> 28 == 0xE && Word(d, i + 8) >> 28 == 0xE; }
        int from = offset, end = offset + size;
        while (from > 0 && offset - from < 2048 && Half(d, from) >> 8 != 0xB5 && !Long(from - 12)) from -= 2;
        while (end < d.Length - 2 && end - offset < 2048 && Half(d, end) >> 8 != 0xB5 && !Long(end)) end += 2;
        for (int i = from; i < end; i += 2)
        {
            if (i >= offset && i < offset + size) continue;
            ushort h = Half(d, i);
            int to;
            if (h >> 12 == 0xD && (h >> 8 & 15) < 14) to = i + 4 + (sbyte)h * 2;
            else if (h >> 11 == 0x1C) to = i + 4 + ((h & 0x7FF) << 21 >> 20);
            else continue;
            if (to > offset && to < offset + size) return true;
        }
        return false;
    }

    static BuildError Cant(uint at) => new($"The game's instruction at {at:X8} only works where it is, so blocks can't run there. Pick a place a little before or after it.");

    static void GoTo(ArmAsm a, uint address)
    {
        a.Ldr(ArmAsm.PC, ArmAsm.PC, -4);
        a.Word(address);
    }

    static void MoveArm(ArmAsm a, uint ins, byte[] d, int offset, uint at)
    {
        uint cond = ins & 0xF0000000;
        if (ins >> 28 != 15 && (ins >> 25 & 7) == 5 || ins >> 25 == 0x7D) // b, bl, blx
        {
            uint to = at + 8 + (uint)((int)(ins << 8) >> 6);
            long off = (long)to - (a.Address + 8);
            if (off is < -0x2000000 or >= 0x2000000) throw Cant(at);
            a.Word(ins & 0xFF000000 | (uint)(off >> 2) & 0xFFFFFF);
        }
        else if ((ins & 0x0F7F0000) == 0x051F0000) // ldr rd, [pc, #x]
        {
            int x = (int)(ins & 0xFFF) * ((ins & 0x800000) != 0 ? 1 : -1), from = offset + 8 + x, rd = (int)(ins >> 12 & 15);
            if (from < 0 || from + 4 > d.Length) throw Cant(at);
            // The number itself, right behind.
            a.Word(cond | 0x059F0000 | (uint)rd << 12);
            a.Word(0xEA000000); // over the number
            a.Word(Word(d, from));
        }
        else if ((ins & 0x0FEF0000) is 0x028F0000 or 0x024F0000) // add/sub rd, pc, #x
        {
            uint imm = System.Numerics.BitOperations.RotateRight(ins & 0xFF, (int)(ins >> 8 & 15) * 2), v = (ins & 0x00800000) != 0 ? at + 8 + imm : at + 8 - imm;
            a.Word(cond | 0x059F0000 | (ins & 0xF000));
            a.Word(0xEA000000);
            a.Word(v);
        }
        else if (UsesPc(ins)) throw Cant(at);
        else a.Word(ins);
        GoTo(a, at + 4);
    }

    /// <summary>The instruction works with its own address.</summary>
    static bool UsesPc(uint w)
    {
        bool rn = (w >> 16 & 15) == 15, rm = (w & 15) == 15, rd = (w >> 12 & 15) == 15;
        switch (w >> 25 & 7)
        {
            case 0:
                if ((w & 0x0FFFFFC0) == 0x012FFF00) return rm; // bx, blx
                if ((w & 0x0FFF0FF0) == 0x016F0F10) return rm;
                if ((w & 0x90) == 0x90 && (w & 0x60) == 0) return false; // multiply, swap
                if ((w & 0x90) == 0x90) return rn;
                bool one = (w >> 21 & 15) is 13 or 15, test = (w >> 23 & 3) == 2;
                if (test && (w & 1 << 20) == 0) return rm; // status registers
                return rm || !one && rn;
            case 1: return rn && (w >> 21 & 15) is not (13 or 15) && (w >> 23 & 3) != 2;
            case 2: case 3: return rn || (w >> 25 & 1) != 0 && rm || rd && (w & 1 << 20) == 0;
            case 4: return rn;
            default: return false;
        }
    }

    static void MoveThumb(ArmAsm a, byte[] d, int offset, int size, uint at)
    {
        // Change to Thumb without touching a register.
        GoTo(a, a.Address + 8 | 1);
        int count = 0;
        var numbers = new List<(int Here, uint Value)>();
        var code = new List<(int H, uint? Number)>();
        uint start = a.Address;
        for (int i = 0; i < size; i += 2)
        {
            int h = Half(d, offset + i);
            uint place = at + (uint)i, here = start + (uint)count * 2;
            int reg = h >> 8 & 7;
            if (h >> 11 == 9) // ldr rd, [pc, #x]
            {
                long from = offset + (long)((place + 4 & ~3u) - at) + (h & 255) * 4;
                if (from + 4 > d.Length) throw Cant(place);
                code.Add((0x4800 | reg << 8, Word(d, (int)from)));
            }
            else if (h >> 11 == 0x14) code.Add((0x4800 | reg << 8, (place + 4 & ~3u) + (uint)(h & 255) * 4)); // add rd, pc, #x
            else if (h >> 11 == 0x1E) // a call
            {
                int second = Half(d, offset + i + 2);
                bool arm = second >> 11 == 0x1D;
                uint to = place + 4 + (uint)((h & 0x7FF) << 21 >> 9) + (uint)((second & 0x7FF) << 1);
                if (arm) to &= ~3u;
                long off = (long)to - (arm ? here + 4 & ~3u : here + 4);
                if (off is < -0x400000 or >= 0x400000 || i + 4 > size) throw Cant(place);
                code.Add((0xF000 | (int)(off >> 12 & 0x7FF), null));
                code.Add(((arm ? 0xE800 : 0xF800) | (int)(off >> 1 & 0x7FF), null));
                i += 2;
                count++;
            }
            else if (h >> 11 == 0x1C || h >> 12 == 0xD && (h >> 8 & 15) < 14) throw Cant(place);
            else if (h >> 10 == 0x11 && ((h >> 3 & 15) == 15 || (h & 0x87) == 0x87 && (h >> 8 & 3) == 0)) throw Cant(place);
            else code.Add((h, null));
            count++;
        }
        if (count % 2 != 0) code.Add((0x46C0, null));
        // After the code: back to ARM, the jump to the game (4 words from here), then the numbers.
        uint pool = start + (uint)code.Count * 2 + 12;
        for (int i = 0; i < code.Count; i++)
        {
            var (h, number) = code[i];
            if (number is { } v)
            {
                uint pc = start + (uint)i * 2 + 4 & ~3u;
                h |= (int)(pool + (uint)numbers.Count * 4 - pc) / 4;
                numbers.Add((i, v));
            }
            a.T((ushort)h);
        }
        a.T(0x4778); a.T(0x46C0);
        GoTo(a, at + (uint)size | 1);
        foreach (var (_, v) in numbers) a.Word(v);
    }

    // ================================================================ dividing without the DS's divider, which the game may be using

    static void SoftDivide(ArmAsm a, Func<string, Label> find)
    {
        // r0 / r1 → r0, rest in r1. Dividing by 0 gives 0.
        var ok = new Label();
        a.Cmp(1, 0);
        a.B(ok, Cond.NE);
        a.Mov(0, 0);
        a.Ret();
        a.Mark(ok);
        a.Push(4, 5);
        a.Eor(4, 0, Op2.R(1));           // the sign of the result
        a.Mov(5, Op2.R(0));              // the sign of the rest
        a.Cmp(0, 0); a.Rsb(0, 0, 0, Cond.LT);
        a.Cmp(1, 0); a.Rsb(1, 1, 0, Cond.LT);
        a.Mov(2, 0);                     // the result
        a.Mov(3, 1);
        var up = a.Here();               // make the divider as big as it goes
        var go = new Label();
        a.Tst(1, 0x80000000u); a.B(go, Cond.NE);
        a.Cmp(1, Op2.R(0)); a.B(go, Cond.CS);
        a.Mov(1, Op2.R(1, Shift.LSL, 1));
        a.Mov(3, Op2.R(3, Shift.LSL, 1));
        a.B(up);
        a.Mark(go);
        a.Cmp(0, Op2.R(1));
        a.Sub(0, 0, Op2.R(1), Cond.CS);
        a.Orr(2, 2, Op2.R(3), Cond.CS);
        a.Mov(1, Op2.R(1, Shift.LSR, 1));
        a.Mov(3, Op2.R(3, Shift.LSR, 1), s: true);
        a.B(go, Cond.NE);
        a.Cmp(5, 0); a.Rsb(1, 0, 0, Cond.LT); a.Mov(1, Op2.R(0), Cond.GE);
        a.Cmp(4, 0); a.Rsb(0, 2, 0, Cond.LT); a.Mov(0, Op2.R(2), Cond.GE);
        a.Pop(4, 5);
        a.Ret();
    }

    // ================================================================ the place for "every frame"

    static readonly Dictionary<uint, Trial> Known = new();

    /// <summary>What was seen while a game was tried: where it gets ready for the next picture (if it was found), and its fast code memory.</summary>
    public sealed record Trial(FramePlace? Frame, byte[]? Itcm);

    /// <summary>Plays the game for a moment. Remembered, because it can take a few seconds.</summary>
    public static Trial Try(NdsRom rom)
    {
        uint id = Crc32.Compute(rom.RegionSpan(RegionKind.Arm9)) ^ Crc32.Compute(rom.RegionSpan(RegionKind.Arm7)) * 31 ^ (uint)rom.Data.Length;
        lock (Known) if (Known.TryGetValue(id, out var k)) return k;
        var found = Look(rom.Data);
        lock (Known) Known[id] = found;
        return found;
    }

    static Trial Look(byte[] rom)
    {
        var m = new NdsMachine();
        try { m.Boot((byte[])rom.Clone()); }
        catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException or ArgumentException) { return new(null, null); }
        // Games that sleep with a BIOS call and no interrupt handler, like the ones made with NitroBlocks.
        var sleeps = new Dictionary<(uint At, bool Thumb), int>();
        var bios = m.Arm9.Swi;
        m.Arm9.Swi = (c, n) =>
        {
            if (n is 4 or 5) { var at = (c.Thumb ? c.Pc & ~1u : c.Pc, c.Thumb); sleeps[at] = sleeps.GetValueOrDefault(at) + 1; }
            return bios?.Invoke(c, n) ?? false;
        };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        uint last = 0;
        int same = 0, quiet = 0;
        Trial Done(uint at, bool thumb, bool interrupt)
        {
            var code = new byte[32];
            for (uint i = 0; i < 32; i++) code[i] = m.Arm9.Bus.Read8(at + i);
            return new(new(at, thumb, interrupt, code), m.Itcm);
        }
        for (int f = 1; f <= 1800 && clock.Elapsed.TotalSeconds < 12; f++)
        {
            sleeps.Clear();
            m.RunFrame();
            if (m.Crashed(out _)) break;
            uint handler = m.S9.IME != 0 && (m.S9.IE & 1) != 0 && m.Cp15.DtcmOn ? NdsMachine.R32(m.Dtcm, 0x3FFC) : 0;
            bool takes = handler is >= 0x01000000 and < 0x03000000;
            uint now = takes ? handler : 0;
            if (takes && now == last) same++; else { last = now; same = 0; }
            if (same >= 30) return Done(now & ~1u, (now & 1) != 0, true);
            if (takes || sleeps.Count == 0) { quiet = 0; continue; }
            var (at, thumb) = sleeps.MaxBy(x => x.Value).Key;
            if (at is >= 0x01000000 and < 0x03000000 && ++quiet >= 60) return Done(at, thumb, false);
        }
        return new(null, m.Itcm);
    }
}
