// NitroBlocks game engine: the music's album cover (a JPEG or a PNG picture inside the music file).

// A cover too big for MTAG: its first piece goes where picture files go, and the rest comes from the card while it's made
// (like a picture file). Gives where it starts, or 0.
int domstreampic(int x, int y)
{
    int a = rcluster; int b = rused; int c = rleft;
    rcluster = mfilecl; rused = 0; rleft = msize;
    int from = mpicat & ~511;
    rpass(from);
    rleft = mpicat - from + mpicbytes;
    int n = rtake(PICFILE + 512, 262144 - 512);
    int at = PICFILE + 512 + mpicat - from;
    jend = PICFILE + 512 + (n > 0 ? n : 0);
    jp = at;
    jrd[0] = rcluster; jrd[1] = rused; jrd[2] = rleft;
    jmore = rleft > 0;
    rcluster = a; rused = b; rleft = c;
    return n > mpicat - from ? at : 0;
}

// "show the music's picture on screen s": 0 top, 1 bottom, 2 both. Without one, the backdrop comes back.
void musicshowart(int s)
{
    jstart();
    worked = 0;
    int me = mgen;
    if (mpicbytes && picram() && mstate != 4)
    {
        jcover = 1;
        // One that fits stays in MTAG for the next time; a bigger one comes from the card bit by bit.
        int fits = mpicbytes <= MTAGMOST - 512;
        int at = 0;
        if (fits == 0) at = onbig(&domstreampic, 0, 0);
        else if (mpicfor == me) at = MTAG + (mpicat & 511);
        else at = onbig(&domloadpic, 0, 0);
        if (at && mgen == me)
        {
            if (fits) { mpicfor = me; jp = at; jend = at + mpicbytes; }
            int ok;
            if (r8(at) == 0x89) ok = bigcall(JSTACK, &dopng, 0, 0);
            else ok = bigcall(JSTACK, &dojpeg, jp, jend - jp);
            worked = ok && jabort == 0 && mgen == me;
        }
    }
    jstop();
    picput(s, worked);
}
