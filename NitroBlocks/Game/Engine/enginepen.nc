// NitroBlocks game engine: the pen. It draws on a picture of its own between the backdrop and the sprites (layer 2, 256 colors).
// The colors use the 47 places the text layer leaves free in the last four rows of the palette, and 80 that backdrops do without in games with a pen.
// In 3D games the top screen has no memory left for this, so the pen only works on the bottom screen there.

const PENPIC = 0x06014000; const PENMAX = 127;
int pencolors[254];
int pencount[2];
int pennew;         // the palette has to be filled again
int pensmap[512];   // for stamps: costume color -> pen color + 1

void startpen(int s)
{
    int io = 0x04000000 + s * 0x1000;
    if (s == 0 && USE3D) return;
    dmaclear(PENPIC + s * 0x200000, 49152);
    w16(io + 12, 0x45C2);
    w16(io + 0x20, 0x100); w16(io + 0x22, 0); w16(io + 0x24, 0); w16(io + 0x26, 0x100);
    w32(io + 0x28, 0); w32(io + 0x2C, 0);
    w32(io, r32(io) | 0x400);
}

void penclear()
{
    int s; int i;
    for (s = 0; s < 2; s++)
    {
        if (s || !USE3D) dmaclear(PENPIC + s * 0x200000, 49152);
        pencount[s] = 0;
    }
    for (i = 0; i < 512; i++) pensmap[i] = 0;
}

void beginpen() { penclear(); }

int penplace(int k) { return k >= 47 ? 65 + k : 196 + (k / 12) * 16 + k % 12; }

// The place of a color in the palette. When all are taken, the closest one.
int pencolorat(int s, int c)
{
    int l = pencolors + s * PENMAX * 4;
    int n = pencount[s];
    int i; int best = 0; int least = 99999;
    for (i = 0; i < n; i++)
    {
        int d = l[i];
        if (d == c) return penplace(i);
        int r = (d & 31) - (c & 31);
        int g = ((d >> 5) & 31) - ((c >> 5) & 31);
        int b = ((d >> 10) & 31) - ((c >> 10) & 31);
        r = r * r * 2 + g * g * 4 + b * b;
        if (r < least) { least = r; best = i; }
    }
    if (n < PENMAX)
    {
        l[n] = c;
        pencount[s] = n + 1;
        best = n;
        w16(0x05000000 + s * 0x400 + penplace(n) * 2, c);
    }
    return penplace(best);
}

// A row of pixels from x0 up to (not with) x1. Video memory only takes two pixels at a time.
void penrow(int s, int x0, int x1, int y, int v)
{
    if (y < 0 || y >= 192) return;
    if (x0 < 0) x0 = 0;
    if (x1 > 256) x1 = 256;
    if (x0 >= x1) return;
    int a = PENPIC + s * 0x200000 + y * 256;
    int e = a + x1;
    a += x0;
    if (a & 1) { w16(a - 1, (r16(a - 1) & 255) | (v << 8)); a++; }
    while (a + 1 < e) { w16(a, v | (v << 8)); a += 2; }
    if (a < e) w16(a, (r16(a) & 0xFF00) | v);
}

int dotsize;
int dotrow[64];     // how wide every row of the round dot is
void pendot(int s, int x, int y, int size, int v)
{
    int i;
    if (size != dotsize)
    {
        dotsize = size;
        for (i = 0; i < size; i++)
        {
            int d = i * 2 - size + 1;
            int w = fsqrt((size * size - d * d) << 12) >> 12;
            if ((w ^ size) & 1) w++;
            if (size == 3 && d) w = 1;
            dotrow[i] = w > size ? size : w;
        }
    }
    x = ((x + 2048) >> 12) - (size >> 1);
    y = ((y + 2048) >> 12) - (size >> 1);
    if (x > 256 || y > 192 || x + size < 0 || y + size < 0) return;
    for (i = 0; i < size; i++)
    {
        int left = x + ((size - dotrow[i]) >> 1);
        penrow(s, left, left + dotrow[i], y + i, v);
    }
}

// Draws from where the pen was to where the sprite is now.
void penline(int o)
{
    int s = o[OSCREEN];
    int x0 = clamp(o[OPX], -1000.0, 1000.0);
    int y0 = clamp(o[OPY], -1000.0, 1000.0);
    int x1 = clamp(o[OX], -1000.0, 1000.0);
    int y1 = clamp(o[OY], -1000.0, 1000.0);
    o[OPX] = o[OX];
    o[OPY] = o[OY];
    if (s == 0 && USE3D) return;
    int v = pencolorat(s, o[OPCOLOR]);
    int size = o[OPSIZE] >> 12;
    int n = (imax(fabs(x1 - x0), fabs(y1 - y0)) + 4095) >> 12;
    int step = imax(1, size >> 2);
    n = (n + step - 1) / step;
    int i;
    for (i = 1; i < n; i++) pendot(s, 128.0 + x0 + ((x1 - x0) / n) * i, 96.0 - y0 - ((y1 - y0) / n) * i, size, v);
    pendot(s, 128.0 + x1, 96.0 - y1, size, v);
}

void penfollow(int o) { if (o[OPEN] && o[OMODEL] == 0 && (o[OX] != o[OPX] || o[OY] != o[OPY])) penline(o); }

void penframe()
{
    int i;
    if (pennew)
    {
        // The game was changed while it runs.
        pennew = 0;
        int s;
        for (s = 0; s < 2; s++) for (i = 0; i < pencount[s]; i++) w16(0x05000000 + s * 0x400 + penplace(i) * 2, pencolors[s * PENMAX + i]);
    }
    for (i = 0; i < MAXOBJ; i++) { int o = objs + i * OSTRIDE * 4; if (o[OUSED]) penfollow(o); }
}

void pendown()
{
    me[OPEN] = 1;
    me[OPX] = me[OX];
    me[OPY] = me[OY];
    if (me[OMODEL] == 0) penline(me);
}

void pensize(int n) { me[OPSIZE] = clamp(n, 1.0, 64.0); }

// The pen's color from hue, saturation and brightness (0 to 100).
void penset(int k, int v)
{
    if (k == 0) v = fmod(v, 100.0); else v = clamp(v, 0, 100.0);
    me[OPHUE + k] = v;
    int h = (me[OPHUE] * 6) / 100;
    int s = me[OPSAT] / 100;
    int l = me[OPBRIGHT] / 100;
    int part = h & 4095;
    int p = fmul(l, 4096 - s);
    int q = fmul(l, 4096 - fmul(s, part));
    int t = fmul(l, 4096 - fmul(s, 4096 - part));
    int i = (h >> 12) % 6;
    int r = p; int g = p; int b = p;
    if (i == 0) { r = l; g = t; }
    if (i == 1) { r = q; g = l; }
    if (i == 2) { g = l; b = t; }
    if (i == 3) { g = q; b = l; }
    if (i == 4) { r = t; b = l; }
    if (i == 5) { r = l; b = q; }
    me[OPCOLOR] = ((r * 31 + 2048) >> 12) | (((g * 31 + 2048) >> 12) << 5) | (((b * 31 + 2048) >> 12) << 10);
}

void pencolor(int c)
{
    me[OPCOLOR] = c;
    int r = (c & 31) * 100.0 / 31;
    int g = ((c >> 5) & 31) * 100.0 / 31;
    int b = ((c >> 10) & 31) * 100.0 / 31;
    int max = imax(r, imax(g, b));
    int d = max + imax(-r, imax(-g, -b));
    me[OPBRIGHT] = max;
    me[OPSAT] = max ? fdiv(d, max) * 100 : 0;
    if (d == 0) return;
    int h = fdiv(r - g, d) + 4.0;
    if (max == g) h = fdiv(b - r, d) + 2.0;
    if (max == r) h = fdiv(g - b, d);
    me[OPHUE] = fmod((h * 100) / 6, 100.0);
}

void penstamp()
{
    int s = me[OSCREEN];
    if (me[OMODEL] || (s == 0 && USE3D) || sprdefs[me[OSPRITE] * 2 + 1] == 0 || me[OGHOST] >= 99.0) return;
    int x; int y; int i;
    if (stampnew) { stampnew = 0; for (i = 0; i < 512; i++) pensmap[i] = 0; }
    int c = costumes + (sprdefs[me[OSPRITE] * 2] + me[OCOST]) * CW;
    int turned = me[OROT] == 0 ? me[ODIR] - 90.0 : 0;
    int flip = me[OROT] == 1 && me[ODIR] < 0;
    int cs = fcos(turned);
    int sn = fsin(turned);
    int z = fdiv(me[OSIZE], 100.0);
    // From the sprite's center to the middle of its picture.
    int mx = (flip ? c[C_CX] : -c[C_CX]) * z;
    int my = -c[C_CY] * z;
    int gx = me[OX] + fmul(mx, cs) - fmul(my, sn);
    int gy = me[OY] - fmul(mx, sn) - fmul(my, cs);
    int np = c[C_NP];
    if (np == 0) { stamppart(s, c, 128 + ((gx + 2048) >> 12), 96 - ((gy + 2048) >> 12), turned, flip, z); return; }
    // A big costume: every piece where it belongs.
    int p = pieces + c[C_P1] * PW;
    int k;
    for (k = 0; k < np; k++)
    {
        int dx = ((flip ? -p[P_DX] : p[P_DX]) << 12);
        int dy = p[P_DY] << 12;
        int qx = fmul(fmul(dx, cs) - fmul(dy, sn), z);
        int qy = fmul(fmul(dx, sn) + fmul(dy, cs), z);
        stamppart(s, p, 128 + ((gx + qx + 2048) >> 12), 96 - ((gy - qy + 2048) >> 12), turned, flip, z);
        p += PW;
    }
}

// Puts one DS sprite's picture (a costume, or a piece of a big one) into the pen layer, with its middle at cx, cy.
void stamppart(int s, int c, int cx, int cy, int turned, int flip, int z)
{
    int x; int y; int i;
    int w = c[C_W];
    int h = c[C_H];
    int data = objtiles + c[C_TILE] * 128;
    int cs = fcos(turned);
    int sn = fsin(turned);
    int far = turned == 0 ? imax(w, h) >> 1 : (w + h) >> 1;
    far = ((far * z) >> 12) + 2;
    int inv = fdiv(100.0, me[OSIZE]);
    // Rounded like the DS's own turning (to 1/256), so a stamp matches the sprite.
    cs = ((fmul(cs, inv) + 8) >> 4) << 4;
    sn = ((fmul(sn, inv) + 8) >> 4) << 4;
    int x0 = imax(0, cx - far); int x1 = cx + far;
    int y0 = imax(0, cy - far); int y1 = cy + far;
    if (x1 > 256) x1 = 256;
    if (y1 > 192) y1 = 192;
    int colors = pensmap + s * 1024;
    for (y = y0; y < y1; y++)
    {
        int u = cs * (x0 - cx) + sn * (y - cy) + (w << 11);
        int v = cs * (y - cy) - sn * (x0 - cx) + (h << 11);
        int at = PENPIC + s * 0x200000 + y * 256 + x0;
        for (x = x0; x < x1; x++)
        {
            int tx = u >> 12;
            int ty = v >> 12;
            u += cs;
            v -= sn;
            if (tx >= 0 && ty >= 0 && tx < w && ty < h)
            {
                if (flip) tx = w - 1 - tx;
                i = r8(data + ((ty >> 3) * (w >> 3) + (tx >> 3)) * 64 + (ty & 7) * 8 + (tx & 7));
                if (i)
                {
                    if (colors[i] == 0) colors[i] = pencolorat(s, objcol[i]) + 1;
                    i = colors[i] - 1;
                    if (at & 1) w16(at - 1, (r16(at - 1) & 255) | (i << 8)); else w16(at, (r16(at) & 0xFF00) | i);
                }
            }
            at++;
        }
    }
}
