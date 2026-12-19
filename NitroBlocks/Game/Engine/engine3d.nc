// NitroBlocks game engine, the 3D part. Only goes into games that use 3D blocks.
// The world: x goes right, y goes up, z goes away from you. Direction 0 looks along z, 90 looks along x - the same as
// in 2D, seen from above. (The DS wants z the other way round, so it's turned when numbers go to the 3D chip.)
// The game builder adds: models (table), mdl (drawing lists), skins (table), skintex, SKINBYTES,
// texcolors, TEXCOLORBYTES, shapes (exact shapes to walk on), MSHADOW.

// ---- model table: 16 words each
const MW = 64;
const M_AT = 0; const M_WORDS = 1; const M_POLYS = 2; const M_VERTS = 3; const M_SCALE = 4; const M_HX = 5; const M_HY = 6; const M_HZ = 7;
const M_AWAY = 14;      // a model that stays in the game's file (enginestream.nc) and isn't in memory now
const M_R = 8; const M_TYPE = 9; const M_BOTH = 10; const M_COLOR = 11; const M_SHAPE = 12; const M_BONES = 13;
// ---- animations of characters: 8 words each. The builder adds anims (table) and animdata (12 numbers of 16 bits per bone and picture).
const AW = 32;
const A_MODEL = 0; const A_FRAMES = 1; const A_AT = 2; const A_LOOP = 3;
const ROUND = 1; const RAMP = 2; const EXACT = 3;

const NOWHERE = -500000.0;
const EYES = 2;         // camway: looking through a sprite's eyes
const STEP = 5.0;       // things with gravity walk up steps this high

int camx, camy, camz, camdir, camtilt, camfov;
int camobj, camway, camdist, camhigh, camnew, focx, focy, focz;
int gravity, sundir, sunhigh, bright, fogkind, fogcolor;
int polys3, verts3;
// Which way the camera looks (f), and its right (r) and up (u).
int fx, fy, fz, rx, rz, ux, uy, uz, zoom;

void gx(int command, int v) { w32(0x04000400 + command * 4, v); }

// ================================================================ models

void tomodel(int n)
{
    if (me[OMODEL] == 0)
    {
        me[ODIR] = 0;
        me[OSCREEN] = 0;
        me[OSX] = 1.0; me[OSY] = 1.0; me[OSZ] = 1.0;
        me[OTILES] = 1.0;
        me[OTINT] = -1;
        me[OGY] = NOWHERE;
    }
    if (me[OMODEL] != n + 1) me[OANIM] = 0;
    me[OMODEL] = n + 1;
}

// ================================================================ animations

void playanim(int a, int loop)
{
    if (a == 0) return;
    me[OANIM] = a;
    me[OAFRAME] = 0;
    me[OAONCE] = loop ? 0 : 1;
}

void animwait(int a)
{
    playanim(a, 0);
    while (a && me[OANIM] == a && me[OAONCE] == 1) yield();
}

// The next picture: 30 a second at 100 %.
void animate(int o)
{
    int t = anims + (o[OANIM] - 1) * AW;
    int n = t[A_FRAMES] << 12;
    int f = o[OAFRAME] + (((1.0 + o[OASPEED]) * RATE) >> 1);
    if (o[OAONCE] == 2) return;
    if (f >= n) { if (o[OAONCE]) { f = n - 1.0; o[OAONCE] = 2; } else f = f % n; }
    if (f < 0) { if (o[OAONCE]) { f = 0; o[OAONCE] = 2; } else f = n - ((-f) % n) - 1; }
    o[OAFRAME] = f;
}

// Puts a matrix for every bone into the 3D chip's memory: places 3 and up. The model's drawing list says which corner uses which.
void bones3(int o, int m)
{
    int n = m[M_BONES];
    int k; int j;
    gx(0x13, 2);
    int src = 0;
    if (o[OANIM])
    {
        int t = anims + (o[OANIM] - 1) * AW;
        if (t[A_MODEL] == o[OMODEL] - 1) src = animdata + t[A_AT] + clamp(o[OAFRAME] >> 12, 0, t[A_FRAMES] - 1) * n * 24;
    }
    for (k = 0; k < n; k++)
    {
        if (src)
        {
            gx(0x11, 0);
            for (j = 0; j < 9; j++) { gx(0x19, rs16(src)); src += 2; }
            for (j = 0; j < 3; j++) { gx(0x19, rs16(src) << 4); src += 2; }
            gx(0x13, 3 + k);
            gx(0x12, 1);
        }
        else gx(0x13, 3 + k);
    }
}

void to2d()
{
    if (me[OMODEL]) me[ODIR] = 90.0;
    me[OMODEL] = 0;
}

void stretch(int x, int y, int z)
{
    me[OSX] = clamp(x, 1.0, 5000.0) / 100;
    me[OSY] = clamp(y, 1.0, 5000.0) / 100;
    me[OSZ] = clamp(z, 1.0, 5000.0) / 100;
}

int part(int v) { return clamp(v, 0, 100.0) * 31 / 100.0; }
int rgb3(int r, int g, int b) { return part(r) | (part(g) << 5) | (part(b) << 10); }

// How far an object reaches from its middle: OHX, OHY, OHZ.
void measure(int o)
{
    int m = models + (o[OMODEL] - 1) * MW;
    int s = fdiv(o[OSIZE], 100.0);
    o[OHX] = fmul(fmul(m[M_HX], s), o[OSX]);
    o[OHY] = fmul(fmul(m[M_HY], s), o[OSY]);
    o[OHZ] = fmul(fmul(m[M_HZ], s), o[OSZ]);
}

// Puts me so that my feet are at this height.
void standon(int y)
{
    if (me[OMODEL] == 0) { me[OY] = y; return; }
    measure(me);
    me[OY] = y + me[OHY];
}

int touching3(int a, int b)
{
    if (a[OMODEL] == 0 || b[OMODEL] == 0) return 0;
    measure(a);
    measure(b);
    if (fabs(a[OY] - b[OY]) > a[OHY] + b[OHY] + 0.5) return 0;
    int as = fabs(fsin(a[ODIR])); int ac = fabs(fcos(a[ODIR]));
    int bs = fabs(fsin(b[ODIR])); int bc = fabs(fcos(b[ODIR]));
    if (fabs(a[OX] - b[OX]) > fmul(a[OHX], ac) + fmul(a[OHZ], as) + fmul(b[OHX], bc) + fmul(b[OHZ], bs) + 0.5) return 0;
    return fabs(a[OZ] - b[OZ]) <= fmul(a[OHX], as) + fmul(a[OHZ], ac) + fmul(b[OHX], bs) + fmul(b[OHZ], bc) + 0.5;
}

int distance3(int o) { return hypot(hypot(o[OX] - me[OX], o[OY] - me[OY]), o[OZ] - me[OZ]); }

// ================================================================ moving

void goto3(int x, int y, int z) { me[OX] = x; me[OY] = y; me[OZ] = z; }

void glide3(int secs, int x, int y, int z)
{
    int n = fmul(secs, 59.83) >> 12;
    int from = vbl;
    int x0 = me[OX];
    int y0 = me[OY];
    int z0 = me[OZ];
    while (vbl - from < n)
    {
        int t = fdiv(vbl - from, n);
        goto3(x0 + fmul(x - x0, t), y0 + fmul(y - y0, t), z0 + fmul(z - z0, t));
        yield();
    }
    goto3(x, y, z);
}

// Moves along the direction I point in, up or down if I'm tilted (like a plane).
void fly3(int n)
{
    int c = fmul(n, fcos(me[OTILT]));
    me[OX] += fmul(c, fsin(me[ODIR]));
    me[OZ] += fmul(c, fcos(me[ODIR]));
    me[OY] += fmul(n, fsin(me[OTILT]));
}

void setgravity(int on)
{
    me[OGRAV] = on;
    me[OVY] = 0;
    me[OGND] = 0;
    if (me[OMODEL]) { measure(me); me[OFEET] = me[OY] - me[OHY]; }
}

void setsolid(int on)
{
    me[OSOLID] = on;
    me[OLX] = me[OX]; me[OLY] = me[OY]; me[OLZ] = me[OZ];
}

void jump3(int n) { if (me[OGND]) { me[OVY] = n; me[OGND] = 0; } }

int shapetop;

// Is the flat point (a, b) inside this triangle?
int inside(int t, int a, int b)
{
    if (fmul(t[4], a) + fmul(t[5], b) + t[6] < -0.1) return 0;
    if (fmul(t[7], a) + fmul(t[8], b) + t[9] < -0.1) return 0;
    return fmul(t[10], a) + fmul(t[11], b) + t[12] >= -0.1;
}

// One object with gravity (o) against the exact shape of a solid thing (s). Pushes it out of walls, and leaves the
// height of the highest floor under it in shapetop.
void exact3(int o, int s, int m, int rad, int old)
{
    int c = shapes + m[M_SHAPE];
    int hy = o[OHY];
    int sn = s[OSIN]; int cs = s[OCOS];
    int dx = o[OX] - s[OX]; int dz = o[OZ] - s[OZ];
    // Everything is measured in the model's own size.
    int kx = fdiv(s[OHX], m[M_HX]); int ky = m[M_HY] ? fdiv(s[OHY], m[M_HY]) : 1.0; int kz = fdiv(s[OHZ], m[M_HZ]);
    int x = fdiv(fmul(dx, cs) - fmul(dz, sn), kx);
    int z = fdiv(fmul(dx, sn) + fmul(dz, cs), kz);
    int cx = fdiv(x - c[0], c[2]) >> 12;
    int cz = fdiv(z - c[1], c[3]) >> 12;
    shapetop = NOWHERE;
    if (cx < -1 || cz < -1 || cx > 16 || cz > 16) return;
    int at = 5 + clamp(cz, 0, 15) * 16 + clamp(cx, 0, 15);
    int from = c[at];
    int to = c[at + 1];
    int list = c + (5 + 257) * 4;
    int tris = c + c[4] * 4;
    int r = fdiv(rad, kx);
    int feet = fdiv(o[OY] - hy - s[OY], ky);
    int high = fdiv(hy * 2, ky);
    int step = fdiv(STEP, ky);
    int i; int k;
    int x0 = x; int z0 = z;
    for (i = from; i < to; i++)
    {
        int t = tris + list[i] * 64;
        if (t[13] == 1)
        {
            // A wall: check at knee and head height.
            for (k = 0; k < 2; k++)
            {
                int y = feet + (k ? high - 1.0 : step + 1.0);
                int d = fmul(t[0], x) + fmul(t[1], y) + fmul(t[2], z) + t[3];
                if (d < r && d > -4.0)
                    if (inside(t, fmul(t[14], x) + fmul(t[15], z), y))
                    {
                        x += fmul(r - d, t[0]);
                        z += fmul(r - d, t[2]);
                        o[OWALL] = 1;
                    }
            }
        }
    }
    if (x != x0 || z != z0)
    {
        dx = fmul(x - x0, kx); dz = fmul(z - z0, kz);
        o[OX] += fmul(dx, cs) + fmul(dz, sn);
        o[OZ] += fmul(dz, cs) - fmul(dx, sn);
    }
    int reach = imax(feet, fdiv(old - s[OY], ky)) + step;
    int best = NOWHERE;
    for (i = from; i < to; i++)
    {
        int t = tris + list[i] * 64;
        if (t[13] != 1 && inside(t, x, z))
        {
            int y = fmul(t[0], x) + fmul(t[1], z) + t[2];
            if (t[13] == 0) { if (y <= reach && y > best) best = y; }
            else if (feet + high > y && fdiv(old - s[OY], ky) + high <= y + 1.0)
            {
                // Bumped my head.
                o[OY] = s[OY] + fmul(y, ky) - hy;
                if (o[OVY] > 0) o[OVY] = 0;
            }
        }
    }
    if (best > NOWHERE) shapetop = s[OY] + fmul(best, ky);
}

// One object with gravity against every solid thing.
void fall3(int o)
{
    int g = o[OGND];
    if (g)
        if (g[OUSED] && g[OSOLID])
        {
            // Ride along on a moving platform.
            o[OX] += g[OX] - g[OLX];
            o[OY] += g[OY] - g[OLY];
            o[OZ] += g[OZ] - g[OLZ];
            o[OFEET] += g[OY] - g[OLY];
        }
    int hy = o[OHY];
    int rad = fmul(o[OHX] + o[OHZ], 0.45);
    int old = o[OFEET];
    o[OVY] = imax(o[OVY] - gravity, -14.0);
    o[OY] = imax(o[OY] + o[OVY], -200000.0);
    int ground = NOWHERE;
    int on = 0;
    o[OWALL] = 0;
    int i;
    for (i = 0; i < MAXOBJ; i++)
    {
        int s = objs + i * OSTRIDE * 4;
        if (s[OUSED] && s[OSOLID] && s[OMODEL] && s != o)
        {
            int dx = o[OX] - s[OX];
            int dz = o[OZ] - s[OZ];
            int hx = s[OHX];
            int hz = s[OHZ];
            int reach = hx + hz + rad;
            if (fabs(dx) < reach && fabs(dz) < reach)
            {
                int m = models + (s[OMODEL] - 1) * MW;
                int sn = s[OSIN];
                int cs = s[OCOS];
                // Where I am, seen from the solid thing.
                int lx = fmul(dx, cs) - fmul(dz, sn);
                int lz = fmul(dx, sn) + fmul(dz, cs);
                int nx; int nz; int gap;    // gap: how far I am outside it (negative: inside)
                if (m[M_TYPE] == EXACT)
                {
                    exact3(o, s, m, rad, old);
                    if (shapetop > ground) { ground = shapetop; on = s; }
                    gap = rad;
                }
                else if (m[M_TYPE] == ROUND)
                {
                    int d = hypot(lx, lz);
                    gap = d - ((hx + hz) >> 1);
                    nx = d ? fdiv(lx, d) : 0;
                    nz = d ? fdiv(lz, d) : 1.0;
                }
                else
                {
                    int px = fabs(lx) - hx;
                    int pz = fabs(lz) - hz;
                    if (px > 0 && pz > 0)
                    {
                        gap = hypot(px, pz);
                        nx = fdiv(lx < 0 ? -px : px, gap);
                        nz = fdiv(lz < 0 ? -pz : pz, gap);
                    }
                    else if (px > pz) { gap = px; nx = lx < 0 ? -1.0 : 1.0; nz = 0; }
                    else { gap = pz; nx = 0; nz = lz < 0 ? -1.0 : 1.0; }
                }
                if (gap < rad)
                {
                    int top = s[OY] + s[OHY];
                    int bottom = s[OY] - s[OHY];
                    if (m[M_TYPE] == RAMP && hz) top = s[OY] + fmul(s[OHY], fdiv(clamp(lz, -hz, hz), hz));
                    int feet = o[OY] - hy;
                    if (feet >= top - STEP || old >= top - STEP)
                    {
                        if (gap < (rad >> 1) && top > ground) { ground = top; on = s; }
                    }
                    else if (feet + hy * 2 > bottom)
                    {
                        if (old + hy * 2 <= bottom + 0.1)
                        {
                            // Bumped my head.
                            o[OY] = bottom - hy;
                            if (o[OVY] > 0) o[OVY] = 0;
                        }
                        else
                        {
                            int push = rad - gap;
                            o[OX] += fmul(push, fmul(nx, cs) + fmul(nz, sn));
                            o[OZ] += fmul(push, fmul(nz, cs) - fmul(nx, sn));
                            o[OWALL] = 1;
                        }
                    }
                }
            }
        }
    }
    o[OGY] = ground;
    int feet2 = o[OY] - hy;
    // Walking down a slope or a small step keeps my feet on the ground.
    if (on && o[OVY] <= 0 && (feet2 <= ground || (g && feet2 < ground + STEP)))
    {
        o[OY] = ground + hy;
        o[OVY] = 0;
        o[OGND] = on;
    }
    else o[OGND] = 0;
    o[OFEET] = o[OY] - hy;
}

void physics3()
{
    int i;
    for (i = 0; i < MAXOBJ; i++)
    {
        int o = objs + i * OSTRIDE * 4;
        if (o[OUSED] && o[OMODEL] && (o[OSOLID] || o[OGRAV]))
        {
            measure(o);
            o[OSIN] = fsin(o[ODIR]);
            o[OCOS] = fcos(o[ODIR]);
        }
    }
    for (i = 0; i < MAXOBJ; i++)
    {
        int o = objs + i * OSTRIDE * 4;
        if (o[OUSED] && o[OMODEL] && o[OGRAV]) fall3(o);
    }
    for (i = 0; i < MAXOBJ; i++)
    {
        int o = objs + i * OSTRIDE * 4;
        if (o[OUSED] && o[OSOLID]) { o[OLX] = o[OX]; o[OLY] = o[OY]; o[OLZ] = o[OZ]; }
    }
}

// ================================================================ the camera

void setcamera(int x, int y, int z) { camx = x; camy = y; camz = z; camobj = 0; }

// Points the camera. In first person the body turns along.
void aimcamera(int d, int tilt)
{
    camdir = wrapdir(d);
    camtilt = clamp(tilt, -89.0, 89.0);
    if (camobj && camway == EYES) camobj[ODIR] = camdir;
}
void turncamera(int d)
{
    if (camobj && camway == EYES) camdir = camobj[ODIR];
    aimcamera(camdir + d, camtilt);
}

void glidecamera(int secs, int x, int y, int z)
{
    int n = fmul(secs, 59.83) >> 12;
    int from = vbl;
    int x0 = camx;
    int y0 = camy;
    int z0 = camz;
    while (vbl - from < n)
    {
        int t = fdiv(vbl - from, n);
        setcamera(x0 + fmul(x - x0, t), y0 + fmul(y - y0, t), z0 + fmul(z - z0, t));
        yield();
    }
    setcamera(x, y, z);
}

void movecamera(int n, int way)
{
    camobj = 0;
    if (way & 1) n = -n;
    if (way > 3) { camy += n; return; }
    int sd = fsin(camdir); int cd = fcos(camdir);
    if (way > 1) { camx += fmul(n, cd); camz -= fmul(n, sd); return; }
    int flat = fmul(n, fcos(camtilt));
    camx += fmul(flat, sd);
    camz += fmul(flat, cd);
    camy += fmul(n, fsin(camtilt));
}

// ---- first person

void eyes(int high)
{
    if (me[OMODEL] == 0) tomodel(MSHADOW);      // a body, so it lives in the 3D world
    if (camobj != me || camway != EYES) { camnew = 1; camtilt = 0; }
    camobj = me;
    camway = EYES;
    camhigh = high;
}

int lastx, lasty;

// Turns the camera with the stylus (0), A B X Y (1) or the D-pad's left and right (2).
void look(int with, int speed)
{
    int x = 0; int y = 0;
    if (with == 0)
    {
        if (tdown && oldtdown) { x = (tx - lastx) * 0.6; y = (lasty - ty) * 0.6; }
        lastx = tx; lasty = ty;
    }
    else if (with == 1) { x = (keydown(0) - keydown(11)) * 3.0; y = (keydown(10) - keydown(1)) * 2.0; }
    else x = (keydown(4) - keydown(5)) * 3.5;
    if (x == 0 && y == 0) return;
    speed = fdiv(speed, 100.0);
    turncamera(fmul(clamp(x, -40.0, 40.0), speed));
    aimcamera(camdir, camtilt + fmul(clamp(y, -40.0, 40.0), speed));
}

void fps(int speed, int with, int lookspeed)
{
    if (camobj != me || camway != EYES) eyes(25.0);
    look(with, lookspeed);
    int x = with == 2 ? keydown(8) - keydown(9) : keydown(4) - keydown(5);
    int y = keydown(6) - keydown(7);
    if (x == 0 && y == 0) return;
    int d = wrapdir(me[ODIR] + direction(x << 12, y << 12));
    me[OX] += fmul(speed, fsin(d));
    me[OZ] += fmul(speed, fcos(d));
}

void flycamera(int speed, int with)
{
    camobj = 0;
    look(with, 100.0);
    if (keydown(6)) movecamera(speed, 0);
    if (keydown(7)) movecamera(speed, 1);
    if (with != 2)
    {
        if (keydown(4)) movecamera(speed, 2);
        if (keydown(5)) movecamera(speed, 3);
    }
    if (keydown(8)) movecamera(speed, 4);
    if (keydown(9)) movecamera(speed, 5);
}

// Does the line from the camera, over (dx, dy, dz), go through this solid thing's box?
int hides(int s, int dx, int dy, int dz)
{
    measure(s);
    int sn = fsin(s[ODIR]); int cs = fcos(s[ODIR]);
    int ox = camx - s[OX]; int oz = camz - s[OZ];
    int near = 0; int far = 1.0;
    int i;
    for (i = 0; i < 3; i++)
    {
        int o; int d; int h;
        if (i == 0) { o = fmul(ox, cs) - fmul(oz, sn); d = fmul(dx, cs) - fmul(dz, sn); h = s[OHX]; }
        else if (i == 1) { o = camy - s[OY]; d = dy; h = s[OHY]; }
        else { o = fmul(ox, sn) + fmul(oz, cs); d = fmul(dx, sn) + fmul(dz, cs); h = s[OHZ]; }
        if (fabs(d) < 0.05) { if (fabs(o) > h) return 0; }
        else
        {
            int a = fdiv(-h - o, d); int b = fdiv(h - o, d);
            if (a > b) { int c = a; a = b; b = c; }
            if (a > near) near = a;
            if (b < far) far = b;
            if (near > far) return 0;
        }
    }
    return 1;
}

int aimed()
{
    if (me[OMODEL] == 0 || me[OSHOW] == 0) return 0;
    int dx = me[OX] - camx; int dy = me[OY] - camy; int dz = me[OZ] - camz;
    if (fmul(dx, fx) + fmul(dy, fy) + fmul(dz, fz) < 1.0) return 0;
    measure(me);
    if (fabs(fmul(dx, rx) + fmul(dz, rz)) > imax(me[OHX], me[OHZ])) return 0;
    if (fabs(fmul(dx, ux) + fmul(dy, uy) + fmul(dz, uz)) > imax(me[OHY], 2.0)) return 0;
    int i;
    for (i = 0; i < MAXOBJ; i++)
    {
        int s = objs + i * OSTRIDE * 4;
        if (s[OUSED] && s[OSOLID] && s[OMODEL] && s != me && s != camobj)
            if (r32(models + (s[OMODEL] - 1) * MW + M_TYPE * 4) != EXACT)
                if (hides(s, dx, dy, dz)) return 0;
    }
    return 1;
}

// way 0: swings around to stay behind, 1: keeps looking the same way.
void follow(int way, int distance, int high)
{
    if (camobj != me || camway == EYES) camnew = 1;
    camobj = me;
    camway = way;
    camdist = imax(distance, 5.0);
    camhigh = high;
}

void aimat(int x, int y, int z)
{
    // In first person you keep standing where you are, and look there.
    if (camway != EYES) camobj = 0;
    int dx = x - camx;
    int dz = z - camz;
    aimcamera(direction(dx, dz), direction(y - camy, hypot(dx, dz)));
}
void lookat() { if (camobj != me || camway != EYES) aimat(me[OX], me[OY], me[OZ]); }

void camera3()
{
    int o = camobj;
    if (o)
    {
        if (o[OUSED] == 0) camobj = 0;
        else if (camway == EYES)
        {
            measure(o);
            int eye = o[OY] - o[OHY] + camhigh;
            // Steps and landings are softened a little.
            focy += (eye - focy) / 2;
            if (camnew || fabs(eye - focy) > 15.0) focy = eye;
            camnew = 0;
            camdir = o[ODIR];
            camx = o[OX]; camy = focy; camz = o[OZ];
        }
        else
        {
            if (camnew)
            {
                focx = o[OX]; focy = o[OY]; focz = o[OZ];
                if (camway == 0) camdir = o[ODIR];
                camnew = 0;
            }
            focx += (o[OX] - focx) / 3;
            focy += (o[OY] - focy) / 4;
            focz += (o[OZ] - focz) / 3;
            if (camway == 0) camdir = wrapdir(camdir + fmul(fsin(o[ODIR] - camdir), 3.0));
            camx = focx - fmul(camdist, fsin(camdir));
            camz = focz - fmul(camdist, fcos(camdir));
            camy = focy + camhigh;
            camtilt = -fatan(fdiv(fmul(camhigh, 0.75), camdist));
        }
    }
    int sd = fsin(camdir); int cd = fcos(camdir);
    int st = fsin(camtilt); int ct = fcos(camtilt);
    fx = fmul(sd, ct); fy = st; fz = fmul(cd, ct);
    rx = cd; rz = -sd;
    ux = -fmul(sd, st); uy = ct; uz = -fmul(cd, st);
    int half = clamp(camfov, 10.0, 140.0) >> 1;
    zoom = fdiv(fcos(half), fsin(half));
}

// Where a 3D object is on the screen, for speech bubbles.
int bounds3(int o)
{
    int m = models + (o[OMODEL] - 1) * MW;
    int dx = o[OX] - camx; int dy = o[OY] - camy; int dz = o[OZ] - camz;
    int deep = fmul(dx, fx) + fmul(dy, fy) + fmul(dz, fz);
    if (deep < 4.0) return 0;
    measure(o);
    int k = fdiv(zoom * 96, deep);
    int x = fmul(fmul(dx, rx) + fmul(dz, rz), k) >> 12;
    int y = fmul(fmul(dx, ux) + fmul(dy, uy) + fmul(dz, uz), k) >> 12;
    int w = fmul(imax(o[OHX], o[OHZ]), k) >> 12;
    int h = fmul(o[OHY], k) >> 12;
    bx0 = 128 + x - w; bx1 = 128 + x + w;
    by0 = 96 - y - h; by1 = 96 - y + h;
    return 1;
}

// ================================================================ drawing

void fog3(int kind, int color) { fogkind = kind; fogcolor = color; }

int light10(int v) { return (clamp(v >> 3, -511, 511)) & 1023; }

void drawmodel(int n)
{
    int m = models + n * MW;
    if (m[M_AWAY]) return;
    polys3 += m[M_POLYS];
    verts3 += m[M_VERTS];
    // The drawing list goes straight to the 3D chip, as fast as it can take it.
    w32(0x040000D4, mdl + m[M_AT]);
    w32(0x040000D8, 0x04000400);
    w32(0x040000DC, 0xBC400000 | m[M_WORDS]);
    while (r32(0x040000DC) & 0x80000000) {}
}

void model3(int o, int id)
{
    int m = models + (o[OMODEL] - 1) * MW;
    int size = fdiv(o[OSIZE], 100.0);
    int dx = o[OX] - camx; int dy = o[OY] - camy; int dz = o[OZ] - camz;
    // Skip what the camera can't see.
    int r = fmul(fmul(m[M_R], size), imax(o[OSX], imax(o[OSY], o[OSZ])));
    int deep = fmul(dx, fx) + fmul(dy, fy) + fmul(dz, fz);
    if (deep < -r || deep > 3000.0 + r) return;
    int wide = fdiv(deep + r, zoom);
    if (fabs(fmul(dx, rx) + fmul(dz, rz)) > ((wide * 3) >> 1) + r + (r >> 1)) return;
    if (fabs(fmul(dx, ux) + fmul(dy, uy) + fmul(dz, uz)) > wide + r + (r >> 1)) return;
    if (m[M_AWAY] || polys3 + m[M_POLYS] > 2048 || verts3 + m[M_VERTS] > 6144) return;

    int alpha = 31 - ((o[OGHOST] >> 12) * 31) / 100;
    if (o[OGHOST] >= 99.0) return;
    if (alpha < 1) alpha = 1;

    int c = o[OTINT];
    int skin = o[OSKIN];
    if (skin)
    {
        int t = skins + (skin - 1) * 16;
        gx(0x10, 3);
        gx(0x15, 0);
        gx(0x1B, (t[1] * o[OTILES]) >> 6); gx(0x1B, (t[2] * o[OTILES]) >> 6); gx(0x1B, 1.0);
        gx(0x10, 2);
        gx(0x2A, t[0]);
        gx(0x2B, 0);
        if (c < 0) c = 0x7FFF;
    }
    else gx(0x2A, 0);
    if (c < 0) c = m[M_COLOR];
    int shade = (((c & 31) * 13) >> 5) | ((((c >> 5) & 31) * 13) >> 5 << 5) | ((((c >> 10) & 31) * 13) >> 5 << 10);
    gx(0x30, c | (shade << 16));
    gx(0x31, 0);
    gx(0x29, 0x9001 | (m[M_BOTH] ? 0xC0 : 0x80) | (alpha << 16) | (id << 24));

    int sd = fsin(o[ODIR]); int cd = fcos(o[ODIR]);
    int st = fsin(o[OTILT]); int ct = fcos(o[OTILT]);
    int x0 = cd; int x1 = 0; int x2 = sd;
    int y0 = -fmul(sd, st); int y1 = ct; int y2 = fmul(cd, st);
    if (o[OROLL])
    {
        int sr = fsin(o[OROLL]); int cr = fcos(o[OROLL]);
        int a0 = x0; int a2 = x2;
        x0 = fmul(a0, cr) - fmul(y0, sr); x1 = -fmul(y1, sr); x2 = fmul(a2, cr) - fmul(y2, sr);
        y0 = fmul(a0, sr) + fmul(y0, cr); y1 = fmul(y1, cr); y2 = fmul(a2, sr) + fmul(y2, cr);
    }
    gx(0x11, 0);
    gx(0x1C, dx); gx(0x1C, dy); gx(0x1C, -dz);
    gx(0x1A, x0); gx(0x1A, x1); gx(0x1A, x2);
    gx(0x1A, y0); gx(0x1A, y1); gx(0x1A, y2);
    gx(0x1A, -fmul(sd, ct)); gx(0x1A, -st); gx(0x1A, fmul(cd, ct));
    int k = fmul(m[M_SCALE], size);
    gx(0x1B, fmul(k, o[OSX])); gx(0x1B, fmul(k, o[OSY])); gx(0x1B, fmul(k, o[OSZ]));
    if (m[M_BONES]) bones3(o, m);
    drawmodel(o[OMODEL] - 1);
    gx(0x12, 1);

    // A round shadow where it would land shows how high it is.
    if (o[OGRAV] && o[OGY] > NOWHERE && polys3 < 2000)
    {
        gx(0x2A, 0);
        gx(0x29, 0x9080 | (12 << 16) | (62 << 24));
        gx(0x11, 0);
        gx(0x1C, dx); gx(0x1C, o[OGY] + 0.4 - camy); gx(0x1C, -dz);
        k = fmul(r32(models + MSHADOW * MW + M_SCALE * 4), (o[OHX] + o[OHZ]) >> 1);
        gx(0x1B, k); gx(0x1B, 1.0); gx(0x1B, k);
        drawmodel(MSHADOW);
        gx(0x12, 1);
    }
}

void draw3()
{
    int i;
    polys3 = 0;
    verts3 = 0;
    // Fog hides where the world ends. Without it, the backdrop picture is the sky.
    if (fogkind)
    {
        w16(0x04000060, 0x99 | ((5 - fogkind) << 8));
        w32(0x04000358, fogcolor | 0x1F0000);
        w16(0x0400035C, 320 << fogkind);
        w32(0x04000350, fogcolor | 0x3F1F8000);
    }
    else { w16(0x04000060, 0x19); w32(0x04000350, 0x3F000000); }
    w16(0x04000354, 0x7FFF);

    gx(0x60, 0xBFFF0000);
    gx(0x10, 0);
    gx(0x16, (zoom * 3) >> 2); gx(0x16, 0); gx(0x16, 0); gx(0x16, 0);
    gx(0x16, 0); gx(0x16, zoom); gx(0x16, 0); gx(0x16, 0);
    gx(0x16, 0); gx(0x16, 0); gx(0x16, -1.00267); gx(0x16, -1.0);
    gx(0x16, 0); gx(0x16, 0); gx(0x16, -8.01068); gx(0x16, 0);
    gx(0x10, 2);
    gx(0x17, rx); gx(0x17, ux); gx(0x17, -fx);
    gx(0x17, 0); gx(0x17, uy); gx(0x17, -fy);
    gx(0x17, -rz); gx(0x17, -uz); gx(0x17, fz);
    gx(0x17, 0); gx(0x17, 0); gx(0x17, 0);

    int ch = fcos(sunhigh);
    gx(0x32, light10(-fmul(fsin(sundir), ch)) | (light10(-fsin(sunhigh)) << 10) | (light10(fmul(fcos(sundir), ch)) << 20));
    i = part(bright);
    gx(0x33, i | (i << 5) | (i << 10));

    for (i = 0; i < MAXOBJ; i++)
    {
        int o = objs + i * OSTRIDE * 4;
        if (o[OUSED] && o[OANIM]) animate(o);
        if (o[OUSED] && o[OMODEL] && o[OSHOW] && (o != camobj || camway != EYES)) model3(o, (i & 31) + 1);
    }
    gx(0x50, 2);
}

// ================================================================ starting

void start3()
{
    int i;
    // Textures take video memory bank A, so the top screen's backdrop moves to bank E.
    w8(0x04000240, 0x80);
    if (SKINBYTES) dmacopy(skintex, 0x06800000, SKINBYTES);
    w8(0x04000240, 0x83);
    w8(0x04000244, 0x81);
    w8(0x04000245, 0x80);
    w8(0x04000246, 0x80);
    dmacopy(texcolors, 0x06890000, TEXCOLORBYTES);
    w8(0x04000245, 0x83);
    w8(0x04000246, 0x8B);
    w32(0x04000600, 0x8000);
    for (i = 0; i < 32; i += 2) w16(0x04000360 + i, imax(0, i * 4) | ((i * 4 + 4) << 8));
    w16(0x0400037E, 0x7F7C);
}

void begin3()
{
    camx = 0; camy = 60.0; camz = -150.0;
    camdir = 0; camtilt = -15.0; camfov = 60.0;
    camobj = 0;
    gravity = 1.0;
    sundir = -140.0; sunhigh = 50.0; bright = 100.0;
    fogkind = 0;
}

void frame3()
{
    physics3();
    camera3();
    draw3();
}
