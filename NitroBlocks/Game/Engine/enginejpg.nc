// JPEG and PNG pictures: a music file's album cover, or a picture file from the memory card (read a piece at a time, so any size
// works). JPEG: baseline ones whole, progressive ones from their first part (a picture 8 times smaller, which is still enough for
// 192 x 192). Big pictures are made smaller while they're decoded: each 8 x 8 block becomes 1, 2, 4 or 8 pixels across.

int jp, jend, jcache, jcnt;     // reading: where, the end, bits that are read but not used yet, and how many
int jq[256];                    // 4 tables of 64: what each value is multiplied by (in zigzag order)
int jhuf[2464];                 // 8 tables (4 DC, 4 AC) of 308: maxcode[18], valptr[17], mincode[17], then the values
int jw, jh, jncomp, jprog, jri, jhmax, jvmax;
int jcid[4]; int jch[4]; int jcv[4]; int jcq[4]; int jctd[4]; int jcta[4]; int jcpred[4]; int jcsh[4]; int jcsv[4];
int jss, jse, jah, jal;
// Its working pieces are in the ITCM after the MP3 decoder's (fast, like the DTCM). It runs on a stack in the DTCM, between
// what the microphone uses (up to 0x03000C00) and the main stack.
const JCOEF = 0x01007600;        // 64 values of a block
const JTMP = 0x01007700;         // the half-done block
const JCOS = 0x01007800;         // jpgcos (480 bytes)
const JPLANE = 0x01007A00;       // one MCU, each of the 3 colors: up to 16 x 16 (to 0x01007D00)
const JKEEP = 0x01007D00;        // for each value in zigzag order: where it goes in the block, or 255 if it isn't needed
half jfast[4096];
half jxmap[1028];               // where each pixel across goes in the picture (and the one after the last)
half jymap[1028];               // 8 tables of 512: the first 9 bits of a code give its length << 8 | its value (0: longer)
int js;                         // pixels a block becomes across
int jrw, jrh;                   // the size after that
int jto, jtw, jth, jleft, jtop; // where it goes in the picture, and how big

int jb16(int p) { return r8(p) << 8 | r8(p + 1); }

// A picture file comes a piece at a time: this is where the file is (the memory card's reading place, kept apart from the music's).
int jmore;          // 1: more of the file is still on the card
int jrd[3];

// The next piece of the file. The last byte or two of this piece go in front of it, so they can be looked at together.
void jrefill()
{
    int left = jend - jp;
    if (left < 0) left = 0;
    if (left > 256) return;
    int to = PICFILE + 512 - left;
    int i;
    for (i = 0; i < left; i++) w8(to + i, r8(jp + i));
    int a = rcluster; int b = rused; int c = rleft;
    rcluster = jrd[0]; rused = jrd[1]; rleft = jrd[2];
    int n = rtake(PICFILE + 512, 262144 - 512);
    jrd[0] = rcluster; jrd[1] = rused; jrd[2] = rleft;
    rcluster = a; rused = b; rleft = c;
    if (n < 0) n = 0;
    jp = to; jend = PICFILE + 512 + n;
    if (n == 0 || jrd[2] <= 0) jmore = 0;
}

// The file's first piece is at p (n bytes); the rest comes from the card's reading place as it is now.
void picstream(int p, int n)
{
    jp = p; jend = p + n;
    jrd[0] = rcluster; jrd[1] = rused; jrd[2] = rleft;
    jmore = rleft > 0;
}

int jbyte()
{
    if (jp + 1 >= jend) { if (jmore) jrefill(); if (jp >= jend) return 0; }
    int b = r8(jp);
    if (b == 0xFF)
    {
        int c = jp + 1 < jend ? r8(jp + 1) : 0;
        if (c == 0) { jp += 2; return 0xFF; }
        return 0;               // a marker: stays where it is, and the rest are 0 bits
    }
    jp++;
    return b;
}

void jfill() { while (jcnt <= 24) { jcache |= jbyte() << (24 - jcnt); jcnt += 8; } }

int jbits(int n)
{
    if (n == 0) return 0;
    if (jcnt < n) jfill();
    int v = jcache >>> (32 - n);
    jcache <<= n; jcnt -= n;
    return v;
}

// The other 63 values of a block: most of them only have to be read past. Everything busy is in registers (the compiler
// keeps the first 7 values there): the bits, how many, where the bytes are, and the bytes come in here without a call.
int jacfast, jacq;
void jac()
{
    int cache = jcache; int cnt = jcnt; int p = jp; int n = 1; int rs = 0; int s = 0; int v = 0;
    int fast = jacfast; int q = jacq; int end = jend; int z;
    while (n < 64)
    {
        while (cnt <= 24)
        {
            if (p + 1 < end) { v = r8(p); if (v != 0xFF) { cache |= v << (24 - cnt); cnt += 8; p++; continue; } }
            jp = p; jcache = cache; jcnt = cnt; jfill(); p = jp; cache = jcache; cnt = jcnt; end = jend;
            break;
        }
        rs = r16(fast + ((cache >>> 23) << 1));
        if (rs) { cache <<= rs >> 8; cnt -= rs >> 8; rs &= 255; }
        else { jp = p; jcache = cache; jcnt = cnt; rs = jdecode(jhuf + ((fast - jfast) >> 10) * 1232); p = jp; cache = jcache; cnt = jcnt; end = jend; }
        s = rs & 15;
        if (s == 0) { if (rs != 0xF0) break; n += 16; continue; }
        n += rs >> 4;
        if (n > 63) break;
        if (cnt < s) { jp = p; jcache = cache; jcnt = cnt; jfill(); p = jp; cache = jcache; cnt = jcnt; end = jend; }
        z = r8(JKEEP + n);
        if (z < 64)
        {
            v = cache >>> (32 - s);
            if (v < (1 << (s - 1))) v += (-1 << s) + 1;
            w32(JCOEF + z * 4, v * q[n]);
        }
        cache <<= s; cnt -= s;
        n++;
    }
    jp = p; jcache = cache; jcnt = cnt;
}

int jextend(int v, int t) { if (t && v < (1 << (t - 1))) v += (-1 << t) + 1; return v; }

int jdecode(int t)
{
    if (jcnt < 16) jfill();
    int f = r16(jfast + ((t - jhuf) / 1232) * 1024 + ((jcache >>> 23) << 1));
    if (f) { jcache <<= f >> 8; jcnt -= f >> 8; return f & 255; }
    int l;
    for (l = 10; l <= 16; l++)
    {
        int code = jcache >>> (32 - l);
        if (code <= t[l])
        {
            jcache <<= l; jcnt -= l;
            return r8(t + 208 + t[18 + l] + code - t[35 + l]);
        }
    }
    jcache <<= 16; jcnt -= 16;
    return 0;
}

// DHT: lengths and values into a table, and the numbers that find them fast.
int jtable(int p, int end)
{
    while (p + 17 <= end)
    {
        int tc = r8(p) >> 4; int th = r8(p) & 3;
        int t = jhuf + (tc * 4 + th) * 1232;
        int code = 0; int k = 0; int l;
        for (l = 1; l <= 16; l++)
        {
            int n = r8(p + l);
            t[18 + l] = k;
            t[35 + l] = code;
            t[l] = n ? code + n - 1 : -1;
            code = (code + n) << 1;
            k += n;
        }
        if (k > 256 || p + 17 + k > end) return 0;
        for (l = 0; l < k; l++) w8(t + 208 + l, r8(p + 17 + l));
        // The short codes, found in one look.
        int fast = jfast + (tc * 4 + th) * 1024;
        for (l = 0; l < 512; l++) w16(fast + l * 2, 0);
        int n = 0; code = 0;
        for (l = 1; l <= 9; l++)
        {
            int c = r8(p + l);
            int j;
            for (j = 0; j < c; j++)
            {
                int at = code << (9 - l); int e;
                for (e = 0; e < (1 << (9 - l)); e++) w16(fast + (at + e) * 2, l << 8 | r8(p + 17 + n));
                n++; code++;
            }
            code <<= 1;
        }
        p += 17 + k;
    }
    return 1;
}

// Values of one block into pixels: s x s of them, into the plane at "to" (rows of "wide" bytes).
void jidct(int to, int wide, int q)
{
    int x; int y; int u; int v;
    int c = JCOEF;
    if (js == 1) { int p = (c[0] >> 3) + 128; w8(to, p < 0 ? 0 : p > 255 ? 255 : p); return; }
    // Only the js x js slowest waves: the faster ones are finer than a pixel of the smaller picture.
    int n = js;
    int tab = JCOS + (n - 1) * 32;
    int t = JTMP;
    for (v = 0; v < n; v++)
    {
        int row = c + v * 32;
        for (x = 0; x < n; x++)
        {
            int s = 0;
            int cx = tab + x * 32;
            for (u = 0; u < n; u++) s += cx[u] * row[u];
            t[v * 8 + x] = s >> 8;
        }
    }
    for (y = 0; y < n; y++)
    {
        int cy = tab + y * 32;
        for (x = 0; x < n; x++)
        {
            int s = 0;
            for (v = 0; v < n; v++) s += cy[v] * t[v * 8 + x];
            int p = (s >> 16) + 128;
            w8(to + y * wide + x, p < 0 ? 0 : p > 255 ? 255 : p);
        }
    }
}

// One block of component k: its values, then its pixels.
int jblock(int k, int to, int wide)
{
    int i;
    int q = jq + jcq[k] * 256;
    int c = JCOEF;
    int x; int y;
    for (y = 0; y < js; y++) for (x = 0; x < js; x++) c[y * 8 + x] = 0;
    int t = jdecode(jhuf + jctd[k] * 1232);
    if (t > 16) return 0;
    jcpred[k] += jextend(jbits(t), t);
    c[0] = (jcpred[k] << jal) * q[0];
    if (jprog == 0) { jacfast = jfast + (4 + jcta[k]) * 1024; jacq = q; jac(); }
    jidct(to, wide, q);
    return 1;
}

// The pixels of one MCU go into the picture, made to fit.
void jput(int mx, int my)
{
    int w = jhmax * js; int h = jvmax * js;
    int x; int y;
    int xm = jxmap; int ym = jymap;
    int pl = JPLANE;
    int ch = jcsh[0]; int cv = jcsv[0];
    int bh = jcsh[1]; int bv = jcsv[1];
    int rh = jcsh[2]; int rv = jcsv[2];
    int color = jncomp == 3;
    int rw = jrw; int base = jto + jtop * 512 + jleft * 2;
    int x0 = mx * w;
    for (y = 0; y < h; y++)
    {
        int ry = my * h + y;
        if (ry >= jrh) break;
        int ty0 = r16(ym + ry * 2); int ty1 = r16(ym + ry * 2 + 2);
        if (ty1 <= ty0) continue;
        int py = pl + (y >> cv) * 16; int pb = pl + 256 + (y >> bv) * 16; int pr = pl + 512 + (y >> rv) * 16;
        for (x = 0; x < w; x++)
        {
            int rx = x0 + x;
            if (rx >= rw) break;
            int tx0 = r16(xm + rx * 2); int tx1 = r16(xm + rx * 2 + 2);
            if (tx1 <= tx0) continue;
            int yy = r8(py + (x >> ch));
            int c;
            if (color)
            {
                int cb = r8(pb + (x >> bh)) - 128;
                int cr = r8(pr + (x >> rh)) - 128;
                int r = yy + ((91881 * cr + 32768) >> 16);
                int g = yy - ((22554 * cb + 46802 * cr - 32768) >> 16);
                int b = yy + ((116130 * cb + 32768) >> 16);
                r = r < 0 ? 0 : r > 255 ? 255 : r;
                g = g < 0 ? 0 : g > 255 ? 255 : g;
                b = b < 0 ? 0 : b > 255 ? 255 : b;
                c = 0x8000 | r >> 3 | (g >> 3) << 5 | (b >> 3) << 10;
            }
            else c = 0x8000 | (yy >> 3) * 0x421;
            int ty; int tx;
            for (ty = ty0; ty < ty1; ty++)
            {
                int put = base + ty * 512 + tx0 * 2;
                for (tx = tx0; tx < tx1; tx++) { w16(put, c); put += 2; }
            }
        }
    }
}

// The scan: every MCU, with the restarts in between.
int jscan()
{
    int mcux = (jw + jhmax * 8 - 1) / (jhmax * 8);
    int mcuy = (jh + jvmax * 8 - 1) / (jvmax * 8);
    if (jncomp == 1) { mcux = (jw + 7) >> 3; mcuy = (jh + 7) >> 3; }
    int k; int mx; int my; int n = 0;
    jcache = 0; jcnt = 0;
    for (k = 0; k < 4; k++) jcpred[k] = 0;
    for (my = 0; my < mcuy; my++)
    {
        for (mx = 0; mx < mcux; mx++)
        {
            if (jri && n == jri)
            {
                // A restart: the next bits start after its marker, and the colors start from 0 again.
                jcache = 0; jcnt = 0;
                if (jmore && jp + 1 >= jend) jrefill();
                if (jp + 1 < jend && r8(jp) == 0xFF && (r8(jp + 1) & 0xF8) == 0xD0) jp += 2;
                for (k = 0; k < 4; k++) jcpred[k] = 0;
                n = 0;
            }
            n++;
            for (k = 0; k < jncomp; k++)
            {
                int bx; int by;
                int h = jncomp == 1 ? 1 : jch[k]; int v = jncomp == 1 ? 1 : jcv[k];
                for (by = 0; by < v; by++)
                    for (bx = 0; bx < h; bx++)
                        if (jblock(k, JPLANE + k * 256 + by * js * 16 + bx * js, 16) == 0) return 0;
            }
            jput(mx, my);
            musickeep();
            // The screens go on meanwhile: when a picture is due, this script waits for the next one.
            if (jabort) return 0;
            if (cur && mleft() < 40) { yield(); if (jabort) return 0; }
        }
    }
    return 1;
}

int dojpeg(int p, int n)
{
    int end = p + n;
    if (n < 4 || r8(p) != 0xFF || r8(p + 1) != 0xD8) return 0;
    p += 2;
    jri = 0; jw = 0;
    while (p + 4 <= end)
    {
        if (r8(p) != 0xFF) { p++; continue; }
        int m = r8(p + 1);
        if (m == 0xFF) { p++; continue; }
        if (m == 0xD8 || (m >= 0xD0 && m <= 0xD7)) { p += 2; continue; }
        if (m == 0xD9) return 0;
        int len = jb16(p + 2);
        int at = p + 4;
        int next = p + 2 + len;
        if (len < 2 || next > end) return 0;
        if (m == 0xDB)
        {
            while (at < next)
            {
                int pq = r8(at) >> 4; int q = jq + (r8(at) & 3) * 256; int i;
                at++;
                for (i = 0; i < 64; i++) { q[i] = pq ? jb16(at + i * 2) : r8(at + i); }
                at += pq ? 128 : 64;
            }
        }
        else if (m == 0xC4) { if (jtable(at, next) == 0) return 0; }
        else if (m == 0xDD) jri = jb16(at);
        else if (m == 0xC0 || m == 0xC1 || m == 0xC2)
        {
            jprog = m == 0xC2;
            if (r8(at) != 8) return 0;
            jh = jb16(at + 1); jw = jb16(at + 3); jncomp = r8(at + 5);
            if (jw < 1 || jh < 1 || (jncomp != 1 && jncomp != 3)) return 0;
            int k;
            jhmax = 1; jvmax = 1;
            for (k = 0; k < jncomp; k++)
            {
                int c = at + 6 + k * 3;
                jcid[k] = r8(c); jch[k] = r8(c + 1) >> 4; jcv[k] = r8(c + 1) & 15; jcq[k] = r8(c + 2) & 3;
                if (jch[k] < 1 || jch[k] > 2 || jcv[k] < 1 || jcv[k] > 2) return 0;
                if (jch[k] > jhmax) jhmax = jch[k];
                if (jcv[k] > jvmax) jvmax = jcv[k];
            }
            if (jncomp == 1) { jhmax = 1; jvmax = 1; jch[0] = 1; jcv[0] = 1; }
            for (k = 0; k < jncomp; k++) { jcsh[k] = jhmax > jch[k]; jcsv[k] = jvmax > jcv[k]; }
        }
        else if (m >= 0xC3 && m <= 0xCF && m != 0xC8 && m != 0xCC) return 0;
        else if (m == 0xDA)
        {
            if (jw == 0) return 0;
            int ns = r8(at);
            if (ns != jncomp) return 0;     // a progressive picture whose first part doesn't have every color
            int k;
            for (k = 0; k < ns; k++)
            {
                int id = r8(at + 1 + k * 2); int tt = r8(at + 2 + k * 2);
                int j;
                for (j = 0; j < jncomp && jcid[j] != id; j++) { }
                if (j != k) return 0;
                jctd[k] = tt >> 4 & 3; jcta[k] = tt & 3;
            }
            int a = at + 1 + ns * 2;
            jss = r8(a); jse = r8(a + 1); jah = r8(a + 2) >> 4; jal = r8(a + 2) & 15;
            if (jprog && (jss != 0 || jah != 0)) return 0;
            if (jprog == 0) jal = 0;
            // How big it gets: it fits into 256 x 192, without changing its shape.
            jtw = 256; jth = jh * 256 / jw;
            if (jth > 192) { jth = 192; jtw = jw * 192 / jh; }
            if (jtw < 1) jtw = 1;
            if (jth < 1) jth = 1;
            jleft = (256 - jtw) >> 1; jtop = (192 - jth) >> 1;
            js = 1;
            if (jprog == 0) while (js < 8 && jw * js / 8 < jtw) js <<= 1;
            jrw = (jw * js + 7) >> 3; jrh = (jh * js + 7) >> 3;
            if (jrw > 1024 || jrh > 1024) return 0;
            int i;
            for (i = 0; i < 64; i++) { int z = r8(jpgzig + i); w8(JKEEP + i, (z & 7) < js && (z >> 3) < js ? z : 255); }
            for (i = 0; i <= jrw; i++) jxmap[i] = i * jtw / jrw;
            for (i = 0; i <= jrh; i++) jymap[i] = i * jth / jrh;
            for (i = 0; i < PIC; i += 4) w32(jto + i, 0x80008000);
            jp = next; jend = end;
            return jscan();
        }
        p = next;
    }
    return 0;
}


// Only one picture is made at a time (they use the same stack): a new one stops the one that's being made, and waits for it.
int jthread;        // the script that is making one now (its stack is JSTACK), or 0

void jstart()
{
    int waited = 0;
    while (cur && jthread && jthread != cur && jthread[TON] && waited < 120) { jabort = 1; yield(); waited++; }
    if (jthread && jthread != cur) jthread[TON] = 0;     // it didn't stop: it mustn't go on with this stack
    jthread = cur;
    jabort = 0;
    jbusy = 1;
    jmore = 0;
    jcover = 0;
    jto = ARTPIC;
    int i;
    for (i = 0; i < 480; i += 4) w32(JCOS + i, r32(jpgcos + i));
}

void jstop() { jthread = 0; jbusy = 0; jcover = 0; }

// ---------------------------------------------------------------- PNG
// Every kind of color (gray, colors, a palette, with or without see-through), 1 to 16 bits. Not interlaced ones.
// The packed data is unpacked a row at a time; only the rows that are shown are made into pixels.
const ZWIN = 0x024B0000;        // the last 128 KB that came out (deflate looks up to 32 KB back; whole rows wait here too)
const ZROW0 = 0x024D0000;       // this row and the one before: up to 64 KB each, with the filter byte in front
const ZROW1 = 0x024E1000;
int zb, zn;                     // bits read but not used yet, and how many
int zidat, zend, zdone, zbad;   // bytes left of this IDAT chunk; 1: no more data; 1: every shown row is made; 1: the file ended too soon
int zw, zh, zdepth, zct, zbpp, zbpr, zchan;
int zy, zoy, zrow, zprev;
int ztw, zth, zleftx, ztop;
int zpal[256]; int zprgb[256]; int zpa[256];
int zoffs[17];
half zxmap[257];
half zlen[320];
half zlcnt[16]; half zlsym[288]; half zlfast[512];
half zdcnt[16]; half zdsym[32]; half zdfast[512];
half zlbase[29]; half zlextra[29]; half zdbase[30]; half zdextra[30];
half zord[19];

int pbyte()
{
    if (jp >= jend) { if (jmore) jrefill(); if (jp >= jend) return -1; }
    int b = r8(jp);
    jp++;
    return b;
}

int p32()
{
    int a = pbyte(); int b = pbyte(); int c = pbyte(); int d = pbyte();
    if (d < 0) return -1;
    return a << 24 | b << 16 | c << 8 | d;
}

void pskip(int n) { while (n > 0 && pbyte() >= 0) n--; }

// The next byte of the packed data, which goes on over the IDAT chunks.
int zbyte()
{
    while (zidat <= 0)
    {
        if (zend) return 0;
        pskip(4);
        int len = p32(); int type = p32();
        if (type == -1) zbad = 1;
        if (type != 0x49444154 || len < 0) { zend = 1; return 0; }
        zidat = len;
    }
    zidat--;
    int b = pbyte();
    if (b < 0) { zend = 1; zbad = 1; return 0; }
    return b;
}

void zneed(int n) { while (zn < n) { zb |= zbyte() << zn; zn += 8; } }

int zbits(int n)
{
    if (n == 0) return 0;
    zneed(n);
    int v = zb & ((1 << n) - 1);
    zb = zb >>> n; zn -= n;
    return v;
}

// A Huffman table from code lengths: how many codes of each length, the symbols in that order, and a quick table for
// codes of up to 9 bits (the next 9 bits give length << 9 | symbol, or 0 for a longer one).
void zbuild(int lens, int n, int cnt, int sym, int fast)
{
    int i; int len;
    for (i = 0; i < 16; i++) w16(cnt + i * 2, 0);
    for (i = 0; i < n; i++) { len = r16(lens + i * 2); w16(cnt + len * 2, r16(cnt + len * 2) + 1); }
    w16(cnt, 0);
    zoffs[1] = 0;
    for (len = 1; len < 15; len++) zoffs[len + 1] = zoffs[len] + r16(cnt + len * 2);
    for (i = 0; i < n; i++) { len = r16(lens + i * 2); if (len) { w16(sym + zoffs[len] * 2, i); zoffs[len] = zoffs[len] + 1; } }
    for (i = 0; i < 512; i++) w16(fast + i * 2, 0);
    int code = 0; int idx = 0;
    for (len = 1; len <= 9; len++)
    {
        int c = r16(cnt + len * 2);
        int j;
        for (j = 0; j < c; j++)
        {
            int s = r16(sym + (idx + j) * 2);
            int rev = 0; int b;
            for (b = 0; b < len; b++) rev |= ((code >> b) & 1) << (len - 1 - b);
            int e;
            for (e = rev; e < 512; e += 1 << len) w16(fast + e * 2, len << 9 | s);
            code++;
        }
        idx += c;
        code <<= 1;
    }
}

int zdecode(int cnt, int sym, int fast)
{
    zneed(9);
    int f = r16(fast + (zb & 511) * 2);
    if (f) { int l = f >> 9; zb = zb >>> l; zn -= l; return f & 511; }
    zneed(15);
    int code = 0; int first = 0; int index = 0; int len;
    for (len = 1; len < 16; len++)
    {
        code |= zb & 1; zb = zb >>> 1; zn--;
        int c = r16(cnt + len * 2);
        if (code - first < c) return r16(sym + (index + code - first) * 2);
        index += c; first += c; first <<= 1; code <<= 1;
    }
    return -1;
}

int zpixel(int x)
{
    int r; int g; int b; int a = 255;
    int p = zrow + 1;
    if (zdepth < 8)
    {
        int per = 8 / zdepth;
        int v = (r8(p + x / per) >> (8 - zdepth * (x % per + 1))) & ((1 << zdepth) - 1);
        if (zct == 3) return zpal[v];
        v = v * 255 / ((1 << zdepth) - 1);
        r = v; g = v; b = v;
    }
    else
    {
        int step = zdepth >> 3;
        int q = p + x * zbpp;
        if (zct == 3) return zpal[r8(q)];
        if (zct == 0 || zct == 4) { r = r8(q); g = r; b = r; if (zct == 4) a = r8(q + step); }
        else { r = r8(q); g = r8(q + step); b = r8(q + step * 2); if (zct == 6) a = r8(q + step * 3); }
    }
    // See-through parts: over black, like the edges.
    if (a < 255) { r = r * a / 255; g = g * a / 255; b = b * a / 255; }
    return 0x8000 | r >> 3 | (g >> 3) << 5 | (b >> 3) << 10;
}

// A row's filter undone, straight out of the window (it goes around at its end) into the row at p; q is the row before.
// Only a few values, so they all stay in registers (the compiler keeps the first 7; the rest are in the slow main memory).
void zunfilter(int p, int q, int at, int n, int bpp, int f)
{
    int i = 0;
    if (f == 0) { while (i < n) { w8(p + i, r8(ZWIN + (at & 131071))); at++; i++; } }
    else if (f == 1)
    {
        while (i < n && i < bpp) { w8(p + i, r8(ZWIN + (at & 131071))); at++; i++; }
        while (i < n) { w8(p + i, r8(ZWIN + (at & 131071)) + r8(p + i - bpp)); at++; i++; }
    }
    else if (f == 2) { while (i < n) { w8(p + i, r8(ZWIN + (at & 131071)) + r8(q + i)); at++; i++; } }
    else if (f == 3)
    {
        while (i < n && i < bpp) { w8(p + i, r8(ZWIN + (at & 131071)) + (r8(q + i) >> 1)); at++; i++; }
        while (i < n) { w8(p + i, r8(ZWIN + (at & 131071)) + ((r8(p + i - bpp) + r8(q + i)) >> 1)); at++; i++; }
    }
    else
    {
        while (i < n && i < bpp) { w8(p + i, r8(ZWIN + (at & 131071)) + r8(q + i)); at++; i++; }
        zpaeth(p, q, at, n, bpp, i);
    }
}

int zpp, zpq, zpat, zpn, zpbpp, zpi;
void zpaeth(int p, int q, int at, int n, int bpp, int i) { zpp = p; zpq = q; zpat = at; zpn = n; zpbpp = bpp; zpi = i; zpaeth2(); }
// The busy values first: the compiler keeps the first 7 in registers. x walks along the row; the row before is y bytes away.
void zpaeth2()
{
    int x = zpp + zpi; int a = 0; int b = 0; int c = 0; int pa = 0; int pb = 0; int pc = 0;
    int y = zpq - zpp; int bpp = zpbpp; int end = zpp + zpn; int at = zpat;
    while (x < end)
    {
        a = r8(x - bpp); b = r8(x + y); c = r8(x + y - bpp);
        pa = b - c; pb = a - c; pc = pa + pb;
        if (pa < 0) pa = -pa;
        if (pb < 0) pb = -pb;
        if (pc < 0) pc = -pc;
        if (pa <= pb && pa <= pc) c = a;
        else if (pb <= pc) c = b;
        w8(x, r8(ZWIN + (at & 131071)) + c); at++; x++;
    }
}

// Whole rows that have come out: each one's filter is undone, and the rows of the screen that show it are made.
// Gives where the next row starts.
int zrows(int pos, int rs)
{
    int n = zbpr;
    while (pos - rs > n && zdone == 0)
    {
        int row = zrow; int prev = zprev;
        zunfilter(row + 1, prev + 1, rs + 1, n, zbpp, r8(ZWIN + (rs & 131071)));
        int y = zy; int oy = zoy; int th = zth; int h = zh;
        while (oy < th && oy * h / th == y)
        {
            int put = jto + (ztop + oy) * 512 + zleftx * 2;
            int x; int tw = ztw;
            for (x = 0; x < tw; x++) { w16(put, zpixel(zxmap[x])); put += 2; }
            oy++;
        }
        zoy = oy;
        zrow = prev; zprev = row;
        zy = y + 1;
        rs += n + 1;
        if (oy >= th) zdone = 1;
        musickeep();
        // The screens go on meanwhile: when a picture is due, this script waits for the next one.
        if (cur && mleft() < 40) yield();
    }
    return rs;
}

void zfixed()
{
    int i;
    for (i = 0; i < 288; i++) zlen[i] = i < 144 ? 8 : i < 256 ? 9 : i < 280 ? 7 : 8;
    zbuild(zlen, 288, zlcnt, zlsym, zlfast);
    for (i = 0; i < 30; i++) zlen[i] = 5;
    zbuild(zlen, 30, zdcnt, zdsym, zdfast);
}

int zdynamic()
{
    int hlit = zbits(5) + 257; int hdist = zbits(5) + 1; int hclen = zbits(4) + 4;
    if (hlit > 286 || hdist > 30) return 0;
    int i;
    for (i = 0; i < 19; i++) zlen[i] = 0;
    for (i = 0; i < hclen; i++) zlen[zord[i]] = zbits(3);
    zbuild(zlen, 19, zdcnt, zdsym, zdfast);
    i = 0;
    while (i < hlit + hdist)
    {
        int s = zdecode(zdcnt, zdsym, zdfast);
        if (s < 0) return 0;
        if (s < 16) { zlen[i] = s; i++; }
        else
        {
            int v = 0; int rep;
            if (s == 16) { if (i == 0) return 0; v = zlen[i - 1]; rep = 3 + zbits(2); }
            else if (s == 17) rep = 3 + zbits(3);
            else rep = 11 + zbits(7);
            if (i + rep > hlit + hdist) return 0;
            while (rep > 0) { zlen[i] = v; i++; rep--; }
        }
    }
    zbuild(zlen, hlit, zlcnt, zlsym, zlfast);
    zbuild(zlen + hlit * 2, hdist, zdcnt, zdsym, zdfast);
    return 1;
}

// Unpacks the data (zlib's deflate) until every shown row is made.
int zinflate()
{
    // The busy ones first: they're kept in registers.
    int pos = 0; int s = 0; int len = 0; int from = 0; int rs = 0; int rowlen = zbpr;     // where the next byte goes in the window, ..., and where the next row starts
    int cmf = zbits(8); int flg = zbits(8);
    if ((cmf & 15) != 8 || flg < 0) return 0;
    int last = 0;
    while (last == 0 && zdone == 0)
    {
        if (jabort || zbad) return 0;
        last = zbits(1);
        int type = zbits(2);
        if (type == 0)
        {
            int drop = zn & 7;
            zb = zb >>> drop; zn -= drop;
            len = zbits(16); zbits(16);
            while (len > 0 && zdone == 0 && zbad == 0)
            {
                w8(ZWIN + (pos & 131071), zbits(8)); pos++; len--;
                if (pos - rs > rowlen) rs = zrows(pos, rs);
            }
        }
        else
        {
            if (type == 1) zfixed();
            else if (type == 2) { if (zdynamic() == 0) return 0; }
            else return 0;
            while (zdone == 0)
            {
                if (jabort || zbad) return 0;
                s = zdecode(zlcnt, zlsym, zlfast);
                if (s < 0) return 0;
                if (s < 256) { w8(ZWIN + (pos & 131071), s); pos++; }
                else if (s == 256) break;
                else
                {
                    s -= 257;
                    if (s >= 29) return 0;
                    len = zlbase[s] + zbits(zlextra[s]);
                    int d = zdecode(zdcnt, zdsym, zdfast);
                    if (d < 0 || d >= 30) return 0;
                    from = pos - zdbase[d] - zbits(zdextra[d]);
                    if (from < 0) return 0;
                    while (len > 0) { w8(ZWIN + (pos & 131071), r8(ZWIN + (from & 131071))); pos++; from++; len--; }
                }
                if (pos - rs > rowlen) rs = zrows(pos, rs);
            }
        }
    }
    return zdone;
}

// The PNG picture at jp (the rest of the file comes as it's needed), made to fit into 256 x 192 at jto.
int dopng(int x0, int y0)
{
    int i;
    if (p32() != 0x89504E47 || p32() != 0x0D0A1A0A) return 0;
    zw = 0; zidat = 0; zend = 0; zdone = 0; zbad = 0;
    for (i = 0; i < 256; i++) { zprgb[i] = 0; zpa[i] = 255; }
    while (1)
    {
        int len = p32(); int type = p32();
        if (len < 0 || type < 0) return 0;
        if (type == 0x49484452)
        {
            zw = p32(); zh = p32(); zdepth = pbyte(); zct = pbyte();
            int comp = pbyte(); int filt = pbyte(); int lace = pbyte();
            pskip(len - 13 + 4);
            if (zw < 1 || zh < 1 || comp != 0 || filt != 0 || lace != 0) return 0;
        }
        else if (type == 0x504C5445)
        {
            for (i = 0; i * 3 + 2 < len && i < 256; i++) { int r = pbyte(); int g = pbyte(); int b = pbyte(); zprgb[i] = r << 16 | g << 8 | b; }
            pskip(len - i * 3 + 4);
        }
        else if (type == 0x74524E53 && zct == 3)
        {
            for (i = 0; i < len && i < 256; i++) zpa[i] = pbyte();
            pskip(len - i + 4);
        }
        else if (type == 0x49444154) { zidat = len; break; }
        else if (type == 0x49454E44) return 0;
        else pskip(len + 4);
    }
    if (zw == 0) return 0;
    zchan = zct == 0 ? 1 : zct == 2 ? 3 : zct == 3 ? 1 : zct == 4 ? 2 : zct == 6 ? 4 : 0;
    if (zchan == 0) return 0;
    if (zdepth != 1 && zdepth != 2 && zdepth != 4 && zdepth != 8 && zdepth != 16) return 0;
    if (zdepth < 8 && zct != 0 && zct != 3) return 0;
    if (zdepth == 16 && zct == 3) return 0;
    zbpp = zchan * zdepth >> 3;
    if (zbpp < 1) zbpp = 1;
    if (zw > 32768) return 0;
    zbpr = (zw * zchan * zdepth + 7) >> 3;
    if (zbpr > 65536) return 0;
    for (i = 0; i < 256; i++)
    {
        int c = zprgb[i]; int a = zpa[i];
        int r = (c >> 16 & 255) * a / 255; int g = (c >> 8 & 255) * a / 255; int b = (c & 255) * a / 255;
        zpal[i] = 0x8000 | r >> 3 | (g >> 3) << 5 | (b >> 3) << 10;
    }
    // How big it gets: it fits into 256 x 192, without changing its shape.
    ztw = 256; zth = zh * 256 / zw;
    if (zh > 8388608 / 256) zth = 192;
    if (zth > 192) { zth = 192; ztw = zw * 192 / zh; }
    if (ztw < 1) ztw = 1;
    if (zth < 1) zth = 1;
    zleftx = (256 - ztw) >> 1; ztop = (192 - zth) >> 1;
    for (i = 0; i <= ztw; i++) zxmap[i] = i * zw / ztw;
    for (i = 0; i < PIC; i += 4) w32(jto + i, 0x80008000);
    for (i = 0; i <= zbpr; i++) w8(ZROW1 + i, 0);
    // The tables of deflate's lengths and distances.
    int b = 3;
    for (i = 0; i < 28; i++) { int e = i < 8 ? 0 : (i - 4) >> 2; zlbase[i] = b; zlextra[i] = e; b += 1 << e; }
    zlbase[28] = 258; zlextra[28] = 0;
    b = 1;
    for (i = 0; i < 30; i++) { int e = i < 4 ? 0 : (i - 2) >> 1; zdbase[i] = b; zdextra[i] = e; b += 1 << e; }
    zord[0] = 16; zord[1] = 17; zord[2] = 18; zord[3] = 0; zord[4] = 8; zord[5] = 7; zord[6] = 9; zord[7] = 6; zord[8] = 10; zord[9] = 5;
    zord[10] = 11; zord[11] = 4; zord[12] = 12; zord[13] = 3; zord[14] = 13; zord[15] = 2; zord[16] = 14; zord[17] = 1; zord[18] = 15;
    zrow = ZROW0; zprev = ZROW1; zy = 0; zoy = 0; zb = 0; zn = 0;
    return zinflate() && jabort == 0;
}
