// NitroBlocks game engine: 3D models that stay in the game's own .nds file until a block loads them into memory,
// like big games on a disc do. Uses enginecard.nc and engine3d.nc.
//
// The game builder puts the models at the end of the .nds file, each in a few sizes (the whole model and simpler ones),
// with a last block that says "NBSTREAM", this game's STREAMID, and where the models start. It adds:
// streams: for every model that's kept in the file, SW words: its number in the models table, how many sizes, (S_SEC) its section
//          or -1, then (from SL on) for every size: where it is from the start of the models, bytes, words, polygons, corners, scale.
//          A section's backdrops and sounds are one more of them, with -1 for the model and only one size.
// secstop(s): stops the sounds of a section; bdsec(n): the section of backdrop n, or -1.
// STREAMS: how many there are.

const SW = 56;          // words for each model
const S_MODEL = 0; const S_SIZES = 1; const S_STATE = 2; const S_AT = 3; const S_SIZE = 4; const S_DONE = 5; const S_SEC = 6;
const SL = 8; const SLW = 8;     // where the sizes start, and words for each size
const SPIECE = 32;      // blocks of 512 bytes read for each picture, so the game goes on while a model comes in

int sfile;              // the first place of the game's own file on the card; 0: not looked yet, -1: not found
int ssize, sdata;       // its size, and where the models start in it
int sat, satc;          // the place found last: its number in the file, and which one it is
int heapstart, heapend, bigheap;
int sloading;           // which model is coming in now, + 1
byte sargv[256];        // the file's name, as the menu that started the game says it
byte sblock[512];
int scand[64];          // files that could be this game: their first place and size

// Before anything uses the memory behind the game: the menu leaves the file's name there.
void streambegin()
{
    int i;
    int a = 0x02FFFE70;
    sargv[0] = 0;
    if (r32(a) != 0x5F617267) a = 0x023FFE70;
    if (r32(a) == 0x5F617267)
    {
        int s = r32(a + 4);
        int n = r32(a + 8);
        if (s >= 0x02000000 && s < 0x03000000 && n > 0)
        {
            for (i = 0; i < 255 && r8(s + i); i++) sargv[i] = r8(s + i);
            sargv[i] = 0;
        }
    }
    // A DSi has 16 MB: the models get 7 of them. A DS only has what the game leaves free.
    bigheap = sbigram();
    if (bigheap) { heapstart = 0x02800000; heapend = 0x02F00000; }
    else { heapstart = (textend() + 31) & ~31; heapend = roomend() & ~31; }
    sfile = 0;
    sloading = 0;
    for (i = 0; i < STREAMS; i++)
    {
        int e = streams + i * SW * 4;
        e[S_STATE] = 0; e[S_AT] = 0; e[S_DONE] = 0;
        if (e[S_MODEL] >= 0) w32(models + e[S_MODEL] * MW + M_AWAY * 4, 1);
    }
}

int sramtest()
{
    int a = 0x02000000; int b = 0x02400000;
    int old = r32(a); int oldb = r32(b);
    w32(b, old ^ 0x5A5A1234);
    int more = r32(a) == old && r32(b) == (old ^ 0x5A5A1234);
    w32(b, oldb); w32(a, old);
    return more;
}

int sbigram()
{
    if (sramtest()) return 1;
    if ((r32(0x04004008) & 0x80000000) == 0) return 0;
    w32(0x04004008, r32(0x04004008) | 0xC000);
    return sramtest();
}

// Text files get what's left on a DS: the first 256 KB of the free memory, and the models the rest.
int textend() { if (bigheap) return roomend(); int e = roomstart() + 262144; return e < roomend() ? e : roomend(); }

// ================================================================ reading the game's own file

int splace(int n)
{
    if (n < sat || satc < 2) { sat = 0; satc = sfile; }
    while (sat < n && satc >= 2) { satc = nextplace(satc); sat++; }
    return satc;
}

// Whole blocks from a place in the file (a multiple of 512).
int sread(int off, int to, int blocks)
{
    int cb = percluster << 9;
    while (blocks > 0)
    {
        int c = splace(off / cb);
        if (c < 2) return 0;
        int in = (off >> 9) & (percluster - 1);
        int run = percluster - in;
        if (run > blocks) run = blocks;
        if (readblocks(placelba(c) + in, run, to) == 0) return 0;
        off += run << 9; to += run << 9; blocks -= run;
    }
    return 1;
}

// Is the file at this place this very game? Its last block says so.
int isours(int c, int size)
{
    if (size < 1024 || (size & 511)) return 0;
    sfile = c; sat = 0; satc = c;
    if (sread(size - 512, sblock, 1) == 0) { sfile = 0; return 0; }
    if (sblock[0] != 'N' || sblock[1] != 'B' || sblock[2] != 'S' || sblock[3] != 'T' || sblock[4] != 'R' || sblock[5] != 'E' || sblock[6] != 'A' || sblock[7] != 'M'
        || get32(sblock + 8) != STREAMID) { sfile = 0; return 0; }
    ssize = size;
    sdata = get32(sblock + 12);
    return 1;
}

int endsnds(int s)
{
    int n = tsize(s);
    return n > 4 && r8(s + n - 4) == '.' && lowletter(r8(s + n - 3)) == 'n' && lowletter(r8(s + n - 2)) == 'd' && lowletter(r8(s + n - 1)) == 's';
}

// The .nds files of a folder that could be this game.
int sfolder(int path)
{
    int i;
    int n = 0;
    if (findpath(path, 0) == 0) return 0;
    dopen(atfolder);
    while (n < 32 && dnext())
    {
        if ((ekind & 16) || esize < 1024 || (esize & 511) || endsnds(ename) == 0) continue;
        scand[n * 2] = ecluster; scand[n * 2 + 1] = esize;
        n++;
    }
    for (i = 0; i < n; i++) if (isours(scand[i * 2], scand[i * 2 + 1])) return 1;
    return 0;
}

int dofindself(int a, int b)
{
    // The name the menu gave, like "sd:/roms/nds/Game.nds".
    int p = sargv;
    int i;
    for (i = 0; sargv[i]; i++) if (sargv[i] == ':') p = sargv + i + 1;
    if (sargv[0] && findfile(p) && (ekind & 16) == 0 && isours(ecluster, esize)) return 1;
    // Or it's in one of the usual folders.
    if (sfolder("/")) return 1;
    if (sfolder("/roms/nds/")) return 1;
    if (sfolder("/nds/")) return 1;
    if (sfolder("/roms/")) return 1;
    if (sfolder("/games/")) return 1;
    if (sfolder("/homebrew/")) return 1;
    if (sfolder("/NitroBlocks/")) return 1;
    return 0;
}

int findself()
{
    if (sfile == 0) sfile = cardready() && onbig(&dofindself, 0, 0) ? sfile : -1;
    return sfile > 0;
}

// ================================================================ memory for the models

// The lowest place where n bytes fit between the models that are in.
int sroom(int n)
{
    int i; int j;
    int best = -1;
    for (i = -1; i < STREAMS; i++)
    {
        int p = heapstart;
        if (i >= 0)
        {
            int e = streams + i * SW * 4;
            if (e[S_STATE] == 0) continue;
            p = e[S_AT] + e[SL + e[S_SIZE] * SLW + 1];
        }
        if (p + n > heapend || (best >= 0 && p >= best)) continue;
        int free = 1;
        for (j = 0; j < STREAMS && free; j++)
        {
            int f = streams + j * SW * 4;
            if (f[S_STATE] == 0) continue;
            int q = f[S_AT];
            if (p < q + f[SL + f[S_SIZE] * SLW + 1] && q < p + n) free = 0;
        }
        if (free) best = p;
    }
    return best;
}

int sentry(int model)
{
    int i;
    for (i = 0; i < STREAMS; i++) if (r32(streams + i * SW * 4) == model) return streams + i * SW * 4;
    return 0;
}

void freeentry(int e)
{
    if (e[S_MODEL] >= 0) w32(models + e[S_MODEL] * MW + M_AWAY * 4, 1);
    if (sloading == ((e - streams) / (SW * 4)) + 1) sloading = 0;
    e[S_STATE] = 0;
}

// Finds room for size k of it and puts it in the line for loading.
int loadentry(int e, int k)
{
    freeentry(e);
    e[S_SIZE] = k;
    int at = sroom(e[SL + k * SLW + 1]);
    if (at < 0) return 0;
    e[S_AT] = at; e[S_DONE] = 0; e[S_STATE] = 1;
    return 1;
}

void ramfree(int model) { int e = sentry(model); if (e) freeentry(e); }

// Starts loading a model. unit: 0 for the whole model, else most is how many KB (1) or MB (1024) it may take.
// The biggest size that fits is taken, or the smallest one there is.
void ramload(int model, int most, int unit)
{
    int e = sentry(model);
    worked = 1;
    if (e == 0) return;     // it's in the game itself
    int k = 0;
    int bytes = 0;
    if (unit) bytes = imax(1, unit == 1 ? imax(most, 0) >> 2 : clamp(most, 0, 512.0) << 8);
    if (bytes > 0) while (k < e[S_SIZES] - 1 && e[SL + k * SLW + 1] > bytes) k++;
    if (e[S_STATE] != 0 && e[S_SIZE] == k) return;
    if (findself() == 0 || loadentry(e, k) == 0) worked = 0;
}

int ramin(int model)
{
    int e = sentry(model);
    return e == 0 || e[S_STATE] == 2;
}

// How much room is left, in KB: the biggest piece that's still free.
int ramleft()
{
    int lo = 0; int hi = (heapend - heapstart) >> 10;
    while (lo < hi) { int mid = (lo + hi + 1) >> 1; if (sroom(mid << 10) >= 0) lo = mid; else hi = mid - 1; }
    return lo << 12;
}

// ================================================================ sections: backdrops, sounds and models that come in together

void secload(int sec)
{
    int i;
    worked = 0;
    if (sec < 0 || findself() == 0) return;
    worked = 1;
    for (i = 0; i < STREAMS; i++)
    {
        int e = streams + i * SW * 4;
        if (e[S_SEC] != sec) continue;
        if (e[S_STATE] != 0 && e[S_SIZE] == 0) continue;
        if (loadentry(e, 0) == 0) worked = 0;
    }
}

void secfree(int sec)
{
    int i;
    if (sec < 0) return;
    secstop(sec);
    for (i = 0; i < STREAMS; i++) { int e = streams + i * SW * 4; if (e[S_SEC] == sec) freeentry(e); }
}

int secin(int sec)
{
    int i;
    int n = 0;
    if (sec < 0) return 0;
    for (i = 0; i < STREAMS; i++)
    {
        int e = streams + i * SW * 4;
        if (e[S_SEC] != sec) continue;
        if (e[S_STATE] != 2 || e[S_SIZE] != 0) return 0;
        n++;
    }
    return n > 0;
}

int secpct(int sec)
{
    int i;
    int done = 0; int all = 0;
    for (i = 0; i < STREAMS && sec >= 0; i++)
    {
        int e = streams + i * SW * 4;
        if (e[S_SEC] != sec) continue;
        int bytes = e[SL + 1];
        all += bytes >> 8;
        if (e[S_STATE] == 2 && e[S_SIZE] == 0) done += bytes >> 8;
        else if (e[S_STATE] == 1 && e[S_SIZE] == 0) done += e[S_DONE] >> 8;
    }
    if (all == 0) return 0;
    return ((done * 100) / all) << 12;
}

// Where something of a section is in memory, or 0 while it isn't there.
int secat(int sec, int off)
{
    int i;
    for (i = 0; i < STREAMS; i++)
    {
        int e = streams + i * SW * 4;
        if (e[S_MODEL] == -1 && e[S_SEC] == sec) return e[S_STATE] == 2 ? e[S_AT] + off : 0;
    }
    return 0;
}

int dostream(int e, int a)
{
    int k = e[S_SIZE];
    int s = e + (SL + k * SLW) * 4;
    int bytes = s[1];
    int blocks = (bytes - e[S_DONE] + 511) >> 9;
    if (blocks > SPIECE) blocks = SPIECE;
    if (sread(sdata + s[0] + e[S_DONE], e[S_AT] + e[S_DONE], blocks) == 0) return 0;
    e[S_DONE] += blocks << 9;
    return 1;
}

// After every picture: a piece of what's coming in.
void streamframe()
{
    int i;
    if (sloading == 0)
    {
        for (i = 0; i < STREAMS && sloading == 0; i++) if (r32(streams + i * SW * 4 + S_STATE * 4) == 1) sloading = i + 1;
        if (sloading == 0) return;
    }
    int e = streams + (sloading - 1) * SW * 4;
    if (onbig(&dostream, e, 0) == 0) { e[S_STATE] = 0; sloading = 0; worked = 0; return; }
    int s = e + (SL + e[S_SIZE] * SLW) * 4;
    if (e[S_DONE] < s[1]) return;
    e[S_STATE] = 2;
    sloading = 0;
    if (e[S_MODEL] < 0)
    {
        // A backdrop of it that's on a screen now is shown again, with its picture.
        for (i = 0; i < 2; i++) if (bdsec(backnew[i]) == e[S_SEC]) backnow[i] = -1;
        return;
    }
    int m = models + e[S_MODEL] * MW;
    m[M_AT] = e[S_AT] - mdl;
    m[M_WORDS] = s[2]; m[M_POLYS] = s[3]; m[M_VERTS] = s[4]; m[M_SCALE] = s[5];
    m[M_AWAY] = 0;
}
