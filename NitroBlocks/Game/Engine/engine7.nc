// NitroBlocks game engine, ARM7 side: touch screen, X and Y buttons, clock and sound.

const SH = 0x023FE000;      // memory shared with the ARM9 (same layout as engine9.nc)
const MAGIC = 0x4E424C4B;
const SECOND = 100;         // how loud the second channel of a sound is: a bit less, so music and a loud sound together don't crackle
const NOTE = 96;            // and a note

int noteleft[6];
int chan[16];               // which sound each channel plays
int nextnote, nextsound, clockwait;

// ---------------------------------------------------------------- touch screen

int adcraw(int command)
{
    while (r16(0x040001C0) & 0x80) {}
    w16(0x040001C0, 0x8A01);
    spi(command);
    int hi = spi(0);
    w16(0x040001C0, 0x8201);
    int lo = spi(0);
    return ((hi & 0x7F) << 5) | (lo >> 3);
}
int adc(int command) { spibusy = 1; int v = adcraw(command); spifree(); return v; }

// Every touch screen is a little different. The console's own settings say which readings belong to which pixels: two points.
int ax1, ax2, ay1, ay2;     // readings
int px1, px2, py1, py2;     // and their pixels
byte user[232];             // both copies of the settings
const USER = 0x02FFFC80;    // where they are in memory. In a DSi's own mode they're only here; on a DS this is 0x027FFC80 too

void readflash(int from, int to, int n)
{
    int i;
    spibusy = 1;
    while (r16(0x040001C0) & 0x80) {}
    w16(0x040001C0, 0x8900);
    spi(3); spi(from >> 16); spi(from >> 8 & 255); spi(from & 255);
    for (i = 0; i < n - 1; i++) w8(to + i, spi(0));
    w16(0x040001C0, 0x8100);
    w8(to + n - 1, spi(0));
    spifree();
}

// Are these settings whole? They end with a checksum.
int whole(int u)
{
    int c = 0xFFFF;
    int i; int k;
    for (i = 0; i < 0x70; i++)
    {
        c = c ^ r8(u + i);
        for (k = 0; k < 8; k++) c = c & 1 ? c >> 1 ^ 0xA001 : c >> 1;
    }
    return c == r16(u + 0x72);
}

// Two points that make sense? A pixel is about 14 steps wide and 19 high.
int sensible(int a1, int a2, int s1, int s2)
{
    int a = a2 - a1;
    int s = s2 - s1;
    if (s < 0) { a = -a; s = -s; }
    return s >= 16 && a1 < 4096 && a2 < 4096 && a > s * 6 && a < s * 40;
}

int takepoints(int u)
{
    if (sensible(r16(u + 0x58), r16(u + 0x5E), r8(u + 0x5C), r8(u + 0x62)) == 0) return 0;
    if (sensible(r16(u + 0x5A), r16(u + 0x60), r8(u + 0x5D), r8(u + 0x63)) == 0) return 0;
    ax1 = r16(u + 0x58); ax2 = r16(u + 0x5E); px1 = r8(u + 0x5C); px2 = r8(u + 0x62);
    ay1 = r16(u + 0x5A); ay2 = r16(u + 0x60); py1 = r8(u + 0x5D); py2 = r8(u + 0x63);
    return 1;
}

void readuser()
{
    int i;
    // How most touch screens are, if there's nothing better.
    ax1 = 735; ax2 = 3387; px1 = 32; px2 = 224;
    ay1 = 812; ay2 = 3303; py1 = 32; py2 = 160;
    // Not every menu puts the settings into memory, so they're read from where the console keeps them, twice. The newer ones count.
    int a = &user;
    int b = a + 116;
    readflash(0x20, a, 2);
    int at = r16(a) * 8;
    readflash(at, a, 116);
    readflash(at + 256, b, 116);
    int okb = whole(b);
    if (whole(a) == 0) { if (okb) a = b; else a = 0; }
    else if (okb && ((r16(a + 0x70) + 1) & 0x7F) == (r16(b + 0x70) & 0x7F)) a = b;
    if (a)
    {
        // For the ARM9 too: the player's name is in there.
        for (i = 0; i < 0x70; i += 2) w16(USER + i, r16(a + i));
        if (takepoints(a)) return;
    }
    if (takepoints(USER) == 0) takepoints(0x027FFC80);
}

// Rounded to the closest pixel.
int calibrate(int v, int a1, int a2, int s1, int s2)
{
    int n = (v - a1) * (s2 - s1) * 2 / (a2 - a1) + s1 * 2 + 1;
    return n < 0 ? 0 : n >> 1;
}

// On a real DSi XL the screen's own signal gets into the touch readings: about 5 pixels too far left in one picture and
// 5 too far right in the next. So what counts is always the middle of two pictures. And while the stylus is being lifted there
// can be one reading from somewhere else entirely, so a big jump only counts when the next picture agrees.
int touches;                // 0: not touched, 1: one reading that the game doesn't know yet, 2: touched
int lastx, lasty;
int jumpx, jumpy, jumped;

void telltouch(int x, int y)
{
    x = calibrate(x, ax1, ax2, px1, px2);
    y = calibrate(y, ay1, ay2, py1, py2);
    SH[2] = x < 0 ? 0 : x > 255 ? 255 : x;
    SH[3] = y < 0 ? 0 : y > 191 ? 191 : y;
    SH[1] = 1;
}

int far(int a, int b, int most) { return a - b > most || b - a > most; }

void readtouch()
{
    int k = r16(0x04000136);
    SH[4] = ~k & 3;
    if (k & 0x40)
    {
        // A tap that was over after one picture still is one.
        if (touches == 1) telltouch(lastx, lasty); else SH[1] = 0;
        touches = 0;
        jumped = 0;
        return;
    }
    adc(0xD0);
    int x = (adc(0xD0) + adc(0xD0)) >> 1;
    int y = (adc(0x90) + adc(0x90)) >> 1;
    if (r16(0x04000136) & 0x40) return; // lifted while reading
    if (touches == 0) { touches = 1; lastx = x; lasty = y; return; }
    if (far(x, lastx, 500) || far(y, lasty, 680))
    {
        // About 36 pixels since the last picture.
        int first = jumped == 0;
        int ox = jumpx; int oy = jumpy;
        jumped = 1; jumpx = x; jumpy = y;
        if (first) return;
        lastx = ox; lasty = oy;
    }
    else jumped = 0;
    telltouch((x + lastx + 1) >> 1, (y + lasty + 1) >> 1);
    touches = 2;
    lastx = x; lasty = y;
}

// ---------------------------------------------------------------- clock

void pause(int n) { while (n > 0) n--; }
void clk(int v) { w8(0x04000138, v); pause(12); }
int bcd(int v) { return (v >> 4) * 10 + (v & 15); }

int clockbyte()
{
    int i;
    int v = 0;
    for (i = 0; i < 8; i++)
    {
        clk(0x64);
        clk(0x66);
        v |= (r8(0x04000138) & 1) << i;
    }
    return v;
}

void readclock()
{
    int i;
    clk(0x72);
    clk(0x76);
    for (i = 7; i >= 0; i--)
    {
        int b = (0x65 >> i) & 1;
        clk(0x74 | b);
        clk(0x76 | b);
    }
    SH[10] = 2000 + bcd(clockbyte());
    SH[9] = bcd(clockbyte());
    SH[8] = bcd(clockbyte());
    SH[11] = clockbyte() & 7;
    SH[5] = bcd(clockbyte() & 0x3F);
    SH[6] = bcd(clockbyte() & 0x7F);
    SH[7] = bcd(clockbyte() & 0x7F);
    clk(0x72);
}

// ---------------------------------------------------------------- sound

// One channel in the middle only reaches half of what the speakers can do. So every sound gets a second channel that plays
// the same thing, when there's one free: that's how the games in shops get loud too.
int partner[16];            // the channel that plays the same sound, or -1

void silence(int c)
{
    w32(0x04000400 + c * 16, 0);
    if (partner[c] >= 0)
    {
        w32(0x04000400 + partner[c] * 16, 0);
        chan[partner[c]] = 0;
        partner[partner[c]] = -1;
    }
    partner[c] = -1;
}

int playing(int c) { return (r32(0x04000400 + c * 16) & 0x80000000) != 0; }

// Channels 0-7 and 14-15 are for sounds, 8-13 for notes.
int freechannel(int not)
{
    int i;
    for (i = 0; i < 8; i++) if (i != not && playing(i) == 0) return i;
    for (i = 14; i < 16; i++) if (i != not && playing(i) == 0) return i;
    return -1;
}

void channel(int c, int id, int data, int words, int timer)
{
    int r = 0x04000400 + c * 16;
    chan[c] = id;
    w32(r, 0);
    w32(r + 4, data);
    w16(r + 8, timer);
    w16(r + 10, 1);
    w32(r + 12, words - 1);
}

// info: bits 0-15 timer, bit 16 loop, bits 17+ sound number
void playsample(int data, int words, int info, int kind)
{
    int loop = (info >> 16) & 1;
    int id = info >>> 17;
    int i;
    // Looping music plays only once at a time.
    if (loop) for (i = 0; i < 16; i++) if (chan[i] == id) silence(i);
    // What ended by itself has no partner anymore.
    for (i = 0; i < 16; i++) if (partner[i] >= 0 && playing(i) == 0 && playing(partner[i]) == 0) { partner[partner[i]] = -1; partner[i] = -1; }
    int c = freechannel(-1);
    // All of them are busy: a second channel of another sound, or else the oldest sound.
    for (i = 15; i >= 0 && c < 0; i--) if (partner[i] >= 0 && partner[i] < i) { c = i; partner[partner[c]] = -1; partner[c] = -1; }
    if (c < 0) { c = nextsound & 7; nextsound++; silence(c); }
    int two = freechannel(c);
    channel(c, id, data, words, info);
    partner[c] = two;
    if (two >= 0) { channel(two, id, data, words, info); partner[two] = c; }
    int how = (loop ? 0x88000000 : 0x90000000) | kind | (64 << 16);
    w32(0x04000400 + c * 16, how | 127);
    if (two >= 0) w32(0x04000400 + two * 16, how | SECOND);
}

void command(int op, int a, int b, int c)
{
    int i;
    if (op == 1) playsample(a, b, c, 0x40000000);
    if (op == 6) playsample(a, b, c, 0);
    if (op == 2)
    {
        for (i = 0; i < 16; i++) { w32(0x04000400 + i * 16, 0); partner[i] = -1; }
        for (i = 0; i < 6; i++) noteleft[i] = 0;
    }
    if (op == 3)
    {
        i = nextnote % 6;
        nextnote++;
        int r = 0x04000480 + i * 16;
        w32(r, 0);
        w16(r + 8, a);
        w32(r, 0xE3400000 | NOTE);
        noteleft[i] = b;
    }
    if (op == 4) w16(0x04000500, 0x8000 | a);
    if (op == 5) for (i = 0; i < 16; i++) if (chan[i] == a) silence(i);
    // Music from a file: a ring of 16-bit sound that the ARM9 keeps filling, played over and over on the last two channels.
    if (op == 7)
    {
        for (i = 14; i < 16; i++)
        {
            int r = 0x04000400 + i * 16;
            silence(i);
            chan[i] = 3000;
            w32(r + 4, a);
            w16(r + 8, c);
            w16(r + 10, 0);
            w32(r + 12, b);
        }
        w32(0x04000400 + 15 * 16, 0xA8400000 | 127);
        w32(0x04000400 + 14 * 16, 0xA8400000 | SECOND);
    }
}

// Notes end by themselves, with a short fade.
void notes()
{
    int i;
    for (i = 0; i < 6; i++)
        if (noteleft[i])
        {
            noteleft[i] -= 1;
            int r = 0x04000480 + i * 16;
            if (noteleft[i] == 0) w32(r, 0);
            else if (noteleft[i] < 8) w8(r, noteleft[i] * (NOTE / 8));
        }
}

void main()
{
    speakers();
    screenwait();
    int i;
    for (i = 0; i < 16; i++) partner[i] = -1;
    readuser();
    while (SH[0] != MAGIC) waitvblank();
    while (1)
    {
        rest7();
        readtouch();
        if (clockwait == 0) { readclock(); clockwait = 30; }
        clockwait--;
        while (SH[17] != SH[16])
        {
            int e = SH + (32 + (SH[17] & 31) * 4) * 4;
            command(e[0], e[1], e[2], e[3]);
            SH[17] += 1;
        }
        notes();
        net7();
    }
}
