// NitroBlocks game engine: recordings and taught sounds on the memory card.

byte wavhead[44];

int dosaverec(int path, int n)
{
    if (findpath(path, 1) == 0 || lastname[0] == 0) return 0;
    int folder = atfolder;
    int p = recplace(n);
    int left = reclen[n];
    int i;
    put32(wavhead, 0x46464952); put32(wavhead + 4, 36 + left); put32(wavhead + 8, 0x45564157); put32(wavhead + 12, 0x20746D66);
    put32(wavhead + 16, 16); put16(wavhead + 20, 1); put16(wavhead + 22, 1); put32(wavhead + 24, MICRATE); put32(wavhead + 28, MICRATE);
    put16(wavhead + 32, 1); put16(wavhead + 34, 8); put32(wavhead + 36, 0x61746164); put32(wavhead + 40, left);
    wopen();
    wput(wavhead, 44);
    while (left > 0 && wbad == 0)
    {
        int k = left > 4096 ? 4096 : left;
        for (i = 0; i < k; i += 4) w32(copyblock + i, r32(p + i) ^ 0x80808080);
        wput(copyblock, k);
        p += k;
        left -= k;
    }
    return wdone(folder, lastname);
}

void recsave(int n)
{
    int path = tpop();
    n = recof(n);
    if (recslot == n + 1) recstop();
    worked = reclen[n] && cardready() ? onbig(&dosaverec, path, n) : 0;
    if (worked) again();
}

// Plays .wav files from a PC too: 8 or 16 bits, one or two sides, any speed.
int doloadrec(int path, int n)
{
    if (findfile(path) == 0 || (ekind & 16)) return 0;
    ropen(ecluster, esize);
    int have = rtake(copyblock, 4096);
    if (have < 44 || get32(copyblock) != 0x46464952 || get32(copyblock + 8) != 0x45564157) return 0;
    int at = 12; int sides = 0; int rate = 0; int bits = 0;
    while (at + 8 < have && get32(copyblock + at) != 0x61746164)
    {
        if (get32(copyblock + at) == 0x20746D66)
        {
            if (get16(copyblock + at + 8) != 1) return 0;
            sides = get16(copyblock + at + 10); rate = get32(copyblock + at + 12); bits = get16(copyblock + at + 22);
        }
        at += 8 + ((get32(copyblock + at + 4) + 1) & ~1);
        if (at < 0) return 0;
    }
    if (at + 8 >= have || sides < 1 || sides > 2 || rate < 1000 || rate > 100000 || (bits != 8 && bits != 16)) return 0;
    int bytes = sides * bits >> 3;
    int left = get32(copyblock + at + 4);
    at += 8;
    int to = recplace(n);
    int most = recsize();
    int got = 0; int part = 0; int sum = 0; int count = 0;
    while (left >= bytes && got < most)
    {
        if (at + bytes > have)
        {
            if (have < 4096) break;
            at -= have & ~3;
            have = rtake(copyblock, 4096);
            if (have <= 0 || at) break;
        }
        int v = bits == 8 ? r8(copyblock + at) - 128 : rs8(copyblock + at + 1);
        at += bytes; left -= bytes;
        sum += v; count++;
        part += MICRATE;
        while (part >= rate && got < most) { part -= rate; w8(to + got, sum / count); got++; if (part < rate) { sum = 0; count = 0; } }
    }
    while (got & 3) got--;
    reclen[n] = got;
    return got > 0;
}

void recload(int n)
{
    int path = tpop();
    n = recof(n);
    if (recslot == n + 1) recstop();
    worked = cardready() ? onbig(&doloadrec, path, n) : 0;
}

// Taught sounds go next to the saved games.
int soundsfile()
{
    int keeppos = tpos;
    int keepend = tend;
    tbegin(savename, 64);
    tstr("/NitroBlocks/");
    tstr(gamename);
    tstr(" sounds.dat");
    tpos = keeppos; tend = keepend;
    return savename;
}
void savetaught() { worked = writefile(soundsfile(), taught, 3168); }
void loadtaught() { worked = thereis(soundsfile(), 0) && esize == 3168 && readfile(savename, taught, 3168) == 3168; if (worked) micswitch(1); }
