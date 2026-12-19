// The sound test's screen side.
const SH = 0x023FE000;
const MAGIC = 0x4E424C4B;

void irq()
{
    int f = r32(0x04000210) & r32(0x04000214);
    w32(0x04000214, f);
    w32(0x03003FF8, r32(0x03003FF8) | f);
}

int text(int screen, int col, int row, int s)
{
    int at = 0x06003800 + screen * 0x200000 + (row * 32 + col) * 2;
    while (r8(s)) { w16(at, (r8(s) - 31) | 0xF000); at += 2; s++; }
    return 0;
}

void hex(int col, int row, int v, int digits)
{
    int at = 0x06003800 + (row * 32 + col) * 2;
    while (digits > 0)
    {
        digits--;
        int d = (v >>> (digits * 4)) & 15;
        w16(at, ((d < 10 ? '0' + d : 'A' + d - 10) - 31) | 0xF000);
        at += 2;
    }
}

int ask;
void press(int n, int row)
{
    int i;
    ask = ask + 1;
    SH[18] = n;
    SH[16] = ask;
    for (i = 0; i < 4; i++) text(1, 1, 6 + i * 3, " ");
    text(1, 1, row, ">");
}

void main()
{
    int i; int s;
    for (i = 0; i < 64; i++) if (i < 8 || i > 15) SH[i] = 0;
    w16(0x04000304, 0x820F);
    w8(0x04000240, 0x81); w8(0x04000242, 0x84);
    for (s = 0; s < 2; s++)
    {
        int io = 0x04000000 + s * 0x1000;
        w32(io, 0x00010100);
        w16(io + 8, 0x0700);
        w32(io + 0x10, 0);
        w16(io + 0x50, 0);
        w16(io + 0x6C, 0);
        for (i = 0; i < FONTBYTES; i += 4) w32(0x06000000 + s * 0x200000 + i, r32(font + i));
        for (i = 0; i < 1536; i += 2) w16(0x06003800 + s * 0x200000 + i, 0);
        for (i = 0; i < 128; i += 2) w16(0x05000180 + s * 0x400 + i, r16(fontpal + i));
        w16(0x05000000 + s * 0x400, s ? 0x2C41 : 0x3061);
        w16(0x050001E2 + s * 0x400, 0x7FFF);
    }
    w32(0x03003FFC, &irq);
    w32(0x03003FF8, 0);
    w16(0x04000004, 8);
    w32(0x04000210, 1);
    w32(0x04000214, -1);
    w32(0x04000208, 1);

    text(0, 1, 1, "NITROBLOCKS SOUND TEST 2");
    text(0, 1, 4, "Sound processor:");
    text(0, 1, 6, "Console:");
    text(0, 1, 9, "When it started      Now");
    text(0, 1, 11, "Speaker");
    text(0, 1, 12, "Mixer");
    text(0, 1, 13, "Level");
    text(0, 1, 14, "DSi sound");
    text(0, 1, 15, "DSi mode");
    text(0, 1, 16, "Power");
    text(0, 1, 17, "Power 4");
    text(0, 1, 18, "Buttons");
    text(0, 1, 19, "Beep");
    text(0, 1, 22, "Please send a photo of this.");
    text(1, 1, 1, "Turn the volume up. Press each");
    text(1, 1, 2, "button and listen for a beep.");
    text(1, 3, 6, "A  normal");
    text(1, 3, 9, "B  switch sound to DS mode");
    text(1, 3, 12, "X  restart the sound chip");
    text(1, 3, 15, "Y  the way the games do it");
    text(1, 3, 18, "Which button beeped first?");
    SH[0] = MAGIC;

    int before = 0xFFFF;
    int seen = 0; int still = 0;
    while (1)
    {
        waitvblank();
        if (SH[1] != seen) { seen = SH[1]; still = 0; } else still++;
        text(0, 18, 4, still > 60 || seen == 0 ? "STOPPED" : "RUNNING");
        text(0, 10, 6, SH[11] || (SH[12] & 3) == 1 ? "DSi or 3DS type " : "DS type         ");
        hex(12, 11, SH[8], 4); hex(12, 12, SH[9], 4); hex(12, 13, SH[10], 4);
        hex(12, 14, SH[11], 4); hex(22, 14, SH[5], 4);
        hex(12, 15, SH[12], 2);
        hex(12, 16, SH[13], 2); hex(22, 16, SH[6], 2);
        hex(12, 17, SH[14], 2);
        hex(12, 18, SH[15], 4); hex(22, 18, SH[2], 4);
        hex(22, 12, SH[4], 4);
        hex(22, 19, SH[3], 8);
        int k = (r16(0x04000130) & 3) | ((SH[2] & 3) << 2);
        if (seen == 0) k = k | 12;
        int now = before & ~k;
        before = k;
        if (now & 1) press(1, 6);
        else if (now & 2) press(2, 9);
        else if (now & 4) press(3, 12);
        else if (now & 8) press(4, 15);
    }
}
