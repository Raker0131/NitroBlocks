// NitroBlocks game engine: music files. Plays .mp3 files from the memory card and reads their name, artist and album.
//
// The decoder is a fixed-point rewrite of minimp3 (github.com/lieff/minimp3, which its authors gave to the public domain).
// To keep up on a DS it decodes one channel: the middle of a stereo song. Songs with more than 24000 samples a second are
// decoded without their highest sounds and played at half their rate, which is all a DS speaker can play anyway.
// Its work memory is the ARM9's 32 KB of fast code memory (ITCM), which NitroBlocks games don't use for anything else, and the
// sound it makes goes into a ring in the DSi's own memory that the ARM7 plays over and over while the decoder stays ahead.
//
// Numbers: the decoded values are 16.16 fixed point (Q16), the constants are Q30 or Q27, and mulsh(a, b, n) is (a * b) >> n
// with all 64 bits of the product.

const MI = 0x01000000;
const M_MAIN = 0x01000000;      // 2560 bytes: the bits of this frame, after what the frames before left for it
const M_RESV = 0x01000A00;      // 512 bytes: what this frame leaves for the next ones
const M_GR0 = 0x01000C00;       // 576 values of the middle (or left) channel
const M_GR1 = 0x01001500;       // 576 values of the right channel
const M_TMP = 0x01001E00;       // 576 values, for putting short blocks in order
const M_OVL0 = 0x01002700;      // 288 values: what each band leaves for the next granule
const M_OVL1 = 0x01002B80;
const M_LINS = 0x01003000;      // 33 x 32 values for the last step
const M_QMF = 0x01004080;       // 15 x 32 values that the last step keeps
const M_HUF = 0x01004800;       // 2164 halves: the Huffman tables
const M_WIN = 0x01005900;       // 240 words: the window of the last step
const M_POW = 0x01005CC0;       // 257 words: n to the power of 4/3, Q12
const M_SCN = 0x01006100;       // 40 words: how far the values of each band are shifted
const M_SCM = 0x010061A0;       // 40 words: and what they're multiplied by (Q30)
const M_ISCF = 0x01006240;      // 40 bytes
const M_IST = 0x01006268;       // 2 x 40 bytes
const M_SZ = 0x010062B8;        // 4 bytes
const M_GI = 0x01006300;        // 4 x 32 words: the side information of each granule and channel
const M_SFL = 0x01006500;       // 8 x 40 bytes: the widths of the long bands
const M_SFS = 0x01006640;       // short bands
const M_SFM = 0x01006780;       // mixed
const M_C32 = 0x010068C0;       // 32 bytes
const M_C33 = 0x010068E0;       // 16 bytes
const M_TAB = 0x010068F0;       // 32 halves: where each Huffman table starts
const M_LIN = 0x01006930;       // 32 bytes
const M_PART = 0x01006950;      // 84 bytes
const M_SCFC = 0x010069A8;      // 16 bytes
const M_MOD = 0x010069B8;       // 24 bytes
const M_PRE = 0x010069D0;       // 12 bytes
const M_AA = 0x010069E0;        // 16 words
const M_TW9 = 0x01006A20;       // 18 words
const M_TW3 = 0x01006A68;       // 6 words
const M_MW0 = 0x01006A80;       // 18 words
const M_MW1 = 0x01006AC8;       // 18 words
const M_SEC = 0x01006B10;       // 24 words
const M_CO = 0x01006B70;        // 9 words
const M_SI = 0x01006B94;        // 9 words
const M_T18 = 0x01006BB8;       // 18 words
const M_T32 = 0x01006C00;       // 32 words
const M_OUT = 0x01006C80;       // 576 words: the sound of one granule
// 0x01007580: free

// In the DSi's own memory, after the room that videos take.
const MRING = 0x02F00000;       // the sound that's playing: 32768 samples, over and over
const MRINGLEN = 32768;
const MIN = 0x02F10000;         // the file comes through here
const MINLEN = 16384;
const MSPARE = 0x02F20000;      // 64 KB for turning the ring when the music goes on after a pause
const MUSICID = 3000;

// ================================================================ reading bits

int bsbuf, bspos, bslimit;

void bsinit(int buf, int bytes) { bsbuf = buf; bspos = 0; bslimit = bytes * 8; }

int getbits(int n)
{
    int s = bspos & 7;
    int shl = n + s;
    int p = bsbuf + (bspos >> 3);
    bspos += n;
    if (bspos > bslimit) return 0;
    int next = r8(p) & (255 >> s);
    p++;
    int cache = 0;
    shl -= 8;
    while (shl > 0) { cache |= next << shl; next = r8(p); p++; shl -= 8; }
    return cache | (next >>> -shl);
}

// ================================================================ frame headers, kept as one number: the first byte highest

int hdrword(int p) { return r8(p) << 24 | r8(p + 1) << 16 | r8(p + 2) << 8 | r8(p + 3); }
int hdrmpeg1(int h) { return (h >> 19) & 1; }
int hdrnot25(int h) { return (h >> 20) & 1; }

int hdrok(int h)
{
    int b1 = (h >> 16) & 255; int b2 = (h >> 8) & 255;
    if ((h >>> 24) != 0xFF) return 0;
    if ((b1 & 0xF0) != 0xF0 && (b1 & 0xFE) != 0xE2) return 0;
    if (((b1 >> 1) & 3) != 1) return 0;                     // only layer III
    if ((b2 >> 4) == 15 || (b2 >> 4) == 0) return 0;        // free format isn't played
    return ((b2 >> 2) & 3) != 3;
}

int hdrsame(int a, int b) { return hdrok(b) && ((a ^ b) & 0x00FE0C00) == 0; }

int hdrrate(int h)
{
    int r = (h >> 10) & 3;
    int hz = r == 0 ? 44100 : r == 1 ? 48000 : 32000;
    return hz >> (1 - hdrmpeg1(h)) >> (1 - hdrnot25(h));
}

int hdrkbps(int h) { return r8(mp3kbps + hdrmpeg1(h) * 16 + ((h >> 12) & 15)) * 2; }
int hdrsamples(int h) { return hdrmpeg1(h) ? 1152 : 576; }
int hdrbytes(int h) { return hdrsamples(h) * hdrkbps(h) * 125 / hdrrate(h) + ((h >> 9) & 1); }
int hdrside(int h) { int mono = (h & 0xC0) == 0xC0; return hdrmpeg1(h) ? (mono ? 17 : 32) : (mono ? 9 : 17); }

// ================================================================ side information
// Each granule and channel gets 32 words: 0 the widths of its bands, 1 its bits, 2 big values, 3 scalefac compress,
// 4 global gain, 5 block type, 6 mixed, 7 long bands, 8 short bands, 9-11 tables, 12-14 region counts, 15-17 subblock gains,
// 18 preflag, 19 scalefac scale, 20 count1 table, 21 scfsi.

int sideinfo(int h)
{
    int g = M_GI;
    int scfsi = 0; int mdb; int sum = 0; int tables;
    int mono = (h & 0xC0) == 0xC0;
    int count = mono ? 1 : 2;
    int mpeg1 = hdrmpeg1(h);
    int sr = ((h >> 10) & 3) + (mpeg1 + hdrnot25(h)) * 3;
    if (sr) sr--;
    if (mpeg1) { count *= 2; mdb = getbits(9); scfsi = getbits(7 + count); }
    else mdb = getbits(8 + count) >> count;
    do
    {
        if (mono) scfsi <<= 4;
        g[1] = getbits(12);
        sum += g[1];
        g[2] = getbits(9);
        if (g[2] > 288) return -1;
        g[4] = getbits(8);
        g[3] = getbits(mpeg1 ? 4 : 9);
        g[0] = M_SFL + sr * 40;
        g[7] = 22; g[8] = 0;
        if (getbits(1))
        {
            g[5] = getbits(2);
            if (g[5] == 0) return -1;
            g[6] = getbits(1);
            g[12] = 7; g[13] = 255;
            if (g[5] == 2)
            {
                scfsi &= 0x0F0F;
                if (g[6] == 0) { g[12] = 8; g[0] = M_SFS + sr * 40; g[7] = 0; g[8] = 39; }
                else { g[0] = M_SFM + sr * 40; g[7] = mpeg1 ? 8 : 6; g[8] = 30; }
            }
            tables = getbits(10) << 5;
            g[15] = getbits(3); g[16] = getbits(3); g[17] = getbits(3);
        }
        else
        {
            g[5] = 0; g[6] = 0;
            tables = getbits(15);
            g[12] = getbits(4); g[13] = getbits(3); g[14] = 255;
        }
        g[9] = tables >> 10; g[10] = (tables >> 5) & 31; g[11] = tables & 31;
        g[18] = mpeg1 ? getbits(1) : g[3] >= 500;
        g[19] = getbits(1);
        g[20] = getbits(1);
        g[21] = (scfsi >> 12) & 15;
        scfsi <<= 4;
        g += 128;
        count--;
    } while (count);
    if (sum + bspos > bslimit + mdb * 8) return -1;
    return mdb;
}

// ================================================================ scale factors

void readscf(int scf, int ist, int part, int scfsi)
{
    int i; int k;
    for (i = 0; i < 4 && r8(part + i); i++)
    {
        int cnt = r8(part + i);
        if (scfsi & 8) { for (k = 0; k < cnt; k++) w8(scf + k, r8(ist + k)); }
        else
        {
            int bits = r8(M_SZ + i);
            if (bits == 0) { for (k = 0; k < cnt; k++) { w8(scf + k, 0); w8(ist + k, 0); } }
            else
            {
                int most = scfsi < 0 ? (1 << bits) - 1 : -1;
                for (k = 0; k < cnt; k++) { int s = getbits(bits); w8(ist + k, s == most ? 255 : s); w8(scf + k, s); }
            }
        }
        ist += cnt;
        scf += cnt;
        scfsi *= 2;
    }
    w8(scf, 0); w8(scf + 1, 0); w8(scf + 2, 0);
}

// adj: quarter steps to make it quieter, 4 for half
void scalefactors(int h, int ist, int g, int adj)
{
    int part = M_PART + ((g[8] != 0) + (g[7] == 0)) * 28;
    int sh = g[19] + 1;
    int scfsi = g[21];
    int i;
    if (hdrmpeg1(h))
    {
        int pt = r8(M_SCFC + g[3]);
        w8(M_SZ, pt >> 2); w8(M_SZ + 1, pt >> 2); w8(M_SZ + 2, pt & 3); w8(M_SZ + 3, pt & 3);
    }
    else
    {
        int ist2 = (h & 0x10) != 0 && ist != M_IST;
        int sfc = g[3] >> ist2;
        int k = ist2 * 12;
        while (sfc >= 0)
        {
            int mp = 1;
            for (i = 3; i >= 0; i--) { int md = r8(M_MOD + k + i); w8(M_SZ + i, sfc / mp % md); mp *= md; }
            sfc -= mp;
            k += 4;
        }
        part += k;
        scfsi = -16;
    }
    readscf(M_ISCF, ist, part, scfsi);
    int nl = g[7]; int ns = g[8];
    if (ns)
    {
        int s3 = 3 - sh;
        int p = M_ISCF + nl;
        for (i = 0; i < ns; i += 3)
        {
            w8(p + i, r8(p + i) + (g[15] << s3));
            w8(p + i + 1, r8(p + i + 1) + (g[16] << s3));
            w8(p + i + 2, r8(p + i + 2) + (g[17] << s3));
        }
    }
    else if (g[18]) { for (i = 0; i < 10; i++) w8(M_ISCF + 11 + i, r8(M_ISCF + 11 + i) + r8(M_PRE + i)); }
    // A value v of band i is v^(4/3) * 2^(t/4) in Q16, with t = global gain - 214 - what the scale factor takes + 64.
    int ge = g[4] - 214 - ((h & 0xE0) == 0x60 ? 2 : 0) - adj + 64;
    int n = M_SCN; int m = M_SCM;
    for (i = 0; i < nl + ns; i++)
    {
        int t = ge - (r8(M_ISCF + i) << sh);
        n[i] = 42 - (t >> 2);
        int r = t & 3;
        m[i] = r == 0 ? 1073741824 : r == 1 ? 1276901417 : r == 2 ? 1518500250 : 1805811302;
    }
}

// ================================================================ Huffman codes and the values they stand for

// v^(4/3) in Q12, for v up to 8206
int pow43(int q)
{
    int p = M_POW;
    if (q < 256) return p[q];
    int s = 1;
    while ((q >> s) >= 256) s++;
    int t = q >> s;
    int a = p[t];
    int v = a + (((p[t + 1] - a) * (q & ((1 << s) - 1))) >> s);
    while (s >= 3) { v <<= 4; s -= 3; }
    if (s == 1) v = mulsh(v << 1, 1352829926, 30);
    if (s == 2) v = mulsh(v << 2, 1704458901, 30);
    return v;
}

// Decodes the values of one granule and channel into dst (Q16), at most "most" of them.
void huffman(int dst, int g, int limit, int most)
{
    int sc = 0; int ireg = 0; int big = g[2];
    int sfb = g[0];
    int ptr = M_MAIN + (bspos >> 3);
    int end = M_MAIN + (bslimit >> 3);
    int sh = (bspos & 7) - 8;
    int cache = 0; int i; int n = 0; int m = 0; int np;
    int stop = dst + most * 4;
    for (i = 0; i < 4; i++) cache = (cache << 8) | (ptr + i < end ? r8(ptr + i) : 0);
    cache <<= bspos & 7;
    ptr += 4;
    int bits = M_MAIN * 8 - 24;     // the bit at ptr, sh is ((ptr - M_MAIN) * 8 - 24 + sh)
    while (big > 0 && ptr * 8 - bits + sh <= limit && dst < stop)
    {
        int tab = g[9 + ireg];
        int cnt = g[12 + ireg];
        ireg++;
        int book = M_HUF + rs16(M_TAB + tab * 2) * 2;
        int lin = r8(M_LIN + tab);
        do
        {
            np = r8(sfb) >> 1;
            sfb++;
            int pairs = big < np ? big : np;
            n = M_SCN[sc]; m = M_SCM[sc]; sc++;
            do
            {
                int w = 5;
                int leaf = rs16(book + ((cache >>> 27) << 1));
                if (ptr * 8 - bits + sh > limit) break;
                while (leaf < 0)
                {
                    cache <<= w; sh += w;
                    w = leaf & 7;
                    leaf = rs16(book + (((cache >>> (32 - w)) - (leaf >> 3)) << 1));
                }
                cache <<= leaf >> 8; sh += leaf >> 8;
                int j;
                for (j = 0; j < 2; j++)
                {
                    int q = leaf & 15;
                    int v = 0;
                    if (q == 15 && lin)
                    {
                        q += cache >>> (32 - lin);
                        cache <<= lin; sh += lin;
                        while (sh >= 0 && ptr < end) { cache |= r8(ptr) << sh; ptr++; sh -= 8; }
                    }
                    if (q)
                    {
                        v = mulshv(pow43(q), m, n);
                        if (cache < 0) v = -v;
                        cache <<= 1; sh++;
                    }
                    dst[0] = v;
                    dst += 4;
                    leaf >>= 4;
                }
                while (sh >= 0 && ptr < end) { cache |= r8(ptr) << sh; ptr++; sh -= 8; }
                pairs--;
            } while (pairs);
            big -= np;
            cnt--;
        } while (big > 0 && cnt >= 0 && dst < stop);
    }
    // Then values of 1, 0 and -1, four at a time.
    np = 1 - big;
    int book1 = g[20] ? M_C33 : M_C32;
    int one = mulshv(4096, m, n);
    while (dst < stop)
    {
        int leaf = r8(book1 + (cache >>> 28));
        if ((leaf & 8) == 0) leaf = r8(book1 + (leaf >> 3) + ((cache << 4) >>> (32 - (leaf & 3))));
        cache <<= leaf & 7; sh += leaf & 7;
        if (ptr * 8 - bits + sh > limit) break;
        np--;
        if (np == 0) { np = r8(sfb) >> 1; sfb++; if (np == 0) break; one = mulshv(4096, M_SCM[sc], M_SCN[sc]); sc++; }
        if (leaf & 128) { dst[0] = cache < 0 ? -one : one; cache <<= 1; sh++; }
        if (leaf & 64) { dst[1] = cache < 0 ? -one : one; cache <<= 1; sh++; }
        np--;
        if (np == 0) { np = r8(sfb) >> 1; sfb++; if (np == 0) break; one = mulshv(4096, M_SCM[sc], M_SCN[sc]); sc++; }
        if (leaf & 32) { dst[2] = cache < 0 ? -one : one; cache <<= 1; sh++; }
        if (leaf & 16) { dst[3] = cache < 0 ? -one : one; cache <<= 1; sh++; }
        while (sh >= 0 && ptr < end) { cache |= r8(ptr) << sh; ptr++; sh -= 8; }
        dst += 16;
    }
    bspos = limit;
}

// ================================================================ from values to sound

// Short blocks come window by window; this puts them in the order of their sounds.
void reorder(int gr, int sfb)
{
    int src = gr; int dst = M_TMP; int i;
    int len = r8(sfb);
    while (len)
    {
        for (i = 0; i < len; i++) { dst[0] = src[0]; dst[1] = src[len]; dst[2] = src[len * 2]; dst += 12; src += 4; }
        src += len * 8;
        sfb += 3;
        len = r8(sfb);
    }
    int n = (dst - M_TMP) >> 2;
    dst = M_TMP;
    for (i = 0; i < n; i++) gr[i] = dst[i];
}

void antialias(int gr, int nb)
{
    int aa = M_AA; int i;
    for (; nb > 0; nb--)
    {
        for (i = 0; i < 8; i++)
        {
            int u = gr[18 + i]; int d = gr[17 - i];
            int ca = aa[i]; int cs = aa[8 + i];
            gr[18 + i] = mulsh(u, ca, 30) - mulsh(d, cs, 30);
            gr[17 - i] = mulsh(u, cs, 30) + mulsh(d, ca, 30);
        }
        gr += 72;
    }
}

void dct39(int y)
{
    int s0 = y[0]; int s2 = y[2]; int s4 = y[4]; int s6 = y[6]; int s8 = y[8];
    int t0 = s0 + (s6 >> 1);
    s0 -= s6;
    int t4 = mulsh(s4 + s2, 1008987268, 30);
    int t2 = mulsh(s8 + s2, 822533954, 30);
    s6 = mulsh(s4 - s8, 186453314, 30);
    s4 += s8 - s2;
    s2 = s0 - (s4 >> 1);
    y[4] = s4 + s0;
    s8 = t0 - t2 + s6;
    s0 = t0 - t4 + t2;
    s4 = t0 + t4 - s6;
    int s1 = y[1]; int s3 = y[3]; int s5 = y[5]; int s7 = y[7];
    s3 = mulsh(s3, 929887693, 30);
    t0 = mulsh(s5 + s1, 1057429270, 30);
    t4 = mulsh(s5 - s7, 367241329, 30);
    t2 = mulsh(s1 + s7, 690187941, 30);
    s1 = mulsh(s1 - s5 - s7, 929887693, 30);
    s5 = t0 - s3 - t2;
    s7 = t4 - s3 - t0;
    s3 = t4 + s3 - t2;
    y[0] = s4 - s7; y[1] = s2 + s1; y[2] = s0 - s3; y[3] = s8 + s5;
    y[5] = s8 - s5; y[6] = s0 + s3; y[7] = s2 - s1; y[8] = s4 + s7;
}

void imdct36(int gr, int ovl, int win, int nb)
{
    int co = M_CO; int si = M_SI; int tw = M_TW9; int i; int j;
    for (j = 0; j < nb; j++)
    {
        co[0] = -gr[0]; si[0] = gr[17];
        for (i = 0; i < 4; i++)
        {
            int a = gr[4 * i + 1]; int b = gr[4 * i + 2]; int c = gr[4 * i + 3]; int d = gr[4 * i + 4];
            si[8 - 2 * i] = a - b;
            co[1 + 2 * i] = a + b;
            si[7 - 2 * i] = d - c;
            co[2 + 2 * i] = -(c + d);
        }
        dct39(co);
        dct39(si);
        si[1] = -si[1]; si[3] = -si[3]; si[5] = -si[5]; si[7] = -si[7];
        for (i = 0; i < 9; i++)
        {
            int ov = ovl[i];
            int sum = mulsh(co[i], tw[9 + i], 30) + mulsh(si[i], tw[i], 30);
            ovl[i] = mulsh(co[i], tw[i], 30) - mulsh(si[i], tw[9 + i], 30);
            gr[i] = mulsh(ov, win[i], 30) - mulsh(sum, win[9 + i], 30);
            gr[17 - i] = mulsh(ov, win[9 + i], 30) + mulsh(sum, win[i], 30);
        }
        gr += 72;
        ovl += 36;
    }
}

void idct3(int x0, int x1, int x2, int dst)
{
    int m1 = mulsh(x1, 929887693, 30);
    int a1 = x0 - (x2 >> 1);
    dst[1] = x0 + x2;
    dst[0] = a1 + m1;
    dst[2] = a1 - m1;
}

void imdct12(int x, int dst, int ovl)
{
    int co = M_CO; int si = M_SI; int tw = M_TW3; int i;
    idct3(-x[0], x[6] + x[3], x[12] + x[9], co);
    idct3(x[15], x[12] - x[9], x[6] - x[3], si);
    si[1] = -si[1];
    for (i = 0; i < 3; i++)
    {
        int ov = ovl[i];
        int sum = mulsh(co[i], tw[3 + i], 30) + mulsh(si[i], tw[i], 30);
        ovl[i] = mulsh(co[i], tw[i], 30) - mulsh(si[i], tw[3 + i], 30);
        dst[i] = mulsh(ov, tw[2 - i], 30) - mulsh(sum, tw[5 - i], 30);
        dst[5 - i] = mulsh(ov, tw[5 - i], 30) + mulsh(sum, tw[2 - i], 30);
    }
}

void imdctshort(int gr, int ovl, int nb)
{
    int tmp = M_T18; int i;
    for (; nb > 0; nb--)
    {
        for (i = 0; i < 18; i++) tmp[i] = gr[i];
        for (i = 0; i < 6; i++) gr[i] = ovl[i];
        imdct12(tmp, gr + 24, ovl + 24);
        imdct12(tmp + 4, gr + 48, ovl + 24);
        imdct12(tmp + 8, ovl, ovl + 24);
        gr += 72;
        ovl += 36;
    }
}

// what: block type | long bands << 4 | bands to do << 8
void imdctgr(int gr, int ovl, int what)
{
    int bt = what & 15; int nlong = (what >> 4) & 15; int nb = what >> 8;
    if (nlong) { imdct36(gr, ovl, M_MW0, nlong); gr += 72 * nlong; ovl += 36 * nlong; }
    if (bt == 2) imdctshort(gr, ovl, nb - nlong);
    else imdct36(gr, ovl, bt == 3 ? M_MW1 : M_MW0, nb - nlong);
}

void changesign(int gr, int nb)
{
    int b; int i;
    gr += 72;
    for (b = 0; b < nb; b += 2) { for (i = 1; i < 18; i += 2) gr[i] = -gr[i]; gr += 144; }
}

// The 32 bands of each of the n moments become 32 values that the last step turns into sound.
void dct2(int gr, int n)
{
    int t = M_T32; int sec = M_SEC; int k; int i;
    for (k = 0; k < n; k++)
    {
        int y = gr + k * 4;
        for (i = 0; i < 8; i++)
        {
            int x0 = y[i * 18]; int x1 = y[(15 - i) * 18]; int x2 = y[(16 + i) * 18]; int x3 = y[(31 - i) * 18];
            int t0 = x0 + x3; int t1 = x1 + x2;
            int t2 = mulsh(x1 - x2, sec[3 * i], 27);
            int t3 = mulsh(x0 - x3, sec[3 * i + 1], 27);
            t[i] = t0 + t1;
            t[8 + i] = mulsh(t0 - t1, sec[3 * i + 2], 27);
            t[16 + i] = t3 + t2;
            t[24 + i] = mulsh(t3 - t2, sec[3 * i + 2], 27);
        }
        int x = t;
        for (i = 0; i < 4; i++)
        {
            int a0 = x[0]; int a1 = x[1]; int a2 = x[2]; int a3 = x[3]; int a4 = x[4]; int a5 = x[5]; int a6 = x[6]; int a7 = x[7];
            int xt = a0 - a7; a0 += a7;
            a7 = a1 - a6; a1 += a6;
            a6 = a2 - a5; a2 += a5;
            a5 = a3 - a4; a3 += a4;
            a4 = a0 - a3; a0 += a3;
            a3 = a1 - a2; a1 += a2;
            x[0] = a0 + a1;
            x[4] = mulsh(a0 - a1, 94906264, 27);
            a5 = a5 + a6;
            a6 = mulsh(a6 + a7, 94906264, 27);
            a7 = a7 + xt;
            a3 = mulsh(a3 + a4, 94906264, 27);
            a5 -= mulsh(a7, 26697566, 27);
            a7 += mulsh(a5, 51362901, 27);
            a5 -= mulsh(a7, 26697566, 27);
            a0 = xt - a6; xt += a6;
            x[1] = mulsh(xt + a7, 68423609, 27);
            x[2] = mulsh(a4 + a3, 72638112, 27);
            x[3] = mulsh(a0 - a5, 80711144, 27);
            x[5] = mulsh(a0 + a5, 120792759, 27);
            x[6] = mulsh(a4 - a3, 175363920, 27);
            x[7] = mulsh(xt - a7, 343988704, 27);
            x += 32;
        }
        for (i = 0; i < 7; i++)
        {
            y[0] = t[i];
            y[18] = t[16 + i] + t[24 + i] + t[25 + i];
            y[36] = t[8 + i] + t[9 + i];
            y[54] = t[17 + i] + t[24 + i] + t[25 + i];
            y += 288;
        }
        y[0] = t[7]; y[18] = t[23] + t[31]; y[36] = t[15]; y[54] = t[31];
    }
}

// Two of the sound's values that need fewer steps (16 times the real value).
void synthpair(int pcm, int z)
{
    int a = mulsh(z[448] - z[0], 29, 12);
    a += mulsh(z[32] + z[416], 213, 12);
    a += mulsh(z[384] - z[64], 459, 12);
    a += mulsh(z[96] + z[352], 2037, 12);
    a += mulsh(z[320] - z[128], 5153, 12);
    a += mulsh(z[160] + z[288], 6574, 12);
    a += mulsh(z[256] - z[192], 37489, 12);
    a += mulsh(z[224], 75038, 12);
    pcm[0] = a;
    z += 4;
    a = mulsh(z[448], 104, 12);
    a += mulsh(z[384], 1567, 12);
    a += mulsh(z[320], 9727, 12);
    a += mulsh(z[256], 64019, 12);
    a -= mulsh(z[192], 9975, 12);
    a -= mulsh(z[128], 45, 12);
    a += mulsh(z[64], 146, 12);
    a -= mulsh(z[0], 5, 12);
    pcm[16] = a;
}

// The last step: two moments (x, 18 values apart) become 64 values of sound. Half: only every other one is needed.
void synth(int x, int pcm, int lins, int half)
{
    int z = lins + 1920;            // 15 rows of 32 values
    int i;
    z[30] = x[288]; z[31] = x[0];
    z[62] = x[289]; z[63] = x[1];
    synthpair(pcm, lins + 120);
    synthpair(pcm + 128, lins + 248);
    for (i = 14; i >= 0; i--)
    {
        z[2 * i] = x[18 * (31 - i)];
        z[2 * i + 1] = x[1 + 18 * (31 - i)];
        z[2 * (i + 16)] = x[1 + 18 * (1 + i)];
        z[2 * (i - 16) + 1] = x[18 * (1 + i)];
        if (half == 0 || (i & 1))
        {
            int w = M_WIN + (14 - i) * 64;
            int at = z + i * 8;
            int a0 = 0; int a1 = 0; int b0 = 0; int b1 = 0;
            int k;
            for (k = 0; k < 8; k++)
            {
                int w0 = w[0]; int w1 = w[1];
                int vz = at - k * 128;
                int vy = at - (15 - k) * 128;
                int z0 = vz[0]; int y0 = vy[0]; int z1 = vz[1]; int y1 = vy[1];
                b0 += mulsh(z0, w1, 12) + mulsh(y0, w0, 12);
                b1 += mulsh(z1, w1, 12) + mulsh(y1, w0, 12);
                if (k & 1) { a0 += mulsh(y0, w1, 12) - mulsh(z0, w0, 12); a1 += mulsh(y1, w1, 12) - mulsh(z1, w0, 12); }
                else { a0 += mulsh(z0, w0, 12) - mulsh(y0, w1, 12); a1 += mulsh(z1, w0, 12) - mulsh(y1, w1, 12); }
                w += 8;
            }
            pcm[15 - i] = a0; pcm[17 + i] = b0;
            pcm[47 - i] = a1; pcm[49 + i] = b1;
        }
    }
}

// ================================================================ a whole frame

int mwrite;             // samples written into the ring since it started playing
int mcapture, mcaplen;  // for tests: every sample also goes here
int mreserv;            // bytes in M_RESV
int movl1;              // the right channel's overlap has something
int mhalf;              // 1: only the lower half of the sounds, at half the rate
int mfirst;             // the first frame's header
int mframes;            // frames played
int mlate;              // how many times the decoder fell behind
int mgen;               // counts up with every song that starts and every stop: a song that's still loading sees it's not wanted
int mfilecl;            // the file's first place on the card
int mpicat;             // where in the file its album cover starts
int mpicfor;            // the mgen of the song whose cover is in MTAG now
int jabort;             // 1: a cover that is being made isn't wanted anymore
int jcover;             // 1: what's being made is the music's cover
int jbusy;              // a cover is being made: then the music only stays half a second ahead, and the cover gets the rest
int mtook;              // lines the last one took
int mlines;             // how many of the screen's lines decoding a frame takes, about (and a bit more)

// Lines of the screen since it started (it goes 263 lines a picture, and vbl counts up at line 192).
int mline() { int v = vbl; int c = r16(0x04000006); if (vbl != v) { v = vbl; c = r16(0x04000006); } return v * 263 + (c >= 192 ? c - 192 : c + 71); }

void mzero(int p, int n) { int i; for (i = 0; i < n; i++) p[i] = 0; }

// One channel of a granule, from values to the sound of its 32 bands.
void mprocess(int gr, int g, int ovl, int h)
{
    int nlong = (g[6] ? 2 : 0) << ((((h >> 10) & 3) + (hdrmpeg1(h) + hdrnot25(h)) * 3) == 2);
    int nb = mhalf ? 16 : 32;
    int aab = 31;
    if (g[8]) { aab = nlong - 1; reorder(gr + nlong * 72, g[0] + g[7]); }
    if (aab > nb) aab = nb;
    antialias(gr, aab);
    imdctgr(gr, ovl, g[5] | nlong << 4 | nb << 8);
    changesign(gr, nb);
    if (mhalf) mzero(gr + 1152, 288);
}

void mputout(int n)
{
    // The numbers it needs stay in registers: from the slow memory, they would cost more than the work.
    int o = M_OUT; int end = M_OUT + n * 4; int at = mwrite;
    int step = (mhalf + 1) * 4;
    int ring = MRING; int mask = (MRINGLEN - 1) << 1;
    int top = 32767; int low = -32768;
    int first = at;
    while (o < end)
    {
        int s = (o[0] + 8) >> 4;
        if (s > top) s = top;
        if (s < low) s = low;
        w16(ring + ((at << 1) & mask), s);
        at++;
        o += step;
    }
    mwrite = at;
    if (mcapture)
    {
        int i;
        for (i = first; i < at && mcaplen < 0x200000; i++) { w16(mcapture + mcaplen * 2, r16(MRING + ((i << 1) & mask))); mcaplen++; }
    }
}

void mgranule(int h, int igr)
{
    int mono = (h & 0xC0) == 0xC0;
    int ms = (h & 0xE0) == 0x60;
    int nch = mono ? 1 : 2;
    int g0 = M_GI + igr * nch * 128;
    int g1 = g0 + 128;
    int adj = nch == 2 && ms == 0 ? 4 : 0;
    int most0 = mhalf && g0[5] != 2 ? 306 : 576;
    mzero(M_GR0, 576);
    int lim = bspos + g0[1];
    scalefactors(h, M_IST, g0, adj);
    huffman(M_GR0, g0, lim, most0);
    int both = 0;
    if (nch == 2)
    {
        lim = bspos + g1[1];
        if (ms) bspos = lim;            // the side channel isn't needed for the middle
        else
        {
            mzero(M_GR1, 576);
            scalefactors(h, M_IST + 40, g1, adj);
            huffman(M_GR1, g1, lim, mhalf && g1[5] != 2 ? 306 : 576);
            both = 1;
        }
    }
    int i;
    int a = M_GR0; int b = M_GR1;
    if (both && g0[5] == g1[5] && g0[6] == g1[6])
    {
        // The same kind of blocks: the two channels can be added up first.
        for (i = 0; i < 576; i++) a[i] += b[i];
        both = 0;
    }
    if (both == 0 && movl1) { a = M_OVL0; b = M_OVL1; for (i = 0; i < 288; i++) { a[i] += b[i]; b[i] = 0; } movl1 = 0; a = M_GR0; b = M_GR1; }
    mprocess(M_GR0, g0, M_OVL0, h);
    if (both)
    {
        mprocess(M_GR1, g1, M_OVL1, h);
        movl1 = 1;
        for (i = 0; i < 576; i++) a[i] += b[i];
    }
    dct2(M_GR0, 18);
    int lins = M_LINS; int q = M_QMF;
    for (i = 0; i < 480; i++) lins[i] = q[i];
    mzero(lins + 1920, 576);
    for (i = 0; i < 18; i += 2) synth(M_GR0 + i * 4, M_OUT + i * 128, lins + i * 128, mhalf);
    for (i = 0; i < 480; i++) q[i] = lins[576 + i];
    mputout(576);
}

// Decodes the frame at p (with its header h, n bytes). Gives how many samples went into the ring.
int mframe(int p, int h, int n)
{
    int crc = ((h >> 16) & 1) == 0;
    int at = p + 4 + crc * 2;
    bsinit(at, n - 4 - crc * 2);
    int mdb = sideinfo(h);
    if (mdb < 0) return 0;
    // This frame's bits come after what the frames before left for it.
    int from = bspos >> 3;
    int have = mreserv < mdb ? mreserv : mdb;
    int i;
    int start = mreserv - mdb; if (start < 0) start = 0;
    for (i = 0; i < have; i++) w8(M_MAIN + i, r8(M_RESV + start + i));
    int rest = (bslimit >> 3) - from;
    at += from;
    for (i = 0; i < rest; i++) w8(M_MAIN + have + i, r8(at + i));
    int ok = mreserv >= mdb;
    bsinit(M_MAIN, have + rest);
    int before = mwrite;
    if (ok)
    {
        mgranule(h, 0);
        if (hdrmpeg1(h)) mgranule(h, 1);
    }
    // What's left is for the next frames.
    int pos = (bspos + 7) >> 3;
    int left = (bslimit >> 3) - pos;
    if (left > 511) { pos += left - 511; left = 511; }
    if (left < 0) left = 0;
    for (i = 0; i < left; i++) w8(M_RESV + i, r8(M_MAIN + pos + i));
    mreserv = left;
    mframes++;
    return mwrite - before;
}

// The tables go into the fast memory.
void mtables()
{
    int i;
    for (i = 0; i < 4328; i += 4) w32(M_HUF + i, r32(mp3huff + i));
    for (i = 0; i < 960; i += 4) w32(M_WIN + i, r32(mp3win + i));
    for (i = 0; i < 1028; i += 4) w32(M_POW + i, r32(mp3pow + i));
    for (i = 0; i < 1248; i += 4) w32(M_SFL + i, r32(mp3small + i));
    for (i = 0; i < 400; i += 4) w32(M_AA + i, r32(mp3consts + i));
}

void mreset()
{
    mzero(M_OVL0, 288); mzero(M_OVL1, 288); mzero(M_QMF, 480);
    mreserv = 0; movl1 = 0; mframes = 0;
}

// ================================================================ the file

int mcl[3];             // reading the file: its cluster, the blocks used of that cluster, the bytes that are left
int monbig;             // already on the big stack
int mat, mhave;         // the input buffer: where it's at, and how many bytes are in it
int msize;              // bytes of the file
int mstate;             // 0 nothing, 1 playing, 2 paused, 3 finished
int mh;                 // the first frame's header
int mout;               // samples a second that are played
int mtimer;             // the ARM7's sound timer for that
int mspv;               // samples played while the screen is drawn once, Q16
int mvstart;            // vbl when the ring started
int mbase;              // samples played before the ring started (pauses)
int mend;               // where the sound ends in the ring, or -1
int mpaused;            // where it was paused
int mlength;            // seconds, 20.12
int mtabled;            // the tables are in the fast memory
byte mtitle[64]; byte martist[64]; byte malbum[64];
int mpicbytes, mpictype; // the picture that was in the file (at MTAG), and what kind of picture it is
const MTAG = 0x02F30000;
const MTAGMOST = 0x80000;

int domtake(int to, int n)
{
    int a = rcluster; int b = rused; int c = rleft;
    rcluster = mcl[0]; rused = mcl[1]; rleft = mcl[2];
    int got = rtake(to, n);
    mcl[0] = rcluster; mcl[1] = rused; mcl[2] = rleft;
    rcluster = a; rused = b; rleft = c;
    return got;
}

// At least "want" bytes in the input buffer, unless the file ends first.
void mneed(int want)
{
    int left = mhave - mat;
    if (left >= want || mcl[2] <= 0) return;
    // What's left goes to the front, so that new blocks land on a word.
    int off = (4 - (left & 3)) & 3;
    int i;
    if (off + 0 < mat) { for (i = 0; i < left; i++) w8(MIN + off + i, r8(MIN + mat + i)); }
    else if (off > mat) { for (i = left - 1; i >= 0; i--) w8(MIN + off + i, r8(MIN + mat + i)); }
    mat = off;
    mhave = off + left;
    int room = (MINLEN - mhave) & ~511;
    if (room > 0) mhave += monbig ? domtake(MIN + mhave, room) : onbig(&domtake, MIN + mhave, room);
}

int mbyte() { if (mat >= mhave) mneed(1); if (mat >= mhave) return -1; int b = r8(MIN + mat); mat++; return b; }

// Where in the file the next byte is.
int mfilepos() { return msize - mcl[2] - (mhave - mat); }

int dompass(int n, int x)
{
    int a = rcluster; int b = rused; int c = rleft;
    rcluster = mcl[0]; rused = mcl[1]; rleft = mcl[2];
    rpass(n);
    mcl[0] = rcluster; mcl[1] = rused; mcl[2] = rleft;
    rcluster = a; rused = b; rleft = c;
    return 0;
}

void mskip(int n)
{
    // A lot (like an album cover): whole blocks of the file are gone over without reading them.
    int k = mhave - mat;
    if (n > k + 8192 && mcl[2] > 0)
    {
        n -= k; mat = mhave;
        int whole = n & ~511;
        if (monbig) dompass(whole, 0); else onbig(&dompass, whole, 0);
        n -= whole;
    }
    while (n > 0)
    {
        if (mat >= mhave) { mneed(1); if (mat >= mhave) return; }
        int k = mhave - mat;
        if (k > n) k = n;
        mat += k;
        n -= k;
    }
}

void mcopy(int to, int n)
{
    while (n > 0)
    {
        if (mat >= mhave) { mneed(1); if (mat >= mhave) return; }
        int k = mhave - mat;
        if (k > n) k = n;
        int i;
        for (i = 0; i < k; i++) w8(to + i, r8(MIN + mat + i));
        to += k; mat += k; n -= k;
    }
}

int mbig4(int p) { return hdrword(p); }
int msafe(int p) { return (r8(p) & 127) << 21 | (r8(p + 1) & 127) << 14 | (r8(p + 2) & 127) << 7 | (r8(p + 3) & 127); }

// The text of a tag: what it says, as letters the DS has.
void mtext(int to, int n, int enc)
{
    int k = 0; int be = enc == 2;
    if (enc == 1 && n >= 2) { int a = mbyte(); int b = mbyte(); n -= 2; be = a == 0xFE && b == 0xFF; }
    while (n > 0)
    {
        int c;
        if (enc == 1 || enc == 2) { int a = mbyte(); int b = mbyte(); n -= 2; c = be ? a << 8 | b : b << 8 | a; }
        else if (enc == 3)
        {
            c = mbyte(); n--;
            if (c >= 0xC0 && n > 0)
            {
                int more = c >= 0xF0 ? 3 : c >= 0xE0 ? 2 : 1;
                c &= 0x3F >> more;
                while (more > 0 && n > 0) { c = c << 6 | (mbyte() & 0x3F); n--; more--; }
            }
        }
        else { c = mbyte(); n--; }
        if (c <= 0) { if (k > 0) { mskip(n); n = 0; } }
        else if (k < 63) { c = c >= 0xC0 && c <= 0xFF ? plainletter(c) : plainletter(c); if (c < 32 || c > 126) c = '?'; w8(to + k, c); k++; }
    }
    w8(to + k, 0);
}

// A picture in the tag: the first one, or the front cover.
void mpicture(int n, int ver)
{
    int enc = mbyte(); n--;
    int c;
    if (ver == 2) { mskip(3); n -= 3; }
    else { do { c = mbyte(); n--; } while (c > 0 && n > 0); }
    int type = mbyte(); n--;
    if (enc == 1 || enc == 2) { int a; int b; do { a = mbyte(); b = mbyte(); n -= 2; } while ((a | b) > 0 && n > 0); }
    else { do { c = mbyte(); n--; } while (c > 0 && n > 0); }
    // Only where it is: it's read when it's shown (that makes starting a song much faster).
    if (n > 0 && (mpicbytes == 0 || (type == 3 && mpictype != 3))) { mpicat = mfilepos(); mpicbytes = n; mpictype = type; }
    mskip(n);
}

// The ID3 tag at the start: name, artist, album and picture.
void mid3()
{
    if (mhave - mat < 10 || r8(MIN + mat) != 'I' || r8(MIN + mat + 1) != 'D' || r8(MIN + mat + 2) != '3') return;
    int ver = r8(MIN + mat + 3);
    int flags = r8(MIN + mat + 5);
    int left = msafe(MIN + mat + 6);
    mskip(10);
    if (ver < 2 || ver > 4 || (flags & 0x80)) { mskip(left); return; }
    if (flags & 0x40)
    {
        mneed(4);
        int e = ver == 4 ? msafe(MIN + mat) : mbig4(MIN + mat) + 4;
        mskip(e); left -= e;
    }
    int head = ver == 2 ? 6 : 10;
    while (left > head)
    {
        mneed(head);
        int p = MIN + mat;
        int id; int n;
        if (ver == 2) { id = r8(p) << 16 | r8(p + 1) << 8 | r8(p + 2); n = r8(p + 3) << 16 | r8(p + 4) << 8 | r8(p + 5); }
        else { id = mbig4(p); n = ver == 4 ? msafe(p + 4) : mbig4(p + 4); }
        mskip(head);
        left -= head;
        if (id == 0 || n < 0 || n > left) break;
        left -= n;
        if (n > 1 && (id == 0x54495432 || id == 0x545432)) { int e = mbyte(); mtext(mtitle, n - 1, e); }
        else if (n > 1 && (id == 0x54504531 || id == 0x545031)) { int e = mbyte(); mtext(martist, n - 1, e); }
        else if (n > 1 && (id == 0x54414C42 || id == 0x54414C)) { int e = mbyte(); mtext(malbum, n - 1, e); }
        else if (n > 4 && (id == 0x41504943 || id == 0x504943)) mpicture(n, ver);
        else mskip(n);
    }
    mskip(left);
    if (ver == 4 && (flags & 0x10)) mskip(10);
}

// Finds the next frame and leaves mat at it. Gives its header, or 0 when the file has none anymore.
int mfind()
{
    int tries = 0;
    while (tries < 200000)
    {
        mneed(4096);
        if (mhave - mat < 4) return 0;
        int h = hdrword(MIN + mat);
        if (mh ? hdrsame(mh, h) : hdrok(h))
        {
            int n = hdrbytes(h);
            if (mhave - mat < n) return 0;
            // The first one must be followed by another one like it.
            if (mh || mhave - mat < n + 4 || hdrsame(h, hdrword(MIN + mat + n))) return h;
        }
        mat++;
        tries++;
    }
    return 0;
}

// How long the song is: from the Xing or VBRI frame at the start, or else from the size of the file.
void mxing(int h, int audio)
{
    int p = MIN + mat + 4 + (((h >> 16) & 1) == 0) * 2 + hdrside(h);
    int tag = hdrword(p);
    int frames = 0;
    // "Info" means every frame is the same size, so the size of the file says it best (some programs write a wrong count there).
    if (tag == 0x58696E67 && (r8(p + 7) & 1)) frames = hdrword(p + 8);
    if (hdrword(MIN + mat + 36) == 0x56425249) frames = hdrword(MIN + mat + 50);
    int all; int per;
    if (frames > 0 && frames < 2000000) { all = frames * hdrsamples(h); per = hdrrate(h); }
    else { all = msize - audio; per = hdrkbps(h) * 125; }
    if (per <= 0) per = 1;
    mlength = (all / per) << 12 | ((all % per) << 12) / per;
}

int mnextframe()
{
    int h = mfind();
    if (h == 0) return 0;
    int n = hdrbytes(h);
    mframe(MIN + mat, h, n);
    mat += n;
    return 1;
}

int mramtest()
{
    int a = 0x02000000; int b = 0x02400000;
    int old = r32(a); int oldb = r32(b);
    w32(b, old ^ 0x5A5A1234);
    int more = r32(a) == old && r32(b) == (old ^ 0x5A5A1234);
    w32(b, oldb); w32(a, old);
    return more;
}

// On a DSi, the ARM9 can go twice as fast (133 MHz instead of 67): music needs it.
void mfast()
{
    if ((r32(0x04004008) & 0x80000000) == 0 || (r16(0x04004004) & 1)) return;
    w16(0x04004004, r16(0x04004004) | 1);
    int i; for (i = 0; i < 16; i++) { }
}

int mbigram()
{
    mfast();
    if (mramtest()) return 1;
    // A DSi switches its 16 MB on only when asked.
    if ((r32(0x04004008) & 0x80000000) == 0) return 0;
    w32(0x04004008, r32(0x04004008) | 0xC000);
    return mramtest();
}


int domusicopen(int path, int a)
{
    if (findfile(path) == 0 || (ekind & 16) || esize < 64) return 0;
    monbig = 1;
    mfilecl = ecluster; mpicat = 0; mpicfor = -1;
    mcl[0] = ecluster; mcl[1] = 0; mcl[2] = esize; msize = esize;
    mat = 0; mhave = 0;
    w8(mtitle, 0); w8(martist, 0); w8(malbum, 0);
    mpicbytes = 0; mpictype = -1;
    mneed(4096);
    mid3();
    mh = 0;
    int h = mfind();
    if (h == 0) { monbig = 0; return 0; }
    mh = h;
    mxing(h, msize - mcl[2] - (mhave - mat));
    int rate = hdrrate(h);
    mhalf = rate > 24000;
    mout = mhalf ? rate >> 1 : rate;
    int div = (16756991 + (mout >> 1)) / mout;
    mtimer = (65536 - div) & 0xFFFF;
    mspv = (280095 / div) << 16 | ((280095 % div) << 16) / div;
    mreset();
    mwrite = 0; mbase = 0; mend = -1;
    monbig = 0;
    return 1;
}

// ================================================================ playing it

int mplayed() { return mulsh(vbl - mvstart, mspv, 16); }
void mstartring() { mvstart = vbl; sound(7, MRING, MRINGLEN >> 1, mtimer); }
void mstopring() { sound(5, MUSICID, 0, 0); }

void musicstop() { if (mstate == 1) mstopring(); mstate = 0; mgen++; if (jcover) jabort = 1; jbusy = 0; }

// Lines of the screen that are left before it's done.
int mleft() { int vc = r16(0x04000006); return vc < 192 ? 192 - vc : 455 - vc; }

// How far a song that starts is: 0 to 99 while it gets ready, 100 when it plays (or is paused or over), 0 without one.
int musicloaded()
{
    if (mstate == 0) return 0;
    if (mstate != 4) return 100 << 12;
    int n = mout / 5;
    if (n <= 0) return 0;
    int k = mwrite * 100 / n;
    return (k > 99 ? 99 : k) << 12;
}

void musicplay()
{
    int path = tpop();
    musicstop();
    worked = 0;
    int me = mgen;
    if (cardready() == 0 || mbigram() == 0) return;
    if (mtabled == 0) { mtables(); mtabled = 1; }
    mwrite = 0; mout = 0;
    mstate = 4;
    int ok = onbig(&domusicopen, path, 0);
    if (ok)
    {
        dmaclear(MRING, MRINGLEN * 2);
        // A fifth of a second of sound before it starts (here, where the decoder's numbers are in the fast memory). Meanwhile the
        // screens go on (a loading bar, say): when a picture is due, this script waits for the next one.
        while (mwrite < mout / 5 && mnextframe())
            if (cur && mleft() < (mlines < 70 ? 70 : mlines)) { yield(); if (mgen != me) return; }
        ok = mwrite > 0;
    }
    if (mgen != me) return;
    worked = ok;
    if (ok) { mstartring(); mstate = 1; }
    else mstate = 0;
}

// The album cover from the file into MTAG (on a big stack). Gives where the picture starts, or 0.
int domloadpic(int x, int y)
{
    int a = rcluster; int b = rused; int c = rleft;
    rcluster = mfilecl; rused = 0; rleft = msize;
    int from = mpicat & ~511;
    rpass(from);
    int want = mpicat - from + mpicbytes;
    int got = 0;
    while (got < want)
    {
        int k = want - got;
        if (k > 16384) k = 16384;
        int n = rtake(MTAG + got, k);
        if (n <= 0) break;
        got += n;
        // The music mustn't run out meanwhile.
        int d = rcluster; int e = rused; int f = rleft;
        rcluster = a; rused = b; rleft = c;
        musickeep();
        rcluster = d; rused = e; rleft = f;
    }
    rcluster = a; rused = b; rleft = c;
    return got >= want ? MTAG + mpicat - from : 0;
}

void musicpause()
{
    if (mstate != 1) return;
    int p = mplayed();
    if (p > mwrite) p = mwrite;
    mstopring();
    mpaused = p;
    mstate = 2;
}

void musicresume()
{
    if (mstate != 2) return;
    // The ring turns, so that what comes next is at its start.
    int n = mwrite - mpaused;
    if (n < 0) n = 0;
    if (n > MRINGLEN) n = MRINGLEN;
    int i;
    for (i = 0; i < n; i++) w16(MSPARE + i * 2, r16(MRING + (((mpaused + i) & (MRINGLEN - 1)) << 1)));
    for (i = 0; i < n; i++) w16(MRING + i * 2, r16(MSPARE + i * 2));
    mbase += mpaused;
    mwrite = n;
    if (mend >= 0) mend -= mpaused;
    mstartring();
    mstate = 1;
}

// Done while the DS waits for the screen: decodes a frame when the ring has room for it. Gives 1 if it did something.
int musicwork()
{
    if (mstate != 1) return 0;
    int p = mplayed();
    if (mend >= 0)
    {
        if (p >= mend) { mstopring(); mbase += mend; mstate = 3; }
        return 0;
    }
    if (mwrite - p > MRINGLEN - 2400 || (jbusy && mwrite - p > mout / 2)) return 0;
    // Too late: what's in the ring now is old sound, and silence is better than hearing that again.
    if (mwrite < p) { dmaclear(MRING, MRINGLEN * 2); mwrite = p + 64; mlate++; }
    // A frame that's decoded while the screen should get its next picture makes the game miss a picture: so only when there's
    // time left for it (from how long the last ones took), or when the sound is about to run out.
    int vc = r16(0x04000006);
    int lines = vc < 192 ? 192 - vc : 455 - vc;
    if (mlines < 70) mlines = 70;
    if (lines < mlines && mwrite - p > mout / 8) return 0;
    int from = mline();
    int more = mnextframe();
    int took = mline() - from;
    mtook = took;
    if (took + 16 > mlines) mlines = took + 16; else mlines -= (mlines - took - 16 + 7) >> 3;
    if (mlines > 190) mlines = 190;      // longer than a picture: right after the screen is done is the best time
    if (more == 0)
    {
        // The end: silence after it, until it has been played.
        mend = mwrite;
        int i;
        for (i = 0; i < MRINGLEN - (mend - p); i++) w16(MRING + (((mend + i) & (MRINGLEN - 1)) << 1), 0);
    }
    return 1;
}

// While something else takes long (like a big album cover): enough sound ahead, so it doesn't stop. A few frames at most each
// time: a console that decodes a song only a bit faster than it plays would never get far ahead, and everything else would wait.
void musickeep()
{
    if (mstate != 1 || mend >= 0) return;
    int was = monbig;
    monbig = 1;
    int k = 0;
    while (k < 3 && mwrite - mplayed() < mout / 2) { if (mnextframe() == 0) break; k++; }
    monbig = was;
}

// Every picture: when the game is too busy to leave time, the sound still mustn't run out.
// A frame of a song is about 1/40 of a second: when a busy game has fewer pictures than that, one each time isn't enough.
void musicframe()
{
    int k = 0;
    while (k < 4 && mstate == 1 && mend < 0 && mwrite - mplayed() < mout / 5) { if (musicwork() == 0) break; k++; }
}

int msecs(int n) { if (mout <= 0) return 0; return (n / mout) << 12 | ((n % mout) << 12) / mout; }
int musictime()
{
    if (mstate == 1) { int p = mplayed(); if (mend >= 0 && p > mend) p = mend; return msecs(mbase + p); }
    if (mstate == 2) return msecs(mbase + mpaused);
    if (mstate == 3) return msecs(mbase);
    return 0;
}
int musiclength() { return mstate ? mlength : 0; }
int musicplaying() { return mstate == 1; }
int musicinfo(int k)
{
    int s = k == 0 ? mtitle : k == 1 ? martist : malbum;
    int i;
    for (i = 0; i < 63 && r8(s + i); i++) tchar(r8(s + i));
    return 0;
}
