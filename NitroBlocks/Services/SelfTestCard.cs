using System.IO;
using System.Text;
using NitroBlocks.Game;
using NitroBlocks.Nds.Emu;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>Memory cards: games write files, and the PC's own strict reader looks at what's on the card afterwards.</summary>
static partial class SelfTestGame
{
    /// <summary>The kinds of cards and consoles that everything is tried on.</summary>
    static readonly (string Name, bool Dsi, bool Big, long Blocks, bool Fat32, int PerCluster, bool Partition, int Root)[] Cards =
    {
        ("DSi, 1 GB FAT16", true, false, 2_000_000, false, 32, true, 512),
        ("DSi, 8 GB FAT32", true, true, 15_000_000, true, 64, true, 0),
        ("DSi, FAT32 in small pieces", true, true, 600_000, true, 1, true, 0),
        ("flashcard, 128 MB FAT16 without partitions", false, false, 250_000, false, 8, false, 512),
        ("flashcard, 4 GB FAT32", false, true, 7_800_000, true, 8, true, 0),
        ("flashcard, FAT16 in small pieces", false, false, 34_000, false, 1, true, 128),
    };

    static NdsMachine CardMachine(byte[] rom, MemoryCard? card, bool dsi)
    {
        var m = new NdsMachine { Card = card, DsiMode = dsi, DsiChipReady = dsi, MessyBoot = !dsi, Clock = () => new DateTime(2026, 12, 14, 17, 5, 30) };
        m.Boot(rom);
        return m;
    }

    static string Tree(IEnumerable<(string Path, bool Folder, byte[] Data)> l) =>
        string.Join("\n", l.OrderBy(x => x.Path, StringComparer.OrdinalIgnoreCase).Select(x => x.Path + (x.Folder ? "/" : $" {x.Data.Length} {Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(x.Data))[..8]}")));

    /// <summary>What should be on the card: the same jobs, done on the PC.</summary>
    sealed class CardModel
    {
        public readonly SortedDictionary<string, byte[]?> Things = new(StringComparer.OrdinalIgnoreCase); // null: a folder
        public string Here = "";
        string Full(string p) => p.StartsWith('/') ? p[1..] : Here + p;
        static string Dir(string f) => f.Contains('/') ? f[..(f.LastIndexOf('/') + 1)] : "";
        bool HasDir(string d) => d.Length == 0 || Things.TryGetValue(d.TrimEnd('/'), out var v) && v == null;
        bool Make(string d)
        {
            if (d.Length == 0) return true;
            d = d.TrimEnd('/');
            if (Things.TryGetValue(d, out var v)) return v == null;
            if (!Make(Dir(d))) return false;
            Things[d] = null;
            return true;
        }
        /// <summary>Names keep the letters they were made with.</summary>
        string Known(string f) => Things.Keys.FirstOrDefault(k => k.Equals(f, StringComparison.OrdinalIgnoreCase)) ?? f;
        public bool Write(string p, byte[] d) { var f = Full(p); if (!Make(Dir(f)) || Things.TryGetValue(f, out var v) && v == null) return false; Things[Known(f)] = d; return true; }
        public bool Append(string p, string text)
        {
            var f = Full(p);
            if (!Make(Dir(f)) || Things.TryGetValue(f, out var v) && v == null) return false;
            v = Things.GetValueOrDefault(f) ?? Array.Empty<byte>();
            return Write(p, v.Concat(Encoding.ASCII.GetBytes((v.Length > 0 && v[^1] != 10 ? "\r\n" : "") + text + "\r\n")).ToArray());
        }
        public bool Delete(string p)
        {
            var f = Full(p);
            if (!Things.TryGetValue(f, out var v)) return false;
            if (v == null && (Things.Keys.Any(k => k.StartsWith(f + "/", StringComparison.OrdinalIgnoreCase)) || Here.Equals(f + "/", StringComparison.OrdinalIgnoreCase))) return false;
            return Things.Remove(f);
        }
        public bool Folder(string p) => Make(Full(p));
        public bool Rename(string p, string to)
        {
            string f = Full(p), t = Dir(f) + to;
            if (!Things.ContainsKey(f) || !t.Equals(f, StringComparison.OrdinalIgnoreCase) && Things.ContainsKey(t)) return false;
            f = Known(f);
            foreach (var k in Things.Keys.Where(k => k == f || k.StartsWith(f + "/", StringComparison.OrdinalIgnoreCase)).ToList()) { var v = Things[k]; Things.Remove(k); Things[t + k[f.Length..]] = v; }
            return true;
        }
        public bool Copy(string p, string to)
        {
            string f = Full(p), t = Full(to);
            if (!Make(Dir(t)) || !Things.TryGetValue(f, out var v) || v == null || f.Equals(t, StringComparison.OrdinalIgnoreCase)) return false;
            return Write(to, v);
        }
        public bool Open(string p)
        {
            if (p == "..") { Here = Here.Length == 0 ? "" : Dir(Here.TrimEnd('/')); return true; }
            var f = p == "/" ? "" : Full(p) + "/";
            if (!HasDir(f)) return false;
            Here = f.Length == 0 ? "" : f;
            return true;
        }
        public IEnumerable<(string, bool, byte[])> All => Things.Select(x => (x.Key, x.Value == null, x.Value ?? Array.Empty<byte>()));
    }

    public static void MemoryCards(Action<string, bool> Check)
    {
        var dir = Path.Combine(Path.GetTempPath(), "nitroblocks-card-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "Books", "Old books with a long name"));
        Directory.CreateDirectory(Path.Combine(dir, "Empty"));
        Directory.CreateDirectory(Path.Combine(dir, "Many"));
        var rnd = new Random(5);
        byte[] Noise(int n) { var b = new byte[n]; rnd.NextBytes(b); return b; }
        File.WriteAllBytes(Path.Combine(dir, "Big picture.bin"), Noise(700_001));
        File.WriteAllBytes(Path.Combine(dir, "NOTHING.TXT"), Array.Empty<byte>());
        File.WriteAllText(Path.Combine(dir, "Books", "Story.txt"), "﻿Once upon a time there was a café.\r\nIt had 2 “chairs” and a very long second line that doesn’t fit on the screen at all…\r\n\r\nThe end", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(dir, "Books", "Wide.txt"), "Two bytes\r\nfor every lettér", Encoding.Unicode);
        File.WriteAllText(Path.Combine(dir, "Books", "Old books with a long name", "No end of line.txt"), "start");
        File.WriteAllText(Path.Combine(dir, "Books", "Long.txt"), string.Concat(Enumerable.Range(1, 60000).Select(i => $"This is line {i} of a long book\n")));
        for (int i = 0; i < 60; i++) File.WriteAllText(Path.Combine(dir, "Many", $"File with a long name number {i}.txt"), "x" + i);
        try
        {
            foreach (var c in Cards) CardJobs(Check, dir, c);
            CardReading(Check, dir);
            CardSaves(Check);
            CardTrouble(Check, dir);
        }
        finally { Directory.Delete(dir, true); }
    }

    static (MemoryCard, FatDisk) MakeCard((string Name, bool Dsi, bool Big, long Blocks, bool Fat32, int PerCluster, bool Partition, int Root) c, string? dir, int holes = 0)
    {
        var card = new MemoryCard(c.Blocks) { Big = c.Big };
        var disk = FatDisk.Format(card, c.Fat32, c.PerCluster, c.Partition, c.Root);
        disk.Holes = holes;
        if (dir != null) disk.Fill(dir);
        return (card, disk);
    }

    static CardModel ModelOf(MemoryCard card)
    {
        var m = new CardModel();
        foreach (var e in FatDisk.Read(card, new())) m.Things[e.Path] = e.Folder ? null : e.Data;
        return m;
    }

    /// <summary>A long list of random jobs, the same ones for the DS and for the PC.</summary>
    static void CardJobs(Action<string, bool> Check, string dir, (string Name, bool Dsi, bool Big, long Blocks, bool Fat32, int PerCluster, bool Partition, int Root) c)
    {
        string[] folders = { "Books", "Empty", "Many", "New Folder", "save", "a.b", "Books/Old books with a long name", "x" };
        string[] files = { "Story.txt", "NOTHING.TXT", "Big picture.bin", "diary.txt", "Diary of a very busy NDS.txt", "Diary of a very busy DSi.txt", "a", "README", "two.dots.txt", "File with a long name number 7.txt", "lower.txt", "UPPER.TXT", "über.txt", ".hidden" };
        string Plain(string s) => BlockCompiler.Plain(s);
        for (int round = 0; round < 3; round++)
        {
            var rnd = new Random(round * 31 + c.Name.Length);
            var (card, _) = MakeCard(c, dir, round);
            var problems = new List<string>();
            FatDisk.Read(card, problems);
            if (problems.Count > 0) Check($"card: {c.Name}: the empty card is in order: {problems[0]}", false);
            var model = ModelOf(card);
            var r = new Rig();
            var want = new List<double>();
            var blocks = new List<Block> { B("start") };
            string Name()
            {
                var f = Plain(files[rnd.Next(files.Length)]);
                return rnd.Next(3) switch { 0 => f, 1 => "/" + f, _ => (rnd.Next(2) == 0 ? "/" : "") + folders[rnd.Next(folders.Length)] + "/" + f };
            }
            void Job(Block b, bool works) { blocks.Add(b); blocks.Add(B("listadd", B("worked"), "out")); want.Add(works ? 1 : 0); }
            for (int i = 0; i < 70; i++)
            {
                string a = Name(), b = Name();
                switch (rnd.Next(11))
                {
                    case 0 or 1 or 2: Job(B("addtofile", "line " + i, a), model.Append(a, "line " + i)); break;
                    case 3: Job(B("deletefile", a), model.Delete(a)); break;
                    case 4: Job(B("copyfile", a, b), model.Copy(a, b)); break;
                    case 5: { var to = Plain(files[rnd.Next(files.Length)]); Job(B("renamefile", a, to), model.Rename(a, to)); break; }
                    case 6: { var f = folders[rnd.Next(folders.Length)] + (rnd.Next(2) == 0 ? "/deep " + rnd.Next(3) : ""); Job(B("makefolder", f), model.Folder(f)); break; }
                    case 7: { var f = folders[rnd.Next(folders.Length)]; Job(B("deletefile", f), model.Delete(f)); break; }
                    case 8: { var f = rnd.Next(3) == 0 ? "/" : rnd.Next(3) == 0 ? ".." : folders[rnd.Next(folders.Length)]; blocks.Add(B("openfolder", f)); model.Open(f); break; }
                    case 9: { var f = folders[rnd.Next(4)]; var to = folders[rnd.Next(6)]; Job(B("renamefile", f, to), model.Rename(f, to)); break; }
                    default:
                    {
                        blocks.Add(B("newtext"));
                        int n = rnd.Next(5);
                        for (int k = 0; k < n; k++) blocks.Add(B("addline", $"new {i} {k}"));
                        Job(B("savetext", a), model.Write(a, Encoding.ASCII.GetBytes(string.Join("\r\n", Enumerable.Range(0, n).Select(k => $"new {i} {k}")) + (n > 0 ? "\r\n" : ""))));
                        break;
                    }
                }
                if (i == 35) blocks.Add(B("wait", 0.1));
            }
            blocks.Add(B("listadd", B("things"), "out"));
            want.Add(model.Things.Keys.Count(k => k.StartsWith(model.Here, StringComparison.OrdinalIgnoreCase) && !k[model.Here.Length..].Contains('/') ));
            blocks.Add(B("listadd", 777, "out"));
            want.Add(777);
            r.S.Scripts.Add(Script(0, 0, blocks.ToArray()));
            r.Built = GameBuilder.Build(r.P);
            r.M = CardMachine(r.Built.Rom, card, c.Dsi);
            double[] got = Array.Empty<double>();
            for (int i = 0; i < 400 && (got.Length == 0 || got[^1] != 777); i++) { r.Go(30); got = r.List(1); }
            string say = $"card: {c.Name}, round {round + 1}: ";
            int wrong = Enumerable.Range(0, want.Count).FirstOrDefault(i => i >= got.Length || got[i] != want[i], -1);
            Check(say + "every job says if it worked" + (wrong >= 0 ? $" (nr {wrong} of {want.Count}: {(wrong < got.Length ? got[wrong] : "nothing")} instead of {want[wrong]})" : ""), wrong < 0);
            var list = FatDisk.Read(card, problems);
            Check(say + "the card is in order" + (problems.Count > 0 ? ": " + string.Join("; ", problems.Take(4)) : ""), problems.Count == 0);
            string have = Tree(list.Select(e => (e.Path, e.Folder, e.Data))), should = Tree(model.All);
            Check(say + $"all {list.Count} files and folders are what they should be", have == should);
            if (have != should)
            {
                foreach (var v in new[] { "cardstate", "cardway", "fatlba", "fatsize", "clusters", "percluster", "worked" }) Check($"card:   {v} = {(int)NdsMachine.R32(r.M.MainRam, (int)(r.Built.Symbols!.Live!.Map.Variables[v].Address & 0x3FFFFF))}", false);
                for (int i = 160; i < 166; i++) Check($"card:   SH[{i}] = {(int)NdsMachine.R32(r.M.MainRam, 0x3FE000 + i * 4):X}", false);
                var (x, y) = (have.Split('\n'), should.Split('\n'));
                foreach (var l in x.Except(y).Take(4)) Check("card:   there is " + l, false);
                foreach (var l in y.Except(x).Take(4)) Check("card:   missing " + l, false);
            }
            if (round == 0 && Environment.GetEnvironmentVariable("NB_PICS") is { } pics && c.Blocks < 1_000_000)
            {
                card.SaveTo(Path.Combine(pics, new string(c.Name.Where(char.IsLetterOrDigit).ToArray()) + ".img"));
                File.WriteAllText(Path.Combine(pics, new string(c.Name.Where(char.IsLetterOrDigit).ToArray()) + ".txt"), have);
            }
        }
    }

    /// <summary>Reading folders and text files, also ones made on a PC with all kinds of letters.</summary>
    static void CardReading(Action<string, bool> Check, string dir)
    {
        foreach (var c in new[] { Cards[1], Cards[3] })
        {
            var (card, _) = MakeCard(c, dir);
            var r = new Rig("v");
            var b = new List<Block> { B("start"), B("openfolder", "/") };
            void Keep(Block x) => b.Add(B("addtofile", x, "/result.txt"));
            void Num(Block x) => b.Add(B("listadd", x, "out"));
            Num(B("cardhere")); Num(B("things"));
            for (int i = 1; i <= 6; i++) { Keep(B("thingname", i)); Num(B("thingfolder", i)); }
            Num(B("thingsize", 4));
            b.Add(B("openfolder", "books")); Keep(B("foldername")); Num(B("things"));
            b.Add(B("opentext", "Story.txt", 30)); Num(B("textlines"));
            for (int i = 1; i <= 8; i++) Keep(B("readline", i));
            Num(B("findline", "SECOND", 1)); Num(B("findline", "zebra", 1));
            b.Add(B("opentext", "Story.txt", 0)); Num(B("textlines"));
            b.Add(B("opentext", "Wide.txt", 0)); Keep(B("readline", 2));
            b.Add(B("opentext", "/Books/Long.txt", 0));
            Keep(B("readline", 59999)); Num(B("textlines")); Num(B("findline", "line 4321 ", 1)); Num(B("findline", "line 1", 4000));
            b.Add(B("setline", 2, "Changed")); b.Add(B("insertline", "Inserted", 1)); b.Add(B("removeline", 4)); b.Add(B("addline", "Added"));
            for (int i = 1; i <= 4; i++) Keep(B("readline", i));
            Num(B("textlines")); Keep(B("readline", 60001));
            b.Add(B("savetext", "Changed.txt")); Num(B("worked")); Num(B("filesize", "Changed.txt")); Num(B("fileexists", "Old books with a long name")); Num(B("fileexists", "/Books/CHANGED.TXT"));
            b.Add(B("openfolder", "..")); Num(B("things"));
            b.Add(B("openfolder", "Nowhere")); Num(B("things"));
            Num(B("cardroom", "all the")); Num(B("cardroom", "free"));
            Keep(B("thingdate", 5));
            Num(new Block { Op = "lt", Inputs = { new BlockInput { Value = "1" }, new BlockInput { Value = "2" } } });
            b.Add(B("listadd", 777, "out"));
            r.S.Scripts.Add(Script(0, 0, b.ToArray()));
            r.Built = GameBuilder.Build(r.P);
            r.M = CardMachine(r.Built.Rom, card, c.Dsi);
            double[] got = Array.Empty<double>();
            int frames = 0;
            for (; frames < 400 && (got.Length == 0 || got[^1] != 777); frames++) { r.Go(30); got = r.List(1); }
            var problems = new List<string>();
            var all = FatDisk.Read(card, problems);
            var lines = Encoding.ASCII.GetString(all.FirstOrDefault(e => e.Path == "result.txt")?.Data ?? Array.Empty<byte>()).Split("\r\n");
            string[] text =
            {
                "Books", "Empty", "Many", "Big picture.bin", "NOTHING.TXT", "result.txt", "Books/",
                "Once upon a time there was a", "cafe.", "It had 2 \"chairs\" and a very", "long second line that doesn't", "fit on the screen at all...", "", "The end", "",
                "for every letter", "This is line 59999 of a long book", "Inserted", "This is line 1 of a long book", "Changed", "This is line 4 of a long book", "Added", "2026-12-14", "",
            };
            // The result file changes while it's being written, so its own date is today's.
            int bad = Enumerable.Range(0, text.Length).FirstOrDefault(i => i >= lines.Length || lines[i] != text[i] && text[i] != "2026-12-14", -1);
            Check($"card: {c.Name}: names and lines of text are right" + (bad >= 0 ? $" ({bad}: \"{(bad < lines.Length ? lines[bad] : "")}\" instead of \"{text[bad]}\")" : ""), bad < 0);
            double free = (double)(FreeOf(card) * (long)c.PerCluster) / 2048;
            double[] nums = { 1, 5, 1, 1, 1, 0, 0, 0, 700001 / 1024.0, 4, 7, 4, 0, 4, 60000, 4321, 4000 + 999 - 999, 60001, 1, 0, 0, 1, 6, 6 };
            var long2 = all.FirstOrDefault(e => e.Path == "Books/Changed.txt");
            nums[19] = (long2?.Size ?? 0) / 1024.0;
            // "line 1" from 4000 on: the first one is line 10000.
            nums[16] = 10000;
            int off = Enumerable.Range(0, nums.Length).FirstOrDefault(i => i >= got.Length || !Near(got[i], nums[i], 0.01), -1);
            Check($"card: {c.Name}: numbers about files are right" + (off >= 0 ? $" ({off}: {(off < got.Length ? got[off] : double.NaN)} instead of {nums[off]})" : ""), off < 0);
            Check($"card: {c.Name}: free space is right ({(got.Length > 25 ? got[25] : -1):0.0} MB of {(got.Length > 24 ? got[24] : -1):0.0})", got.Length > 25 && Near(got[25], free, 0.6) && got[24] >= got[25]);
            Check($"card: {c.Name}: it's in order" + (problems.Count > 0 ? ": " + problems[0] : ""), problems.Count == 0);
            var l = long2 == null ? Array.Empty<string>() : Encoding.ASCII.GetString(long2.Data).Split("\r\n");
            Check($"card: {c.Name}: a book of 60000 lines was changed and saved ({l.Length} lines)", l.Length == 60002 && l[0] == "Inserted" && l[2] == "Changed" && l[3] == "This is line 4 of a long book" && l[60000] == "Added" && l[59999] == "This is line 60000 of a long book");
        }
    }

    static int FreeOf(MemoryCard c) { var d = FatDisk.Open(c); d.Walk(new()); return d.Free; }

    static void CardSaves(Action<string, bool> Check)
    {
        foreach (var c in new[] { Cards[0], Cards[4] })
        {
            var (card, _) = MakeCard(c, null);
            Rig Game(bool later, params Block[] script)
            {
                var r = later ? new Rig("new one", "score", "done") : new Rig("score", "done");
                r.P.Title = "Save: Test?";
                r.S.Variables.Add(new Variable { Name = "own" });
                r.S.Scripts.Add(Script(0, 0, script.Prepend(B("start")).Append(B("setvar", "done", 1)).ToArray()));
                r.Built = GameBuilder.Build(r.P);
                r.M = CardMachine(r.Built.Rom, card, c.Dsi);
                for (int i = 0; i < 60 && r.Var(later ? 2 : 1) == 0; i++) r.Go(10);
                return r;
            }
            var a = Game(false, B("listadd", B("hassave", 1), "out"), B("setvar", "score", 42.5), B("setvar", "own", 7), B("listadd", 11, "list"), B("listadd", 22, "list"), B("savegame", 1), B("listadd", B("worked"), "out"),
                B("setvar", "score", 1), B("listclear", "list"), B("savegame", 2), B("keep", 999, "High Score"), B("keep", 5, "lives"), B("keep", 1234, "high score"));
            Check($"save: {c.Name}: saving works", a.List(1) is [0, 1]);
            // Another day, with a newer version of the game: one more variable, and the save still fits.
            var b = Game(true, B("setvar", "new one", 3), B("loadgame", 1), B("listadd", B("worked"), "out"), B("listadd", Var("own"), "out"), B("listadd", B("kept", "high score"), "out"), B("listadd", B("kept", "LIVES"), "out"), B("listadd", B("kept", "nothing"), "out"),
                B("listadd", B("hassave", 2), "out"), B("listadd", B("hassave", 3), "out"), B("loadgame", 3), B("listadd", B("worked"), "out"));
            Check($"save: {c.Name}: everything is back after turning it off, also in a newer version of the game ({b.Var(1)}, {string.Join(" ", b.List(0))}; {string.Join(" ", b.List(1))})",
                b.Var(0) == 3 && b.Var(1) == 42.5 && b.List(0) is [11, 22] && b.List(1) is [0, 1, 7, 1234, 5, 0, 1, 0, 0]);
            var d = Game(false, B("loadgame", 2), B("dropsave", 1), B("listadd", B("hassave", 1), "out"), B("say", B("join", "x", B("join", B("kept", "lives"), B("hassave", 2)))));
            Check($"save: {c.Name}: slots don't mix, and can be deleted", d.Var(0) == 1 && d.List(1) is [0, 1, 0]);
            var problems = new List<string>();
            var files = FatDisk.Read(card, problems).Select(e => e.Path).ToList();
            Check($"save: {c.Name}: the card is in order ({string.Join(", ", files)})", problems.Count == 0 && files.SequenceEqual(new[] { "NitroBlocks", "NitroBlocks/Save_ Test_ 2.sav", "NitroBlocks/Save_ Test_.sav" }));

            // Locked: the numbers can't be found in the file, and a game with another password can't read it.
            {
                var all = FatDisk.Read(card, problems).Where(x => x.Path.EndsWith(".sav")).Select(x => x.Data).ToList();
                bool Has(byte[] d, int v) { for (int i = 0; i + 4 <= d.Length; i += 4) if (BitConverter.ToInt32(d, i) == v) return true; return false; }
                bool hidden = all.All(d => !Has(d, 42 << 12 | 2048) && !Has(d, 999 << 12) && !Has(d, 1234 << 12) && !Has(d, 11 << 12)) && all.All(d => d.Length > 16 && (d[4] & 255) == 2);
                var p1 = Game(false, B("savepassword", "Sesame"), B("setvar", "score", 77), B("savegame", 5), B("keep", 31, "secret"), B("listadd", B("worked"), "out"));
                var p2 = Game(false, B("savepassword", "wrong"), B("setvar", "score", 1), B("loadgame", 5), B("listadd", B("worked"), "out"), B("listadd", B("kept", "secret"), "out"));
                double wrong = p2.Var(0);
                var p3 = Game(false, B("savepassword", "Sesame"), B("setvar", "score", 1), B("loadgame", 5), B("listadd", B("worked"), "out"), B("listadd", B("kept", "secret"), "out"));
                var p4 = Game(false, B("setvar", "score", 8), B("loadgame", 2), B("listadd", B("worked"), "out"));
                Check($"save: {c.Name}: saves are locked ({hidden}); a wrong password can't open them ({wrong} {string.Join(" ", p2.List(1))}), the right one can ({p3.Var(0)} {string.Join(" ", p3.List(1))}), and without a password it's as before ({p4.Var(0)})",
                    hidden && p1.List(1) is [1] && wrong == 1 && p2.List(1) is [0, 0] && p3.Var(0) == 77 && p3.List(1) is [1, 31] && p4.Var(0) == 1);
            }

            // A damaged save doesn't load.
            var name = files.Last();
            var broken = new MemoryCard(card.Blocks) { Big = card.Big };
            var e = FatDisk.Read(card, problems).First(x => x.Path.EndsWith(" 2.sav"));
            for (long i = 0; i < Math.Min(card.Blocks, 80000); i++) { var block = card.Block(i); if (block.Any(v => v != 0)) { if (block.AsSpan().StartsWith(e.Data.AsSpan(0, 16))) block[25] ^= 4; broken.Write(i, block); } }
            card = broken;
            var f = Game(false, B("setvar", "score", 8), B("loadgame", 2), B("listadd", B("worked"), "out"));
            Check($"save: {c.Name}: a damaged save is left alone", f.Var(0) == 8 && f.List(1) is [0]);
        }
    }

    /// <summary>No card, a full card, a card that fails now and then, and one that's pulled out halfway.</summary>
    static void CardTrouble(Action<string, bool> Check, string dir)
    {
        Rig Run(MemoryCard? card, bool dsi, bool locked, params Block[] script)
        {
            var r = new Rig("done");
            r.S.Scripts.Add(Script(0, 0, script.Prepend(B("start")).Append(B("setvar", "done", 1)).ToArray()));
            r.Built = GameBuilder.Build(r.P);
            r.M = new NdsMachine { Card = card, DsiMode = dsi, DsiChipReady = dsi, DsiLocked = locked };
            r.M.Boot(r.Built.Rom);
            for (int i = 0; i < 200 && r.Var(0) == 0; i++) r.Go(10);
            return r;
        }
        foreach (var (dsi, locked, what) in new[] { (false, false, "DS without a flashcard"), (true, false, "DSi without a card"), (true, true, "DSi that keeps its card to itself") })
        {
            var r = Run(null, dsi, locked, B("savegame", 1), B("listadd", B("worked"), "out"), B("listadd", B("cardhere"), "out"), B("listadd", B("things"), "out"), B("opentext", "a.txt", 30), B("listadd", B("textlines"), "out"), B("addline", "Hi"), B("listadd", B("textlines"), "out"), B("savetext", "a.txt"), B("listadd", B("worked"), "out"));
            Check($"card: {what}: the game goes on and says no ({string.Join(" ", r.List(1))})", r.Var(0) == 1 && r.List(1) is [0, 0, 0, 0, 1, 0] && !r.M.Crashed(out _));
        }

        var kind = Cards[5];
        var (full, _) = MakeCard(kind, dir);
        var was = ModelOf(full);
        var b = new List<Block>();
        for (int i = 0; i < 30; i++) { b.Add(B("copyfile", "Big picture.bin", $"copy {i}.bin")); b.Add(B("listadd", B("worked"), "out")); }
        b.Add(B("addtofile", "more", "Books/Story.txt")); b.Add(B("listadd", B("worked"), "out"));
        var x = Run(full, false, false, b.ToArray());
        var bad = new List<string>();
        var now = FatDisk.Read(full, bad);
        int fit = x.List(1).Count(v => v == 1);
        Check($"card: a full card: {fit} copies fit, the others are refused, and nothing is left behind" + (bad.Count > 0 ? ": " + bad[0] : ""), bad.Count == 0 && fit is > 3 and < 30 && now.Count(e => e.Path.StartsWith("copy ")) == fit - (x.List(1)[^1] == 1 ? 1 : 0));

        var (shaky, _) = MakeCard(kind, dir);
        shaky.BadRead = 7;
        var y = Run(shaky, true, false, B("copyfile", "Big picture.bin", "copy.bin"), B("addtofile", "more", "Books/Story.txt"), B("savegame", 1), B("listadd", B("worked"), "out"));
        shaky.BadRead = 0;
        bad.Clear();
        now = FatDisk.Read(shaky, bad);
        Check("card: one that fails now and then: it tries again" + (bad.Count > 0 ? ": " + bad[0] : ""), y.List(1) is [1] && bad.Count == 0 && now.First(e => e.Path == "copy.bin").Data.AsSpan().SequenceEqual(was.Things["Big picture.bin"]));

        // Pulled out at every possible moment while a file is written again: the old or the new one is there, whole, and so is everything else.
        int good = 0, tries = 0;
        string trouble = "";
        foreach (var c in new[] { Cards[2], Cards[5] })
            for (int after = 0; after < 40; after += after < 16 ? 1 : 5)
            {
                var (card, _) = MakeCard(c, dir, 1);
                card.DiesAfter = after;
                Run(card, c.Dsi, false, B("addtofile", "One more line", "Books/Story.txt"), B("copyfile", "NOTHING.TXT", "Books/New.txt"));
                tries++;
                try
                {
                    var l = FatDisk.Read(card, new()).Where(e => !e.Folder).ToDictionary(e => e.Path, e => e.Data);
                    var old = was.Things.Where(t => t.Value != null).ToDictionary(t => t.Key, t => t.Value!);
                    bool ok = old.All(t => l.TryGetValue(t.Key, out var d) && (d.AsSpan().SequenceEqual(t.Value) || t.Key == "Books/Story.txt" && Encoding.UTF8.GetString(d).EndsWith("The end\r\nOne more line\r\n")));
                    if (ok) good++; else trouble = $" ({c.Name}, after {after} blocks)";
                }
                catch (InvalidDataException) { trouble = $" ({c.Name}, after {after} blocks: unreadable)"; }
            }
        Check($"card: pulled out while writing: no file is ever lost ({good} of {tries}){trouble}", good == tries);
    }

    /// <summary>What the console tells about itself, the date as text, and the keyboard.</summary>
    public static void Console(Action<string, bool> Check)
    {
        foreach (bool dsi in new[] { false, true })
        {
            var r = new Rig("a");
            string[] info = { "owner's name", "owner's message", "birthday", "favorite color", "language", "kind of console", "wireless address" };
            string[] dates = BlockDefs.Menus["datetext"].Select(x => x.Label).ToArray();
            var b = new List<Block> { B("start"), B("wait", 1) };
            int row = 88;
            foreach (var i in info) { b.Add(B("write", B("infotext", i), "top", -128, row)); row -= 8; }
            foreach (var d in dates) { b.Add(B("write", B("datetext", d), "top", -128, row)); row -= 8; }
            foreach (var n in new[] { "battery %", "volume %", "birthday month", "birthday day" }) b.Add(B("listadd", B("infonumber", n), "out"));
            b.Add(B("listadd", B("charging"), "out")); b.Add(B("listadd", B("lidclosed"), "out"));
            r.S.Scripts.Add(Script(0, 0, b.ToArray()));
            r.Built = GameBuilder.Build(r.P);
            r.M = new NdsMachine { DsiMode = dsi, DsiChipReady = dsi, Clock = () => new DateTime(2026, 12, 14, 17, 5, 30), Battery = 9, Charging = true, VolumeButtons = 31 };
            r.M.Boot(r.Built.Rom);
            r.Go(140);
            string Row(int i) => new string(Enumerable.Range(0, 32).Select(x => (NdsMachine.R16(r.M.MainRam, (int)(r.Built.Symbols!.Live!.Map.Variables["tmap"].Address & 0x3FFFFF) + (i * 32 + x) * 2) & 0x3FF) is var t and > 0 and < 96 ? (char)(t + 31) : ' ').ToArray()).TrimEnd();
            string[] want = { "NitroBlocks"[..10], "Made with NitroBlocks", "January 1", "blue", "English", dsi ? "DSi" : "DS", Row(7), "2026-12-14", "December 14, 2026", "Monday", "17:05", "17:05:30", "5:05 PM", "December" };
            var got = Enumerable.Range(1, want.Length).Select(Row).ToArray();
            Check($"console: {(dsi ? "DSi" : "DS")}: texts are right ({string.Join(", ", got)})", got.SequenceEqual(want) && System.Text.RegularExpressions.Regex.IsMatch(got[6], "^([0-9A-F]{2}:){5}[0-9A-F]{2}$"));
            var n2 = r.List(1);
            Check($"console: {(dsi ? "DSi" : "DS")}: numbers are right ({string.Join(" ", n2)})", dsi ? n2 is [60, 100, 1, 1, 1, 0] : n2 is [100, 0, 1, 1, 0, 0]);
        }

        var k = new Rig("done", "taps");
        k.S.Scripts.Add(Script(0, 0, B("start"), B("ask", "What's your name?"), B("say", B("join", "Hi ", B("answer"))), B("setvar", "done", B("textlen", B("answer"))), B("ask", "A number"), B("setvar", "done", B("answer"))));
        k.S.Scripts.Add(Script(0, 0, B("ontouch"), B("changevar", "taps", 1)));
        k.Go(20);
        Check("keyboard: it covers the bottom screen", k.Pixel(1, 4, 190) == k.Pixel(1, 250, 4));
        Shot(k.M, "keyboard");
        void Tap(int x, int y) { k.M.TouchX = x; k.M.TouchY = y; k.M.TouchDown = true; k.Go(6); if (x == 20) Shot(k.M, "keyboard-key"); k.M.TouchDown = false; k.Go(6); }
        void Type(string s)
        {
            string[] rows = { "1234567890", "qwertyuiop", "asdfghjkl'", "zxcvbnm,.-" };
            foreach (var c in s)
                if (c == '\n') Tap(8 * 27, 8 * 21); else if (c == '<') Tap(8 * 23, 8 * 21); else if (c == ' ') Tap(8 * 15, 8 * 21); else if (c == '^') Tap(8 * 3, 8 * 21);
                else { int y = Array.FindIndex(rows, q => q.Contains(c)); Tap(8 + rows[y].IndexOf(c) * 24 + 12, (8 + y * 3) * 8 + 8); }
        }
        Type("^nitro 5xx<<");
        Shot(k.M, "keyboard-typed");
        Type("\n");
        Check($"keyboard: typing, capitals, space and delete ({k.Var(0)} letters)", k.Var(0) == 7);
        Type("42.5\n");
        Check($"keyboard: a number can be used as one ({k.Var(0)})", k.Var(0) == 42.5);
        Check($"keyboard: the game doesn't see the taps ({k.Var(1)})", k.Var(1) == 0);
        Tap(100, 100);
        Check("keyboard: and sees them again afterwards", k.Var(1) == 1);
    }

    /// <summary>A folder on the PC as the emulator's memory card.</summary>
    public static void CardFolders(Action<string, bool> Check)
    {
        string top = Path.Combine(Path.GetTempPath(), "nbfolder" + Environment.ProcessId), dir = Path.Combine(top, "card");
        Directory.CreateDirectory(Path.Combine(dir, "Books"));
        File.WriteAllText(Path.Combine(top, "outside.txt"), "don't touch");
        File.WriteAllText(Path.Combine(dir, "Books", "Story.txt"), "Once upon a time\r\nthe end");
        File.WriteAllText(Path.Combine(dir, "old.txt"), "goes away");
        File.WriteAllText(Path.Combine(dir, "changed.txt"), "goes away, but not if somebody changes it");
        File.WriteAllText(Path.Combine(dir, "name.txt"), "gets a new name");
        try
        {
            var card = new CardFolder(dir);
            var r = new Rig("best");
            r.S.Scripts.Add(Script(0, 0, B("start"), B("makefolder", "Mine"), B("addtofile", "I was here", "Mine/Diary.txt"), B("addtofile", "more", "Books/Story.txt"), B("deletefile", "old.txt"), B("deletefile", "changed.txt"), B("renamefile", "name.txt", "new name.txt"), B("setvar", "best", 7), B("savegame", 1)));
            r.Built = GameBuilder.Build(r.P);
            Check("card folder: games with files get one", CardFolder.Wants(r.Built.Rom) && !CardFolder.Wants(GameBuilder.Build(Starter()).Rom));
            r.M = new NdsMachine { Card = card.Card };
            r.M.Boot(r.Built.Rom);
            File.WriteAllText(Path.Combine(dir, "changed.txt"), "somebody changed it");
            File.WriteAllText(Path.Combine(dir, "put in.txt"), "while it runs");
            for (int i = 0; i < 300; i++) { r.Go(1); card.Frame(); }
            string T(string p) => File.Exists(Path.Combine(dir, p)) ? File.ReadAllText(Path.Combine(dir, p)) : "-";
            Check($"card folder: gets what the game wrote ({card.Problem})", card.Problem == null && T("Mine/Diary.txt").Contains("I was here") && T("Books/Story.txt").Contains("the end") && T("Books/Story.txt").Contains("more") && Directory.GetFiles(Path.Combine(dir, "NitroBlocks"), "*.sav").Length == 1);
            Check("card folder: deleted and renamed files", T("old.txt") == "-" && T("name.txt") == "-" && T("new name.txt") == "gets a new name");
            Check("card folder: what somebody else changed stays", T("changed.txt") == "somebody changed it" && T("put in.txt") == "while it runs" && File.ReadAllText(Path.Combine(top, "outside.txt")) == "don't touch" && Directory.GetFileSystemEntries(top).Length == 2);
        }
        finally { Directory.Delete(top, true); }
    }

    /// <summary>Goes through the File Explorer the way a person would, and looks at the card after every change.</summary>
    public static void ExplorerApp(Action<string, bool> Check)
    {
        string dir = Path.Combine(Path.GetTempPath(), "nbexplore" + Environment.ProcessId);
        foreach (var d in new[] { "Books", "Pictures", "Empty" }) Directory.CreateDirectory(Path.Combine(dir, d));
        File.WriteAllText(Path.Combine(dir, "Books", "Long story.txt"), string.Join("\r\n\r\n", Enumerable.Range(1, 60).Select(i => $"Chapter {i}. Once upon a time there was a little robot that lived in a very small house, and it liked to count: {string.Join(", ", Enumerable.Range(i, 20))}.")));
        File.WriteAllText(Path.Combine(dir, "Books", "List.txt"), "milk\r\neggs\r\nbread\r\n");
        File.WriteAllBytes(Path.Combine(dir, "Pictures", "Field.bmp"), Bmp24(Converters.ImageLoader.Fit(SampleGames.Field(), 320, 240, Converters.FitMode.Stretch, false)));
        File.WriteAllBytes(Path.Combine(dir, "Pictures", "Beep.wav"), SampleGames.CollectSound());
        File.WriteAllBytes(Path.Combine(dir, "Game.nds"), new byte[70000]);
        for (int i = 1; i < 14; i++) File.WriteAllText(Path.Combine(dir, $"note {i:00}.txt"), "Note " + i);
        try
        {
            foreach (bool dsi in new[] { true, false })
            {
                var built = GameBuilder.Build(TestGames.Explorer().Respace());
                if (dsi) Check("explorer: no warnings " + string.Join(" ", built.Warnings), built.Warnings.Count == 0);
                var card = new MemoryCard(8L << 20);
                FatDisk.Format(card, true).Fill(dir);
                var m = new NdsMachine { Card = card, DsiMode = dsi, DsiChipReady = dsi };
                m.Boot(built.Rom);
                int V(string name) => (int)NdsMachine.R32(m.MainRam, (int)(built.Symbols!.Values.First(v => v.Name == name).Address - 0x02000000)) >> 12;
                void Go(int n) { for (int i = 0; i < n; i++) m.RunFrame(); }
                void Press(int bit, int times = 1) { for (int i = 0; i < times; i++) { m.Buttons = 1 << bit; Go(4); m.Buttons = 0; Go(14); } }
                void Tap(int x, int y) { m.TouchX = x; m.TouchY = y; m.TouchDown = true; Go(6); m.TouchDown = false; Go(20); }
                void Type(string t) { foreach (char c in t) TapKey(m, c, Go); TapKey(m, '\n', Go); Go(60); }
                Dictionary<string, CardEntry> Now() { var bad = new List<string>(); var d = FatDisk.Read(card, bad).ToDictionary(e => e.Path); if (bad.Count > 0) throw new InvalidDataException(bad[0]); return d; }
                string Say(string p) => Now().TryGetValue(p, out var e) ? Encoding.Latin1.GetString(e.Data) : "-";
                string on = dsi ? "on a DSi" : "on a DS";
                void Pic(string name) { if (dsi) Shot(m, "explorer-" + name); }
                Go(120);
                Pic("1 card");
                Check($"explorer: starts {on} ({V("picked")}, kind {V("kind")})", V("picked") == 1 && V("kind") == 1);
                Press(7, 8); int down = V("picked"); m.Buttons = 1 << 7; Go(60); m.Buttons = 0; Go(10);
                Check($"explorer: the D-pad goes down, also when it's held ({down}, {V("picked")}) {on}", down == 9 && V("picked") == 17);
                Pic("2 down");
                Press(5, 2); Check($"explorer: back to the top ({V("picked")}) {on}", V("picked") == 1);
                Tap(60, 20); Go(30);
                Check($"explorer: a tap opens the folder ({V("kind")}) {on}", V("kind") == 2);
                Press(7); Press(0); Go(90);
                Check($"explorer: opens a book ({V("mode")}, {V("pages")} pages) {on}", V("mode") == 1 && V("pages") > 5);
                Pic("3 book");
                Press(4, 3); Tap(200, 100); Tap(20, 100);
                Check($"explorer: turns pages ({V("page")}) {on}", V("page") == 3);
                Press(11); Go(20); Check($"explorer: smaller lines ({V("page")}) {on}", V("page") == 1); Pic("3 book small"); Press(11); Press(4); int was = V("page");
                Press(1); Go(40); Press(0); Go(90);
                Check($"explorer: remembers the page ({V("page")}) {on}", V("page") == was && was == 2);
                Press(1); Go(30);
                // Change the list: line 2 is typed again, one comes after it.
                Press(6); Press(10); Pic("4 menu"); Press(7, 7); Press(0); Go(60); Pic("5 change");
                Check($"explorer: opens a text to change it ({V("mode")}) {on}", V("mode") == 4);
                Press(7); Press(0); Go(20); Pic("6 typing"); Type("cheese"); Press(10); Go(20); Type("ham"); Press(1); Go(90);
                Check($"explorer: changes a text ({Say("Books/List.txt").Replace("\r\n", "|")}) {on}", Say("Books/List.txt").TrimEnd() == "milk\r\ncheese\r\nham\r\nbread");
                // Copy it into another folder.
                Press(10); Press(7, 3); Press(0); Go(90); Press(1); Go(40);
                Press(7); Press(0); Go(40); Press(10); Press(7, 5); Press(0); Go(120);
                Check($"explorer: copies into another folder ({string.Join(", ", Now().Keys.Where(k => k.Contains("List")))}) {on}", Now().ContainsKey("Empty/List.txt") && Now().ContainsKey("Books/List.txt") && Say("Empty/List.txt") == Say("Books/List.txt"));
                // A new folder, a new name for the file, then the file is deleted.
                Press(10); Press(7, 1); Press(0); Go(20); Type("mine"); Go(60);
                Check($"explorer: makes a folder {on}", Now().TryGetValue("Empty/mine", out var f) && f.Folder);
                Press(7); Press(10); Press(7, 2); Press(0); Go(20); Type("x.txt"); Go(60);
                Check($"explorer: gives a new name {on}", Now().ContainsKey("Empty/x.txt") && !Now().ContainsKey("Empty/List.txt"));
                Press(10); Press(7, 6); Press(0); Go(20); Pic("7 sure"); Press(0); Go(60);
                Check($"explorer: deletes {on}", !Now().ContainsKey("Empty/x.txt") && Now().ContainsKey("Books/List.txt"));
                Press(10); Press(0); Go(20); Type("hi"); Press(0); Go(20); Type("me"); Press(1); Go(60);
                Check($"explorer: a new text file ({Say("Empty/hi.txt").Trim()}) {on}", Say("Empty/hi.txt").Trim() == "me");
                Press(1); Go(40); Press(7, 2); Press(0); Go(40); Press(7); Press(0); Go(160);
                Pic("8 picture");
                int colors; lock (m.Screens) colors = m.Screens.Take(49152).Distinct().Count();
                Check($"explorer: a picture ({V("mode")}, {colors} colors on the top screen) {on}", V("mode") == (dsi ? 2 : 0) && (dsi ? colors > 10 : colors < 10));
                if (dsi) Press(5);
                else Press(6);
                Go(60);
                Pic("9 sound");
                var heard = new short[4096]; double most = 0; while (m.TakeAudio(heard) > 0) { } for (int i = 0; i < 150; i++) { m.Buttons = i < 5 ? 1 : 0; m.RunFrame(); int n; while ((n = m.TakeAudio(heard)) > 0) for (int k = 0; k < n; k++) most = Math.Max(most, Math.Abs((int)heard[k])); }
                Check($"explorer: the sound ({V("mode")}, kind {V("kind")}, {most}) {on}", V("kind") == 4 && V("mode") == 2 && most > 1000);
                Check($"explorer: still runs {on}", !m.Crashed(out _));
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>The testing games for the new blocks and the two apps, with a card, a voice and a drawn face.</summary>
    public static void NewBlockGames(Action<string, bool> Check)
    {
        GameProject Get(string start) => TestGames.Everything().Single(g => g.Game.Title.StartsWith(start)).Game;
        NdsMachine m = null!; BuildResult built = null!; MemoryCard card = null!;
        double V(string name) => (int)NdsMachine.R32(m.MainRam, (int)(built.Symbols!.Values.First(v => v.Name == name).Address - 0x02000000)) / 4096.0;
        void Go(int n) { for (int i = 0; i < n; i++) m.RunFrame(); }
        void Press(int bit, int wait) { m.Buttons = 1 << bit; Go(5); m.Buttons = 0; Go(wait); }
        Dictionary<string, CardEntry> Now() { var bad = new List<string>(); var d = FatDisk.Read(card, bad).ToDictionary(e => e.Path); if (bad.Count > 0) throw new InvalidDataException(bad[0]); return d; }
        void Start(GameProject p, bool dsi = true, bool keep = false)
        {
            built = GameBuilder.Build(p.Respace());
            if (!keep) { card = new MemoryCard(8L << 20); FatDisk.Format(card, true).Fill(Directory.CreateTempSubdirectory("nbempty").FullName); }
            var mic = new FakeMic { Tone = t => t % 1 < 0.5 ? 0.3 * Math.Sin(t * Math.Tau * 440) : 0 };
            m = new NdsMachine { Card = card, DsiMode = dsi, DsiChipReady = dsi, Mic = mic.At };
            m.Boot(built.Rom);
        }
        foreach (bool dsi in new[] { true, false })
        {
            string on = dsi ? "on a DSi" : "on a DS";
            Start(Get("14 "), dsi); Go(900);
            Check($"memory card test: {V("bad")} steps bad, started {V("starts")} times {on}", V("bad") == 0 && V("starts") == 1 && V("gold") == 77 && Now().ContainsKey("NitroBlocks test/One.txt"));
            if (dsi) Shot(m, "new-14");
            Start(Get("14 "), dsi, true); Go(900);
            Check($"memory card test: counts the second start ({V("starts")}) {on}", V("bad") == 0 && V("starts") == 2);
            Start(Get("13 "), dsi); Go(100); if (dsi) Shot(m, "new-13");
            Start(Get("15 "), dsi); Go(200); double loud = V("loudest"); Press(0, 260); Shot(m, "new-15" + (dsi ? "" : " on a DS"));
            Check($"microphone test: loudness {loud:0}, records ({V("busy")}) {on}", loud > 20 && V("busy") == 0); Press(1, 250);
            Check($"microphone test: done playing {on}", V("busy") == 0 && !m.Crashed(out _));
            Start(Get("16 "), dsi); Go(1500); Check($"learning test: learned three ({V("which")}, {V("ready")}) {on}", V("ready") == 1); if (dsi) Shot(m, "new-16");
            Start(TestGames.VoiceChanger(), dsi); Go(60); m.Buttons = 1; Go(120); m.Buttons = 0; Go(30); Press(10, 90);
            Check($"voice changer: {on}", V("has one") == 1 && Now().ContainsKey("Voice.wav")); if (dsi) Shot(m, "new-voice");
        }
    }

    /// <summary>The big examples with the microphone and files put into them.</summary>
    public static void Together(Action<string, bool> Check)
    {
        foreach (var (name, make) in new (string, Func<GameProject>)[] { ("a 3D game", SampleGames.CoinIsland), ("a 3D shooter", SampleGames.BalloonBlaster), ("a 2D game", SampleGames.StarCatcher), ("a drawing app", SampleGames.PaintPad), ("a multiplayer game", SampleGames.StarRace) })
        {
            var p = make();
            foreach (var v in new[] { "t loud", "t kept", "t lines" }) p.Variables.Add(new Variable { Name = v });
            p.Stage.Scripts.Add(Script(0, 900, B("start"), B("addtofile", "hello", "Both.txt"), B("opentext", "Both.txt", 30), B("setvar", "t lines", B("textlines")), B("keep", 5, "k"), B("setvar", "t kept", B("kept", "k")),
                B("forever", new[] { B("if", B("gt", B("loudness"), SampleGames.Var("t loud")), new[] { B("setvar", "t loud", B("loudness")) }) })));
            var built = GameBuilder.Build(p);
            var card = new MemoryCard(8L << 20); FatDisk.Format(card, true);
            var mic = new FakeMic { Tone = t => 0.3 * Math.Sin(t * Math.Tau * 440) };
            var m = new NdsMachine { Card = card, DsiMode = true, DsiChipReady = true, Mic = mic.At };
            m.Boot(built.Rom);
            for (int i = 0; i < 700; i++) m.RunFrame();
            double V(string n) => (int)NdsMachine.R32(m.MainRam, (int)(built.Symbols!.Values.First(v => v.Name == n).Address - 0x02000000)) / 4096.0;
            Check($"together: {name} with files and microphone (lines {V("t lines")}, kept {V("t kept")}, loud {V("t loud"):0}, {built.MemoryBytes / 1024} KB)",
                !m.Crashed(out _) && V("t lines") == 1 && V("t kept") == 5 && V("t loud") > 20);
            Shot(m, "both-" + name);
        }
    }

    /// <summary>Types one letter on the keyboard of the "ask" block. \n is the Start button.</summary>
    static void TapKey(NdsMachine m, char c, Action<int> go)
    {
        if (c == '\n') { m.Buttons = 8; go(5); m.Buttons = 0; go(5); return; }
        string[] rows = { "1234567890", "qwertyuiop", "asdfghjkl'", "zxcvbnm,.-" };
        int row = Array.FindIndex(rows, r => r.Contains(c));
        m.TouchX = 8 + rows[row].IndexOf(c) * 24 + 8; m.TouchY = (KeyTop + row * 3) * 8 + 8;
        m.TouchDown = true; go(4); m.TouchDown = false; go(4);
    }
    const int KeyTop = 8;

    static byte[] Bmp24(NitroBlocks.Nds.Img p)
    {
        int row = (p.Width * 3 + 3) & ~3;
        var b = new byte[54 + row * p.Height];
        b[0] = (byte)'B'; b[1] = (byte)'M';
        NdsMachine.W32(b, 2, (uint)b.Length); NdsMachine.W32(b, 10, 54); NdsMachine.W32(b, 14, 40); NdsMachine.W32(b, 18, (uint)p.Width); NdsMachine.W32(b, 22, (uint)p.Height);
        NdsMachine.W16(b, 26, 1); NdsMachine.W16(b, 28, 24);
        for (int y = 0; y < p.Height; y++) for (int x = 0; x < p.Width; x++)
        {
            uint c = p.Pixels[y * p.Width + x]; int at = 54 + (p.Height - 1 - y) * row + x * 3;
            b[at] = (byte)c; b[at + 1] = (byte)(c >> 8); b[at + 2] = (byte)(c >> 16);
        }
        return b;
    }

    static void Shot(NdsMachine m, string name)
    {
        if (Environment.GetEnvironmentVariable("NB_PICS") is not { } dir) return;
        SelfTestEmu.SaveScreens(m, Path.Combine(dir, name + ".png"));
    }
}
