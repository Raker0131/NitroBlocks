// NitroBlocks game engine: what the console knows about itself, and the date and time as text.

int inforead;               // the owner's settings are in the shared memory, at SH[180]
const OWNER = 0x023FE2D0;
int battery, batteryasked;

void readowner() { if (inforead == 0) inforead = ask7(4, 6, 0, 0); }

// A text with two bytes for every letter.
void widetext(int p, int n)
{
    while (n > 0) { int c = r16(p); if (c) tchar(plainletter(c)); p += 2; n--; }
}

int colorname(int c)
{
    return c == 0 ? "gray" : c == 1 ? "brown" : c == 2 ? "red" : c == 3 ? "pink" : c == 4 ? "orange" : c == 5 ? "yellow" : c == 6 ? "lime" : c == 7 ? "green"
        : c == 8 ? "dark green" : c == 9 ? "sea green" : c == 10 ? "turquoise" : c == 11 ? "blue" : c == 12 ? "dark blue" : c == 13 ? "dark purple" : c == 14 ? "purple" : "magenta";
}

int languagename(int l)
{
    return l == 0 ? "Japanese" : l == 1 ? "English" : l == 2 ? "French" : l == 3 ? "German" : l == 4 ? "Italian" : l == 5 ? "Spanish" : l == 6 ? "Chinese" : "Korean";
}

int monthname(int m)
{
    return m == 1 ? "January" : m == 2 ? "February" : m == 3 ? "March" : m == 4 ? "April" : m == 5 ? "May" : m == 6 ? "June" : m == 7 ? "July" : m == 8 ? "August"
        : m == 9 ? "September" : m == 10 ? "October" : m == 11 ? "November" : "December";
}

int dayname(int d) { return d == 0 ? "Sunday" : d == 1 ? "Monday" : d == 2 ? "Tuesday" : d == 3 ? "Wednesday" : d == 4 ? "Thursday" : d == 5 ? "Friday" : "Saturday"; }

// Everything about the console that's a text.
int infotext(int k)
{
    int i;
    readowner();
    if (k == 0) widetext(OWNER + 6, r16(OWNER + 0x1A) & 15);
    if (k == 1) widetext(OWNER + 0x1C, r16(OWNER + 0x50) & 31);
    if (k == 2) { tstr(monthname(r8(OWNER + 3))); tchar(' '); tint(r8(OWNER + 4)); }
    if (k == 3) tstr(colorname(r8(OWNER + 2) & 15));
    if (k == 4) tstr(languagename(r16(OWNER + 0x64) & 7));
    if (k == 5)
    {
        int t = ask7(4, 3, 0, 0) & 255;
        tstr(t == 0x57 ? "DSi" : t == 0x20 ? "DS Lite" : t == 0x43 || t == 0x63 ? "iQue DS" : "DS");
    }
    if (k == 6)
    {
        ask7(4, 5, 0, 0);
        for (i = 0; i < 6; i++)
        {
            int b = r8(SH + 170 * 4 + i);
            if (i) tchar(':');
            tchar(r8("0123456789ABCDEF" + (b >> 4)));
            tchar(r8("0123456789ABCDEF" + (b & 15)));
        }
    }
    return 0;
}

// The battery's chip is slow, so it's asked once in a while.
int infonumber(int k)
{
    if (k == 1) return clamp(ask7(4, 2, 0, 0), 0, 100) << 12;
    if (k == 2) { readowner(); return r8(OWNER + 3) << 12; }
    if (k == 3) { readowner(); return r8(OWNER + 4) << 12; }
    if (batteryasked == 0 || vbl - batteryasked > 120) { batteryasked = vbl | 1; battery = ask7(4, 0, 0, 0); }
    return battery << 12;
}
int charging() { return ask7(4, 1, 0, 0) == 1; }
int lidclosed() { return ask7(4, 4, 0, 0) == 1; }

void twodigits(int v) { tchar('0' + v / 10 % 10); tchar('0' + v % 10); }
int datetext(int k)
{
    int h = SH[SH_HOUR];
    if (k == 0) { tint(SH[SH_YEAR]); tchar('-'); twodigits(SH[SH_MONTH]); tchar('-'); twodigits(SH[SH_DAY]); }
    if (k == 1) { tstr(monthname(SH[SH_MONTH])); tchar(' '); tint(SH[SH_DAY]); tstr(", "); tint(SH[SH_YEAR]); }
    if (k == 2) tstr(dayname(SH[SH_WDAY]));
    if (k == 3 || k == 4) { tint(h); tchar(':'); twodigits(SH[SH_MIN]); }
    if (k == 4) { tchar(':'); twodigits(SH[SH_SEC]); }
    if (k == 5) { tint(h % 12 ? h % 12 : 12); tchar(':'); twodigits(SH[SH_MIN]); tstr(h < 12 ? " AM" : " PM"); }
    if (k == 6) tstr(monthname(SH[SH_MONTH]));
    return 0;
}
