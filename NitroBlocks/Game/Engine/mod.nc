// The small part that every mod has. Numbers are whole here, unlike in block games.

int started, keysnow, keysnew, deep, rnd, nowhere;
int noregs[16];

// Is there memory at this address? Pointers of games are often 0 while nothing is loaded.
int memok(int a) { return a >= 0x01FF8000 && a < 0x08000000; }

int get8(int a) { if (!memok(a)) return 0; return r8(a); }
int get8s(int a) { if (!memok(a)) return 0; return rs8(a); }
int get16(int a) { if (!memok(a)) return 0; return r16(a & ~1); }
int get16s(int a) { if (!memok(a)) return 0; return rs16(a & ~1); }
int get32(int a) { if (!memok(a)) return 0; return r32(a & ~3); }

void put8(int a, int v) { if (memok(a)) w8(a, v); }
void put16(int a, int v) { if (memok(a)) w16(a & ~1, v); }
void put32(int a, int v) { if (memok(a)) w32(a & ~3, v); }

int readkeys()
{
    int k = ~r16(0x04000130) & 0x3FF;
    // X and Y come from the other processor. Games made with Nintendo's tools keep them here.
    if (HASXY) k = k | (~r16(0x027FFFA8) & 0xC00);
    return k;
}
int keydown(int k)
{
    if (k == 12) return readkeys() != 0;
    return (readkeys() >> k) & 1;
}
int keyhit(int k)
{
    if (k == 12) return keysnew != 0;
    return (keysnew >> k) & 1;
}
void framekeys()
{
    int k = readkeys();
    keysnew = k & ~keysnow;
    keysnow = k;
}

int randomr(int a, int b)
{
    if (a > b) { int t = a; a = b; b = t; }
    rnd = rnd * 1103515245 + 12345 + r16(0x04000006);
    int n = b - a + 1;
    if (n < 1) return a;
    return a + ((rnd >>> 8) % n);
}
int modulo(int a, int b)
{
    int m = a % b;
    if (m != 0 && (m ^ b) < 0) m = m + b;
    return m;
}
int callgame(int f, int a, int b, int c, int d) { if (!memok(f)) return 0; return call(f, a, b, c, d); }
