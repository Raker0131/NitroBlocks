// NitroBlocks game engine: what files, the console's settings and the microphone have in common on the ARM9.

// The ARM7 has its hands on chips that the ARM9 can't reach (chips7.nc). It gets a question, and this waits for the answer.
int ask7(int op, int a, int b, int c)
{
    SH[161] = a; SH[162] = b; SH[163] = c;
    SH[160] = op;
    int from = vbl;
    while (SH[160]) if (vbl - from > 900) { SH[160] = 0; return 0; }
    return SH[165];
}

// Some work needs more room than a script's stack has.
int bigstack[2048];
int onbig(int fn, int a, int b) { return bigcall(bigstack + 8192, fn, a, b); }

// The memory that nothing else in the game needs. The game builder writes down where it is.
int roomstart() { return r32(roominfo + 8); }
int roomend() { return r32(roominfo + 12); }

// Letters that the DS font doesn't have become ones that look alike.
int plainletter(int c)
{
    if (c >= 32 && c < 127) return c;
    if (c == 0x2018 || c == 0x2019) return 39;
    if (c == 0x201C || c == 0x201D) return '"';
    if (c == 0x2013 || c == 0x2014) return '-';
    if (c == 0x2026) return '.';
    if (c == 0xA0 || c == 9) return ' ';
    if (c >= 0xC0 && c <= 0xFF) return r8("AAAAAAACEEEEIIIIDNOOOOOxOUUUUYTsaaaaaaaceeeeiiiidnooooo-ouuuuyty" + c - 0xC0);
    return '_';
}
