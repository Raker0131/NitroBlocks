// More sensing: touching a color, the days since 2000, the console owner's name.

// ================================================================ touching a color
// What the screen shows under a sprite, pixel by pixel: the other sprites (the one most in front), then the pen, then the backdrop.
// Every picture is measured from its costume, turned and sized the way the DS draws it.

const CANW = 9;     // words for each picture: layer, middle x, y, cos, sin, w, h, pixels, flipped
const CANMAX = 24;
int cand[216];
int ncand;

void addcand(int o, int c, int cx, int cy, int turned, int flip)
{
    if (ncand >= CANMAX) return;
    int q = cand + ncand * CANW * 4;
    int inv = fdiv(100.0, o[OSIZE]);
    q[0] = o[OLAYER];
    q[1] = cx;
    q[2] = cy;
    q[3] = ((fmul(fcos(turned), inv) + 8) >> 4) << 4;
    q[4] = ((fmul(fsin(turned), inv) + 8) >> 4) << 4;
    q[5] = c[C_W];
    q[6] = c[C_H];
    q[7] = objtiles + c[C_TILE] * 128;
    q[8] = flip;
    ncand++;
}

// Adds the pictures of a sprite (one, or the pieces of a big costume).
void addparts(int o)
{
    int c = costumes + (sprdefs[o[OSPRITE] * 2] + o[OCOST]) * CW;
    int turned = o[OROT] == 0 ? o[ODIR] - 90.0 : 0;
    int flip = o[OROT] == 1 && o[ODIR] < 0;
    int cs = fcos(turned);
    int sn = fsin(turned);
    int z = fdiv(o[OSIZE], 100.0);
    int mx = (flip ? c[C_CX] : -c[C_CX]) * z;
    int my = -c[C_CY] * z;
    int gx = o[OX] + fmul(mx, cs) - fmul(my, sn);
    int gy = o[OY] - fmul(mx, sn) - fmul(my, cs);
    int np = c[C_NP];
    if (np == 0) { addcand(o, c, 128 + ((gx + 2048) >> 12), 96 - ((gy + 2048) >> 12), turned, flip); return; }
    if (np < 0) return;
    int p = pieces + c[C_P1] * PW;
    int k;
    for (k = 0; k < np; k++)
    {
        int dx = (flip ? -p[P_DX] : p[P_DX]) << 12;
        int dy = p[P_DY] << 12;
        int qx = fmul(fmul(dx, cs) - fmul(dy, sn), z);
        int qy = fmul(fmul(dx, sn) + fmul(dy, cs), z);
        addcand(o, p, 128 + ((gx + qx + 2048) >> 12), 96 - ((gy - qy + 2048) >> 12), turned, flip);
        p += PW;
    }
}

// The costume color number of a picture at a pixel of the screen, 0 if it isn't there.
int texel(int q, int x, int y)
{
    int dx = x - q[1];
    int dy = y - q[2];
    int w = q[5];
    int h = q[6];
    int tx = (q[3] * dx + q[4] * dy + (w << 11)) >> 12;
    int ty = (q[3] * dy - q[4] * dx + (h << 11)) >> 12;
    if (tx < 0 || ty < 0 || tx >= w || ty >= h) return 0;
    if (q[8]) tx = w - 1 - tx;
    return r8(q[7] + ((ty >> 3) * (w >> 3) + (tx >> 3)) * 64 + (ty & 7) * 8 + (tx & 7));
}

// The DS color (15 bits) the screen shows at a pixel, with the pictures 0 to n - 1 of cand.
int colorunder(int s, int x, int y, int n)
{
    int best = 0;
    int top = 0;
    int k;
    for (k = 0; k < n; k++)
    {
        int q = cand + k * CANW * 4;
        if (best && q[0] < top) continue;
        int i = texel(q, x, y);
        if (i) { best = i; top = q[0]; }
    }
    if (best) return r16(objcol + best * 2) & 0x7FFF;
    int pal = 0x05000000 + s * 0x400;
    if (s == 0 && USE3D) return r16(pal) & 0x7FFF;
    if (USEPEN)
    {
        int pen = r8(PENPIC + s * 0x200000 + y * 256 + x);
        if (pen) return r16(pal + pen * 2) & 0x7FFF;
    }
    int w = backwide[s];
    int bx = x;
    int by = y;
    if (w > 0 && w < 256) { bx = (x * w) >> 8; by = (y * w) >> 8; }
    return r16(pal + r8(0x06004000 + s * 0x200000 + by * 256 + bx) * 2) & 0x7FFF;
}

// Two DS colors that look the same: red, green and blue each at most 1 apart (of 31).
int samecolor(int a, int b)
{
    int d = (a & 31) - (b & 31);
    if (d > 1 || d < -1) return 0;
    d = ((a >> 5) & 31) - ((b >> 5) & 31);
    if (d > 1 || d < -1) return 0;
    d = ((a >> 10) & 31) - ((b >> 10) & 31);
    return d <= 1 && d >= -1;
}

// "touching color": does any pixel of this sprite cover that color? With mine >= 0, only its pixels of the color mine count.
int touchcolor(int want, int mine)
{
    if (me[OSHOW] == 0 || me[OMODEL] || sprdefs[me[OSPRITE] * 2 + 1] == 0 || !bounds(me)) return 0;
    int s = me[OSCREEN];
    int x0 = imax(0, bx0); int y0 = imax(0, by0);
    int x1 = bx1; int y1 = by1;
    if (x1 > 256) x1 = 256;
    if (y1 > 192) y1 = 192;
    if (x1 <= x0 || y1 <= y0) return 0;
    // The other sprites that could be there.
    ncand = 0;
    int i;
    for (i = 0; i < MAXOBJ; i++)
    {
        int o = objs + i * OSTRIDE * 4;
        if (o[OUSED] && o != me && o[OSHOW] && o[OSCREEN] == s && o[OMODEL] == 0 && o[OGHOST] < 99.0 && sprdefs[o[OSPRITE] * 2 + 1] && bounds(o)
            && bx0 < x1 && bx1 > x0 && by0 < y1 && by1 > y0) addparts(o);
    }
    int others = ncand;
    addparts(me);
    // A big sprite looks at every other pixel, so it doesn't take too long.
    int step = (x1 - x0) * (y1 - y0) > 8192 ? 2 : 1;
    int x; int y; int k;
    for (y = y0; y < y1; y += step)
        for (x = x0; x < x1; x += step)
        {
            int t = 0;
            for (k = others; k < ncand && t == 0; k++) t = texel(cand + k * CANW * 4, x, y);
            if (t == 0) continue;
            if (mine >= 0 && !samecolor(r16(objcol + t * 2) & 0x7FFF, mine)) continue;
            if (samecolor(colorunder(s, x, y, others), want)) return 1;
        }
    return 0;
}

// ================================================================ the clock and the console

int isleap(int y) { return (y % 4 == 0 && y % 100 != 0) || y % 400 == 0; }

// Days since 1 January 2000, with the part of today that has gone by.
int days2000()
{
    int y = SH[SH_YEAR];
    int m = SH[SH_MONTH];
    int d = SH[SH_DAY];
    int n = 0;
    int k;
    for (k = 2000; k < y; k++) n += isleap(k) ? 366 : 365;
    for (k = 1; k < m; k++) n += k == 2 ? (isleap(y) ? 29 : 28) : (k == 4 || k == 6 || k == 9 || k == 11) ? 30 : 31;
    n += d - 1;
    int secs = SH[SH_HOUR] * 3600 + SH[SH_MIN] * 60 + SH[SH_SEC];
    return (n << 12) + fdiv(secs << 12, 86400 << 12);
}

// The name of the console's owner, from its settings.
int tusername()
{
    int i;
    int n = r16(0x02FFFC9A);
    for (i = 0; i < n && i < 10; i++)
    {
        int c = r16(0x02FFFC86 + i * 2);
        tchar(c < 32 || c > 126 ? '?' : c);
    }
    return 0;
}
