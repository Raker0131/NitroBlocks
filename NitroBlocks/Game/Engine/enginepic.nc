// NitroBlocks game engine: a picture where the backdrop would be. A .bmp file from the memory card, or the music's album cover
// (enginejpg.nc). Like the music, it needs the memory that only a DSi has.

const ARTPIC = 0x02440000;      // the picture: 256 x 192, 2 bytes a pixel
const PICFILE = 0x02470000;     // the file comes through here, in pieces of up to 256 KB
const PIC = 98304;
const JSTACK = 0x03002400;      // JPEG and PNG pictures are made on this stack (in the DTCM), one at a time
int artshow[2];                 // should the screen show it
int artshown[2];                // is it really there
int artstamp[2];                // and which picture that was
int artnow;                     // changes with every new picture
int picramok;                   // 0: not tried yet, 1: the DSi's memory is on, -1: there isn't any
byte pichead[128];

// Is there more memory than a DS has, or is it the same again?
int picbig()
{
    int a = 0x02000000; int b = 0x02400000;
    int old = r32(a);
    int oldb = r32(b);
    w32(b, old ^ 0x5A5A1234);
    int more = r32(a) == old && r32(b) == (old ^ 0x5A5A1234);
    w32(b, oldb);
    w32(a, old);
    return more;
}

// A DSi switches its 16 MB on only when asked.
int picram()
{
    if (picramok) return picramok > 0;
    picramok = -1;
    if (picbig() == 0)
    {
        if ((r32(0x04004008) & 0x80000000) == 0) return 0;
        w32(0x04004008, r32(0x04004008) | 0xC000);
        if (picbig() == 0) return 0;
    }
    picramok = 1;
    return 1;
}

// A new picture is in ARTPIC (or none, if it didn't work): screen s (0 top, 1 bottom, 2 both) shows it, or its backdrop again.
// In 3D games the top screen is the 3D picture.
void picput(int s, int ok)
{
    // In 3D games the top screen shows the 3D, which hides pictures: then "did it work?" says no.
    if (s == 0 && USE3D) { ok = 0; worked = 0; }
    if (ok) artnow += 1;
    if (s != 1 && USE3D == 0) artshow[0] = ok;
    if (s != 0) artshow[1] = ok;
}

void pichide(int s)
{
    if (s != 1) artshow[0] = 0;
    if (s != 0) artshow[1] = 0;
}

// Opens .bmp files of any size, with 8, 16, 24 or 32 bits. They're made to fit, with black at the sides.
// For a .jpg or .png file it only reads the first piece, and says which it is (2: JPEG, 3: PNG): those are made in enginejpg.nc.
half bmpcolors[256];
int doloadpic(int path, int nothing)
{
    int x; int y;
    if (findfile(path) == 0 || (ekind & 16)) return 0;
    ropen(ecluster, esize);
    // The file goes through this memory in big pieces.
    int row = PICFILE;
    int have = rtake(row, 262144);
    if (have >= 8 && r8(row) == 0xFF && r8(row + 1) == 0xD8) { picstream(row, have); return 2; }
    if (have >= 8 && r32(row) == 0x474E5089) { picstream(row, have); return 3; }
    if (have < 60 || get16(row) != 0x4D42) return 0;
    for (x = 0; x < 54; x++) pichead[x] = r8(row + x);
    int start = get32(pichead + 10); int more = get32(pichead + 14);
    int w = get32(pichead + 18); int h = get32(pichead + 22);
    int bits = get16(pichead + 28); int packed = get32(pichead + 30);
    int down = h < 0;
    if (down) h = -h;
    if (w < 1 || h < 1 || w > 8192 || h > 8192 || start < 54 || start > 70000 || start > have) return 0;
    if (bits != 8 && bits != 16 && bits != 24 && bits != 32) return 0;
    if (packed != 0 && packed != 3) return 0;
    int green6 = bits == 16 && packed == 3 && get32(row + 58) == 0x7E0;
    // The colors are needed until the end.
    if (bits == 8) for (x = 0; x < 256; x++)
    {
        int p = row + 14 + more + x * 4;
        bmpcolors[x] = r8(p + 2) >> 3 | (r8(p + 1) >> 3) << 5 | (r8(p) >> 3) << 10;
    }
    int at = start;
    int wide = (w * bits + 31 >> 5) << 2;
    int to = ARTPIC;
    for (x = 0; x < PIC; x += 4) w32(to + x, 0x80008000);
    int tw = 256; int th = h * 256 / w;
    if (th > 192) { th = 192; tw = w * 192 / h; }
    if (tw < 1) tw = 1;
    if (th < 1) th = 1;
    int left = 256 - tw >> 1; int top = 192 - th >> 1;
    int step = (w << 12) / tw;
    int ty = 0;
    int want = down ? 0 : th - 1;
    for (y = 0; y < h; y++)
    {
        if (at + wide > have)
        {
            int cut = at & ~511;
            dmacopy(row + cut, row, have - cut);
            have -= cut;
            at -= cut;
            have += rtake(row + have, 262144);
            if (at + wide > have) break;
        }
        int line = row + at;
        at += wide;
        int real = down ? y : h - 1 - y;
        while (want >= 0 && want < th && want * h / th == real)
        {
            int put = to + (top + want) * 512 + left * 2;
            int sx = 0;
            for (x = 0; x < tw; x++)
            {
                int c;
                int k = sx >> 12;
                if (bits == 24 || bits == 32)
                {
                    int p = line + k * (bits >> 3);
                    c = r8(p + 2) >> 3 | (r8(p + 1) >> 3) << 5 | (r8(p) >> 3) << 10;
                }
                else if (bits == 8)
                    c = bmpcolors[r8(line + k)];
                else
                {
                    int v = get16(line + k * 2);
                    c = green6 ? v >> 11 | ((v >> 6) & 31) << 5 | (v & 31) << 10 : ((v >> 10) & 31) | (v & 0x3E0) | (v & 31) << 10;
                }
                w16(put, 0x8000 | c);
                put += 2;
                sx += step;
            }
            want += down ? 1 : -1;
        }
    }
    return 1;
}

// "show picture file ... on screen s"
void picshow(int s)
{
    int path = tpop();
    worked = 0;
    if (picram() && cardready())
    {
        jstart();
        int kind = onbig(&doloadpic, path, 0);
        if (kind == 1) worked = 1;
        else if (kind == 2) worked = bigcall(JSTACK, &dojpeg, jp, jend - jp) && jabort == 0;
        else if (kind == 3) worked = bigcall(JSTACK, &dopng, 0, 0) && jabort == 0;
        jstop();
    }
    picput(s, worked);
}

// Every picture: it goes where the backdrop would be. With the pen only every second row fits, and the screen makes it twice as high.
int picpresent(int s)
{
    int io = 0x04000000 + s * 0x1000;
    if (artshow[s] == 0)
    {
        if (artshown[s])
        {
            artshown[s] = 0;
            w16(io + 14, 0x61C3);
            backnow[s] = -2;
        }
        return 0;
    }
    if (artshown[s] && artstamp[s] == artnow) return 1;
    artshown[s] = 1;
    artstamp[s] = artnow;
    backwide[s] = 256;
    int to = 0x06004000 + s * 0x200000;
    if (PENUSED)
    {
        int y;
        for (y = 0; y < 96; y++) dmacopy(ARTPIC + y * 1024, to + y * 512, 512);
    }
    else dmacopy(ARTPIC, to, PIC);
    w16(io + 14, 0x61C7);
    return 1;
}

void picstretch(int s)
{
    if (PENUSED == 0 || artshown[s] == 0) return;
    int io = 0x04000000 + s * 0x1000;
    int e = effects + s * 16;
    int inv = fdiv(100.0, e[2]) >> 4;
    w16(io + 0x36, inv >> 1);
    w32(io + 0x3C, 96 * (256 - inv) >> 1);
}
