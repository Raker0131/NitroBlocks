// Switches the speakers on, and gets ready for waitvblank. Shared by every game and by the sound test.

// waitvblank looks at the screen's interrupt flag by itself, so interrupts stay off: no handler is needed, and nothing
// a menu left switched on can get in the way.
void screenwait()
{
    w32(0x04000208, 0);
    w16(0x04000004, 8);
    w32(0x04000210, 1);
    w32(0x04000214, -1);
}

// While somebody uses the serial bus, the microphone (mic7.nc) has to wait for its turn.
int spibusy, miclate;
void spifree() { spibusy = 0; if (miclate) latemic(); }

int spi(int v)
{
    w16(0x040001C2, v);
    while (r16(0x040001C0) & 0x80) {}
    return r16(0x040001C2) & 0xFF;
}

// Two bytes to or from a chip on the serial bus: first what (a register), then the value.
int spi2(int control, int what, int v)
{
    spibusy = 1;
    while (r16(0x040001C0) & 0x80) {}
    w16(0x040001C0, control | 0x8800);
    spi(what);
    w16(0x040001C0, control | 0x8000);
    v = spi(v);
    int i;
    for (i = 0; i < 20; i++) {}
    spifree();
    return v;
}

// The power chip: its first register has the amplifier's switch, and some menus leave it off or muted.
int powerget(int reg) { return spi2(0x002, 0x80 | reg, 0); }
void powerset(int reg, int v) { spi2(0x002, reg, v); }

// ---------------------------------------------------------------- DSi only: the sound and touch chip

// A DSi's chip has two ways of working. DS games need the old one, but when a game is started from a menu on an
// SD card the chip can still be in the DSi's own way. Then there's no DS sound, and the touch screen works differently.

int cbank;

int isdsi() { return r16(0x04004700) != 0 || (r8(0x04004000) & 3) == 1; }

void cput(int reg, int v) { spi2(0x201, reg << 1, v); }
int cget(int reg) { return spi2(0x201, reg << 1 | 1, 0); }

void cpage(int bank)
{
    if (bank == cbank) return;
    cput(cbank == 0xFF ? 0x7F : 0, bank);
    cbank = bank;
}

void cset(int bank, int reg, int v) { cpage(bank); cput(reg, v); }

void codecds()
{
    cbank = 0x63;                           // not known yet
    cset(1, 0x26, 0xA7); cset(1, 0x27, 0xA7);
    cset(1, 0x2E, 0x03);
    cset(3, 0x03, 0x00);
    cset(1, 0x21, 0x20);
    cset(1, 0x22, 0xF0); cset(1, 0x22, 0x70);
    cset(0, 0x52, 0x80); cset(0, 0x51, 0x00);
    cpage(3);
    cput(0x02, cget(0x02) | 0x80);
    cset(0xFF, 0x05, 0x00);                 // from here on it's a DS touch chip
}

// ---------------------------------------------------------------- everything

void mixer()
{
    w16(0x04000304, 1);
    w16(0x04000504, 0x200);
    w16(0x04000500, 0x807F);
    // Only a DSi has this one: play DS sound at full strength.
    if (isdsi()) w16(0x04004700, (r16(0x04004700) & 0x2000) | 0x8008);
}

void amplifier() { powerset(0, (powerget(0) & 0x3C) | 1); }

void speakers()
{
    if (isdsi()) codecds();
    amplifier();
    mixer();
}
