// NitroBlocks game engine: the keyboard on the touch screen, for the "ask and wait" block.

const KBLONG = 60;          // letters at most
const KBTOP = 8;            // the first row of keys, in letters of 8 pixels
int kbon, kbpage, kbheld, kbcount, kbwho;
byte kbask[64];
byte answer[64];
byte kbtext[64];

// Every key is 3 letters wide and 3 high. Pages: small letters, capitals, signs.
int kbrow(int row)
{
    if (kbpage == 2) return row == 0 ? "1234567890" : row == 1 ? "!?@#$%&*()" : row == 2 ? ":;'+-=/_~^" : "<>[]{}|,.\"";
    if (kbpage == 1) return row == 0 ? "1234567890" : row == 1 ? "QWERTYUIOP" : row == 2 ? "ASDFGHJKL'" : "ZXCVBNM,.-";
    return row == 0 ? "1234567890" : row == 1 ? "qwertyuiop" : row == 2 ? "asdfghjkl'" : "zxcvbnm,.-";
}

// The last row: where every wide key starts.
int kbwide(int k) { return k == 0 ? 0 : k == 1 ? 5 : k == 2 ? 10 : k == 3 ? 20 : k == 4 ? 25 : 30; }
int kbname(int k) { return k == 0 ? (kbpage == 1 ? "abc" : "ABC") : k == 1 ? (kbpage == 2 ? "abc" : "#+=") : k == 2 ? "space" : k == 3 ? "del" : "OK"; }

void ask()
{
    int p = tpop();
    int i;
    for (i = 0; i < 64; i++) { kbask[i] = i < 63 ? r8(p) : 0; if (r8(p)) p++; }
    while (kbon) yield();
    kbon = 1; kbpage = 0; kbheld = 0; kbcount = 0; kbtext[0] = 0;
    kbwho = cur;
    while (kbon) yield();
}

void kbput(int c) { if (kbcount < KBLONG) { kbtext[kbcount] = c; kbcount++; kbtext[kbcount] = 0; } }
void kbdel() { if (kbcount) { kbcount--; kbtext[kbcount] = 0; } }
void kbdone() { int i; for (i = 0; i < 64; i++) answer[i] = kbtext[i]; kbon = 0; }

// The key at a place on the screen: 1-40 the small ones, 41-45 the wide ones.
int kbunder(int x, int y)
{
    int row = ((y >> 3) - KBTOP) / 3;
    int col = (x >> 3) - 1;
    if ((y >> 3) < KBTOP || row > 4 || col < 0 || col >= 30) return 0;
    if (row < 4) return row * 10 + col / 3 + 1;
    int k = 0;
    while (col >= kbwide(k + 1)) k++;
    return 41 + k;
}

int kbheldfor;
// Runs instead of the game's own touch and button events while the keyboard is there.
int typing()
{
    if (kbon == 0) return 0;
    if (kbwho[TON] == 0) { kbon = 0; return 0; }
    int down = keys & ~oldkeys;
    if (tdown)
    {
        if (oldtdown == 0)
        {
            kbheld = kbunder(tx, ty);
            kbheldfor = 0;
            if (kbheld >= 1 && kbheld <= 40) kbput(r8(kbrow((kbheld - 1) / 10) + (kbheld - 1) % 10));
            if (kbheld == 41) kbpage = kbpage == 1 ? 0 : 1;
            if (kbheld == 42) kbpage = kbpage == 2 ? 0 : 2;
            if (kbheld == 43) kbput(' ');
            if (kbheld == 44) kbdel();
            // A capital is mostly wanted once.
            if (kbpage == 1 && kbheld > 10 && kbheld <= 40 && kbcount == 1) kbpage = 0;
        }
        kbheldfor++;
        if (kbheld == 44 && kbheldfor > 20 && kbheldfor % 3 == 0) kbdel();
    }
    else if (oldtdown)
    {
        if (kbheld == 45) kbdone();
        kbheld = 0;
    }
    if (down & 2) kbdel();
    if (down & 8) kbdone();
    return 1;
}

void kbbox(int col, int row, int w, int c, int lit)
{
    int x; int y;
    int pal = lit ? PAL_VALUE : PAL_BUBBLE;
    for (y = 0; y < 2; y++) for (x = 0; x < w; x++) put(1, col + x, row + y, 96 | pal);
    if (c) put(1, col + (w >> 1), row, (c + 64) | pal);
}

void kbdraw()
{
    if (kbon == 0) return;
    int i; int k;
    // A quiet background, with the question and what was typed so far.
    for (i = 0; i < 768; i++) smap[768 + i] = 96 | PAL_LABEL;
    for (i = 0; i < 60 && kbask[i]; i++) put(1, 1 + i % 30, 1 + i / 30, (kbask[i] + 64) | PAL_LABEL);
    for (i = 0; i < 64; i++) smap[768 + 4 * 32 + i] = 96 | PAL_BUBBLE;
    for (i = 0; i < kbcount; i++) put(1, 1 + i % 30, 4 + i / 30, (kbtext[i] + 64) | PAL_BUBBLE);
    if ((vbl & 32) == 0 && kbcount < KBLONG) put(1, 1 + i % 30, 4 + i / 30, ('_' + 64) | PAL_BUBBLE);
    for (i = 0; i < 40; i++) kbbox(1 + i % 10 * 3, KBTOP + i / 10 * 3, 3, 0, kbheld == i + 1);
    for (i = 0; i < 40; i++)
    {
        put(1, 2 + i % 10 * 3, KBTOP + i / 10 * 3, (r8(kbrow(i / 10) + i % 10) + 64) | (kbheld == i + 1 ? PAL_VALUE : PAL_BUBBLE));
        // A gap between the keys.
        for (k = 0; k < 2; k++) put(1, 3 + i % 10 * 3, KBTOP + i / 10 * 3 + k, 96 | PAL_LABEL);
    }
    for (i = 0; i < 5; i++)
    {
        int col = 1 + kbwide(i);
        int w = kbwide(i + 1) - kbwide(i) - 1;
        kbbox(col, KBTOP + 12, w, 0, kbheld == 41 + i);
        int s = kbname(i);
        int n = tsize(s);
        for (k = 0; k < n; k++) put(1, col + ((w - n) >> 1) + k, KBTOP + 12, (r8(s + k) + 64) | (kbheld == 41 + i ? PAL_VALUE : PAL_BUBBLE));
    }
}

void beginkeys() { kbon = 0; answer[0] = 0; }
