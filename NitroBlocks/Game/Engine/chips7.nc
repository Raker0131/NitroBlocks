// What only some games need on the ARM7: the DSi's memory card slot, the battery and the microphone.
// The ARM9 asks for something in SH[160..164] and waits for the answer in SH[165].

const ASK = 160;

int ticks;                  // pictures since the start
int vbldone;                // set by the interrupt when the microphone is on
int micon;
void chipwait(int n) { while (n > 0) n--; }

// ---------------------------------------------------------------- the DSi's inner serial bus: battery and volume

int i2cbusy() { int n = 0; while ((r8(0x04004501) & 0x80) && n < 20000) n++; return n < 20000; }
int i2cgot() { i2cbusy(); return (r8(0x04004501) >> 4) & 1; }
int i2cput(int v, int flags) { w8(0x04004500, v); w8(0x04004501, 0xC0 | flags); return i2cgot(); }
int i2ctake(int flags) { w8(0x04004501, 0xE0 | flags); i2cbusy(); return r8(0x04004500); }

// The chip for the battery and buttons needs a moment after every byte.
int powerput(int v, int flags) { i2cbusy(); w8(0x04004500, v); w8(0x04004501, 0xC0 | flags); chipwait(400); return i2cgot(); }
int powerask(int reg)
{
    int n;
    for (n = 0; n < 8; n++)
    {
        if (powerput(0x4A, 2) && powerput(reg, 0) && powerput(0x4B, 2))
        {
            w8(0x04004501, 0xE1);
            chipwait(400);
            i2cbusy();
            return r8(0x04004500);
        }
        w8(0x04004501, 0xC5);
        chipwait(400);
    }
    return -1;
}
void powertell(int reg, int v)
{
    int n;
    for (n = 0; n < 8; n++)
    {
        if (powerput(0x4A, 2) && powerput(reg, 0) && powerput(v, 1)) return;
        w8(0x04004501, 0xC5);
        chipwait(400);
    }
}

// Is this a DSi that lets the game use its extras? Bits of the chip's settings: 18 memory card, 22 the inner bus.
int extras(int bit)
{
    if (isdsi() == 0) return 0;
    return (r32(0x04004008) >> bit) & 1;
}

// ---------------------------------------------------------------- the DSi's memory card slot

const SDIO = 0x04004800;
int sderror, sdanswer, sdbig, sdaddress, sdclock, sdwide;
int sdsize0, sdsize1;

int sdr(int reg) { return r16(SDIO + reg); }
void sdw(int reg, int v) { w16(SDIO + reg, v); }
void sdmask(int reg, int clear, int set) { sdw(reg, (sdr(reg) & ~clear) | set); }

void sdtarget()
{
    sdmask(0x02, 3, 0);
    sdmask(0x24, 0x100, 0);
    sdmask(0x24, 0x2FF, sdclock & 0x2FF);
    sdmask(0x24, 0, 0x100);
    if (sdwide) sdmask(0x28, 0x8000, 0); else sdmask(0x28, 0, 0x8000);
}

// One command. data: where its bytes are or go. Bits of cmd: 16 it answers, 17 reads, 18 writes.
void sdcommand(int cmd, int arg, int data, int blocks)
{
    int need = (cmd >> 16) & 1;
    int reads = cmd & 0x20000;
    int writes = cmd & 0x40000;
    int wait = 0;
    int i;
    if (reads || writes) need |= 4;
    sderror = 0;
    while ((sdr(0x1E) & 0x4000) && wait < 400000) wait++;
    sdw(0x20, 0); sdw(0x22, 0); sdw(0x1C, 0); sdw(0x1E, 0);
    sdmask(0x100, 0x1800, 0x400);
    sdw(0x04, arg); sdw(0x06, arg >>> 16);
    sdw(0x00, cmd);
    wait = 0;
    while (1)
    {
        int s1 = sdr(0x1E);
        int c32 = sdr(0x100);
        if (reads && (c32 & 0x100))
        {
            sdmask(0x1E, 0x100, 0);
            if (blocks > 0) { for (i = 0; i < 128; i++) { w32(data, r32(0x0400490C)); data += 4; } blocks--; }
            sdmask(0x100, 0x800, 0);
            wait = 0;
        }
        if (writes && (c32 & 0x200) == 0)
        {
            sdmask(0x1E, 0x200, 0);
            if (blocks > 0) { for (i = 0; i < 128; i++) { w32(0x0400490C, r32(data)); data += 4; } blocks--; wait = 0; }
            sdmask(0x100, 0x1000, 0);
        }
        if (s1 & 0x807F) { sderror = 4; break; }
        if ((s1 & 0x4000) == 0 && (sdr(0x1C) & need) == need) break;
        wait++;
        if (wait > 400000) { sderror = 4; break; }  // the card doesn't answer anymore
    }
    int s0 = sdr(0x1C);
    if (s0 & 1) sderror |= 1;
    sdw(0x1C, 0); sdw(0x1E, 0);
    if (cmd & 0x10000) sdanswer = r32(SDIO + 0x0C);
}

// Wakes the card up the way every SD card wants it.
int sdstart()
{
    int n;
    if (extras(18) == 0) return 0;
    sdbig = 0; sdaddress = 0; sdclock = 0x80; sdwide = 0;
    sdmask(0x100, 0x1800, 0x402);
    sdw(0xD8, (sdr(0xD8) & 0xFFDD) | 2);
    sdmask(0xD8, 0x20, 0);
    w16(SDIO + 0x104, 512);
    w16(SDIO + 0x108, 1);
    sdmask(0xE0, 1, 0);
    sdmask(0xE0, 0, 1);
    sdmask(0x20, 0, 0x031D);
    sdmask(0x22, 0, 0x837F);
    sdmask(0xFC, 0, 0xDB);
    sdmask(0xFE, 0, 0xDB);
    sdmask(0x02, 3, 0);
    sdw(0x24, 0x20);
    sdw(0x28, 0x40EE);
    sdmask(0x02, 3, 0);
    sdw(0x26, 512);
    sdw(0x08, 0);
    sdtarget();
    chipwait(6000);
    sdcommand(0, 0, 0, 0);
    sdcommand(0x10408, 0x1AA, 0, 0);
    int newer = (sderror & 1) << 30;
    n = 0;
    while (1)
    {
        sdcommand(0x10437, 0, 0, 0);
        sdcommand(0x10769, 0x00FF8000 | newer, 0, 0);
        if ((sderror & 1) && sdanswer < 0) break;   // its highest bit: the card is ready
        n++;
        if (n > 3000) return 0;
        chipwait(2000);
    }
    sdbig = newer && (sdanswer & 0x40000000);
    sdcommand(0x10602, 0, 0, 0);
    if (sderror & 4) return 0;
    sdcommand(0x10403, 0, 0, 0);
    if (sderror & 4) return 0;
    sdaddress = sdanswer & 0xFFFF0000;
    sdcommand(0x10609, sdaddress, 0, 0);
    if (sderror & 4) return 0;
    sdclock = 1;
    sdtarget();
    sdcommand(0x10507, sdaddress, 0, 0);
    if (sderror & 4) return 0;
    sdcommand(0x10437, sdaddress, 0, 0);
    sdcommand(0x1076A, 0, 0, 0);
    if (sderror & 4) return 0;
    sdcommand(0x10437, sdaddress, 0, 0);
    sdwide = 1;
    sdcommand(0x10446, 2, 0, 0);
    if (sderror & 4) return 0;
    sdcommand(0x1040D, sdaddress, 0, 0);
    if (sderror & 4) return 0;
    sdcommand(0x10410, 512, 0, 0);
    if (sderror & 4) return 0;
    sdclock |= 0x200;
    return 1;
}

// n blocks of 512 bytes, from or to main memory.
int sdblocks(int writing, int block, int n, int data)
{
    if (sdbig == 0) block = block << 9;
    sdtarget();
    sdw(0x08, 0x100);
    sdw(0x108, n);
    sdw(0x104, 0x200);
    sdw(0x0A, n);
    sdcommand(writing ? 0x52C19 : 0x33C12, block, data, n);
    return (sderror & 4) == 0;
}

// ---------------------------------------------------------------- the ARM9's questions

int batterypart(int k)
{
    if (extras(22))
    {
        int b = powerask(0x20);
        if (b < 0) return -1;
        if (k == 1) return (b >> 7) & 1;
        return (b & 15) * 100 / 15;
    }
    if (k == 1) return (powerget(4) & 0x48) == 0x48;
    return powerget(1) & 1 ? 10 : 100;
}

int consolepart(int k)
{
    if (k == 0 || k == 1) return batterypart(k);
    if (k == 2) { int v = extras(22) ? powerask(0x40) : -1; return v < 0 ? -1 : v * 100 / 31; }
    if (k == 3) { readflash(0x1D, &user, 2); return isdsi() ? 0x57 : r8(&user); }
    if (k == 4) return (r16(0x04000136) >> 7) & 1;
    if (k == 5) { readflash(0x36, SH + 170 * 4, 6); return 1; }
    if (k == 6) { int i; for (i = 0; i < 0x70; i += 2) w16(SH + 180 * 4 + i, r16(USER + i)); return 1; }
    return 0;
}

void answer()
{
    int op = SH[ASK];
    if (op == 0) return;
    int a = SH[161]; int b = SH[162]; int c = SH[163];
    int r = 0;
    if (op == 1) r = sdstart();
    if (op == 2) r = sdblocks(0, a, b, c);
    if (op == 3) r = sdblocks(1, a, b, c);
    if (op == 4) r = consolepart(a);
    if (op >= 32) r = micanswer(op, a, b, c);
    SH[165] = r;
    SH[ASK] = 0;
}

// Until the screen has finished drawing: answer questions. Between looks it sleeps, and timer 0 wakes it 4000 times a second.
// It mustn't keep looking without a break: the ARM7's code is in main memory, and an ARM7 that never stops reading it leaves the
// ARM9 waiting for main memory all the time (on a real DSi that made music play far too slowly).
void rest7()
{
    // A question can turn the microphone on or off in the middle of this, and then something else says when it's done.
    while (1)
    {
        if (micon) { if (vbldone) { vbldone = 0; break; } answer(); chipwait(30); continue; }
        w32(0x04000210, 9);
        if ((r16(0x04000102) & 0x80) == 0) { w16(0x04000100, 65536 - 131); w16(0x04000102, 0xC1); }
        int f = r32(0x04000214);
        if (f & 8) w32(0x04000214, 8);
        if (f & 1) { w32(0x04000214, 1); break; }
        answer();
        if (micon == 0 && (r32(0x04000214) & 9) == 0) halt7();
    }
    ticks++;
}
