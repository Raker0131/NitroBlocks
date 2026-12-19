// NitroBlocks game engine: the memory card. Reads and writes files on cards that are formatted the usual way (FAT16 and FAT32).
// On a DSi the card slot belongs to the ARM7 (chips7.nc). On a DS the card is in the flashcard, and the flashcard's menu puts
// its own driver into the game: the "dldi" block that the game builder leaves room for.
//
// Writing is done in an order that keeps everything whole even if the power goes away: first the new contents into free places,
// then the table of places, then the folder's entry, and only then the old contents are given back.

// ================================================================ blocks of 512 bytes

int cardstate;              // 0: not looked yet, 1: ready, -1: there's none
int cardway;                // 1: the DSi's slot, 2: the flashcard's driver
int cardfull;               // the last thing didn't fit
int fatlba, fatsize, fatcount, percluster, datalba, clusters, rootcluster, rootlba, rootsectors, wide32, infolba;
int freecount, nextfree;    // freecount -1: not known

void cardours() { w16(0x04000204, r16(0x04000204) & 0xF77F); }

int readpart(int lba, int n, int to)
{
    int tries;
    for (tries = 0; tries < 3; tries++)
    {
        if (cardway == 1) { if (ask7(2, lba, n, to)) return 1; }
        else { cardours(); if (call(r32(dldi + 0x70), lba, n, to) & 255) return 1; }
    }
    return 0;
}

// A card that stumbles over many blocks at once gets them one by one.
int readblocks(int lba, int n, int to)
{
    if (readpart(lba, n, to)) return 1;
    if (n == 1) return 0;
    while (n > 0) { if (readpart(lba, 1, to) == 0) return 0; lba++; n--; to += 512; }
    return 1;
}

int writeblocks(int lba, int n, int from)
{
    // Never outside of this card's files and tables.
    if (lba != infolba && lba < fatlba) return 0;
    if (lba + n > datalba + clusters * percluster) return 0;
    int tries;
    for (tries = 0; tries < 3; tries++)
    {
        if (cardway == 1) { if (ask7(3, lba, n, from)) return 1; }
        else { cardours(); if (call(r32(dldi + 0x74), lba, n, from) & 255) return 1; }
    }
    return 0;
}

int get16(int p) { return r8(p) | r8(p + 1) << 8; }
int get32(int p) { return get16(p) | get16(p + 2) << 16; }
void put16(int p, int v) { w8(p, v); w8(p + 1, v >> 8); }
void put32(int p, int v) { put16(p, v); put16(p + 2, v >> 16); }

byte sector[512];           // for single blocks
byte dirblock[512];         // the block of a folder that's being looked at
int dirat;                  // which one it is
byte fatblock[4096];        // eight blocks of the table of places
int fatat, fatchanged;

// ================================================================ finding out how the card is formatted

int findsystem(int lba)
{
    if (readblocks(lba, 1, sector) == 0) return 0;
    if (sector[510] != 0x55 || sector[511] != 0xAA) return 0;
    if (get16(sector + 11) != 512) return 0;
    percluster = sector[13];
    if (percluster == 0 || (percluster & (percluster - 1))) return 0;
    int reserved = get16(sector + 14);
    fatcount = sector[16];
    if (reserved == 0 || fatcount < 1 || fatcount > 2) return 0;
    int all = get16(sector + 19);
    if (all == 0) all = get32(sector + 32);
    fatsize = get16(sector + 22);
    if (fatsize == 0) fatsize = get32(sector + 36);
    rootsectors = (get16(sector + 17) * 32 + 511) >> 9;
    fatlba = lba + reserved;
    rootlba = fatlba + fatsize * fatcount;
    datalba = rootlba + rootsectors;
    if (all <= 0 || fatsize <= 0 || datalba - lba >= all) return 0;
    clusters = (all - (datalba - lba)) / percluster;
    if (clusters < 4085) return 0;                  // very small disks work differently
    wide32 = clusters >= 65525;
    int most = fatsize * (wide32 ? 128 : 256) - 2;  // no more places than the table has
    if (clusters > most) clusters = most;
    rootcluster = 0;
    infolba = -1;
    freecount = -1;
    nextfree = 2;
    if (wide32)
    {
        if (rootsectors) return 0;
        if (get16(sector + 40) & 0x80)
        {
            // Only one of the tables is used.
            fatlba += (get16(sector + 40) & 15) * fatsize;
            fatcount = 1;
        }
        rootcluster = get32(sector + 44);
        int info = get16(sector + 48);
        if (info > 0 && info < reserved && readblocks(lba + info, 1, sector) && get32(sector) == 0x41615252 && get32(sector + 484) == 0x61417272)
        {
            infolba = lba + info;
            freecount = get32(sector + 488);
            if (freecount < 0 || freecount > clusters) freecount = -1;
            int hint = get32(sector + 492);
            if (hint >= 2 && hint < clusters + 2) nextfree = hint;
        }
    }
    else if (rootsectors == 0) return 0;
    return 1;
}

int lookforcard(int a, int b)
{
    int i;
    fatat = -1; fatchanged = 0; dirat = -1; infolba = -1;
    cardway = 1;
    if (ask7(1, 0, 0, 0) == 0)
    {
        cardway = 2;
        if (r32(dldi + 0x60) == 0x49444C44) return 0;       // nobody put a driver in
        cardours();
        if ((call(r32(dldi + 0x68)) & 255) == 0) return 0;
        if ((call(r32(dldi + 0x6C)) & 255) == 0) return 0;
    }
    if (findsystem(0)) return 1;
    for (i = 0; i < 4; i++)
    {
        if (readblocks(0, 1, sector) == 0) return 0;
        if (sector[510] != 0x55 || sector[511] != 0xAA) return 0;
        int kind = sector[446 + i * 16 + 4];
        int start = get32(sector + 446 + i * 16 + 8);
        if ((kind == 4 || kind == 6 || kind == 11 || kind == 12 || kind == 14) && start > 0 && findsystem(start)) return 1;
    }
    return 0;
}

int cardready()
{
    if (cardstate == 0) cardstate = onbig(&lookforcard, 0, 0) ? 1 : -1;
    return cardstate == 1;
}

// ================================================================ the table of places: where a file goes on

void savefat()
{
    int i; int k;
    for (i = 0; i < 8; i++)
        if ((fatchanged >> i) & 1)
            for (k = 0; k < fatcount; k++) writeblocks(fatlba + k * fatsize + fatat + i, 1, fatblock + i * 512);
    fatchanged = 0;
}

int fatplace(int c)
{
    int at = c >> (wide32 ? 7 : 8);
    if (fatat < 0 || at < fatat || at >= fatat + 8)
    {
        savefat();
        fatat = at & ~7;
        int n = fatsize - fatat;
        if (readblocks(fatlba + fatat, n > 8 ? 8 : n, fatblock) == 0) { fatat = -1; return 0; }
    }
    return fatblock + (wide32 ? (c << 2) : (c << 1)) - fatat * 512;
}

// What comes after place c: another place, 0 (free), or -1 at the end.
int nextplace(int c)
{
    if (c < 2 || c >= clusters + 2) return -1;
    int p = fatplace(c);
    if (p == 0) return -1;
    int v = wide32 ? r32(p) & 0x0FFFFFFF : r16(p);
    if (v == 0) return 0;
    return v >= 2 && v < clusters + 2 ? v : -1;
}

int setplace(int c, int v)
{
    if (c < 2 || c >= clusters + 2) return 0;
    int p = fatplace(c);
    if (p == 0) return 0;
    if (wide32) w32(p, (r32(p) & 0xF0000000) | (v & 0x0FFFFFFF));
    else w16(p, v);
    fatchanged |= 1 << (((p - fatblock) >> 9) & 7);
    return 1;
}

// Takes a free place, if it can right at "want".
int takeplace(int want)
{
    int c = want >= 2 && want < clusters + 2 ? want : nextfree;
    int i;
    for (i = 0; i < clusters; i++)
    {
        if (c >= clusters + 2) c = 2;
        if (nextplace(c) == 0)
        {
            if (setplace(c, -1) == 0) return 0;
            nextfree = c + 1 < clusters + 2 ? c + 1 : 2;
            if (freecount >= 0) freecount--;
            return c;
        }
        c++;
    }
    cardfull = 1;
    return 0;
}

void giveback(int c)
{
    int i;
    for (i = 0; i < clusters && c >= 2; i++)
    {
        int n = nextplace(c);
        if (n == 0) return;
        setplace(c, 0);
        if (freecount >= 0) freecount++;
        c = n;
    }
}

// Everything that was changed goes to the card.
void settle()
{
    savefat();
    if (infolba < 0) return;
    if (readblocks(infolba, 1, sector) == 0 || get32(sector) != 0x41615252) return;
    put32(sector + 488, freecount);
    put32(sector + 492, nextfree);
    writeblocks(infolba, 1, sector);
}

int placelba(int c) { return datalba + (c - 2) * percluster; }

// ================================================================ walking through a folder

int dcluster, dlba, dleft, doff, dend, dsteps;

void dopen(int cluster)
{
    dend = 0; doff = 0; dsteps = 0;
    dcluster = cluster;
    if (cluster < 2)
    {
        if (wide32) dcluster = rootcluster;
        else { dcluster = 0; dlba = rootlba; dleft = rootsectors; return; }
    }
    dlba = placelba(dcluster);
    dleft = percluster;
}

// The entry here, or 0 after the last one.
int dhere()
{
    if (dend) return 0;
    if (dirat != dlba)
    {
        dirat = -1;
        if (readblocks(dlba, 1, dirblock) == 0) { dend = 1; return 0; }
        dirat = dlba;
    }
    return dirblock + doff;
}

void dstep()
{
    doff += 32;
    if (doff < 512) return;
    doff = 0;
    dleft--;
    dlba++;
    dsteps++;
    if (dleft > 0) return;
    int n = dcluster ? nextplace(dcluster) : -1;
    if (n < 2 || dsteps > 8192) { dend = 1; return; }
    dcluster = n;
    dlba = placelba(n);
    dleft = percluster;
}

int savedplace[4];
void dsave() { savedplace[0] = dcluster; savedplace[1] = dlba; savedplace[2] = dleft; savedplace[3] = doff; }
int foundplace[4];
void dback(int p) { dcluster = p[0]; dlba = p[1]; dleft = p[2]; doff = p[3]; dend = 0; dsteps = 0; }

// What dnext found: its name, kind, first place, size, time, and where the entry is.
byte ename[260];
int ekind, ecluster, esize, edate, etime, elba, eoff, eparts;

int shortsum(int e)
{
    int s = 0;
    int i;
    for (i = 0; i < 11; i++) s = (((s & 1) << 7) + (s >> 1) + r8(e + i)) & 255;
    return s;
}

void longpart(int e)
{
    int n = ((r8(e) & 31) - 1) * 13;
    int i;
    if (n < 0 || n > 240) return;
    for (i = 0; i < 13; i++)
    {
        int at = i < 5 ? 1 + i * 2 : i < 11 ? 4 + i * 2 : 6 + i * 2;
        int c = get16(e + at);
        if (c == 0) { w8(ename + n + i, 0); return; }
        w8(ename + n + i, plainletter(c));
    }
}

void shortname(int e)
{
    int n = 0;
    int i;
    int kind = r8(e + 12);
    int c;
    for (i = 0; i < 8; i++)
    {
        c = r8(e + i);
        if (c == ' ') break;
        if (c == 5 && i == 0) c = 0xE5;
        c = c > 126 ? '_' : c;
        if ((kind & 8) && c >= 'A' && c <= 'Z') c += 32;
        ename[n] = c;
        n++;
    }
    if (r8(e + 8) != ' ')
    {
        ename[n] = '.';
        n++;
        for (i = 8; i < 11; i++)
        {
            c = r8(e + i);
            if (c == ' ') break;
            c = c > 126 ? '_' : c;
            if ((kind & 16) && c >= 'A' && c <= 'Z') c += 32;
            ename[n] = c;
            n++;
        }
    }
    ename[n] = 0;
}

// Goes to the next file or folder. 0: there are no more.
int dnext()
{
    int sum = -1;
    int expect = 0;
    eparts = 0;
    while (1)
    {
        int e = dhere();
        if (e == 0) return 0;
        int first = r8(e);
        if (first == 0) { dend = 1; return 0; }
        int kind = r8(e + 11);
        if (first == 0xE5) { eparts = 0; expect = 0; }
        else if ((kind & 63) == 15)
        {
            // A long name is in front of its entry, in pieces, the last one first.
            int nr = first & 31;
            if (first & 64)
            {
                dsave();
                eparts = 0;
                sum = r8(e + 13);
                expect = nr;
                if (nr * 13 < 260) ename[nr * 13] = 0;
            }
            if (nr == expect && nr > 0 && r8(e + 13) == sum) { longpart(e); eparts++; expect--; }
            else { eparts = 0; expect = 0; }
        }
        else if (kind & 8) { eparts = 0; expect = 0; }
        else
        {
            if (eparts && (expect != 0 || shortsum(e) != sum)) eparts = 0;
            if (eparts == 0) { shortname(e); dsave(); }
            ekind = kind;
            ecluster = get16(e + 26);
            if (wide32) ecluster |= get16(e + 20) << 16;
            esize = get32(e + 28);
            etime = get16(e + 22);
            edate = get16(e + 24);
            elba = dlba;
            eoff = doff;
            dstep();
            return 1;
        }
        dstep();
    }
    return 0;
}

int isdots() { return ename[0] == '.' && (ename[1] == 0 || (ename[1] == '.' && ename[2] == 0)); }
int lowletter(int c) { return c >= 'A' && c <= 'Z' ? c + 32 : c; }
int samename(int a, int b)
{
    while (r8(a) && lowletter(r8(a)) == lowletter(r8(b))) { a++; b++; }
    return r8(a) == 0 && r8(b) == 0;
}

// Looks for a name in a folder.
int dfind(int folder, int name)
{
    dopen(folder);
    while (dnext()) if (samename(ename, name)) { dmacopy(savedplace, foundplace, 16); return 1; }
    return 0;
}

// ================================================================ paths like Books/Story.txt

int herefolder;             // the open folder: its first place, 0 for the card itself
byte herepath[200];         // and its name: "" or "Books/Old/"
int atfolder;               // what findpath found: a folder...
byte lastname[128];         // ...and the last name, without spaces and dots at the end
byte piece[128];

int badletter(int c) { return c < 32 || c > 126 || c == '"' || c == '*' || c == ':' || c == '<' || c == '>' || c == '?' || c == 92 || c == '|'; }

// Splits a path. make: folders that don't exist yet are made.
int findpath(int path, int make)
{
    atfolder = herefolder;
    if (r8(path) == '/') { atfolder = 0; path++; }
    while (1)
    {
        int n = 0;
        while (r8(path) && r8(path) != '/')
        {
            if (n < 120) { piece[n] = badletter(r8(path)) ? '_' : r8(path); n++; }
            path++;
        }
        if (r8(path) == '/')
        {
            path++;
            piece[n] = 0;
            if (n == 0) continue;
            if (dfind(atfolder, piece))
            {
                if ((ekind & 16) == 0) return 0;
                atfolder = ecluster;
            }
            else
            {
                if (make == 0) return 0;
                atfolder = newfolderhere(atfolder, piece);
                if (atfolder == 0) return 0;
            }
            continue;
        }
        while (n > 0 && (piece[n - 1] == ' ' || piece[n - 1] == '.') && !(piece[0] == '.' && n <= 2)) n--;
        piece[n] = 0;
        int i;
        for (i = 0; i <= n; i++) lastname[i] = piece[i];
        return 1;
    }
    return 0;
}

int findfile(int path) { return findpath(path, 0) && lastname[0] && dfind(atfolder, lastname); }

// ================================================================ new entries in a folder

int cardtime() { return SH[SH_HOUR] << 11 | SH[SH_MIN] << 5 | SH[SH_SEC] >> 1; }
int carddate() { return clamp(SH[SH_YEAR] - 1980, 0, 127) << 9 | SH[SH_MONTH] << 5 | SH[SH_DAY]; }

byte short[12];
int shortletter(int c)
{
    if (c >= 'a' && c <= 'z') return c - 32;
    if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-') return c;
    return 0;
}

int shorttaken(int folder)
{
    int i;
    dopen(folder);
    while (1)
    {
        int e = dhere();
        if (e == 0 || r8(e) == 0) return 0;
        if ((r8(e + 11) & 63) != 15)
        {
            for (i = 0; i < 11; i++) if (r8(e + i) != short[i]) break;
            if (i == 11) return 1;
        }
        dstep();
    }
    return 0;
}

// The 8.3 name that every file has too. 1: it's the whole name, so there's no need for a long one.
int makeshort(int folder, int name)
{
    int i; int n = 0; int dot = -1; int plain = 1; int c;
    for (i = 0; i < 11; i++) short[i] = ' ';
    for (i = 0; r8(name + i); i++) if (r8(name + i) == '.') dot = i;
    int length = i;
    for (i = 0; i < length; i++)
    {
        if (i == dot) continue;
        c = shortletter(r8(name + i));
        if (c != r8(name + i)) plain = 0;
        if (c == 0) continue;
        if (dot >= 0 && i > dot) { if (i - dot <= 3) short[7 + i - dot] = c; else plain = 0; }
        else if (n < 8) { short[n] = c; n++; }
        else plain = 0;
    }
    if (dot == 0 || n == 0) plain = 0;
    if (plain && shorttaken(folder) == 0) return 1;
    if (n == 0) { short[0] = 'F'; n = 1; }
    if (n > 6) n = 6;
    for (i = 1; i < 100; i++)
    {
        // NAME~1, NAME~2, ... and from 10 on with a number made from the name.
        if (i == 10)
        {
            int h = 0; int k;
            for (k = 0; k < length; k++) h = h * 31 + r8(name + k);
            if (n > 2) n = 2;
            for (k = 0; k < 4; k++) { short[n] = r8("0123456789ABCDEF" + ((h >> (k * 4)) & 15)); n++; }
        }
        for (c = n; c < 8; c++) short[c] = ' ';
        short[n] = '~';
        short[n + 1] = '0' + i % 10;
        if (shorttaken(folder) == 0) return 0;
    }
    return -1;
}

int dirwrite() { return writeblocks(dirat, 1, dirblock); }

// Puts a name into a folder. The place was already filled.
int newentry(int folder, int name, int first, int size, int kind)
{
    int i; int k;
    int length = tsize(name);
    if (length == 0) return 0;
    int parts = (length + 12) / 13;
    int plain = makeshort(folder, name);
    if (plain < 0) return 0;
    if (plain) parts = 0;
    int need = parts + 1;
    // A row of free entries that's long enough.
    int tries;
    int run = 0;
    for (tries = 0; tries < 4 && run < need; tries++)
    {
        int last = 0;
        run = 0;
        dopen(folder);
        while (run < need)
        {
            int e = dhere();
            if (e == 0) break;
            if (r8(e) == 0 || r8(e) == 0xE5) { if (run == 0) dsave(); run++; } else run = 0;
            last = dcluster;
            dstep();
        }
        if (run < need)
        {
            // The folder is full and gets another place, which has to be empty first.
            if (last == 0) return 0;
            int c = takeplace(last + 1);
            if (c == 0) return 0;
            for (i = 0; i < 512; i++) sector[i] = 0;
            for (i = 0; i < percluster; i++) if (writeblocks(placelba(c) + i, 1, sector) == 0) return 0;
            setplace(last, c);
            savefat();
        }
    }
    if (run < need) return 0;
    dback(savedplace);
    int sum = shortsum(short);
    for (k = parts; k >= 0; k--)
    {
        int e = dhere();
        if (e == 0) return 0;
        int wasend = r8(e) == 0;
        for (i = 0; i < 32; i++) w8(e + i, 0);
        if (k > 0)
        {
            w8(e, k == parts ? k | 64 : k);
            w8(e + 11, 15);
            w8(e + 13, sum);
            for (i = 0; i < 13; i++)
            {
                int n = (k - 1) * 13 + i;
                put16(e + (i < 5 ? 1 + i * 2 : i < 11 ? 4 + i * 2 : 6 + i * 2), n < length ? r8(name + n) : n == length ? 0 : 0xFFFF);
            }
        }
        else
        {
            for (i = 0; i < 11; i++) w8(e + i, short[i]);
            w8(e + 11, kind);
            put16(e + 14, cardtime()); put16(e + 16, carddate()); put16(e + 18, carddate());
            put16(e + 22, cardtime()); put16(e + 24, carddate());
            put16(e + 20, first >>> 16); put16(e + 26, first);
            put32(e + 28, size);
        }
        // What comes after the old end stays the end.
        if (k == 0 && wasend && doff < 480) w8(e + 32, 0);
        if (doff == 480 || k == 0) if (dirwrite() == 0) return 0;
        if (k > 0) dstep();
        else if (wasend && doff == 480)
        {
            dstep();
            e = dhere();
            if (e && r8(e)) { w8(e, 0); dirwrite(); }
        }
    }
    return 1;
}

// Marks the entry that dfind found as free again, with its long name.
int dropentry()
{
    int i;
    int n = eparts + 1;
    dback(foundplace);
    for (i = 0; i < n; i++)
    {
        int e = dhere();
        if (e == 0) return 0;
        w8(e, 0xE5);
        if (doff == 480 || i == n - 1) if (dirwrite() == 0) return 0;
        dstep();
    }
    return 1;
}

int newfolderhere(int folder, int name)
{
    int i;
    cardfull = 0;
    int c = takeplace(0);
    if (c == 0) return 0;
    for (i = 0; i < 512; i++) sector[i] = 0;
    for (i = percluster - 1; i >= 0; i--)
    {
        if (i == 0)
        {
            int k;
            for (k = 0; k < 2; k++)
            {
                int e = sector + k * 32;
                int j;
                for (j = 0; j < 11; j++) w8(e + j, ' ');
                w8(e, '.');
                if (k) w8(e + 1, '.');
                w8(e + 11, 16);
                put16(e + 22, cardtime()); put16(e + 24, carddate());
                int to = k ? folder : c;
                put16(e + 20, to >>> 16); put16(e + 26, to);
            }
        }
        if (writeblocks(placelba(c) + i, 1, sector) == 0) { giveback(c); settle(); return 0; }
    }
    savefat();
    if (newentry(folder, name, c, 0, 16) == 0) { giveback(c); settle(); return 0; }
    settle();
    return c;
}

// ================================================================ writing a file, piece by piece

int wfirst, wlast, wused, wbytes, wbad, wfill;
byte wblock[512];

int wopen()
{
    wfirst = 0; wlast = 0; wused = 0; wbytes = 0; wbad = 0; wfill = 0;
    cardfull = 0;
    return 1;
}

void wblocks(int from, int n)
{
    while (n > 0 && wbad == 0)
    {
        if (wlast == 0 || wused == percluster)
        {
            int c = takeplace(wlast ? wlast + 1 : 0);
            if (c == 0) { wbad = 1; return; }
            if (wlast) setplace(wlast, c); else wfirst = c;
            wlast = c;
            wused = 0;
        }
        int lba = placelba(wlast) + wused;
        int run = percluster - wused;
        if (run > n) run = n;
        wused += run;
        // As many places next to each other as there are go in one piece.
        while (run < n && run < 120 && wlast + 1 < clusters + 2 && nextplace(wlast + 1) == 0)
        {
            int d = takeplace(wlast + 1);
            if (d != wlast + 1) { if (d) giveback(d); break; }
            setplace(wlast, d);
            wlast = d;
            wused = n - run < percluster ? n - run : percluster;
            run += wused;
        }
        if (writeblocks(lba, run, from) == 0) { wbad = 1; return; }
        from += run * 512;
        n -= run;
    }
}

void wput(int from, int n)
{
    wbytes += n;
    while (n > 0 && wbad == 0)
    {
        if (wfill == 0 && n >= 512 && (from & 3) == 0)
        {
            int k = n >> 9;
            wblocks(from, k);
            from += k * 512;
            n -= k * 512;
        }
        else
        {
            while (n > 0 && wfill < 512) { wblock[wfill] = r8(from); wfill++; from++; n--; }
            if (wfill == 512) { wblocks(wblock, 1); wfill = 0; }
        }
    }
}

void wtext(int s) { wput(s, tsize(s)); }

// Everything is on the card: now the folder gets to know about it.
int wdone(int folder, int name)
{
    if (wfill) { while (wfill < 512) { wblock[wfill] = 0; wfill++; } wblocks(wblock, 1); }
    int ok = wbad == 0;
    if (ok) { savefat(); ok = fatchanged == 0; }
    if (ok)
    {
        if (dfind(folder, name))
        {
            if (ekind & 17) ok = 0;     // a folder, or protected
            else
            {
                int old = ecluster;
                dirat = -1;
                ok = readblocks(elba, 1, dirblock);
                if (ok)
                {
                    dirat = elba;
                    int e = dirblock + eoff;
                    put16(e + 22, cardtime()); put16(e + 24, carddate());
                    put16(e + 20, wfirst >>> 16); put16(e + 26, wfirst);
                    put32(e + 28, wbytes);
                    w8(e + 11, r8(e + 11) | 32);
                    ok = dirwrite();
                }
                if (ok) giveback(old);
            }
        }
        else ok = newentry(folder, name, wfirst, wbytes, 32);
    }
    if (ok == 0 && wfirst) giveback(wfirst);
    settle();
    return ok;
}

// ================================================================ reading a file

int rcluster, rused, rleft;
byte rblock[4096];
int rat, rhave;

void ropen(int cluster, int size) { rcluster = cluster; rused = 0; rleft = size; rat = 0; rhave = 0; }

// The next n bytes (whole blocks, except at the end of the file). Gives how many there were.
int rtake(int to, int n)
{
    int got = 0;
    if (n > rleft) n = rleft;
    while (got < n)
    {
        if (rused == percluster) { rcluster = nextplace(rcluster); rused = 0; }
        if (rcluster < 2) return got;
        int want = (n - got + 511) >> 9;
        int lba = placelba(rcluster) + rused;
        int run = percluster - rused;
        if (run > want) run = want;
        rused += run;
        while (run < want && run < 120 && rused == percluster && nextplace(rcluster) == rcluster + 1)
        {
            rcluster++;
            rused = want - run < percluster ? want - run : percluster;
            run += rused;
        }
        int bytes = run * 512;
        if (got + bytes > n)
        {
            // The last block can be more than there's room for.
            int whole = (n - got) >> 9;
            if (whole && readblocks(lba, whole, to + got) == 0) return got;
            if (readblocks(lba + whole, 1, sector) == 0) return got;
            int k = got + whole * 512;
            int i = 0;
            while (k < n) { w8(to + k, sector[i]); k++; i++; }
            got = n;
        }
        else
        {
            if (readblocks(lba, run, to + got) == 0) return got;
            got += bytes;
        }
    }
    rleft -= got;
    return got;
}

// Goes over n bytes of the open file (whole blocks) without reading them.
void rpass(int n)
{
    if (n > rleft) n = rleft;
    int b = n >> 9;
    rleft -= b << 9;
    while (b > 0)
    {
        if (rused == percluster) { rcluster = nextplace(rcluster); rused = 0; if (rcluster < 2) return; }
        int k = percluster - rused;
        if (k > b) k = b;
        rused += k;
        b -= k;
    }
}

// The next n bytes, however many.
int rget(int to, int n)
{
    int got = 0;
    while (got < n)
    {
        if (rat == rhave) { rat = 0; rhave = rtake(rblock, 4096); if (rhave == 0) return got; }
        int k = rhave - rat;
        if (k > n - got) k = n - got;
        int from = rblock + rat;
        int i = 0;
        if (((from | to + got) & 3) == 0) { dmacopy(from, to + got, k & ~3); i = k & ~3; }
        while (i < k) { w8(to + got + i, r8(from + i)); i++; }
        rat += k;
        got += k;
    }
    return got;
}

// ================================================================ whole jobs, for the blocks. They run on the big stack.

int jobfrom, jobbytes;

int dowrite(int path, int make)
{
    if (findpath(path, make) == 0 || lastname[0] == 0) return 0;
    int folder = atfolder;
    wopen();
    wput(jobfrom, jobbytes);
    return wdone(folder, lastname);
}
int writefile(int path, int from, int bytes)
{
    if (cardready() == 0) return 0;
    jobfrom = from; jobbytes = bytes;
    return onbig(&dowrite, path, 1);
}

// Reads at most jobbytes. Gives the number of bytes, or -1 if there's no such file.
int doread(int path, int a)
{
    if (findfile(path) == 0 || (ekind & 16)) return -1;
    if (esize < 0) return -1;
    ropen(ecluster, esize);
    return rtake(jobfrom, jobbytes);
}
int readfile(int path, int to, int most)
{
    if (cardready() == 0) return -1;
    jobfrom = to; jobbytes = most;
    return onbig(&doread, path, 0);
}

// Puts a text at the end of a file. The file is written again with the text behind it, so nothing can get lost halfway.
byte copyblock[4096];
int doappend(int path, int text)
{
    if (findpath(path, 1) == 0 || lastname[0] == 0) return 0;
    int folder = atfolder;
    int there = dfind(folder, lastname);
    if (there && (ekind & 17)) return 0;
    wopen();
    if (there)
    {
        int c = ecluster;
        int size = esize;
        ropen(c, size);
        int last = 10;
        while (rleft > 0)
        {
            int n = rtake(copyblock, 4096);
            if (n <= 0) { wbad = 1; break; }
            wput(copyblock, n);
            last = copyblock[n - 1];
        }
        if (last != 10) wtext("\r\n");
    }
    wtext(text);
    wtext("\r\n");
    return wdone(folder, lastname);
}

int dodelete(int path, int a)
{
    if (findfile(path) == 0 || isdots() || (ekind & 1)) return 0;
    int c = ecluster;
    if (ekind & 16)
    {
        // Only empty folders, and not the open one.
        if (c == herefolder) return 0;
        dopen(c);
        while (dnext()) if (isdots() == 0) return 0;
        if (findfile(path) == 0) return 0;
    }
    if (dropentry() == 0) return 0;
    giveback(c);
    settle();
    return 1;
}

int domakefolder(int path, int a)
{
    if (findpath(path, 1) == 0 || lastname[0] == 0) return 0;
    if (dfind(atfolder, lastname)) return (ekind & 16) != 0;
    return newfolderhere(atfolder, lastname) != 0;
}

byte othername[128];

// A new name in the same folder.
int dorename(int path, int name)
{
    if (findpath(name, 0) == 0 || lastname[0] == 0) return 0;
    int i;
    for (i = 0; i < 128; i++) othername[i] = lastname[i];
    if (findfile(path) == 0 || isdots() || (ekind & 1)) return 0;
    int folder = atfolder;
    int c = ecluster; int size = esize; int kind = ekind;
    int same = samename(lastname, othername);
    if (same == 0 && dfind(folder, othername)) return 0;
    if (same)
    {
        // Only small and capital letters are different: the old one has to go first.
        if (dfind(folder, lastname) == 0 || dropentry() == 0) return 0;
        return newentry(folder, othername, c, size, kind);
    }
    if (newentry(folder, othername, c, size, kind) == 0) return 0;
    if (dfind(folder, lastname) == 0) return 0;
    return dropentry();
}

int docopy(int path, int to)
{
    if (findpath(to, 1) == 0 || lastname[0] == 0) return 0;
    int i;
    int folder = atfolder;
    for (i = 0; i < 128; i++) othername[i] = lastname[i];
    if (findfile(path) == 0 || (ekind & 16)) return 0;
    if (folder == atfolder && samename(lastname, othername)) return 0;
    wopen();
    ropen(ecluster, esize);
    while (rleft > 0 && wbad == 0)
    {
        int n = rtake(copyblock, 4096);
        if (n <= 0) { wbad = 1; break; }
        wput(copyblock, n);
    }
    return wdone(folder, othername);
}

int dofind(int path, int a)
{
    if (r8(path) == 0 || (r8(path) == '/' && r8(path + 1) == 0)) { ekind = 16; ecluster = 0; esize = 0; return 1; }
    return findfile(path);
}
int thereis(int path, int folder)
{
    if (cardready() == 0 || onbig(&dofind, path, 0) == 0) return 0;
    return ((ekind >> 4) & 1) == folder;
}
int filebytes(int path) { return thereis(path, 0) ? esize : 0; }

// How much room there is, in KB.
int dofree(int a, int b)
{
    int c;
    if (freecount >= 0) return 1;
    freecount = 0;
    for (c = 2; c < clusters + 2; c++) if (nextplace(c) == 0) freecount++;
    return 1;
}
int roomkb(int all)
{
    if (cardready() == 0) return 0;
    if (all) return (clusters >> 1) * percluster;
    onbig(&dofree, 0, 0);
    return freecount * percluster >> 1;
}
int megabytes(int kb) { return (kb >> 10) << 12 | (kb & 1023) << 2; }
