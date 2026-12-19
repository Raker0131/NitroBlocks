namespace NitroBlocks.Nds.Code;

public sealed record BiosCall(int Number, string Name, int Args, bool Returns, string About);

/// <summary>The DS's built-in functions (SWI calls).</summary>
public static class BiosCalls
{
    static readonly BiosCall[] All =
    {
        new(0x00, "SoftReset", 0, false, "Restarts the program"),
        new(0x03, "WaitByLoop", 1, false, "Waits a very short time"),
        new(0x04, "IntrWait", 2, false, "Sleeps until a chosen interrupt happens"),
        new(0x05, "VBlankIntrWait", 0, false, "Sleeps until the screen has been drawn"),
        new(0x06, "Halt", 0, false, "Sleeps until any interrupt"),
        new(0x07, "Sleep", 0, false, "Puts the DS to sleep"),
        new(0x08, "SoundBias", 2, false, "Sets the sound's middle level"),
        new(0x09, "Div", 2, true, "Divides two numbers"),
        new(0x0B, "CpuSet", 3, false, "Copies or fills memory"),
        new(0x0C, "CpuFastSet", 3, false, "Copies or fills memory quickly"),
        new(0x0D, "Sqrt", 1, true, "Square root"),
        new(0x0E, "GetCRC16", 3, true, "Calculates a checksum"),
        new(0x0F, "IsDebugger", 0, true, "Checks for a developer's DS"),
        new(0x10, "BitUnPack", 3, false, "Unpacks small pixels"),
        new(0x11, "LZ77UnCompWram", 2, false, "Unpacks LZ data"),
        new(0x12, "LZ77UnCompVram", 4, true, "Unpacks LZ data to video memory"),
        new(0x13, "HuffUnComp", 4, true, "Unpacks Huffman data"),
        new(0x14, "RLUnCompWram", 2, false, "Unpacks run-length data"),
        new(0x15, "RLUnCompVram", 4, true, "Unpacks run-length data to video memory"),
        new(0x16, "Diff8bitUnFilterWram", 2, false, "Undoes a difference filter"),
        new(0x18, "Diff16bitUnFilter", 2, false, "Undoes a difference filter"),
        new(0x1A, "GetSineTable", 1, true, "Sine table for sound"),
        new(0x1B, "GetPitchTable", 1, true, "Pitch table for sound"),
        new(0x1C, "GetVolumeTable", 1, true, "Volume table for sound"),
        new(0x1D, "GetBootProcs", 0, true, "Start-up functions"),
        new(0x1F, "CustomPost", 1, false, "Writes the POSTFLG register"),
    };

    public static BiosCall? Find(int n) => Array.Find(All, c => c.Number == n);
}

/// <summary>Names and meanings of the DS's hardware registers.</summary>
public static class HardwareRegisters
{
    public sealed record Register(string Name, string About);

    static readonly Dictionary<uint, Register> Nine = new(), Seven = new();
    static readonly Dictionary<string, Register> ByName = new();

    static void R9(uint a, string n, string t) { Nine[a] = new(n, t); ByName[n] = Nine[a]; }
    static void R7(uint a, string n, string t) { Seven[a] = new(n, t); ByName[n] = Seven[a]; }
    static void Both(uint a, string n, string t) { R9(a, n, t); R7(a, n, t); }

    static HardwareRegisters()
    {
        for (uint s = 0; s < 2; s++)
        {
            uint b = 0x04000000 + s * 0x1000;
            string x = s == 0 ? "" : "_SUB", chip = s == 0 ? "main" : "second";
            R9(b, "DISPCNT" + x, $"How the {chip} drawing chip works: mode, and which layers are on");
            for (uint i = 0; i < 4; i++)
            {
                R9(b + 8 + i * 2, $"BG{i}CNT{x}", $"Settings of background layer {i} ({chip} chip)");
                R9(b + 0x10 + i * 4, $"BG{i}HOFS{x}", $"Sideways scroll of background {i} ({chip} chip)");
                R9(b + 0x12 + i * 4, $"BG{i}VOFS{x}", $"Up and down scroll of background {i} ({chip} chip)");
            }
            string[] parts = { "PA", "PB", "PC", "PD" };
            for (uint i = 2; i < 4; i++)
            {
                uint o = b + 0x20 + (i - 2) * 16;
                for (uint k = 0; k < 4; k++) R9(o + k * 2, $"BG{i}{parts[k]}{x}", $"Turning and scaling of background {i} ({chip} chip)");
                R9(o + 8, $"BG{i}X{x}", $"Start position of background {i} ({chip} chip)");
                R9(o + 12, $"BG{i}Y{x}", $"Start position of background {i} ({chip} chip)");
            }
            R9(b + 0x40, "WIN0H" + x, "Window 0: left and right edge");
            R9(b + 0x42, "WIN1H" + x, "Window 1: left and right edge");
            R9(b + 0x44, "WIN0V" + x, "Window 0: top and bottom edge");
            R9(b + 0x46, "WIN1V" + x, "Window 1: top and bottom edge");
            R9(b + 0x48, "WININ" + x, "What shows inside the windows");
            R9(b + 0x4A, "WINOUT" + x, "What shows outside the windows");
            R9(b + 0x4C, "MOSAIC" + x, "Size of the blocky mosaic effect");
            R9(b + 0x50, "BLDCNT" + x, "Which layers are mixed or faded");
            R9(b + 0x52, "BLDALPHA" + x, "How strongly layers are mixed");
            R9(b + 0x54, "BLDY" + x, "How much the picture is faded");
            R9(b + 0x6C, "MASTER_BRIGHT" + x, $"Brightness of the whole {chip} picture (used for fades)");
        }
        Both(0x04000004, "DISPSTAT", "Screen timing: is it drawing right now, and its interrupts");
        Both(0x04000006, "VCOUNT", "The screen line being drawn now");
        R9(0x04000060, "DISP3DCNT", "3D settings: textures, edges, fog");
        R9(0x04000064, "DISPCAPCNT", "Copies the picture into video memory");
        for (uint i = 0; i < 4; i++)
        {
            Both(0x040000B0 + i * 12, $"DMA{i}SAD", $"Copier {i}: where it copies from");
            Both(0x040000B4 + i * 12, $"DMA{i}DAD", $"Copier {i}: where it copies to");
            Both(0x040000B8 + i * 12, $"DMA{i}CNT", $"Copier {i}: how much, and start");
            R9(0x040000E0 + i * 4, $"DMA{i}FILL", $"Copier {i}: value for filling memory");
            Both(0x04000100 + i * 4, $"TM{i}CNT_L", $"Timer {i}: its count");
            Both(0x04000102 + i * 4, $"TM{i}CNT_H", $"Timer {i}: speed, on or off");
        }
        Both(0x04000130, "KEYINPUT", "Which buttons are held. A bit that is 0 means pressed: A, B, Select, Start, Right, Left, Up, Down, R, L");
        Both(0x04000132, "KEYCNT", "Which buttons cause an interrupt");
        R7(0x04000134, "RCNT", "Old link port");
        R7(0x04000136, "EXTKEYIN", "X, Y, touching the screen and lid closed. A bit that is 0 means pressed");
        R7(0x04000138, "RTC", "The clock chip");
        Both(0x04000180, "IPCSYNC", "Small messages between the two processors");
        Both(0x04000184, "IPCFIFOCNT", "Message queue between the two processors: status");
        Both(0x04000188, "IPCFIFOSEND", "Sends a message to the other processor");
        Both(0x04100000, "IPCFIFORECV", "Reads a message from the other processor");
        Both(0x040001A0, "AUXSPICNT", "Save memory on the game card: control");
        Both(0x040001A2, "AUXSPIDATA", "Save memory on the game card: data");
        Both(0x040001A4, "ROMCTRL", "Game card: control");
        Both(0x040001A8, "CARD_COMMAND", "Game card: command");
        Both(0x04100010, "CARD_DATA", "Game card: data that was read");
        R7(0x040001C0, "SPICNT", "Control of the touch screen, power chip and firmware");
        R7(0x040001C2, "SPIDATA", "Data for the touch screen, power chip and firmware");
        Both(0x04000204, "EXMEMCNT", "Who may use the GBA slot and game card");
        Both(0x04000208, "IME", "Interrupts on or off");
        Both(0x04000210, "IE", "Which interrupts are wanted");
        Both(0x04000214, "IF", "Which interrupts happened");
        for (uint i = 0; i < 7; i++) R9(0x04000240 + i, $"VRAMCNT_{(char)('A' + i)}", $"What video memory bank {(char)('A' + i)} is used for");
        R9(0x04000247, "WRAMCNT", "Who gets the shared work memory");
        R9(0x04000248, "VRAMCNT_H", "What video memory bank H is used for");
        R9(0x04000249, "VRAMCNT_I", "What video memory bank I is used for");
        R7(0x04000240, "VRAMSTAT", "Video memory given to this processor");
        R7(0x04000241, "WRAMSTAT", "Shared work memory given to this processor");
        R9(0x04000280, "DIVCNT", "Division chip: settings, and whether it's busy");
        R9(0x04000290, "DIV_NUMER", "Division chip: number to divide");
        R9(0x04000298, "DIV_DENOM", "Division chip: number to divide by");
        R9(0x040002A0, "DIV_RESULT", "Division chip: result");
        R9(0x040002A8, "DIVREM_RESULT", "Division chip: what's left over");
        R9(0x040002B0, "SQRTCNT", "Square root chip: settings, and whether it's busy");
        R9(0x040002B4, "SQRT_RESULT", "Square root chip: result");
        R9(0x040002B8, "SQRT_PARAM", "Square root chip: number");
        Both(0x04000300, "POSTFLG", "Has the DS finished starting up");
        R7(0x04000301, "HALTCNT", "Puts this processor to sleep");
        R7(0x04000304, "POWCNT2", "Power of the sound and wireless parts");
        R9(0x04000304, "POWCNT1", "Power of the drawing chips, and which picture is on which screen");
        R9(0x04000330, "EDGE_COLOR", "3D edge colors");
        R9(0x04000340, "ALPHA_TEST_REF", "3D: how see-through a dot may be before it's skipped");
        R9(0x04000350, "CLEAR_COLOR", "3D background color");
        R9(0x04000354, "CLEAR_DEPTH", "3D background distance");
        R9(0x04000358, "FOG_COLOR", "Fog color");
        R9(0x0400035C, "FOG_OFFSET", "Where fog starts");
        R9(0x04000380, "TOON_TABLE", "Cartoon shading colors");
        foreach (var (o, n, t) in new (uint, string, string)[]
        {
            (0x400, "GXFIFO", "3D drawing commands"), (0x440, "MTX_MODE", "Which 3D matrix is changed"), (0x444, "MTX_PUSH", "Remembers the 3D matrix"),
            (0x448, "MTX_POP", "Goes back to a remembered 3D matrix"), (0x44C, "MTX_STORE", "Stores a 3D matrix"), (0x450, "MTX_RESTORE", "Gets a stored 3D matrix"),
            (0x454, "MTX_IDENTITY", "Resets the 3D matrix"), (0x458, "MTX_LOAD_4x4", "Loads a 3D matrix"), (0x45C, "MTX_LOAD_4x3", "Loads a 3D matrix"),
            (0x460, "MTX_MULT_4x4", "Multiplies the 3D matrix"), (0x464, "MTX_MULT_4x3", "Multiplies the 3D matrix"), (0x468, "MTX_MULT_3x3", "Multiplies the 3D matrix (turning)"),
            (0x46C, "MTX_SCALE", "Scales what's drawn next"), (0x470, "MTX_TRANS", "Moves what's drawn next"), (0x480, "COLOR", "Color of the next corner"),
            (0x484, "NORMAL", "Direction of a surface, for lighting"), (0x488, "TEXCOORD", "Texture position of the next corner"), (0x48C, "VTX_16", "A corner of a 3D shape"),
            (0x490, "VTX_10", "A corner of a 3D shape"), (0x494, "VTX_XY", "A corner of a 3D shape"), (0x498, "VTX_XZ", "A corner of a 3D shape"),
            (0x49C, "VTX_YZ", "A corner of a 3D shape"), (0x4A0, "VTX_DIFF", "A corner of a 3D shape"), (0x4A4, "POLYGON_ATTR", "How see-through the next polygons are, their lights and sides"),
            (0x4A8, "TEXIMAGE_PARAM", "Which texture is used"), (0x4AC, "PLTT_BASE", "Which texture colors are used"), (0x4C0, "DIF_AMB", "Material colors"),
            (0x4C4, "SPE_EMI", "Shine colors"), (0x4C8, "LIGHT_VECTOR", "Direction of a light"), (0x4CC, "LIGHT_COLOR", "Color of a light"), (0x4D0, "SHININESS", "Shine table"),
            (0x500, "BEGIN_VTXS", "Starts drawing triangles or squares"), (0x504, "END_VTXS", "Ends drawing"), (0x540, "SWAP_BUFFERS", "Shows the finished 3D picture"),
            (0x580, "VIEWPORT", "Part of the screen for 3D"), (0x5C0, "BOX_TEST", "Checks if a box is on the screen"), (0x5C4, "POS_TEST", "Works out where a point ends up"),
            (0x600, "GXSTAT", "Is the 3D chip busy"), (0x604, "RAM_COUNT", "How many polygons are used"), (0x620, "POS_RESULT", "Answer of the point test"),
            (0x640, "CLIPMTX_RESULT", "The current view matrix"), (0x680, "VECMTX_RESULT", "The current direction matrix"),
        }) R9(0x04000000 + o, n, t);
        for (uint i = 0; i < 16; i++)
        {
            uint o = 0x04000400 + i * 16;
            R7(o, $"SOUND{i}CNT", $"Sound channel {i}: volume, left or right, kind, on or off");
            R7(o + 4, $"SOUND{i}SAD", $"Sound channel {i}: where the sound is");
            R7(o + 8, $"SOUND{i}TMR", $"Sound channel {i}: pitch");
            R7(o + 10, $"SOUND{i}PNT", $"Sound channel {i}: where it repeats from");
            R7(o + 12, $"SOUND{i}LEN", $"Sound channel {i}: length");
        }
        R7(0x04000500, "SOUNDCNT", "Sound on or off, and its volume");
        R7(0x04000504, "SOUNDBIAS", "The sound's middle level");
        R7(0x04000508, "SNDCAPCNT", "Sound recording");
        R7(0x04004700, "SNDEXCNT", "DSi: which sound is heard");
        Both(0x04004000, "SCFG", "DSi: which parts are on");
        Both(0x027FFFA8, "SHARED_XYKEYS", "Where many games keep X, Y and touch for the main program");
        Both(0x027FFE0C, "HEADER_GAMECODE", "The game's code from its header");
        Both(0x027FFC80, "USER_SETTINGS", "The player's DS settings: name, language, color");
    }

    public static Register? Find(uint a, bool arm9) => (arm9 ? Nine : Seven).TryGetValue(a, out var r) ? r : null;
    public static Register? Find(string name) => ByName.TryGetValue(name, out var r) ? r : null;

    /// <summary>The kind of memory at an address, in plain words.</summary>
    public static string? Region(uint a) => (a >> 24) switch
    {
        0x01 => "fast code memory",
        0x02 => "main memory",
        0x03 => "shared work memory",
        0x04 => "a hardware register",
        0x05 => a < 0x05000400 ? "colors of the main picture" : "colors of the second picture",
        0x06 => "video memory",
        0x07 => "the sprite list",
        0x08 or 0x09 => "GBA cartridge",
        0xFF => "BIOS",
        _ => null,
    };
}
