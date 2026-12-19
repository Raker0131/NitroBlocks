// The DS's wireless chip, ARM7 side: sends and receives one kind of small packet. Only in games with Multiplayer blocks.
// Written after the hardware documentation in GBATEK. Everything looks at flags by itself: no interrupts are used.
// Packets go to everyone nearby at once ("broadcast"), so nothing here knows who the players are. enginenet.nc does.

const WP = 0x04808000;      // the chip's ports
const WM = 0x04804000;      // its own memory: 0x0000 the packet to send, 0x0C00 to 0x1F60 a ring of received ones
const RXFROM = 0x600;       // the ring, in halfwords
const RXTO = 0xFB0;
const NTX = 0x023FE400;     // shared with the ARM9: the packet to send, and 8 received ones
const NRX = 0x023FE540;
const NBUF = 320;
const NMAGIC = 0x504D424E;  // "NBMP"
const CHANNEL = 7;
// Words in SH: 18 wanted, 19 state (1 starting, 2 works, -1 no wireless), 20/21 packets to send/sent, 22/23 received/read, 24-25 the DS's address

byte fw[512];               // the console's own radio settings
int radio;                  // 0 off, then a step for every frame, 100 = works
int rf9, stuck;

int fw16(int i) { return fw[i] | fw[i + 1] << 8; }

void readsettings()
{
    int i;
    while (r16(0x040001C0) & 0x80) {}
    w16(0x040001C0, 0x8900);
    spi(3); spi(0); spi(0); spi(0);
    for (i = 0; i < 511; i++) fw[i] = spi(0);
    w16(0x040001C0, 0x8100);
    fw[511] = spi(0);
}

void ready(int port)
{
    int n = 0;
    pause(20);
    while ((r16(WP + port) & 1) && n < 20000) n++;
}

void bbput(int i, int v) { ready(0x15E); w16(WP + 0x15A, v); w16(WP + 0x158, 0x5000 | i); ready(0x15E); }
int bbget(int i) { ready(0x15E); w16(WP + 0x158, 0x6000 | i); ready(0x15E); return r16(WP + 0x15C) & 0xFF; }
void rfput(int high, int low) { ready(0x180); w16(WP + 0x17E, low); w16(WP + 0x17C, high); ready(0x180); }

// The first DS has another radio than the DS Lite, DSi and 3DS.
int oldradio() { return fw[0x40] != 3; }

void rfold(int at)
{
    int v = fw16(at) | fw[at + 2] << 16;
    if ((v >>> 18) == 9) rf9 = v;
    rfput(v >>> 16, v & 0xFFFF);
}

void tune(int ch)
{
    int i; int n; int at;
    if (oldradio())
    {
        rfold(0xF2 + (ch - 1) * 6);
        rfold(0xF5 + (ch - 1) * 6);
        pause(30000);
        if ((rf9 & 0x10000) == 0) bbput(0x1E, fw[0x146 + ch - 1]);
        else if ((rf9 & 0x8000) == 0)
        {
            rf9 = (rf9 & ~0x7C00) | (fw[0x154 + ch - 1] & 31) << 10;
            rfput(rf9 >>> 16, rf9 & 0xFFFF);
        }
        return;
    }
    at = 0xCE + fw[0x42];
    n = fw[at];
    at++;
    for (i = 0; i < n && at < 480; i++) { bbput(fw[at], fw[at + ch]); at += 15; }
    n = fw[0x43];
    for (i = 0; i < n && at < 480; i++) { rfput(5, fw[at] << 8 | fw[at + ch]); at += 15; }
}

void radioports()
{
    int i;
    // the packet machine
    w16(WP + 0x004, 0); w16(WP + 0x008, 0); w16(WP + 0x00A, 0); w16(WP + 0x012, 0); w16(WP + 0x010, 0xFFFF);
    w16(WP + 0x254, 0); w16(WP + 0x0B4, 0xFFFF); w16(WP + 0x080, 0); w16(WP + 0x02A, 0); w16(WP + 0x028, 0);
    w16(WP + 0x0E8, 0); w16(WP + 0x0EA, 0); w16(WP + 0x0EE, 1); w16(WP + 0x0EC, 0x3F03); w16(WP + 0x1A2, 1);
    w16(WP + 0x1A0, 0); w16(WP + 0x110, 0x0800); w16(WP + 0x0BC, 1); w16(WP + 0x0D4, 3); w16(WP + 0x0D8, 4);
    w16(WP + 0x0DA, 0x0602); w16(WP + 0x076, 0);
    // what this console was set to in the factory
    w16(WP + 0x146, fw16(0x44)); w16(WP + 0x148, fw16(0x46)); w16(WP + 0x14A, fw16(0x48)); w16(WP + 0x14C, fw16(0x4A));
    w16(WP + 0x120, fw16(0x4C)); w16(WP + 0x122, fw16(0x4E)); w16(WP + 0x154, fw16(0x50)); w16(WP + 0x144, fw16(0x52));
    w16(WP + 0x130, fw16(0x54)); w16(WP + 0x132, fw16(0x56)); w16(WP + 0x140, fw16(0x58) + 0x0202 - 0x6161); /* timing for 2 Mbit/s */ w16(WP + 0x142, fw16(0x5A));
    w16(WP + 0x038, fw16(0x5C)); w16(WP + 0x124, fw16(0x5E)); w16(WP + 0x128, fw16(0x60)); w16(WP + 0x150, fw16(0x62));
    // the radio
    w16(WP + 0x184, (fw[0x41] + 0x80) & 0x17F);
    for (i = 0; i < fw[0x42]; i++) if (oldradio()) rfold(0xCE + i * 3); else rfput(5, i << 8 | fw[0xCE + i]);
    w16(WP + 0x160, 0x100);
    for (i = 0; i < 0x69; i++) bbput(i, fw[0x64 + i]);
    for (i = 0; i < 3; i++) w16(WP + 0x018 + i * 2, fw16(0x36 + i * 2));
    w16(WP + 0x02C, 0x0707);
    tune(CHANNEL);
    w16(WP + 0x006, 2);
    bbput(0x13, 0);
    bbput(0x35, 0x1F);
    // sending and receiving
    w16(WP + 0x032, 0x8000); w16(WP + 0x134, 0xFFFF); w16(WP + 0x028, 0); w16(WP + 0x02A, 0); w16(WP + 0x0E8, 1);
    w16(WP + 0x038, 0);
    w16(WP + 0x020, 0x4E02); w16(WP + 0x022, 0x4C42); w16(WP + 0x024, 0x004B);
    w16(WP + 0x0AE, 0x000D);
    w16(WP + 0x030, 0x8000);
    w16(WP + 0x050, 0x4C00); w16(WP + 0x052, 0x5F60); w16(WP + 0x056, RXFROM); w16(WP + 0x05A, RXFROM); w16(WP + 0x062, 0x5F5E);
    w16(WP + 0x030, 0x8001);
    w16(WP + 0x030, 0x8000);
    w16(WP + 0x010, 0xFFFF); w16(WP + 0x1AE, 0x1FFF); w16(WP + 0x1AA, 0);
    // Let every packet in; netpoll looks whether it's one of ours.
    w16(WP + 0x0D0, 0x0EFF); w16(WP + 0x0E0, 8);
    w16(WP + 0x004, 1);
    w16(WP + 0x0EA, 1); w16(WP + 0x048, 0);
    w16(WP + 0x0AE, 2);
    w16(WP + 0x03C, r16(WP + 0x03C) | 2);
    w16(WP + 0x0AC, 0xFFFF);
}

void radiooff()
{
    if (radio > 1)
    {
        w16(WP + 0x030, 0);
        w16(WP + 0x0B4, 0xFFFF);
        w16(WP + 0x004, 0);
        w16(WP + 0x168, 0x800D);
        w16(WP + 0x036, 1);
    }
    w16(0x04000304, r16(0x04000304) & ~2);
    radio = 0;
    SH[19] = 0;
}

void radiostep()
{
    int i;
    radio++;
    if (radio == 1)
    {
        SH[19] = 1;
        stuck = 0;
        w16(0x04000304, r16(0x04000304) | 2);
        pause(100);
        w16(0x04000206, 0x30);
        // A DSi has two wireless chips. This picks the one that works like a DS's.
        if (isdsi()) w16(0x04004C04, r16(0x04004C04) | 0x100);
        readsettings();
        SH[24] = fw16(0x36) | fw16(0x38) << 16;
        SH[25] = fw16(0x3A);
    }
    if (radio == 2)
    {
        if (fw[0x41] == 0xFF || fw[0x42] == 0 || fw[0x42] > 64) { SH[19] = -1; w16(0x04000304, r16(0x04000304) & ~2); radio = -1; return; }
        w16(WP + 0x012, 0);
        w16(WP + 0x036, 0);
    }
    if (radio == 4)
    {
        w16(WP + 0x168, 0);
        if (oldradio())
        {
            i = bbget(1);
            bbput(1, i & 0x7F);
            bbput(1, i);
        }
    }
    if (radio == 8) { radioports(); radio = 100; SH[19] = 2; SH[21] = SH[20]; }
}

// ---------------------------------------------------------------- packets

void netsendone()
{
    int i;
    if (r16(WP + 0x0B6) & 8)
    {
        // The last one is still waiting for a quiet moment.
        stuck++;
        if (stuck < 20) return;
        w16(WP + 0x0B4, 8);
    }
    stuck = 0;
    // So two DSes that draw at the same moment don't always talk at the same moment.
    int until = 192 + (r16(WP + 0x044) & 15);
    while (r16(0x04000006) >= 192 && r16(0x04000006) < until) {}
    for (i = 0; i < 18; i++) w16(WM + i * 2, 0);
    w16(WM + 8, 0x14);                      // 2 Mbit/s
    w16(WM + 10, 24 + NBUF + 4);
    w16(WM + 12, 0x0008);                   // a data packet, from one DS to others
    for (i = 0; i < 3; i++)
    {
        w16(WM + 16 + i * 2, 0xFFFF);
        w16(WM + 22 + i * 2, fw16(0x36 + i * 2));
    }
    w16(WM + 28, 0x4E02); w16(WM + 30, 0x4C42); w16(WM + 32, 0x004B);
    for (i = 0; i < NBUF; i += 2) w16(WM + 36 + i, r16(NTX + i));
    w16(WP + 0x0A8, 0x8000);
    w16(WP + 0x0AE, 0x000D);
    SH[21] = SH[20];
}

// A halfword of the packet that starts at p in the ring.
int ringat(int p, int i)
{
    p += i;
    if (p >= RXTO) p -= RXTO - RXFROM;
    return r16(WM + p * 2);
}

void netpoll()
{
    int n; int i;
    for (n = 0; n < 40; n++)
    {
        int p = r16(WP + 0x05A);
        if (p == r16(WP + 0x054)) return;
        int bytes = ringat(p, 4);
        if (p < RXFROM || p >= RXTO || bytes < 10 || bytes > 2400)
        {
            w16(WP + 0x05A, r16(WP + 0x054)); // lost track: forget what's there
            return;
        }
        if (bytes >= 24 + NBUF && (ringat(p, 18) | ringat(p, 19) << 16) == NMAGIC && SH[22] - SH[23] < 8)
        {
            int to = NRX + (SH[22] & 7) * NBUF;
            for (i = 0; i < NBUF; i += 2) w16(to + i, ringat(p, 18 + (i >> 1)));
            SH[22] += 1;
        }
        p += ((12 + bytes + 3) >> 2) << 1;
        if (p >= RXTO) p -= RXTO - RXFROM;
        w16(WP + 0x05A, p);
    }
}

void net7()
{
    if (SH[18] == 0) { if (radio) radiooff(); return; }
    if (radio < 0) return;
    if (radio < 100) { radiostep(); return; }
    netpoll();
    if (SH[20] != SH[21]) netsendone();
}
