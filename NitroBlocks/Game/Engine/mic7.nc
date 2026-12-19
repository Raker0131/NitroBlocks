// The microphone, ARM7 side. A timer asks for one sample 8182 times a second and puts it into a ring in main memory.
// The touch screen's chip is also the one that listens, so a sample that comes while it's busy is taken right after.

const MICAT = 190;          // SH[MICAT] counts the samples
int micring;

void micstore()
{
    int n = SH[MICAT];
    w16(micring + (n & 4095) * 2, adcraw(0xE4));
    SH[MICAT] = n + 1;
}

void latemic() { while (miclate) { miclate = 0; spibusy = 1; micstore(); spibusy = 0; } }

void irq7()
{
    int f = r32(0x04000210) & r32(0x04000214);
    w32(0x04000214, f);
    if (f & 1) vbldone = 1;
    if (f & 8) { if (spibusy) miclate = 1; else micstore(); }
}

void micswitch(int on)
{
    w32(0x04000208, 0);
    w16(0x04000102, 0);
    powerset(2, on);
    micon = on;
    vbldone = 0;
    w32(0x04000210, on ? 9 : 1);
    if (on == 0) return;
    w32(0x0380FFFC, &irq7);
    w16(0x04000100, 0xF000);
    w32(0x04000214, 8);
    w16(0x04000102, 0xC0);
    w32(0x04000208, 1);
}

int micanswer(int op, int a, int b, int c)
{
    if (op == 32) { micring = a; SH[MICAT] = 0; powerset(3, b); micswitch(1); }
    if (op == 33) micswitch(0);
    if (op == 34) powerset(3, b);
    return 1;
}
