// NitroBlocks game engine: the microphone. How loud it is, how high a sound is, recordings, and sounds that the game was taught.

const MICRATE = 8182;       // samples a second
const FAST = 0x03000000;    // a piece of the ARM9's fast memory for counting in
half micring[4096];         // the ARM7 writes here
int micison, micwant, micread, micdc, micgain;
half wave[1024];            // the last samples, as numbers around 0
int wavepos;
int loud;                   // 0 to 100.0

// ================================================================ recordings

const RECS = 10;
int reclen[RECS];
int recslot, recmost;       // recslot: which one is being recorded, plus 1
int recsize() { return r32(roominfo + 20) / RECS & ~3; }
int recplace(int n) { return r32(roominfo + 16) + n * recsize(); }
int recof(int n) { return clamp(n >> 12, 1, RECS) - 1; }
int secsof(int samples) { return fdiv(samples, MICRATE); }

void micswitch(int on)
{
    micwant = on;
    if (on == micison) return;
    micison = on;
    micread = 0; micdc = 0x80000; loud = 0;
    if (on) ask7(32, micring, micgain, 0); else ask7(33, 0, 0, 0);
}

void recstop()
{
    int i; int p; int most = 8;
    if (recslot == 0) return;
    int n = recslot - 1;
    recslot = 0;
    p = recplace(n);
    int count = reclen[n];
    // Voices are quiet, so what was recorded gets as loud as it can be.
    for (i = 0; i < count; i++) { int v = rs8(p + i); if (v < 0) v = -v; if (v > most) most = v; }
    int up = 120 * 256 / most;
    if (up > 260) for (i = 0; i < count; i++) w8(p + i, rs8(p + i) * up >> 8);
    while (count & 3) { w8(p + count, 0); count++; }
    reclen[n] = count;
}

void recstart(int n)
{
    recstop();
    micswitch(1);
    n = recof(n);
    micframe();
    reclen[n] = 0;
    recslot = n + 1;
}

void recwait(int n, int secs)
{
    recstart(n);
    waitsecs(secs);
    if (recslot == recof(n) + 1) recstop();
}

void recplay(int n, int speed)
{
    n = recof(n);
    if (recslot == n + 1) recstop();
    if (reclen[n] < 16) return;
    speed = clamp(speed, 12.5, 400.0);
    int timer = 65536 - 16756991 / (MICRATE * (speed >> 8) / 1600);
    sound(6, recplace(n), reclen[n] >> 2, (timer & 0xFFFF) | (1000 + n) << 17);
}
void recplaywait(int n, int speed)
{
    recplay(n, speed);
    waitsecs(fdiv(secsof(reclen[recof(n)]), fdiv(clamp(speed, 12.5, 400.0), 100.0)));
}
int recsecs(int n) { return secsof(reclen[recof(n)]); }

// ================================================================ what's in a sound: how strong the low and high parts are

const BANDS = 8;
const STEPS = 16;
byte hist[1024];            // the bands of the last 128 moments
int histpos, quiet, filled;
int segfrom, segquiet;      // a sound that's going on: when it began (0: none), and how long it has been quiet
byte now[128];              // the sound that was just heard, always 16 moments long

// Taught sounds: 8 numbers, each can have 3 examples.
const WORDS = 8; const EXAMPLES = 3; const ONE = 132;
byte taught[3168];          // [0] is its length, [4...] the moments
int teaching;               // number that gets the next sound, plus 1
int heard, heardsure, heardcount;

int bandend(int b) { return b == 0 ? 6 : b == 1 ? 9 : b == 2 ? 13 : b == 3 ? 18 : b == 4 ? 25 : b == 5 ? 34 : b == 6 ? 46 : 63; }

// The logarithm (2) of a number, times 8.
int log8(int v)
{
    int n = 0;
    if (v < 1) return 0;
    while (v >= 256) { v = v >> 1; n++; }
    while (v < 128) { v = v << 1; n--; }
    return (n + 7) * 8 + ((v - 128) >> 4);
}

// Splits 128 samples into how strong every pitch in them is.
void bandsof()
{
    int re = FAST; int im = FAST + 512;
    int i; int j; int k;
    for (i = 0; i < 128; i++)
    {
        j = 0;
        for (k = 0; k < 7; k++) j = j << 1 | ((i >> k) & 1);
        int s = rs16(FAST + 1024 + i * 2);
        re[j] = s * (4096 - rs16(sintab + ((i * 8 + 256) & 1023) * 2)) >> 13;
        im[j] = 0;
    }
    int half2 = 1;
    while (half2 < 128)
    {
        int step = 512 / half2;
        for (k = 0; k < half2; k++)
        {
            int c = rs16(sintab + ((k * step + 256) & 1023) * 2);
            int s2 = rs16(sintab + (k * step & 1023) * 2);
            for (i = k; i < 128; i += half2 * 2)
            {
                j = i + half2;
                int x = (re[j] * c + im[j] * s2) >> 12;
                int y = (im[j] * c - re[j] * s2) >> 12;
                re[j] = re[i] - x; im[j] = im[i] - y;
                re[i] = re[i] + x; im[i] = im[i] + y;
            }
        }
        half2 = half2 << 1;
    }
    int at = hist + (histpos & 127) * 8;
    int bin = 3;
    for (k = 0; k < BANDS; k++)
    {
        int e = 0;
        int end = bandend(k);
        while (bin < end)
        {
            int p = re[bin]; int q = im[bin];
            if (p < 0) p = -p;
            if (q < 0) q = -q;
            e += (p > q ? p + (q >> 1) : q + (p >> 1));
            bin++;
        }
        w8(at + k, log8(e));
    }
    histpos++;
}

// Makes every sound 16 moments long, and takes out how loud it was.
void squash(int from, int count)
{
    int i; int b;
    for (i = 0; i < STEPS; i++)
    {
        int a = i * count / STEPS;
        int z = imax(a + 1, (i + 1) * count / STEPS);
        int mean = 0;
        for (b = 0; b < BANDS; b++)
        {
            int sum = 0; int k;
            for (k = a; k < z; k++) sum += hist[((from + k) & 127) * 8 + b];
            sum = sum * 2 / (z - a);
            FAST[b] = sum;
            mean += sum;
        }
        mean = mean / BANDS;
        for (b = 0; b < BANDS; b++) now[i * BANDS + b] = clamp(FAST[b] - mean + 128, 0, 255);
    }
}

// How different two sounds are. Parts of a word can be said faster or slower.
int unlike(int t)
{
    int row = FAST; int next = FAST + 128;
    int i; int j; int b;
    for (j = 0; j < STEPS; j++) row[j] = 1000000;
    for (i = 0; i < STEPS; i++)
    {
        for (j = 0; j < STEPS; j++)
        {
            next[j] = 1000000;
            if (i - j < 5 && j - i < 5)
            {
                int d = 0;
                int p = now + i * BANDS; int q = t + j * BANDS;
                for (b = 0; b < BANDS; b++) { int v = r8(p + b) - r8(q + b); d += v < 0 ? -v : v; }
                int best = i == 0 && j == 0 ? 0 : row[j] + 6;
                if (j > 0) { if (row[j - 1] < best) best = row[j - 1]; if (next[j - 1] + 6 < best) best = next[j - 1] + 6; }
                next[j] = best + d;
            }
        }
        for (j = 0; j < STEPS; j++) row[j] = next[j];
    }
    return row[STEPS - 1] / STEPS;
}

void heardone(int from, int count)
{
    int w; int i; int k;
    squash(from, count);
    if (teaching)
    {
        // The oldest of its examples makes room.
        int at = taught + (teaching - 1) * EXAMPLES * ONE;
        for (i = (EXAMPLES - 1) * ONE - 1; i >= 0; i--) w8(at + ONE + i, r8(at + i));
        w8(at, count);
        for (i = 0; i < 128; i++) w8(at + 4 + i, now[i]);
        teaching = 0;
        return;
    }
    int best = 1000; int who = 0; int other = 1000;
    for (w = 0; w < WORDS; w++)
    {
        int least = 1000;
        for (k = 0; k < EXAMPLES; k++)
        {
            int t = taught + (w * EXAMPLES + k) * ONE;
            if (r8(t))
            {
                int d = unlike(t + 4);
                int longer = r8(t) - count;
                if (longer < 0) longer = -longer;
                d += longer;
                if (d < least) least = d;
            }
        }
        if (least < best) { other = best; best = least; who = w + 1; }
        else if (least < other) other = least;
    }
    if (who == 0) return;
    heardsure = clamp(130 - best, 0, 100);
    // Two that are about as close: not sure at all.
    if (other - best < 6) heardsure = heardsure >> 1;
    if (heardsure < 35) { heard = 0; return; }
    heard = who;
    heardcount++;
    fire(EV_HEAR, who, 0);
}

int anytaught()
{
    int i;
    if (teaching) return 1;
    for (i = 0; i < WORDS; i++) if (taught[i * EXAMPLES * ONE]) return 1;
    return 0;
}

// One moment (128 samples) is there. Is somebody making a sound?
void moment(int energy)
{
    int f = histpos;
    bandsof();
    if (quiet == 0) quiet = energy;
    int line = quiet * 3 + 24;
    if (segfrom == 0)
    {
        quiet = (quiet * 31 + (energy > quiet * 2 ? quiet * 2 + 1 : energy) + 16) >> 5;
        if (energy > line) { segfrom = imax(1, f - 2); segquiet = 0; }
        return;
    }
    if (energy < quiet * 2 + 16) segquiet++; else segquiet = 0;
    int count = f + 1 - segfrom;
    if (segquiet < 14 && count < 110) return;
    int from = segfrom;
    segfrom = 0;
    count -= segquiet > 2 ? segquiet - 2 : 0;
    // A click isn't a word, and something that never stops isn't one either.
    if (count >= 9 && segquiet >= 14) heardone(from, count);
    else if (segquiet < 14) quiet = energy;
}

// ================================================================ every picture

int momentsum;
void micframe()
{
    int i;
    if (micwant && micison == 0) micswitch(1);
    if (micison == 0) return;
    int count = SH[190];
    if (count - micread > 4000) micread = count - 4000;
    int n = count - micread;
    if (n <= 0) return;
    int want = anytaught();
    int rec = recslot ? recplace(recslot - 1) + reclen[recslot - 1] : 0;
    int room = recslot ? recsize() - reclen[recslot - 1] : 0;
    int sum = 0;
    for (i = 0; i < n; i++)
    {
        int v = micring[(micread + i) & 4095] << 8;
        micdc += (v - micdc) >> 9;
        v = (v - micdc) >> 8;
        wave[wavepos & 1023] = v;
        wavepos++;
        if (room > 0) { w8(rec, clamp(v >> 3, -127, 127)); rec++; room--; reclen[recslot - 1] += 1; }
        int a = v < 0 ? -v : v;
        sum += a;
        if (want)
        {
            w16(FAST + 1024 + filled * 2, v);
            momentsum += a;
            filled++;
            if (filled == 128) { filled = 0; a = momentsum >> 5; momentsum = 0; moment(a); }
        }
    }
    micread = count;
    if (recslot && room == 0) recstop();
    // Ears work like this too: twice as loud is four times as strong.
    int l = fmul(fsqrt(fdiv(sum, n * 700)), 100.0);
    if (l > 100.0) l = 100.0;
    loud = imax(l, loud - (loud >> 3));
}

int loudness() { if (micison == 0) micswitch(1); return fround(loud); }

// Wind has a lot of everything, mostly the low part, and never the same twice.
int blowwhen;
int blowing()
{
    int i; int turns = 0; int sum = 0; int low = 0; int slow = 0;
    if (loudness() < 45.0) return 0;
    int last = 0;
    for (i = 0; i < 512; i++)
    {
        int v = rs16(wave + ((wavepos - 512 + i) & 1023) * 2);
        slow += v - (slow >> 3);
        low += slow < 0 ? -slow : slow;
        sum += v < 0 ? -v : v;
        if ((v ^ last) < 0) turns++;
        last = v;
    }
    // Humming and music have a clear tone, wind doesn't.
    if (low >> 3 > sum * 2 / 5 && turns > 8 && pitch() == 0) blowwhen = vbl | 1;
    // Breath goes up and down a little.
    return blowwhen && vbl - blowwhen < 12;
}

// ================================================================ how high a sound is

int pitchnow, pitchwhen;
int pitch()
{
    int i; int lag;
    if (micison == 0) micswitch(1);
    if (pitchwhen && vbl - pitchwhen < 4) return pitchnow;
    pitchwhen = vbl | 1;
    pitchnow = 0;
    if (loud < 12.0) return 0;
    int p = FAST + 2048;
    for (i = 0; i < 512; i++) w16(p + i * 2, rs16(wave + ((wavepos - 512 + i) & 1023) * 2) >> 1);
    int all = alike(p, p, 256);
    if (all < 256 * 16) return 0;
    // Moves the wave along itself until it fits again: that's how long one swing takes.
    int down = 0; int best = 0; int at = 0;
    int f = FAST;
    for (lag = 2; lag < 160; lag++)
    {
        int c = alike(p, p + lag * 2, 256);
        f[lag] = c;
        if (c < all >> 2) down = 1;
        if (down && c > best) { best = c; at = lag; }
    }
    if (best < all >> 1) return 0;
    // The first place that's almost as good. Later ones are two or three swings.
    for (i = 3; i < at; i++) if (f[i] > best - (best >> 3) && f[i] >= f[i - 1] && f[i] >= f[i + 1]) { for (lag = 2; lag < i; lag++) if (f[lag] < all >> 2) { at = i; lag = i; } if (at == i) break; }
    // Many swings together can be measured better than one.
    int many = imax(1, 150 / at);
    int far = at; int k = 1;
    while (k < many)
    {
        k++;
        int guess = far * k / (k - 1);
        best = -0x7FFFFFFF;
        for (i = guess - 1; i <= guess + 1; i++) if (i < 158 && f[i] > best) { best = f[i]; far = i; }
    }
    int a = f[far - 1] >> 8; int b = f[far] >> 8; int c2 = f[far + 1] >> 8;
    int bend = a - 2 * b + c2;
    int exact = (far << 12) + (bend ? fdiv(a - c2, 2 * bend) : 0);
    pitchnow = fdiv(MICRATE * k << 8, exact) << 4;
    return pitchnow;
}

// As the number of a piano key: 60 is middle C, 69 is 440 Hz.
int pitchnote()
{
    int f = pitch();
    if (f < 33.0) return 0;
    int period = 2094624 / (f >> 12);
    // With the fraction, because high notes are close together.
    period = fdiv(2094624, f >> 4) >> 4;
    int n;
    for (n = 25; n < 126; n++)
    {
        int here = 65536 - notetab[n];
        int next = 65536 - notetab[n + 1];
        if (period > next && period <= here) return (n << 12) + fdiv(here - period, here - next);
    }
    return 0;
}

// ================================================================ the blocks for taught sounds

void teach(int n)
{
    micswitch(1);
    while (teaching) yield();
    segfrom = 0;
    teaching = n;
    while (teaching == n && micwant) yield();
    teaching = 0;
}
void forget() { int i; for (i = 0; i < 3168; i++) taught[i] = 0; heard = 0; }

void beginmic()
{
    int i;
    if (micison) ask7(33, 0, 0, 0);
    micison = 0; micwant = 0; recslot = 0; teaching = 0; heard = 0; loud = 0; quiet = 0; segfrom = 0; filled = 0; momentsum = 0; pitchwhen = 0; blowwhen = 0; histpos = 1;
    micgain = 2;
    for (i = 0; i < RECS; i++) reclen[i] = 0;
    forget();
}
void setgain(int g) { micgain = g; if (micison) ask7(34, 0, g, 0); }
