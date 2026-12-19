// The sound test's ARM7 side. Reports what it finds at SH and beeps when asked.
const SH = 0x023FE000;
const MAGIC = 0x4E424C4B;
int left;

void longwait(int frames) { while (frames > 0) { waitvblank(); frames--; } }

// Sets up a DSi's sound chip from nothing, the way the DSi menu does.
void codecreset()
{
    int i;
    w16(0x04004700, 0);
    cbank = 0x63;
    cset(0, 0x01, 0x01);
    longwait(3);
    cbank = 0;
    cset(0, 0x39, 0x66); cset(1, 0x20, 0x16);
    cset(0, 0x04, 0x00); cset(0, 0x12, 0x81); cset(0, 0x13, 0x82); cset(0, 0x51, 0x82); cset(0, 0x51, 0x00);
    cset(0, 0x04, 0x03); cset(0, 0x05, 0xA1); cset(0, 0x06, 0x15);
    longwait(2);
    cset(0, 0x0B, 0x87); cset(0, 0x0C, 0x83); cset(0, 0x12, 0x87); cset(0, 0x13, 0x83);
    cset(3, 0x10, 0x88);
    for (i = 0; i < 2; i++)
    {
        cset(4, 0x08, 0x7F); cset(4, 0x09, 0xE1); cset(4, 0x0A, 0x80); cset(4, 0x0B, 0x1F); cset(4, 0x0C, 0x7F); cset(4, 0x0D, 0xC1);
        cset(0, 0x41, 0x08); cset(0, 0x42, 0x08); cset(0, 0x3A, 0x00);
    }
    cset(1, 0x2F, 0x2B); cset(1, 0x30, 0x40); cset(1, 0x31, 0x40); cset(1, 0x32, 0x60);
    cset(0, 0x74, 0x82); cset(0, 0x74, 0x92); cset(0, 0x74, 0xD2);
    cset(1, 0x21, 0x20); cset(1, 0x22, 0xF0);
    cset(0, 0x3F, 0xD4); cset(1, 0x23, 0x44); cset(1, 0x1F, 0xD4);
    cset(1, 0x28, 0x4E); cset(1, 0x29, 0x4E); cset(1, 0x24, 0x9E); cset(1, 0x25, 0x9E);
    cset(1, 0x20, 0xD4); cset(1, 0x2A, 0x14); cset(1, 0x2B, 0x14); cset(1, 0x26, 0xA7); cset(1, 0x27, 0xA7);
    cset(0, 0x40, 0x00); cset(0, 0x3A, 0x60);
    longwait(2);
    w16(0x04004700, 0x0008);
    w16(0x04004700, 0x8008);
}

void beep()
{
    w32(0x04000480, 0);
    w16(0x04000488, 0xF6B3);
    w32(0x04000480, 0xE340007F);
    left = 45;
}

void main()
{
    int i;
    // How it was when the game started, before touching anything.
    SH[8] = r16(0x04000304);
    SH[9] = r16(0x04000500);
    SH[10] = r16(0x04000504);
    SH[11] = r16(0x04004700);
    SH[12] = r8(0x04004000);
    SH[13] = powerget(0);
    SH[14] = powerget(4);
    SH[15] = r16(0x04000136);
    screenwait();
    while (SH[0] != MAGIC) waitvblank();
    while (1)
    {
        waitvblank();
        SH[1] += 1;
        SH[2] = r16(0x04000136);
        if (SH[17] != SH[16])
        {
            int c = SH[18];
            if (c == 4) speakers();
            if (c == 2) codecds();
            if (c == 3) { codecreset(); codecds(); }
            amplifier();
            mixer();
            beep();
            SH[17] = SH[16];
        }
        if (left) { left--; if (left == 0) w32(0x04000480, 0); }
        SH[3] = r32(0x04000480);
        SH[4] = r16(0x04000500);
        SH[5] = r16(0x04004700);
        SH[6] = powerget(0);
    }
}
