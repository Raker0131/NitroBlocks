// NitroBlocks game engine: the blocks for folders, text files and saved games. Uses enginecard.nc.

// ================================================================ the open folder

const THINGS = 1000;
const NAMEROOM = 32768;
int things;
int thing[4000];            // for every file or folder: its name, kind, size, date
byte names[NAMEROOM];
int thingorder[THINGS];

int before(int a, int b)
{
    int x = thing + a * 16;
    int y = thing + b * 16;
    if ((x[1] ^ y[1]) & 16) return x[1] & 16;
    int p = x[0]; int q = y[0];
    while (r8(p) && lowletter(r8(p)) == lowletter(r8(q))) { p++; q++; }
    return lowletter(r8(p)) < lowletter(r8(q));
}

// Reads what's in the open folder: folders first, then files, both in the order of the alphabet.
int dolist(int a, int b)
{
    int i;
    things = 0;
    int at = names;
    dopen(herefolder);
    while (things < THINGS && dnext())
    {
        if (isdots() || (ekind & 6)) continue;      // hidden things and the console's own stay hidden
        int n = tsize(ename);
        if (at + n + 1 > names + NAMEROOM) break;
        int t = thing + things * 16;
        t[0] = at; t[1] = ekind; t[2] = esize; t[3] = edate << 16 | etime;
        for (i = 0; i <= n; i++) w8(at + i, ename[i]);
        at += n + 1;
        thingorder[things] = things;
        things++;
    }
    int gap = things;
    int moved = 1;
    while (gap > 1 || moved)
    {
        gap = gap * 10 / 13;
        if (gap < 1) gap = 1;
        moved = 0;
        for (i = 0; i + gap < things; i++)
            if (before(thingorder[i + gap], thingorder[i])) { int k = thingorder[i]; thingorder[i] = thingorder[i + gap]; thingorder[i + gap] = k; moved = 1; }
    }
    return 1;
}

int dofolder(int path, int a)
{
    int i; int n;
    if (r8(path) == 0) return dolist(0, 0);
    if (r8(path) == '.' && r8(path + 1) == '.' && r8(path + 2) == 0)
    {
        // Back to the folder that this one is in.
        n = tsize(herepath);
        if (n == 0) return dolist(0, 0);
        n--;
        while (n > 0 && herepath[n - 1] != '/') n--;
        if (dfind(herefolder, "..") == 0) return 0;
        herefolder = ecluster;
        herepath[n] = 0;
        return dolist(0, 0);
    }
    int from = path;
    if (r8(path) == '/' && r8(path + 1) == 0) { herefolder = 0; herepath[0] = 0; return dolist(0, 0); }
    if (findpath(path, 0) == 0) return 0;
    if (lastname[0])
    {
        if (dfind(atfolder, lastname) == 0 || (ekind & 16) == 0) return 0;
        atfolder = ecluster;
    }
    herefolder = atfolder;
    n = r8(from) == '/' ? 0 : tsize(herepath);
    if (r8(from) == '/') from++;
    while (r8(from) && n < 190) { herepath[n] = r8(from); n++; from++; }
    if (lastname[0] && n < 190)
    {
        // With the small and capital letters that it really has.
        if (herepath[n - 1] == '/') n--;
        int l = tsize(ename);
        for (i = 0; i < l; i++) if (n - l + i >= 0) herepath[n - l + i] = ename[i];
    }
    if (n && herepath[n - 1] != '/') { herepath[n] = '/'; n++; }
    herepath[n] = 0;
    return dolist(0, 0);
}
void openfolder(int path) { if (cardready()) onbig(&dofolder, path, 0); else things = 0; }
int thingat(int n) { n = n >> 12; return n >= 1 && n <= things ? thing + thingorder[n - 1] * 16 : 0; }
int foldername() { return tstr(herepath); }
int thingname(int n) { int t = thingat(n); if (t) tstr(t[0]); return 0; }
int thingfolder(int n) { int t = thingat(n); return t ? (t[1] >> 4) & 1 : 0; }
int kilobytes(int n) { return n <= 0 ? 0 : n < 536870912 ? imax(4, (n >> 10) << 12 | (n & 1023) << 2) : 524287.0; }
int thingsize(int n) { int t = thingat(n); return t ? kilobytes(t[2]) : 0; }
int two(int v) { tchar('0' + v / 10 % 10); tchar('0' + v % 10); return 0; }
int thingdate(int n)
{
    int t = thingat(n);
    if (t == 0) return 0;
    int d = t[3] >>> 16;
    tint(1980 + (d >> 9)); tchar('-'); two((d >> 5) & 15); tchar('-'); two(d & 31);
    return 0;
}
// After a change the open folder is looked through again.
void again() { onbig(&dolist, 0, 0); }

int worked;                 // did the last thing with the card work?
void makefolder(int path) { worked = cardready() ? onbig(&domakefolder, path, 0) : 0; if (worked) again(); }
void deletefile(int path) { worked = cardready() ? onbig(&dodelete, path, 0) : 0; if (worked) again(); }
void renamefile() { int b = tpop(); int a = tpop(); worked = cardready() ? onbig(&dorename, a, b) : 0; if (worked) again(); }
void copyfile() { int b = tpop(); int a = tpop(); worked = cardready() ? onbig(&docopy, a, b) : 0; if (worked) again(); }
void addtofile() { int b = tpop(); int a = tpop(); worked = cardready() ? onbig(&doappend, b, a) : 0; if (worked) again(); }

// ================================================================ the open text file

int tfbuf, tflen, tfmax, tfwide, tfcut;     // tfcut: the file is bigger than the memory, so it can only be read
int tflines, tfat, tfgo;
int tfmark[16384];                          // where every 16th line starts
byte tfname[300];

// Where the line at p ends. tfgo: where the next one starts. (tfscan is machine code, because books are long.)
int tfbox[2];
int tfstop(int p)
{
    tfbox[0] = tfwide;
    p = tfscan(p, tfbuf + tflen, tfbox);
    tfgo = tfbox[1];
    return p;
}

// Finds out where lines start, a piece at a time.
void tfcount(int bytes)
{
    int stop = tfbuf + tflen;
    int until = tfat + bytes;
    while (tfat < stop && tfat < until)
    {
        if ((tflines & 15) == 0) { if (tflines >= 262144) return; tfmark[tflines >> 4] = tfat; }
        tfstop(tfat);
        tfat = tfgo;
        tflines++;
    }
}

// Counts again from the line before the one at p.
void tfagain(int p)
{
    int k = (tflines + 15) >> 4;
    while (k > 0 && tfmark[k - 1] > p) k--;
    if (k > 0) k--;
    tflines = k * 16;
    tfat = k ? tfmark[k] : tfbuf;
    tfcount(65536);
}

int tfline(int n)
{
    if (n < 0) return 0;
    while (n >= tflines && tfat < tfbuf + tflen) tfcount(16384);
    if (n >= tflines) return 0;
    int p = tfmark[n >> 4];
    n = n & 15;
    while (n > 0) { tfstop(p); p = tfgo; n--; }
    return p;
}

void fileframe() { if (tfbuf && tfat < tfbuf + tflen) tfcount(6144); }

void closetext()
{
    tfbuf = roomstart();
    tfmax = textend() - tfbuf - 512;
    tflen = 0; tflines = 0; tfat = tfbuf; tfcut = 0; tfname[0] = 0;
}

void remembername(int path)
{
    // Its whole path, so it's still the same file when another folder is opened.
    int n = 0;
    if (r8(path) != '/')
    {
        tfname[0] = '/';
        n = 1;
        int k;
        for (k = 0; herepath[k]; k++) { tfname[n] = herepath[k]; n++; }
    }
    while (r8(path) && n < 299) { tfname[n] = r8(path); n++; path++; }
    tfname[n] = 0;
}

void opentext(int path, int wide)
{
    closetext();
    tfwide = clamp(wide >> 12, 0, 150);
    int n = readfile(path, tfbuf, tfmax);
    worked = n >= 0;
    if (worked == 0) return;
    remembername(path);
    tflen = n;
    tfcut = esize > n;
    int from = tfbuf;
    int stop = tfbuf + n;
    int to = tfbuf;
    if (n >= 2 && r8(from) == 0xFF && r8(from + 1) == 0xFE)
    {
        // Two bytes for every letter.
        for (from += 2; from + 1 < stop; from += 2) { int c = get16(from); if (c != 13) { w8(to, c < 128 ? c : plainletter(c)); to++; } }
        tflen = to - tfbuf;
    }
    else
    {
        if (n >= 3 && r8(from) == 0xEF && r8(from + 1) == 0xBB && r8(from + 2) == 0xBF) from += 3;
        to = squeeze(from, to, stop);
        tflen = to - tfbuf;
    }
    tfcount(65536);
}

// One letter of the text file. Files from a PC can have letters that take two or three bytes.
int readline(int n)
{
    int p = tfline((n >> 12) - 1);
    if (p == 0) return 0;
    int end = tfstop(p);
    while (p < end)
    {
        int c = r8(p);
        p++;
        if (c >= 0x80)
        {
            int d = r8(p) ^ 0x80;
            if (c >= 0xC2 && c < 0xE0 && p < end && d < 64) { c = (c & 31) << 6 | d; p++; }
            else if (c >= 0xE0 && c < 0xF0 && p + 1 < end && d < 64) { c = (c & 15) << 12 | d << 6 | (r8(p + 1) & 63); p += 2; }
            else if (c >= 0xF0 && p + 2 < end && d < 64) { c = 0xFFFF; p += 3; }
            if (c == 0x2026) { tchar('.'); tchar('.'); }
        }
        if (c == 0xFEFF || c == 0xAD) continue;
        tchar(plainletter(c));
    }
    return 0;
}

// Takes "gone" bytes away at p and puts n bytes from a text there.
void tfchange(int p, int gone, int from, int n)
{
    if (tfcut || tfbuf == 0 || tflen + n - gone > tfmax) return;
    int more = n - gone;
    int end = tfbuf + tflen;
    int q;
    if (more > 0) for (q = end - 1; q >= p + gone; q--) w8(q + more, r8(q));
    if (more < 0) for (q = p + gone; q < end; q++) w8(q + more, r8(q));
    while (n > 0) { w8(p, r8(from)); p++; from++; n--; }
    tflen += more;
    tfagain(p - 1 > tfbuf ? p - 1 : tfbuf);
}

void textready() { if (tfbuf == 0) closetext(); }

void setline(int n)
{
    int s = tpop();
    int p = tfline((n >> 12) - 1);
    if (p) tfchange(p, tfstop(p) - p, s, tsize(s));
}
void addtext(int s)
{
    textready();
    int end = tfbuf + tflen;
    if (tflen && r8(end - 1) != 10) tfchange(end, 0, "\n", 1);
    end = tfbuf + tflen;
    tfchange(end, 0, "\n", 1);
    tfchange(end, 0, s, tsize(s));
}
void addline() { addtext(tpop()); }
void insertline(int n)
{
    int s = tpop();
    textready();
    int p = tfline((n >> 12) - 1);
    if (p == 0) { addtext(s); return; }
    tfchange(p, 0, "\n", 1);
    tfchange(p, 0, s, tsize(s));
}
void removeline(int n)
{
    int p = tfline((n >> 12) - 1);
    if (p == 0) return;
    tfstop(p);
    tfchange(p, tfgo - p, p, 0);
}

// The next line from line n on that has this text in it, or 0.
int findline(int n)
{
    int s = tpop();
    int length = tsize(s);
    if (length == 0) return 0;
    int l = imax(1, n >> 12);
    int p = tfline(l - 1);
    int first = lowletter(r8(s));
    while (p)
    {
        int end = tfstop(p);
        int next = tfgo;
        while (p + length <= end)
        {
            if (lowletter(r8(p)) == first)
            {
                int i = 1;
                while (i < length && lowletter(r8(p + i)) == lowletter(r8(s + i))) i++;
                if (i == length) return l << 12;
            }
            p++;
        }
        if (next >= tfbuf + tflen) return 0;
        p = next;
        l++;
    }
    return 0;
}

// Lines end the way Windows likes it, so the file looks right in Notepad too.
int dosavetext(int path, int a)
{
    if (findpath(path, 1) == 0 || lastname[0] == 0) return 0;
    int folder = atfolder;
    int p = tfbuf;
    int end = tfbuf + tflen;
    wopen();
    while (p < end && wbad == 0)
    {
        int q = p;
        while (q < end && r8(q) != 10) q++;
        wput(p, q - p);
        if (q < end) wtext("\r\n");
        p = q + 1;
    }
    return wdone(folder, lastname);
}
void savetext(int path)
{
    worked = 0;
    textready();
    if (tfcut || cardready() == 0) return;
    if (r8(path) == 0) path = tfname;
    if (r8(path) == 0) return;
    worked = onbig(&dosavetext, path, 0);
    if (worked && path != tfname) remembername(path);
    if (worked) again();
}
int textlines() { if (tfbuf) tfcount(0x1000000); return tflines << 12; }

// ================================================================ saved games

// A saved game has every variable and list, each with a number made from its name. So a save still works
// after the game got more variables. SAVEROOM: how many words all of them can need.
int savebuf[SAVEROOM];
int savehow, savepos, saveend;
byte savename[64];

int savesum(int p, int words)
{
    int s = 0x1234567;
    int i;
    for (i = 0; i < words; i++) s = (s << 5 | s >>> 27) ^ p[i] + 0x9E3779B9;
    return s;
}

// The game's own functions call this for everything that belongs into a saved game.
void saveitem(int id, int at, int words)
{
    int i;
    if (savehow == 0)
    {
        if (words > 1) words = at[0] + 1;       // a list: only as long as it is
        savebuf[savepos] = id; savebuf[savepos + 1] = words;
        for (i = 0; i < words; i++) savebuf[savepos + 2 + i] = at[i];
        savepos += words + 2;
        return;
    }
    int p = 4;
    while (p < saveend)
    {
        int n = savebuf[p + 1];
        if (savebuf[p] == id)
        {
            for (i = 0; i < n && i < words; i++) at[i] = savebuf[p + 2 + i];
            return;
        }
        p += n + 2;
    }
}

int savefile(int slot)
{
    // This can happen in the middle of building another text.
    int keeppos = tpos;
    int keepend = tend;
    tbegin(savename, 64);
    tstr("/NitroBlocks/");
    tstr(gamename);
    if (slot > 0) { tchar(' '); tint(slot); }
    tstr(".sav");
    tpos = keeppos; tend = keepend;
    return savename;
}

// Saves are locked (XTEA, a well known cipher), the way many DS games do it: somebody who looks into the file only sees noise,
// and a changed or damaged file doesn't load. The key comes from the game's name, and from a password if the game set one.
int savepw[4];
int keptread;
int lockkey[4];
int lx, ly;
void lockpair()
{
    int s = 0; int i;
    for (i = 0; i < 32; i++)
    {
        lx += (((ly << 4) ^ (ly >>> 5)) + ly) ^ (s + lockkey[s & 3]);
        s += 0x9E3779B9;
        ly += (((lx << 4) ^ (lx >>> 5)) + lx) ^ (s + lockkey[(s >>> 11) & 3]);
    }
}
// The same both ways: it mixes the words with noise that only the key makes.
void lock(int p, int words, int nonce)
{
    int i;
    for (i = 0; i < 4; i++) lockkey[i] = r32(savekey + i * 4) ^ savepw[i];
    for (i = 0; i < words; i += 2)
    {
        lx = nonce; ly = i;
        lockpair();
        p[i] ^= lx;
        if (i + 1 < words) p[i + 1] ^= ly;
    }
}

void savepassword()
{
    int s = tpop();
    int i;
    for (i = 0; i < 4; i++)
    {
        int h = 0x811C9DC5 + i * 0x01000193;
        int k = s;
        while (r8(k)) { h = (h ^ r8(k)) * 0x01000193; k++; }
        savepw[i] = r8(s) ? h : 0;
    }
    keptread = 0;
}

int slotof(int n) { return clamp((n + 2048) >> 12, 1, 999); }

int writesave(int slot)
{
    savebuf[0] = 0x5653424E;
    int nonce = (vbl * 0x6C8E9CF5 ^ r16(0x04000006) << 16 ^ savepos) & 0xFFFFFF;
    savebuf[1] = 2 | nonce << 8;
    savebuf[2] = savepos;
    savebuf[3] = savesum(savebuf + 16, savepos - 4);
    lock(savebuf + 16, savepos - 4, nonce);
    int ok = writefile(savefile(slot), savebuf, savepos * 4);
    lock(savebuf + 16, savepos - 4, nonce);
    return ok;
}

int readsave(int slot)
{
    int n = readfile(savefile(slot), savebuf, SAVEROOM * 4);
    int v = savebuf[1] & 255;
    if (n < 16 || savebuf[0] != 0x5653424E || v < 1 || v > 2) return 0;
    saveend = savebuf[2];
    if (saveend * 4 != n) return 0;
    // Saves of older versions of NitroBlocks aren't locked.
    if (v == 2) lock(savebuf + 16, saveend - 4, savebuf[1] >>> 8);
    return saveend * 4 == n && savebuf[3] == savesum(savebuf + 16, saveend - 4);
}

void savegame(int n)
{
    savehow = 0; savepos = 4;
    saveall();
    worked = writesave(slotof(n));
}
void loadgame(int n)
{
    worked = readsave(slotof(n));
    if (worked == 0) return;
    savehow = 1;
    saveall();
}
int hassave(int n) { return thereis(savefile(slotof(n)), 0); }
void dropsave(int n) { if (hassave(n)) worked = onbig(&dodelete, savename, 0); }

// Single numbers with a name, like a high score. They're in a file of their own.
const KEPT = 100;
int kept[200];
int keptcount;
int nameid(int s)
{
    int h = 5381;
    while (r8(s) == ' ') s++;
    while (r8(s)) { h = h * 33 + lowletter(r8(s)); s++; }
    return h;
}
void readkept()
{
    if (keptread) return;
    if (cardready() == 0) return;
    keptread = 1;
    keptcount = 0;
    if (readsave(0) == 0) return;
    int p = 4;
    while (p < saveend && keptcount < KEPT) { kept[keptcount * 2] = savebuf[p]; kept[keptcount * 2 + 1] = savebuf[p + 2]; keptcount++; p += 3; }
}
int keptplace(int id) { int i; for (i = 0; i < keptcount; i++) if (kept[i * 2] == id) return i; return -1; }
void keep(int v)
{
    int id = nameid(tpop());
    readkept();
    int i = keptplace(id);
    if (i >= 0 && kept[i * 2 + 1] == v) { worked = 1; return; }
    if (i < 0) { if (keptcount >= KEPT) { worked = 0; return; } i = keptcount; keptcount++; kept[i * 2] = id; }
    kept[i * 2 + 1] = v;
    savepos = 4;
    for (i = 0; i < keptcount; i++) { savebuf[savepos] = kept[i * 2]; savebuf[savepos + 1] = 1; savebuf[savepos + 2] = kept[i * 2 + 1]; savepos += 3; }
    worked = writesave(0);
}
int keptvalue()
{
    int id = nameid(tpop());
    readkept();
    int i = keptplace(id);
    return i < 0 ? 0 : kept[i * 2 + 1];
}

// ---- when the game starts
void beginfiles()
{
    herefolder = 0;
    herepath[0] = 0;
    things = 0;
    worked = 1;
    closetext();
}
