// NitroBlocks game engine, ARM9 side: scripts, sprites, text, input.
// Numbers in blocks are 20.12 fixed point (1.0 == 4096). Plain counters are ordinary ints.
// The game builder adds: OSTRIDE, RATE, NSPRITES, FONTBYTES, OBJBYTES, data blocks (costumes, sprdefs, font, fontpal,
// sintab, atantab, notetab, objpal, objtiles) and the functions
// setup(), fire(event, arg, obj), monitors(), bdcount(), bdmap(n), bdpal(n), bdcolor(n), bdwide(n).

// ---- memory shared with the ARM7
const SH = 0x023FE000;
const SH_READY = 0; const SH_TDOWN = 1; const SH_TX = 2; const SH_TY = 3; const SH_XY = 4;
const SH_HOUR = 5; const SH_MIN = 6; const SH_SEC = 7; const SH_DAY = 8; const SH_MONTH = 9; const SH_YEAR = 10; const SH_WDAY = 11;
const SH_WR = 16; const SH_RD = 17; const SH_RING = 32;
const MAGIC = 0x4E424C4B;

// ---- sprites in the game ("objects"): one per sprite plus one per clone
const MAXOBJ = 64;
const OUSED = 0; const OSPRITE = 1; const OX = 2; const OY = 3; const ODIR = 4; const OSIZE = 5; const OCOST = 6; const OSHOW = 7;
const OCLONE = 8; const OSCREEN = 9; const OROT = 10; const OGHOST = 11; const OSAY = 12; const OLAYER = 13; const OSAYID = 14;
const OSHARE = 15;  // the other players see this one (enginenet.nc)
// Only used by sprites that wear a 3D model (see engine3d.nc):
const OMODEL = 16; const OZ = 17; const OTILT = 18; const OROLL = 19; const OSX = 20; const OSY = 21; const OSZ = 22; const OTINT = 23;
const OSKIN = 24; const OTILES = 25; const OGRAV = 26; const OSOLID = 27; const OVY = 28; const OGND = 29; const OWALL = 30; const OGY = 31;
const OSIN = 32; const OCOS = 33; const OHX = 34; const OHY = 35; const OHZ = 36; const OLX = 37; const OLY = 38; const OLZ = 39; const OFEET = 40;
// The pen: is it down, its color, size, the color as hue/saturation/brightness, and the last point it drew.
const OPEN = 41; const OPCOLOR = 42; const OPSIZE = 43; const OPHUE = 44; const OPSAT = 45; const OPBRIGHT = 46; const OPX = 47; const OPY = 48;
// 3D characters: the animation playing (0: none), which picture (with 12 bits after the point), speed - 100 %, and 1 = once, 2 = once and done.
const OANIM = 49; const OAFRAME = 50; const OASPEED = 51; const OAONCE = 52;
const ODRAG = 53;   // the player can drag it with the stylus (set drag mode)
const OV0 = 54;     // this sprite's own variables start here
int objs[MAXOBJ * OSTRIDE];
int me;             // the object whose script is running
int toplayer, botlayer;
const SAYMAX = 96;
byte saybuf[MAXOBJ * SAYMAX];
int orig[NSPRITES];

// ---- costume table: 13 words each
const CW = 52;
const C_TILE = 0; const C_SHAPE = 1; const C_SIZE = 2; const C_W = 3; const C_H = 4; const C_L = 5; const C_T = 6; const C_R = 7; const C_B = 8; const C_CX = 9; const C_CY = 10;
// A costume bigger than 64 x 64 is made of pieces (C_NP of them, from C_P1 on in "pieces"): tile, shape, size, w, h like a
// costume, then where the piece's middle is from the middle of the whole picture. 0 pieces: a costume of one DS sprite.
const C_NP = 11; const C_P1 = 12;
const PW = 28; const P_DX = 5; const P_DY = 6;

// ---- scripts run as threads, each with its own stack
const MAXTH = 64; const TWORDS = 8; const STACK = 1536;
const TSP = 0; const TOBJ = 1; const TFN = 2; const TON = 3; const TTAG = 4; const TWARP = 5; const TVAL = 6; const TFROM = 7;
int th[MAXTH * TWORDS];
int stacks[MAXTH * 384];
int cur, mainsp, tag, lasttag, restarting;
int msgval, msgfrom; // the number that came with a message from another DS, and which player sent it

const EV_START = 1; const EV_KEY = 2; const EV_TOUCH = 3; const EV_TAP = 4; const EV_MSG = 5; const EV_CLONE = 6; const EV_RELEASE = 7; const EV_BACKDROP = 8; const EV_NET = 9; const EV_HEAR = 10; const EV_WORLD = 11;

int vbl, lastvbl, framevbl, timer0, rng;
int keys, oldkeys, heldatstart, tdown, oldtdown, tx, ty;
int zero;
int hold;           // NitroBlocks Studio makes this 1 to swap in changed blocks while the game waits

// ================================================================ interrupts and copying

void irq()
{
    int f = r32(0x04000210) & r32(0x04000214);
    w32(0x04000214, f);
    if (f & 1) vbl++;
    w32(0x03003FF8, r32(0x03003FF8) | f);
}

// One piece, as fast as it can be: for rows, where every step counts.
void dmarow(int src, int dst, int bytes)
{
    w32(0x040000D4, src);
    w32(0x040000D8, dst);
    w32(0x040000DC, 0x84000000 | (bytes >> 2));
    while (r32(0x040000DC) & 0x80000000) {}
}

void dmacopy(int src, int dst, int bytes)
{
    while (bytes > PIECE) { dmarow(src, dst, PIECE); src += PIECE; dst += PIECE; bytes -= PIECE; }
    dmarow(src, dst, bytes);
}

void dmaclear(int dst, int bytes)
{
    while (bytes > 0)
    {
        int n = bytes > PIECE ? PIECE : bytes;
        w32(0x040000D4, &zero);
        w32(0x040000D8, dst);
        w32(0x040000DC, 0x85000000 | (n >> 2));
        while (r32(0x040000DC) & 0x80000000) {}
        dst += n; bytes -= n;
    }
}

// ================================================================ math

int fabs(int a) { return a < 0 ? -a : a; }
int imax(int a, int b) { return a > b ? a : b; }
int clamp(int v, int a, int b) { return v < a ? a : v > b ? b : v; }

// Like Scratch: the result has the same sign as b.
int fmod(int a, int b)
{
    if (b == 0) return 0;
    int r = a % b;
    if (r != 0 && (r ^ b) < 0) r += b;
    return r;
}

int fround(int a) { return (a + 2048) & ~4095; }
int ffloor(int a) { return a & ~4095; }
int fceil(int a) { return (a + 4095) & ~4095; }

int fsin(int deg)
{
    int a = fmul(fmod(deg, 360.0), 11651);
    int i = a >> 12;
    int p = rs16(sintab + (i & 1023) * 2);
    int q = rs16(sintab + ((i + 1) & 1023) * 2);
    return p + (((q - p) * (a & 4095)) >> 12);
}

int fcos(int deg) { return fsin(deg + 90.0); }
int ftan(int deg) { return fdiv(fsin(deg), fcos(deg)); }

// Angle whose tangent is r (0..1), in degrees.
int atan01(int r)
{
    r = clamp(r, 0, 4096);
    int i = r >> 4;
    int a = atantab[i];
    return i == 256 ? a : a + (((atantab[i + 1] - a) * (r & 15)) >> 4);
}

int fatan(int v)
{
    int a = fabs(v);
    int r = a <= 4096 ? atan01(a) : 90.0 - atan01(fdiv(4096, a));
    return v < 0 ? -r : r;
}

// Direction towards (dx, dy) the Scratch way: 0 = up, 90 = right.
int direction(int dx, int dy)
{
    int ax = fabs(dx);
    int ay = fabs(dy);
    if (ax + ay == 0) return 90.0;
    int d = ax <= ay ? atan01(fdiv(ax, ay)) : 90.0 - atan01(fdiv(ay, ax));
    if (dy < 0) d = 180.0 - d;
    return dx < 0 ? -d : d;
}

int wrapdir(int d) { d = fmod(d + 180.0, 360.0) - 180.0; return d == -180.0 ? 180.0 : d; }

int random32()
{
    rng ^= rng << 13;
    rng ^= rng >>> 17;
    rng ^= rng << 5;
    return rng >>> 1;
}

int randomr(int a, int b)
{
    if (a > b) { int t = a; a = b; b = t; }
    if (((a | b) & 4095) == 0) return a + ((random32() % (((b - a) >> 12) + 1)) << 12);
    return a + random32() % (b - a + 1);
}

int timer() { return ((vbl - timer0) * 1095) >> 4; }

// ================================================================ threads

void endthread()
{
    cur[TON] = 0;
    swapstack(cur, &mainsp);
}

void threadmain()
{
    call(cur[TFN]);
    endthread();
}

// Lets the other scripts and the screen have a turn.
void yield()
{
    if (cur[TWARP] && vbl - framevbl < 20) return;
    swapstack(cur, &mainsp);
}

void startfn(int o, int fn)
{
    int i;
    for (i = 0; i < MAXTH; i++)
    {
        int t = th + i * TWORDS * 4;
        if (t[TON] && t[TOBJ] == o && t[TFN] == fn) t[TON] = 0;
    }
    for (i = 0; i < MAXTH; i++)
    {
        int t = th + i * TWORDS * 4;
        if (t[TON] == 0 && t != cur)
        {
            int s = stacks + (i + 1) * STACK - 40;
            int k;
            for (k = 0; k < 8; k++) s[k] = 0;
            s[8] = &threadmain;
            t[TSP] = s; t[TOBJ] = o; t[TFN] = fn; t[TON] = 1; t[TTAG] = tag; t[TWARP] = 0; t[TVAL] = msgval; t[TFROM] = msgfrom;
            return;
        }
    }
}

// Starts a script for every copy of a sprite, or only for one object.
void startfor(int sprite, int fn, int only)
{
    int i;
    if (only) { if (only[OSPRITE] == sprite) startfn(only, fn); return; }
    for (i = 0; i < MAXOBJ; i++)
    {
        int o = objs + i * OSTRIDE * 4;
        if (o[OUSED] && o[OSPRITE] == sprite) startfn(o, fn);
    }
}

void runthreads()
{
    int i;
    for (i = 0; i < MAXTH; i++)
    {
        int t = th + i * TWORDS * 4;
        if (t[TON] && !restarting)
        {
            cur = t;
            me = t[TOBJ];
            swapstack(&mainsp, t);
        }
    }
    cur = 0;
}

void killthreads(int o, int except)
{
    int i;
    for (i = 0; i < MAXTH; i++)
    {
        int t = th + i * TWORDS * 4;
        if ((o == 0 || t[TOBJ] == o) && t != except) t[TON] = 0;
    }
}

// A custom block that calls itself too deep ends its script instead of crashing the game.
void stackcheck()
{
    int base = stacks + ((cur - th) / (TWORDS * 4)) * STACK;
    if (getsp() - base < 420) endthread();
}

void waitsecs(int s)
{
    int n = fmul(s, 59.83) >> 12;
    int from = vbl;
    do yield(); while (vbl - from < n);
}

void broadcast(int m)
{
    fire(EV_MSG, m, 0);
    if (cur[TON] == 0) endthread();
}

void broadcastwait(int m)
{
    lasttag++;
    int id = lasttag;
    tag = id;
    fire(EV_MSG, m, 0);
    tag = 0;
    if (cur[TON] == 0) endthread();
    int busy = 1;
    while (busy)
    {
        yield();
        busy = 0;
        int i;
        for (i = 0; i < MAXTH; i++)
        {
            int t = th + i * TWORDS * 4;
            if (t[TON] && t[TTAG] == id) busy = 1;
        }
    }
}

void stopall() { killthreads(0, 0); sound(2, 0, 0, 0); endthread(); }
void stopothers() { killthreads(me, cur); }
void restartgame() { restarting = 1; endthread(); }

// ================================================================ objects and clones

void freshobj(int o, int sprite)
{
    int k;
    for (k = 0; k < OSTRIDE; k++) o[k] = 0;
    o[OUSED] = 1;
    o[OSPRITE] = sprite;
    o[ODIR] = 90.0;
    o[OSIZE] = 100.0;
    toplayer++;
    o[OLAYER] = toplayer;
    o[OPCOLOR] = 0x7C00; o[OPSIZE] = 1.0; o[OPHUE] = 66.667; o[OPSAT] = 100.0; o[OPBRIGHT] = 100.0;
}

int newobj(int sprite)
{
    int i;
    for (i = 0; i < MAXOBJ; i++)
    {
        int o = objs + i * OSTRIDE * 4;
        // A sprite of another world keeps its place while it's away (it isn't used then).
        if (o[OUSED] == 0 && orig[o[OSPRITE]] != o)
        {
            freshobj(o, sprite);
            return o;
        }
    }
    return 0;
}

// ================================================================ worlds

int world;          // the world the game is in
int worldgo;        // 1 + the world to go to after this picture, or 0
int worldafter;     // 1 + the world that comes after the loading screen, or 0
int worldfrom;      // when the loading screen started
int loadworld;      // 1 + the world that shows while another one loads, or 0
int loadframes;

void goworld(int w) { if (WORLDS) worldgo = w + 1; }
void setloading(int w, int secs) { if (WORLDS) { loadworld = w + 1; loadframes = fmul(clamp(secs, 0, 600.0), 59.83) >> 12; } }
int loadingpct()
{
    if (worldafter == 0 || loadframes <= 0) return 100.0;
    return clamp(((vbl - worldfrom) * 100 / loadframes) << 12, 0, 100.0);
}

// The world's own costumes go into the picture memory, after the ones of the sprites that are in every world.
void worldtiles(int w)
{
    int s;
    if (WORLDS == 0 || worldbytes[w] == 0) return;
    for (s = 0; s < 2; s++) dmacopy(objtiles + worldtile[w], 0x06400000 + s * 0x200000 + SHAREDBYTES, worldbytes[w]);
}

void enterworld(int w, int go)
{
    int i;
    world = w;
    // The sprites of worlds stop, their clones go, and they all start again where they were put.
    for (i = 0; i < MAXOBJ; i++)
    {
        int o = objs + i * OSTRIDE * 4;
        if (o[OUSED] && sprworld[o[OSPRITE]] >= 0) { killthreads(o, 0); if (o[OCLONE]) o[OUSED] = 0; }
    }
    for (i = 1; i < NSPRITES; i++)
    {
        int p = orig[i];
        if (p && sprworld[i] >= 0)
        {
            killthreads(p, 0);
            freshobj(p, i);
            place(i);
            if (sprworld[i] != w) p[OUSED] = 0;
        }
    }
    // Nothing of the old world shows with the new pictures until the next picture is drawn.
    for (i = 0; i < 2048; i += 8) w16(0x07000000 + i, 0x200);
    worldtiles(w);
    if (go) fire(EV_WORLD, w, 0);
}

// After the scripts had their turn: going to another world, or on from the loading screen.
void worldframe()
{
    if (worldgo)
    {
        int w = worldgo - 1;
        worldgo = 0;
        worldafter = 0;
        if (loadworld && loadworld - 1 != w && loadframes > 0) { enterworld(loadworld - 1, 1); worldafter = w + 1; worldfrom = vbl; }
        else enterworld(w, 1);
    }
    else if (worldafter && vbl - worldfrom >= loadframes)
    {
        int next = worldafter - 1;
        worldafter = 0;
        enterworld(next, 1);
    }
}

// sprite < 0: a clone of myself. When all 64 places are taken nothing happens.
void clone(int sprite)
{
    int from = sprite < 0 ? me : orig[sprite];
    if (from == 0 || from[OUSED] == 0) return;
    int o = newobj(from[OSPRITE]);
    if (o == 0) return;
    int k;
    for (k = 0; k < OSTRIDE; k++) o[k] = from[k];
    o[OCLONE] = 1;
    o[OSHARE] = 0;
    o[OSAY] = 0;
    fire(EV_CLONE, 0, o);
}

void deleteclone()
{
    if (me[OCLONE] == 0) return;
    killthreads(me, 0);
    me[OUSED] = 0;
    endthread();
}

// ================================================================ motion

void movesteps(int n)
{
    me[OX] += fmul(n, fsin(me[ODIR]));
    if (me[OMODEL]) me[OZ] += fmul(n, fcos(me[ODIR]));
    else me[OY] += fmul(n, fcos(me[ODIR]));
}

void turn(int d) { me[ODIR] = wrapdir(me[ODIR] + d); }
void pointdir(int d) { me[ODIR] = wrapdir(d); }
void gotoxy(int x, int y) { me[OX] = x; me[OY] = y; }
void pointat(int x, int y) { me[ODIR] = direction(x - me[OX], y - me[OY]); }
void gotoobj(int o) { if (o) { me[OX] = o[OX]; me[OY] = o[OY]; me[OZ] = o[OZ]; me[OSCREEN] = o[OSCREEN]; } }
void pointobj(int o)
{
    if (o == 0) return;
    if (me[OMODEL]) me[ODIR] = direction(o[OX] - me[OX], o[OZ] - me[OZ]);
    else pointat(o[OX], o[OY]);
}
void gotorandom() { gotoxy(randomr(-128.0, 127.0), randomr(-96.0, 95.0)); }

void glide(int secs, int x, int y)
{
    int n = fmul(secs, 59.83) >> 12;
    int from = vbl;
    int x0 = me[OX];
    int y0 = me[OY];
    while (vbl - from < n)
    {
        int t = fdiv(vbl - from, n);
        me[OX] = x0 + fmul(x - x0, t);
        me[OY] = y0 + fmul(y - y0, t);
        yield();
    }
    me[OX] = x;
    me[OY] = y;
}

int touchx() { return (tx - 128) << 12; }
int touchy() { return (96 - ty) << 12; }

// Where a sprite's picture is, in screen pixels: bx0..bx1, by0..by1.
int bx0, by0, bx1, by1;
int bounds(int o)
{
    if (o[OMODEL]) return bounds3(o);
    if (sprdefs[o[OSPRITE] * 2 + 1] == 0) return 0;
    int c = costumes + (sprdefs[o[OSPRITE] * 2] + o[OCOST]) * CW;
    int s = fdiv(o[OSIZE], 100.0);
    int l = c[C_L]; int t = c[C_T]; int r = c[C_R]; int b = c[C_B];
    if (o[OROT] == 1 && o[ODIR] < 0) { int q = l; l = -r; r = -q; }
    if (o[OROT] == 0 && o[ODIR] != 90.0)
    {
        int sn = fsin(o[ODIR] - 90.0);
        int cs = fcos(o[ODIR] - 90.0);
        int mx = ((l + r) * cs - (t + b) * sn) >> 1;
        int my = ((l + r) * sn + (t + b) * cs) >> 1;
        sn = fabs(sn);
        cs = fabs(cs);
        int hw = ((r - l) * cs + (b - t) * sn) >> 1;
        int hh = ((r - l) * sn + (b - t) * cs) >> 1;
        l = (mx - hw) >> 12; r = (mx + hw) >> 12; t = (my - hh) >> 12; b = (my + hh) >> 12;
    }
    int cx = 128 + ((o[OX] + 2048) >> 12);
    int cy = 96 - ((o[OY] + 2048) >> 12);
    bx0 = cx + ((l * s) >> 12);
    bx1 = cx + ((r * s) >> 12);
    by0 = cy + ((t * s) >> 12);
    by1 = cy + ((b * s) >> 12);
    return 1;
}

void bounce()
{
    if (!bounds(me)) return;
    int dx = fsin(me[ODIR]);
    int dy = fcos(me[ODIR]);
    int hit = 0;
    if (bx0 < 0) { dx = fabs(dx); me[OX] -= bx0 << 12; hit = 1; }
    if (bx1 > 256) { dx = -fabs(dx); me[OX] -= (bx1 - 256) << 12; hit = 1; }
    if (by0 < 0) { dy = -fabs(dy); me[OY] += by0 << 12; hit = 1; }
    if (by1 > 192) { dy = fabs(dy); me[OY] += (by1 - 192) << 12; hit = 1; }
    if (hit) me[ODIR] = direction(dx, dy);
}

// ================================================================ sensing

int touchingedge() { return bounds(me) ? bx0 < 0 || by0 < 0 || bx1 > 256 || by1 > 192 : 0; }

int under(int o, int x, int y)
{
    if (o[OSHOW] == 0 || !bounds(o)) return 0;
    return x >= bx0 && x < bx1 && y >= by0 && y < by1;
}

int touchingstylus() { return tdown && me[OSCREEN] == 1 ? under(me, tx, ty) : 0; }

int touching(int sprite)
{
    int i;
    if (me[OSHOW] == 0) return 0;
    if (me[OMODEL])
    {
        for (i = 0; i < MAXOBJ; i++)
        {
            int p = objs + i * OSTRIDE * 4;
            if (p[OUSED] && p != me && p[OSPRITE] == sprite && p[OSHOW] && touching3(me, p)) return 1;
        }
        return 0;
    }
    if (!bounds(me)) return 0;
    int x0 = bx0; int y0 = by0; int x1 = bx1; int y1 = by1;
    for (i = 0; i < MAXOBJ; i++)
    {
        int o = objs + i * OSTRIDE * 4;
        if (o[OUSED] && o != me && o[OSPRITE] == sprite && o[OSHOW] && o[OMODEL] == 0 && o[OSCREEN] == me[OSCREEN] && bounds(o))
            if (x0 < bx1 && bx0 < x1 && y0 < by1 && by0 < y1) return 1;
    }
    return 0;
}

int distanceto(int o) { if (o && me[OMODEL]) return distance3(o); return o ? hypot(o[OX] - me[OX], o[OY] - me[OY]) : 10000.0; }
int distancetouch() { return hypot(touchx() - me[OX], touchy() - me[OY]); }

// ================================================================ looks

void setcostume(int n)
{
    int count = sprdefs[me[OSPRITE] * 2 + 1];
    if (count == 0) return;
    n = ((n >> 12) - 1) % count;
    if (n < 0) n += count;
    me[OCOST] = n;
}

// An animation that keeps time: shows costumes a to b, however slow the game is.
void playcostumes(int a, int b, int secs)
{
    int d = b < a ? -1 : 1;
    int n = (((b - a) * d) >> 12) + 1;
    int total = imax(1, fmul(secs, 59.83) >> 12);
    int from = vbl;
    do
    {
        int k = ((vbl - from) * n) / total;
        if (k >= n) k = n - 1;
        setcostume(a + ((k * d) << 12));
        yield();
    } while (vbl - from < total - RATE);
    setcostume(b);
}

void setsize(int s) { me[OSIZE] = clamp(s, 5.0, 800.0); }
void setghost(int g) { me[OGHOST] = clamp(g, 0, 100.0); }
void tofront() { toplayer++; me[OLAYER] = toplayer; }
void toback() { botlayer--; me[OLAYER] = botlayer; }

int backnow[2];
int backnew[2];
void backdrop(int screen, int n)
{
    int count = bdcount();
    n = ((n >> 12) - 1) % count;
    if (n < 0) n += count;
    if (backnew[screen] == n) return;
    backnew[screen] = n;
    fire(EV_BACKDROP, n, 0);
    if (cur[TON] == 0) endthread();
}

void playbackdrops(int screen, int a, int b, int secs)
{
    int d = b < a ? -1 : 1;
    int n = (b - a) * d + 1;
    int total = imax(1, fmul(secs, 59.83) >> 12);
    int from = vbl;
    do
    {
        int k = ((vbl - from) * n) / total;
        if (k >= n) k = n - 1;
        backdrop(screen, (a + k * d + 1) << 12);
        yield();
    } while (vbl - from < total - RATE);
    backdrop(screen, (b + 1) << 12);
}

// A backdrop that was made smaller to save room: w pixels wide, stretched over the whole screen.
void stretchdrop(int src, int vram, int w)
{
    int last = -1;
    int step = w << 8;
    int y;
    for (y = 0; y < 192; y++)
    {
        int row = ((y * 2 + 1) * w) >> 9;
        int to = vram + y * 256;
        if (row == last) { dmarow(to - 256, to, 256); continue; }
        last = row;
        int from = src + row * w;
        int at = step >> 1;
        int end = to + 256;
        while (to < end)
        {
            int a = r8(from + (at >> 16));
            at += step;
            w16(to, a | r8(from + (at >> 16)) << 8);
            at += step;
            to += 2;
        }
    }
}

// A new backdrop has to be on the screen before it starts drawing the next picture, or you see the top of one and the rest of the other.
// So a small one is copied as it is, and the screen's own hardware stretches it (showeffects). Only with "backdrop scroll" that doesn't
// work, because the hardware goes around after 256 pixels: then it's stretched in main memory first, while the old one is still showing.

int backwide[2];    // how many pixels of video memory go over the whole width
int wideready;      // the screen + 1 that the stretched picture is for

int smalldrop(int s) { int n = backnew[s]; return bdmap(n) && bdwide(n) < 256; }

void preparebackdrop()
{
    int s;
    for (s = 0; s < 2 && wideready == 0; s++)
        if (WIDE && effects[s * 4 + 3] && smalldrop(s) && (backnow[s] != backnew[s] || backwide[s] < 256))
        {
            stretchdrop(bdmap(backnew[s]), widebuf, bdwide(backnew[s]));
            wideready = s + 1;
        }
}

void showbackdrop(int s)
{
    int n = backnew[s];
    int flat = effects[s * 4 + 3] && smalldrop(s);
    if (backnow[s] == n && (flat == 0 || backwide[s] == 256)) return;
    if (WIDE && flat && wideready != s + 1) return; // both screens have a new one: this one comes with the next picture
    backnow[s] = n;
    backwide[s] = 256;
    int pal = 0x05000000 + s * 0x400;
    int vram = 0x06004000 + s * 0x200000;
    int src = bdmap(n);
    if (src)
    {
        dmacopy(bdpal(n), pal, BDCOLORS * 2);
        int w = bdwide(n);
        if (w == 256) dmacopy(src, vram, 49152);
        else if (flat)
        {
            if (WIDE) { dmacopy(widebuf, vram, 49152); wideready = 0; }
            else stretchdrop(src, vram, w);
        }
        else
        {
            backwide[s] = w;
            int end = src + w * (w * 3 / 4);
            while (src < end) { dmarow(src, vram, w); src += w; vram += 256; }
        }
    }
    else dmaclear(vram, 49152);
    w16(pal, bdcolor(n));
}

// ================================================================ building text

int tpos, tend;
void tbegin(int buf, int max) { tpos = buf; tend = buf + max - 1; w8(buf, 0); }
void tchar(int c) { if (tpos < tend) { w8(tpos, c); tpos++; w8(tpos, 0); } }
int tstr(int s) { while (r8(s)) { tchar(r8(s)); s++; } return 0; }

void tint(int v)
{
    if (v >= 10) tint(v / 10);
    tchar('0' + v % 10);
}

// Writes a number with up to 3 decimals: 5, -0.25, 3.333
int tnum(int v)
{
    if (v < 0) { tchar('-'); v = -v; }
    int whole = v >>> 12;
    int f = ((v & 4095) * 1000 + 2048) >> 12;
    if (f >= 1000) { whole++; f = 0; }
    tint(whole);
    if (f == 0) return 0;
    tchar('.');
    tchar('0' + f / 100);
    f = f % 100;
    if (f == 0) return 0;
    tchar('0' + f / 10);
    if (f % 10) tchar('0' + f % 10);
    return 0;
}

int tbool(int v) { return tstr(v ? "true" : "false"); }

// Blocks that look at a text build it in a place of its own first. Those can be inside each other, up to 8 deep.
const TDEEP = 8; const TLONG = 160;
int tdepth;
int tback[16];
byte tplace[1280];
int seq(int a, int b) { return b; }
int tpush()
{
    if (tdepth < TDEEP)
    {
        tback[tdepth * 2] = tpos;
        tback[tdepth * 2 + 1] = tend;
        tbegin(tplace + tdepth * TLONG, TLONG);
    }
    tdepth++;
    return 0;
}
int tpop()
{
    tdepth--;
    if (tdepth >= TDEEP) return tplace + (TDEEP - 1) * TLONG;
    tpos = tback[tdepth * 2];
    tend = tback[tdepth * 2 + 1];
    return tplace + tdepth * TLONG;
}
int tsize(int s) { int n = 0; while (r8(s + n)) n++; return n; }
int tlen() { return tsize(tpop()) << 12; }
int tletter(int n)
{
    int s = tpop();
    n = n >> 12;
    if (n >= 1 && n <= tsize(s)) tchar(r8(s + n - 1));
    return 0;
}
int tsmall(int c) { return c >= 'A' && c <= 'Z' ? c + 32 : c; }
int thas()
{
    int b = tpop();
    int a = tpop();
    while (1)
    {
        int i = 0;
        while (r8(b + i) && tsmall(r8(a + i)) == tsmall(r8(b + i))) i++;
        if (r8(b + i) == 0) return 1;
        if (r8(a) == 0) return 0;
        a++;
    }
    return 0;
}
// The number in a text, or 0 if it isn't one.
int tval()
{
    int s = tpop();
    int minus = 0; int v = 0; int digits = 0;
    while (r8(s) == ' ') s++;
    if (r8(s) == '-') { minus = 1; s++; }
    while (r8(s) >= '0' && r8(s) <= '9') { if (v < 600000) v = v * 10 + r8(s) - '0'; digits++; s++; }
    if (v > 524287) v = 524287;
    v = v << 12;
    if (r8(s) == '.')
    {
        s++;
        int part = 40960000;
        int f = 0;
        while (r8(s) >= '0' && r8(s) <= '9') { part = part / 10; f += part * (r8(s) - '0'); s++; digits++; }
        v += (f + 5000) / 10000;
    }
    while (r8(s) == ' ') s++;
    if (r8(s) || digits == 0) return 0;
    return minus ? -v : v;
}

// ================================================================ the text layer

half smap[1536];    // what's shown: text, then variables and speech bubbles on top
half tmap[1536];    // text placed by the "write" block
byte wbuf[160];
int textcolor[2];

const PAL_TEXT = 0xF000; const PAL_BUBBLE = 0xE000; const PAL_VALUE = 0xD000; const PAL_LABEL = 0xC000;

void put(int screen, int col, int row, int v)
{
    if (col >= 0 && col < 32 && row >= 0 && row < 24) smap[screen * 768 + row * 32 + col] = v;
}

// Writes the text in wbuf, starting at a Scratch position.
void writetext(int screen, int x, int y)
{
    int col = (x + 128.0) >> 15;
    int row = (96.0 - y) >> 15;
    int p = wbuf;
    while (r8(p))
    {
        if (col >= 0 && col < 32 && row >= 0 && row < 24) tmap[screen * 768 + row * 32 + col] = (r8(p) - 31) | PAL_TEXT;
        col++;
        p++;
    }
}

void cleartext(int screen)
{
    int i;
    for (i = 0; i < 768; i++) tmap[screen * 768 + i] = 0;
}

void settextcolor(int screen, int c) { textcolor[screen] = c; }

int monrow[2];
void monitor(int screen, int name, int v)
{
    int row = monrow[screen];
    int col = 1;
    monrow[screen] = row + 1;
    while (r8(name) && col < 20) { put(screen, col, row, (r8(name) + 64) | PAL_LABEL); col++; name++; }
    tbegin(wbuf, 32);
    tchar(' ');
    tnum(v);
    tchar(' ');
    int p = wbuf;
    while (r8(p)) { put(screen, col, row, (r8(p) + 64) | PAL_VALUE); col++; p++; }
}

// A shown block's value, already written as text (like "say" writes it).
int monbuf[12];
void monitortext(int screen, int name, int text)
{
    int row = monrow[screen];
    int col = 1;
    monrow[screen] = row + 1;
    while (r8(name) && col < 20) { put(screen, col, row, (r8(name) + 64) | PAL_LABEL); col++; name++; }
    while (r8(text) && col < 32) { put(screen, col, row, (r8(text) + 64) | PAL_VALUE); col++; text++; }
}

int mybuf() { return saybuf + ((me - objs) / (OSTRIDE * 4)) * SAYMAX; }
void say() { me[OSAY] = r8(mybuf()) != 0; me[OSAYID] += 1; }
void saywait(int secs)
{
    say();
    int id = me[OSAYID];
    waitsecs(secs);
    if (me[OSAYID] == id) me[OSAY] = 0;
}

// ================================================================ more looks

void showobj(int o, int v) { if (o) o[OSHOW] = v; }
int isshown(int o) { return o ? o[OSHOW] != 0 : 0; }
int costumesin(int o) { return o ? sprdefs[o[OSPRITE] * 2 + 1] << 12 : 0; }

// Layers as 1, 2, 3... from the back. The stage isn't one.
int layerof(int o)
{
    if (o == 0 || o[OSPRITE] == 0) return 0;
    int n = 1;
    int i;
    for (i = 0; i < MAXOBJ; i++)
    {
        int p = objs + i * OSTRIDE * 4;
        if (p[OUSED] && p[OSPRITE] && p != o && p[OLAYER] < o[OLAYER]) n++;
    }
    return n << 12;
}

void setlayer(int o, int n)
{
    if (o == 0 || o[OSPRITE] == 0) return;
    n = n >> 12;
    if (n < 1) n = 1;
    // Number the others again and leave a gap for this one.
    int count = 0;
    int i;
    int last = 0x80000000;
    while (1)
    {
        int best = 0;
        for (i = 0; i < MAXOBJ; i++)
        {
            int p = objs + i * OSTRIDE * 4;
            if (p[OUSED] && p[OSPRITE] && p != o && p[OLAYER] > last && (best == 0 || p[OLAYER] < best[OLAYER])) best = p;
        }
        if (best == 0) break;
        order[count] = best;
        last = best[OLAYER];
        count++;
    }
    if (n > count + 1) n = count + 1;
    for (i = 0; i < count; i++) w32(order[i] + OLAYER * 4, i + 1 < n ? i + 1 : i + 2);
    o[OLAYER] = n;
    toplayer = count + 1;
    botlayer = 1;
}

int lookof(int o, int k)
{
    if (o == 0) return 0;
    if (k == 0) return o[OSIZE];
    if (k == 1) return (o[OCOST] + 1) << 12;
    if (k == 2) return o[OGHOST];
    if (!bounds(o)) return 0;
    return (k == 3 ? bx1 - bx0 : by1 - by0) << 12;
}

int costumewh(int n, int k)
{
    if (sprdefs[me[OSPRITE] * 2 + 1] == 0) return 0;
    int c = costumes + (sprdefs[me[OSPRITE] * 2] + (n >> 12) - 1) * CW;
    return (k ? c[C_B] - c[C_T] : c[C_R] - c[C_L]) << 12;
}

int clones()
{
    int n = 0;
    int i;
    for (i = 0; i < MAXOBJ; i++) { int o = objs + i * OSTRIDE * 4; if (o[OUSED] && o[OCLONE]) n++; }
    return n << 12;
}

// The costumes' 256 colors, with some of them replaced.
half objcol[256];
int objcolnew, stampnew;
int close5(int a, int b) { return fabs((a & 31) - (b & 31)) <= 2; }
void swapcolor(int a, int b)
{
    int i;
    for (i = 1; i < 256; i++)
    {
        int c = r16(objpal + i * 2);
        if (close5(c, a) && close5(c >> 5, a >> 5) && close5(c >> 10, a >> 10)) objcol[i] = b;
    }
    objcolnew = 1;
    stampnew = 1;
}
void colorsback() { dmacopy(objpal, objcol, 512); objcolnew = 1; stampnew = 1; }

// ================================================================ screen effects: brightness, pixelate, backdrop zoom, backdrop scroll

int effects[8];
void seteffect(int k, int s, int v)
{
    if (s == 2) { seteffect(k, 0, v); seteffect(k, 1, v); return; }
    if (k == 0) v = clamp(v, -100.0, 100.0);
    if (k == 1) v = clamp(v, 0, 100.0);
    if (k == 2) v = clamp(v, 100.0, 800.0);
    if (k == 3) v = fmod(v, 256.0);
    effects[s * 4 + k] = v;
}
void changeeffect(int k, int s, int v)
{
    if (s != 1) seteffect(k, 0, effects[k] + v);
    if (s != 0) seteffect(k, 1, effects[4 + k] + v);
}
void glideeffect(int k, int s, int v, int secs)
{
    int n = fmul(secs, 59.83) >> 12;
    int from = vbl;
    int a = effects[k];
    int b = effects[4 + k];
    while (vbl - from < n)
    {
        int t = fdiv(vbl - from, n);
        if (s != 1) seteffect(k, 0, a + fmul(v - a, t));
        if (s != 0) seteffect(k, 1, b + fmul(v - b, t));
        yield();
    }
    seteffect(k, s, v);
}
void cleareffects()
{
    int i;
    for (i = 0; i < 8; i++) effects[i] = (i & 3) == 2 ? 100.0 : 0;
}

void showeffects(int s)
{
    int io = 0x04000000 + s * 0x1000;
    int e = effects + s * 16;
    int v = ((e[0] >> 12) * 16) / 100;
    w16(io + 0x6C, v > 0 ? 0x4000 | v : v < 0 ? 0x8000 | -v : 0);
    v = ((e[1] >> 12) * 15) / 100;
    w16(io + 0x4C, v * 0x1111);
    int inv = fdiv(100.0, e[2]) >> 4;
    int x = 128 * (256 - inv);
    int y = 96 * (256 - inv);
    int w = backwide[s];
    if (w == 256) x += (e[3] >> 12) << 8;
    else if (w) { inv = (inv * w) >> 8; x = ((x + 128) * w) >> 8; y = ((y + 128) * w) >> 8; }
    w16(io + 0x30, inv);
    w16(io + 0x36, inv);
    w32(io + 0x38, x);
    w32(io + 0x3C, y);
}

// A frame around the screen, made of 8 letters of its own: top, bottom, left, right and the corners.
const FRAME = 208;
int border[8];      // for both screens: how wide, the kind of line, its color, the color of the gaps
int borderold[8];
void setborder(int s, int w, int kind, int a, int b)
{
    if (s == 2) { setborder(0, w, kind, a, b); setborder(1, w, kind, a, b); return; }
    int p = border + s * 16;
    p[0] = clamp(w, 0, 8.0) >> 12; p[1] = kind; p[2] = a; p[3] = b;
}

void showborder(int s)
{
    int p = border + s * 16;
    int q = borderold + s * 16;
    int i;
    int same = 1;
    for (i = 0; i < 4; i++) { if (p[i] != q[i]) same = 0; q[i] = p[i]; }
    if (same || p[0] == 0) return;
    int w = p[0];
    w16(0x050001E4 + s * 0x400, p[2]);
    w16(0x050001FE + s * 0x400, p[3]);
    int t; int x; int y;
    for (t = 0; t < 8; t++)
        for (y = 0; y < 8; y++)
        {
            int row = 0;
            for (x = 0; x < 8; x++)
            {
                int flat = ((t == 0 || t == 4 || t == 5) && y < w) || ((t == 1 || t == 6 || t == 7) && y >= 8 - w);
                int up = ((t == 2 || t == 4 || t == 6) && x < w) || ((t == 3 || t == 5 || t == 7) && x >= 8 - w);
                if (flat || up)
                {
                    int along = flat ? x : y;
                    int line = p[1] == 0 || (p[1] == 1 && (along & 3) < 2) || (p[1] == 2 && along < 5);
                    row |= (line ? 2 : 15) << (x * 4);
                }
            }
            w32(0x06000000 + s * 0x200000 + (FRAME + t) * 32 + y * 4, row);
        }
}

void framecell(int s, int at, int t) { at += s * 768; if (smap[at] == 0) smap[at] = (FRAME + t) | PAL_TEXT; }
void drawborder(int s)
{
    if (border[s * 4] == 0) return;
    int i;
    framecell(s, 0, 4); framecell(s, 31, 5); framecell(s, 736, 6); framecell(s, 767, 7);
    for (i = 1; i < 31; i++) { framecell(s, i, 0); framecell(s, 736 + i, 1); }
    for (i = 1; i < 23; i++) { framecell(s, i * 32, 2); framecell(s, i * 32 + 31, 3); }
}

int lstart[5];
int llen[5];
void bubble(int o)
{
    int p = saybuf + ((o - objs) / (OSTRIDE * 4)) * SAYMAX;
    int lines = 0;
    int w = 1;
    // Break into lines of up to 18 letters, at spaces when possible.
    while (r8(p) && lines < 5)
    {
        int n = 0;
        int space = 0;
        while (r8(p + n) && n < 18) { if (r8(p + n) == ' ') space = n; n++; }
        if (r8(p + n) && r8(p + n) != ' ' && space) n = space;
        lstart[lines] = p;
        llen[lines] = n;
        w = imax(w, n);
        lines++;
        p += n;
        while (r8(p) == ' ') p++;
    }
    int s = o[OSCREEN];
    int bottom = 12;
    int col = 8;
    if (bounds(o)) { bottom = by0 >> 3; col = ((bx0 + bx1) >> 4) + 1; }
    int tail = 1;
    if (bottom < lines + 3) { bottom = lines + 3; tail = 0; }
    if (bottom > 23) bottom = 23;
    col = clamp(col, 0, 30 - w);
    int top = bottom - lines - 3;
    int i; int k;
    put(s, col, top, 192 | PAL_BUBBLE);
    put(s, col + w + 1, top, 194 | PAL_BUBBLE);
    put(s, col, top + lines + 1, 197 | PAL_BUBBLE);
    put(s, col + w + 1, top + lines + 1, 199 | PAL_BUBBLE);
    for (k = 1; k <= w; k++)
    {
        put(s, col + k, top, 193 | PAL_BUBBLE);
        put(s, col + k, top + lines + 1, (k == 1 && tail ? 200 : 198) | PAL_BUBBLE);
    }
    if (tail) put(s, col + 1, top + lines + 2, 201 | PAL_BUBBLE);
    for (i = 0; i < lines; i++)
    {
        put(s, col, top + 1 + i, 195 | PAL_BUBBLE);
        put(s, col + w + 1, top + 1 + i, 196 | PAL_BUBBLE);
        for (k = 0; k < w; k++) put(s, col + 1 + k, top + 1 + i, ((k < llen[i] ? r8(lstart[i] + k) : ' ') + 64) | PAL_BUBBLE);
    }
}

// ================================================================ drawing sprites

half oam[1024];
int nobj[2];
int naff[2];
int blend[2];
int order[MAXOBJ];

// One DS sprite of a sprite's picture: the whole costume, or a piece of a big one. c: its tile, shape, size, w and h.
void drawpart(int o, int c, int cx, int cy, int aff, int dbl, int flip)
{
    int s = o[OSCREEN];
    int n = nobj[s];
    if (n >= 128) return;
    int w = c[C_W];
    int h = c[C_H];
    int a0 = (c[C_SHAPE] << 14) | 0x2000;
    int a1 = c[C_SIZE] << 14;
    if (aff >= 0)
    {
        a0 |= 0x100;
        a1 |= aff << 9;
        if (dbl && cy + h <= 256)
        {
            // Double-size box, so corners aren't cut off.
            a0 |= 0x200;
            w = w * 2;
            h = h * 2;
        }
    }
    else if (flip) a1 |= 0x1000;
    int x = cx - (w >> 1);
    int y = cy - (h >> 1);
    if (x >= 256 || y >= 192 || x + w <= 0 || y + h <= 0) return;
    if (o[OGHOST] > 0)
    {
        a0 |= 0x400;
        blend[s] = o[OGHOST];
    }
    if (effects[s * 4 + 1] > 6.0) a0 |= 0x1000;
    int e = s * 512 + n * 4;
    oam[e] = a0 | (y & 255);
    oam[e + 1] = a1 | (x & 511);
    oam[e + 2] = c[C_TILE] | 0x400;
    nobj[s] = n + 1;
}

void drawobj(int o)
{
    int s = o[OSCREEN];
    int c = costumes + (sprdefs[o[OSPRITE] * 2] + o[OCOST]) * CW;
    int turned = o[OROT] == 0 ? o[ODIR] - 90.0 : 0;
    int flip = o[OROT] == 1 && o[ODIR] < 0;
    int m = naff[s];
    // From the sprite's center to the middle of its picture.
    int mx = (flip ? c[C_CX] : -c[C_CX]) << 12;
    int my = -c[C_CY] << 12;
    if (mx || my)
    {
        if (turned != 0)
        {
            int tc = fcos(turned);
            int ts = fsin(turned);
            int qx = fmul(mx, tc) - fmul(my, ts);
            my = fmul(mx, ts) + fmul(my, tc);
            mx = qx;
        }
        if (o[OSIZE] != 100.0) { int z = fdiv(o[OSIZE], 100.0); mx = fmul(mx, z); my = fmul(my, z); }
    }
    int fx = o[OX] + mx;
    int fy = o[OY] - my;
    int cx = 128 + ((fx + 2048) >> 12);
    int cy = 96 - ((fy + 2048) >> 12);
    if (cx < -600 || cx > 900 || cy < -600 || cy > 800) return;
    if (o[OGHOST] >= 99.0) return;
    int aff = -1;
    int dbl = 0;
    if ((turned != 0 || o[OSIZE] != 100.0) && m < 32)
    {
        naff[s] = m + 1;
        aff = m;
        dbl = turned != 0 || o[OSIZE] > 100.0;
        int inv = fdiv(100.0, o[OSIZE]);
        // To the nearest 1/256: rounding down would slant a quarter turn a little.
        int cs = (fmul(fcos(turned), inv) + 8) >> 4;
        int sn = (fmul(fsin(turned), inv) + 8) >> 4;
        int at = s * 512 + m * 16;
        oam[at + 3] = flip ? -cs : cs;
        oam[at + 7] = sn;
        oam[at + 11] = -sn;
        oam[at + 15] = cs;
    }
    int np = c[C_NP];
    if (np == 0) { drawpart(o, c, cx, cy, aff, dbl, flip); return; }
    // A big costume: each piece where it belongs, turned and sized together with the others.
    int tc = fcos(turned);
    int ts = fsin(turned);
    int z = fdiv(o[OSIZE], 100.0);
    int p = pieces + c[C_P1] * PW;
    int k;
    for (k = 0; k < np; k++)
    {
        int dx = (flip ? -p[P_DX] : p[P_DX]) << 12;
        int dy = p[P_DY] << 12;
        if (turned != 0) { int qx = fmul(dx, tc) - fmul(dy, ts); dy = fmul(dx, ts) + fmul(dy, tc); dx = qx; }
        if (o[OSIZE] != 100.0) { dx = fmul(dx, z); dy = fmul(dy, z); }
        drawpart(o, p, 128 + ((fx + dx + 2048) >> 12), 96 - ((fy - dy + 2048) >> 12), aff, dbl, flip);
        p += PW;
    }
}

void draw()
{
    int i; int k;
    int n = 0;
    for (i = 0; i < 2; i++) { nobj[i] = 0; naff[i] = 0; blend[i] = 0; monrow[i] = 1; }
    for (i = 0; i < 1024; i += 4) oam[i] = 0x200;
    // Sort front to back.
    for (i = 0; i < MAXOBJ; i++)
    {
        int o = objs + i * OSTRIDE * 4;
        if (o[OUSED] && o[OSHOW])
        {
            k = n;
            while (k > 0 && r32(order[k - 1] + OLAYER * 4) < o[OLAYER]) { order[k] = order[k - 1]; k--; }
            order[k] = o;
            n++;
        }
    }
    for (i = 0; i < n; i++) if (r32(order[i] + OMODEL * 4) == 0 && sprdefs[r32(order[i] + OSPRITE * 4) * 2 + 1]) drawobj(order[i]);
    dmacopy(tmap, smap, 3072);
    drawborder(0);
    drawborder(1);
    monitors();
    for (i = n - 1; i >= 0; i--) { int o = order[i]; if (o[OSAY]) bubble(o); }
    kbdraw();
}

void present()
{
    dmacopy(oam, 0x07000000, 2048);
    dmacopy(smap, 0x06003800, 1536);
    dmacopy(smap + 1536, 0x06203800, 1536);
    int s;
    for (s = 0; s < 2; s++)
    {
        int io = 0x04000000 + s * 0x1000;
        int b = 16 - ((blend[s] >> 12) * 16) / 100;
        w16(io + 0x50, 0x3F00);
        w16(io + 0x52, b | ((16 - b) << 8));
        w16(0x050001E2 + s * 0x400, textcolor[s]);
        if (picpresent(s) == 0) showbackdrop(s);
        showeffects(s);
        picstretch(s);
        showborder(s);
        if (objcolnew) dmacopy(objcol, 0x05000200 + s * 0x400, 512);
    }
    objcolnew = 0;
}

// ================================================================ sound

void sound(int op, int a, int b, int c)
{
    int w = SH[SH_WR];
    if (w - SH[SH_RD] >= 32) return;
    int e = SH + (SH_RING + (w & 31) * 4) * 4;
    e[0] = op; e[1] = a; e[2] = b; e[3] = c;
    SH[SH_WR] = w + 1;
}

int volume;
void setvolume(int v) { volume = clamp(v, 0, 100.0); sound(4, (volume >> 12) * 127 / 100, 0, 0); }

void playnote(int note, int secs)
{
    note = clamp(note >> 12, 36, 119);
    sound(3, notetab[note], imax(1, fmul(secs, 59.83) >> 12), 0);
    waitsecs(secs);
}

// ================================================================ lists: [0] = length, then the items

const LISTMAX = 200;
int lindex(int l, int i) { i = i >> 12; return i >= 1 && i <= l[0] ? i : 0; }
int lget(int l, int i) { i = lindex(l, i); return i ? l[i] : 0; }
void ladd(int l, int v) { if (l[0] < LISTMAX) { l[0] += 1; l[l[0]] = v; } }
void lset(int l, int i, int v) { i = lindex(l, i); if (i) l[i] = v; }
void ldel(int l, int i)
{
    i = lindex(l, i);
    if (i == 0) return;
    while (i < l[0]) { l[i] = l[i + 1]; i++; }
    l[0] -= 1;
}
void lins(int l, int i, int v)
{
    i = i >> 12;
    if (i < 1 || i > l[0] + 1 || l[0] >= LISTMAX) return;
    int k = l[0] + 1;
    while (k > i) { l[k] = l[k - 1]; k--; }
    l[i] = v;
    l[0] += 1;
}
int lfind(int l, int v)
{
    int i;
    for (i = 1; i <= l[0]; i++) if (l[i] == v) return i << 12;
    return 0;
}

// ================================================================ the game loop

void readinput()
{
    oldkeys = keys;
    oldtdown = tdown;
    keys = (~r16(0x04000130) & 0x3FF) | ((SH[SH_XY] & 3) << 10);
    tdown = SH[SH_TDOWN];
    if (tdown) { tx = SH[SH_TX]; ty = SH[SH_TY]; }
    rng += keys + tx * 7;
    if (rng == 0) rng = 1;
}

// ---- dragging sprites with the stylus ("set drag mode")
int dragged;
int dragdx; int dragdy;
void dragframe()
{
    if (tdown == 0 || (dragged && (dragged[OUSED] == 0 || dragged[OSHOW] == 0))) { dragged = 0; if (tdown == 0) return; }
    if (dragged) { dragged[OX] = ((tx - 128) << 12) + dragdx; dragged[OY] = ((96 - ty) << 12) + dragdy; return; }
    if (oldtdown) return;
    // Just touched: the draggable sprite most in front under the stylus.
    int i;
    int top = 0;
    for (i = 0; i < MAXOBJ; i++)
    {
        int o = objs + i * OSTRIDE * 4;
        if (o[OUSED] && o[ODRAG] && o[OSCREEN] == 1 && o[OMODEL] == 0 && under(o, tx, ty) && (dragged == 0 || o[OLAYER] > top)) { dragged = o; top = o[OLAYER]; }
    }
    if (dragged) { dragdx = dragged[OX] - ((tx - 128) << 12); dragdy = dragged[OY] - ((96 - ty) << 12); }
}

int keydown(int k) { return k == 12 ? keys != 0 : (keys >> k) & 1; }

void events()
{
    int down = keys & ~oldkeys;
    int up = oldkeys & ~keys & ~heldatstart;
    heldatstart &= keys;
    int k;
    if (typing()) { watch(); return; }
    for (k = 0; k < 12; k++)
    {
        if ((down >> k) & 1) { fire(EV_KEY, k, 0); fire(EV_KEY, 12, 0); }
        if ((up >> k) & 1) fire(EV_RELEASE, k, 0);
    }
    watch();
    if (tdown && !oldtdown)
    {
        fire(EV_TOUCH, 0, 0);
        int best = 0;
        int i;
        for (i = 0; i < MAXOBJ; i++)
        {
            int o = objs + i * OSTRIDE * 4;
            if (o[OUSED] && o[OSCREEN] == 1 && under(o, tx, ty))
                if (best == 0 || o[OLAYER] > best[OLAYER]) best = o;
        }
        if (best) fire(EV_TAP, 0, best);
    }
}

void begin()
{
    int i;
    restarting = 0;
    killthreads(0, 0);
    for (i = 0; i < MAXOBJ; i++) w32(objs + i * OSTRIDE * 4, 0);
    for (i = 0; i < NSPRITES; i++) orig[i] = 0;
    begin3();
    cleareffects();
    colorsback();
    for (i = 0; i < 8; i++) border[i] = 0;
    beginpen();
    netreset();
    beginextras();
    toplayer = 0;
    botlayer = 0;
    timer0 = vbl;
    for (i = 0; i < 2; i++) { cleartext(i); textcolor[i] = 0x7FFF; backnew[i] = 0; }
    sound(2, 0, 0, 0);
    setvolume(100.0);
    world = 0; worldgo = 0; worldafter = 0; loadworld = 0;
    setup();
    if (WORLDS) enterworld(0, 0);
    fire(EV_START, 0, 0);
    if (WORLDS) fire(EV_WORLD, 0, 0);
}

void main()
{
    int i; int s;
    for (i = 0; i < 256; i++) SH[i] = 0;
    SH[SH_READY] = MAGIC;

    // Each screen has a 256-color backdrop, sprites and a text layer.
    w16(0x04000304, 0x820F);
    w8(0x04000240, 0x81); w8(0x04000241, 0x82); w8(0x04000242, 0x84); w8(0x04000243, 0x84);
    start3();
    for (s = 0; s < 2; s++)
    {
        int io = 0x04000000 + s * 0x1000;
        // Text is on layer 1, the backdrop on layer 3. In 3D games layer 0 of the top screen is the 3D picture.
        w32(io, 0x00211A15 | (s == 0 && USE3D ? 0x108 : 0));
        w16(io + 8, 1);
        w16(io + 10, 0x0740);
        w16(io + 14, 0x61C3);
        w16(io + 0x30, 0x100); w16(io + 0x32, 0); w16(io + 0x34, 0); w16(io + 0x36, 0x100);
        w32(io + 0x38, 0); w32(io + 0x3C, 0);
        w16(io + 0x6C, 0);
        dmacopy(font, 0x06000000 + s * 0x200000, FONTBYTES);
        dmacopy(fontpal, 0x05000180 + s * 0x400, 128);
        dmacopy(objpal, 0x05000200 + s * 0x400, 512);
        if (OBJBYTES) dmacopy(objtiles, 0x06400000 + s * 0x200000, OBJBYTES);
        backnow[s] = -2;
        startpen(s);
    }

    w32(0x03003FFC, &irq);
    w32(0x03003FF8, 0);
    w16(0x04000004, 8);
    w32(0x04000210, 1);
    w32(0x04000214, -1);
    w32(0x04000208, 1);

    // The clock makes random numbers different every time.
    for (i = 0; i < 4; i++) waitvblank();
    rng = SH[SH_SEC] * 7919 + SH[SH_MIN] * 104729 + SH[SH_HOUR] * 1299709 + 12345;
    // The buttons held right now: "button held?" sees them, but they don't count as pressed when the game starts
    // (the first readinput in the loop makes them the old keys), and letting go of them isn't a release.
    readinput();
    heldatstart = 0xFFF;
    begin();
    if (USE3D) runthreads();
    frame3();
    draw();
    while (1)
    {
        preparebackdrop();
        int late = 1;
        // While it waits for the screen, music files get decoded.
        while (vbl - lastvbl < RATE || hold) { if (musicwork() == 0) waitvblank(); late = 0; }
        // A game that can't keep up gets here while the screen is being drawn, and so does one where decoding music took longer than
        // the time that was left. Changing things now would show half of the old picture and half of the new one (and a picture
        // file or a stretched backdrop would start again lower down), so it waits for the end.
        if ((r16(0x04000004) & 1) == 0) { late = vbl; while (vbl == late) waitvblank(); }
        lastvbl = vbl;
        framevbl = vbl;
        present();
        readinput();
        events();
        dragframe();
        netframe();
        extraframe();
        runthreads();
        if (WORLDS) worldframe();
        if (restarting) { begin(); if (USE3D) runthreads(); }
        netsend();
        penframe();
        frame3();
        draw();
    }
}
