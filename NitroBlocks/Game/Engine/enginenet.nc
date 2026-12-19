// Playing together, ARM9 side: who's there, messages that always arrive, shared numbers and sprites.
// Every DS tells everyone everything it wants them to know in each packet, so a lost packet never matters:
//  0 "NBMP"  1 which game  2 who (a random number)  3 player number, state << 8  4 shared sprites
//  5 first waiting message, how many << 16  6-13 the last message I have from players 1-8, and their who << 16
//  14-29 waiting messages: which, number  30-37 shared numbers  38-65 sprites: which, x, y, z, direction, size, look  66-68 the DS's name

const NTX = 0x023FE400; const NRX = 0x023FE540; const NBUF = 320; const NMAGIC = 0x504D424E;
const SH_NON = 18; const SH_NST = 19; const SH_NTXW = 20; const SH_NTXR = 21; const SH_NRXW = 22; const SH_NRXR = 23; const SH_NMAC = 24;
const N_OFF = 0; const N_LISTEN = 1; const N_CLAIM = 2; const N_IN = 3; const N_FULL = 4; const N_BYE = 5;

int netst, netno, netmax, netid, netwait, netturn;
int pon[9];             // someone has this player number
int pst[9];             // their state
int pid[9];             // who it is
int pseen[9];           // when the last packet came
int pseq[9];            // the last message I have from them
int pack[9];            // the last message they have from me
int pkt[720];           // everyone's last packet
int qid[8];
int qval[8];
int qfirst, qn;
int netnum[9];
int joined, left;       // a bit for every player, until the blocks know
int netgot;             // a bit for every message that came from the others in this picture
int lid[8];             // my own messages that wait a picture because of that
int lval[8];
int lnum;

int npacket(int p) { return pkt + p * NBUF; }
int nhere(int p) { return p >= 1 && p <= 8 && netst == N_IN && (p == netno || (pon[p] && pst[p] == N_IN)); }

void netclear()
{
    int i;
    for (i = 0; i < 9; i++) { pon[i] = 0; pst[i] = 0; netnum[i] = 0; }
    netid = 0; netno = 0; qfirst = 1; qn = 0; joined = 0; left = 0; netgot = 0; lnum = 0;
}

// The game starts over.
void netreset()
{
    netclear();
    netst = N_OFF;
    SH[SH_NON] = 0;
}

void netstart(int most)
{
    netmax = clamp(most >> 12, 1, 8);
    if (netst != N_OFF && netst != N_BYE) return;
    netclear();
    netst = N_LISTEN;
    SH[SH_NON] = 1;
}

void netstop()
{
    if (netst == N_OFF || netst == N_BYE) return;
    int said = netst == N_CLAIM || netst == N_IN;
    netst = said ? N_BYE : N_OFF;
    netwait = vbl + 12;
    qn = 0; joined = 0; left = 0;
    if (said == 0) SH[SH_NON] = 0;
}

void gone(int p)
{
    if (pst[p] == N_IN) { if ((joined >> p) & 1) joined &= ~(1 << p); else left |= 1 << p; }
    pon[p] = 0;
    pst[p] = 0;
}

void nethear(int e)
{
    int p;
    if (e[0] != NMAGIC || e[1] != NETID || e[2] == netid) return;
    int st = e[3] >> 8;
    int n = e[3] & 255;
    if (n < 1 || n > 8) return;
    if (st == N_BYE) { if (pon[n] && pid[n] == e[2]) gone(n); return; }
    if (st != N_CLAIM && st != N_IN) return;
    for (p = 1; p <= 8; p++) if (p != n && pon[p] && pid[p] == e[2]) gone(p);
    if (netno == n && (netst == N_CLAIM || netst == N_IN))
    {
        // Two want the same number. Whoever is already playing keeps it; else the bigger random number wins.
        if (netst > st || (netst == st && netid > e[2])) return;
        netst = N_LISTEN;
        netno = 0;
        qn = 0;
        netwait = vbl + 10 + (random32() & 15);
    }
    if (pon[n] && pid[n] != e[2])
    {
        if (vbl - pseen[n] < 30 && (pst[n] > st || (pst[n] == st && pid[n] > e[2]))) return;
        gone(n);
    }
    if (pon[n] == 0)
    {
        pon[n] = 1;
        pid[n] = e[2];
        pseq[n] = ((e[5] & 0xFFFF) - 1) & 0xFFFF;
        pack[n] = (qfirst - 1) & 0xFFFF;
    }
    if (st == N_IN && pst[n] != N_IN) { if ((left >> n) & 1) left &= ~(1 << n); joined |= 1 << n; }
    pst[n] = st;
    pseen[n] = vbl;
    dmacopy(e, npacket(n), NBUF);
    if (netst == N_IN)
    {
        int a = e[5 + netno];
        if ((a >>> 16) == (netid & 0xFFFF)) pack[n] = a & 0xFFFF;
    }
}

void netmsg(int m, int v, int from)
{
    msgval = v;
    msgfrom = from << 12;
    fire(EV_MSG, m, 0);
    msgval = 0;
    msgfrom = 0;
}

void netevent(int what, int p)
{
    msgfrom = p << 12;
    fire(EV_NET, what, 0);
    msgfrom = 0;
}

int msgbit(int m) { return 1 << (m >= 31 ? 31 : m); }

// Messages from the others. The same one twice waits for the next picture, or the second would stop what the first started.
void netdeliver()
{
    int p; int i;
    int fired = 0;
    // My own ones that had to wait go first.
    for (i = 0; i < lnum; i++) { fired |= msgbit(lid[i]); netmsg(lid[i], lval[i], netno); }
    lnum = 0;
    for (p = 1; p <= 8; p++)
        if (pon[p] && pst[p] == N_IN && ((joined >> p) & 1) == 0)
        {
            int e = npacket(p);
            int first = e[5] & 0xFFFF;
            int n = e[5] >>> 16;
            int k = (pseq[p] + 1 - first) & 0xFFFF;
            if (k >= 0x8000) k = 0;
            int go = 1;
            while (go && k < n && n <= 8)
            {
                int m = e[14 + k * 2];
                if (fired & msgbit(m)) go = 0;
                else
                {
                    fired |= msgbit(m);
                    netgot |= msgbit(m);
                    pseq[p] = (first + k) & 0xFFFF;
                    netmsg(m, e[15 + k * 2], p);
                    k++;
                }
            }
        }
}

// Forgets the messages that everyone has.
void netpop()
{
    while (qn > 0)
    {
        int p; int i;
        for (p = 1; p <= 8; p++)
            if (pon[p] && pst[p] == N_IN && ((pack[p] - qfirst) & 0xFFFF) >= 0x8000) return;
        for (i = 1; i < qn; i++) { qid[i - 1] = qid[i]; qval[i - 1] = qval[i]; }
        qn--;
        qfirst = (qfirst + 1) & 0xFFFF;
    }
}

int netfirst(int bits) { int p = 1; while (((bits >> p) & 1) == 0) p++; return p; }

// Before the scripts run.
void netframe()
{
    int p;
    netgot = 0;
    if (netst == N_OFF) { SH[SH_NRXR] = SH[SH_NRXW]; return; }
    if (netst == N_BYE)
    {
        SH[SH_NRXR] = SH[SH_NRXW];
        if (vbl - netwait >= 0) { netst = N_OFF; SH[SH_NON] = 0; }
        return;
    }
    if (SH[SH_NST] != 2) return;
    if (netid == 0)
    {
        netid = (random32() ^ (SH[SH_NMAC] * 7919) ^ (SH[SH_NMAC + 1] * 104729)) | 1;
        // Switched on at the same moment, they still ask one after another.
        netwait = vbl + 60 + ((SH[SH_NMAC + 1] >>> 8) & 7) * 8 + (netid >>> 8 & 3);
    }
    while (SH[SH_NRXR] != SH[SH_NRXW])
    {
        nethear(NRX + (SH[SH_NRXR] & 7) * NBUF);
        SH[SH_NRXR] += 1;
    }
    for (p = 1; p <= 8; p++) if (pon[p] && vbl - pseen[p] > 150) gone(p);
    if (netst == N_FULL || (netst == N_LISTEN && vbl - netwait >= 0))
    {
        netst = N_FULL;
        for (p = netmax; p >= 1; p--) if (pon[p] == 0) { netno = p; netst = N_CLAIM; }
        netwait = vbl + 40;
    }
    if (netst == N_CLAIM && vbl - netwait >= 0)
    {
        netst = N_IN;
        for (p = 1; p <= 8; p++) pack[p] = (qfirst - 1) & 0xFFFF;
    }
    if (netst != N_IN) return;
    if (left) { p = netfirst(left); left &= ~(1 << p); netevent(1, p); }
    if (joined) { p = netfirst(joined); joined &= ~(1 << p); netevent(0, p); }
    netdeliver();
    netpop();
}

int nick(int i) { return i < r16(0x02FFFC9A) && i < 10 ? r16(0x02FFFC86 + i * 2) : 0; }

int players()
{
    int p;
    int n = 0;
    for (p = 1; p <= 8; p++) n += nhere(p);
    return n;
}

// After the scripts ran.
void netsend()
{
    int i; int k;
    if (SH[SH_NST] != 2 || (netst != N_CLAIM && netst != N_IN && netst != N_BYE)) return;
    if (SH[SH_NTXW] != SH[SH_NTXR]) return;
    netturn++;
    if (RATE == 1 && (netturn & 1) && players() > 4) return; // the air isn't big enough for everyone 60 times a second
    int e = NTX;
    e[0] = NMAGIC;
    e[1] = NETID;
    e[2] = netid;
    e[3] = netno | netst << 8;
    e[5] = qfirst | qn << 16;
    for (i = 1; i <= 8; i++) e[5 + i] = pon[i] ? pid[i] << 16 | pseq[i] : 0;
    for (i = 0; i < 8; i++) { e[14 + i * 2] = qid[i]; e[15 + i * 2] = qval[i]; e[30 + i] = netnum[i + 1]; }
    int at = e + 38 * 4;
    k = 0;
    for (i = 0; i < MAXOBJ && k < 4; i++)
    {
        int o = objs + i * OSTRIDE * 4;
        if (o[OUSED] && o[OSHARE])
        {
            at[0] = o[OSPRITE]; at[1] = o[OX]; at[2] = o[OY]; at[3] = o[OZ]; at[5] = o[OSIZE];
            // The Y rotation in steps of 1/256 degree, with X and Z in steps of 1/32 in the bits that are left.
            at[4] = (o[ODIR] >> 4) << 15 | ((o[OTILT] >> 7) & 0x7FFF);
            at[6] = o[OCOST] | o[OSHOW] << 16 | o[OSCREEN] << 17 | (o[OROLL] >> 7) << 18;
            at += 28;
            k++;
        }
    }
    e[4] = k;
    for (i = 0; i < 12; i++)
    {
        int c = nick(i);
        w8(e + 264 + i, c == 0 ? 0 : c < 32 || c > 126 ? '?' : c);
    }
    SH[SH_NTXW] += 1;
}

// ---------------------------------------------------------------- blocks

void nettell(int m, int v)
{
    while (netst == N_IN && qn >= 8) yield();
    if (netst == N_IN) { qid[qn] = m; qval[qn] = v; qn++; }
    // The same message from someone else came in this picture: mine would stop the scripts that it started before they did anything.
    if (netst == N_IN && (netgot & msgbit(m)) && lnum < 8) { lid[lnum] = m; lval[lnum] = v; lnum++; }
    else netmsg(m, v, netst == N_IN ? netno : 0);
    if (cur[TON] == 0) endthread();
}

void netwaitfor(int n) { while (players() < n >> 12) yield(); }
int netme() { return netst == N_IN ? netno << 12 : 0; }
int netcount() { return players() << 12; }
int nethere(int p) { return nhere(p >> 12); }
int netlead() { int p; for (p = 1; p <= 8; p++) if (nhere(p)) return p << 12; return 0; }

int netshared(int slot, int p)
{
    p = p >> 12;
    if (nhere(p) == 0) return 0;
    if (p == netno) return netnum[slot];
    int e = npacket(p);
    return e[29 + slot];
}

// Makes this sprite look like another player's.
void netcopy(int sprite, int p)
{
    int i;
    p = p >> 12;
    if (nhere(p) == 0) { me[OSHOW] = 0; return; }
    if (p == netno)
    {
        int o = orig[sprite];
        if (o == 0 || o == me) return;
        me[OX] = o[OX]; me[OY] = o[OY]; me[OZ] = o[OZ]; me[ODIR] = o[ODIR]; me[OSIZE] = o[OSIZE];
        me[OTILT] = o[OTILT]; me[OROLL] = o[OROLL];
        me[OCOST] = o[OCOST]; me[OSHOW] = o[OSHOW]; me[OSCREEN] = o[OSCREEN];
        return;
    }
    int e = npacket(p);
    for (i = 0; i < e[4] && i < 4; i++)
    {
        int at = e + (38 + i * 7) * 4;
        if (at[0] == sprite)
        {
            me[OX] = at[1]; me[OY] = at[2]; me[OZ] = at[3]; me[ODIR] = (at[4] >> 15) << 4; me[OSIZE] = at[5];
            me[OTILT] = ((at[4] << 17) >> 17) << 7; me[OROLL] = (at[6] >> 18) << 7;
            int count = sprdefs[me[OSPRITE] * 2 + 1];
            int c = at[6] & 0xFFFF;
            me[OCOST] = c < count ? c : count ? count - 1 : 0;
            me[OSHOW] = (at[6] >> 16) & 1;
            me[OSCREEN] = (at[6] >> 17) & 1;
            return;
        }
    }
    me[OSHOW] = 0;
}

int tname(int p)
{
    int i; int c;
    p = p >> 12;
    if (nhere(p) == 0) return 0;
    int e = npacket(p);
    for (i = 0; i < 10; i++)
    {
        c = p == netno ? nick(i) : r8(e + 264 + i);
        if (c == 0) return 0;
        tchar(c < 32 || c > 126 ? '?' : c);
    }
    return 0;
}
