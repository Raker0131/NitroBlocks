using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NitroBlocks.Game;
using NitroBlocks.Nds;
using NitroBlocks.Nds.Emu;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

public static partial class TestGames
{
    /// <summary>Shows the file /pic on the top screen, and says whether it worked.</summary>
    internal static GameProject PictureFile()
    {
        var p = New("Picture file", 60, new[] { "ok", "done" });
        On(p.Stage, B("start"), Set("done", 0), B("wait", 0.1), B("picshow", "/pic", "top"), Set("ok", B("worked")), Set("done", 1));
        return p;
    }
}

static partial class SelfTestGame
{
    /// <summary>
    /// "show picture file" with PNG and JPEG files of every kind (dir has them; their names say what they are). Every pixel
    /// on the screen is compared with the same file opened on the PC: PNG exactly (the nearest pixel), JPEG against a PC's smaller copy.
    /// </summary>
    public static void PictureFiles(Action<string, bool> Check, string dir)
    {
        var built = GameBuilder.Build(TestGames.PictureFile().Respace());
        Check($"picture files: the game builds ({string.Join(" ", built.Warnings)})", built.Warnings.Count == 0);
        foreach (var file in Directory.GetFiles(dir).Where(f => f.EndsWith(".png") || f.EndsWith(".jpg")).OrderBy(f => f))
        {
            string name = Path.GetFileName(file);
            string cardDir = Path.Combine(Path.GetTempPath(), "nbpicfile" + Environment.ProcessId);
            Directory.CreateDirectory(cardDir);
            try
            {
                File.Copy(file, Path.Combine(cardDir, "pic"), true);
                var card = new MemoryCard(64L << 20);
                FatDisk.Format(card, true).Fill(cardDir);
                var m = new NdsMachine { Card = card, DsiMode = true, DsiChipReady = true };
                m.Boot(built.Rom);
                int V(string v) => (int)NdsMachine.R32(m.MainRam, (int)(built.Symbols!.Values.First(x => x.Name == v).Address - 0x02000000)) >> 12;
                int frames = 0;
                var prof = Environment.GetEnvironmentVariable("NB_PROFPIC") == name ? new Profiler(m.Arm9, built.Symbols!.Functions9) : null;
                if (prof != null) { m.Arm9.Bus = prof; prof.On = true; }
                while (frames < 3000 && V("done") == 0) { m.RunFrame(); frames++; }
                if (prof != null)
                {
                    prof.On = false;
                    Check($"PROFILE {name}: {prof.Per.Keys.Where(k => k is not ("waitvblank" or "?")).Sum(prof.Cycles) / 67000:0} ms at 67 MHz: " + string.Join(" | ", prof.Per.OrderByDescending(k => prof.Cycles(k.Key)).Take(14).Select(k => $"{k.Key} {prof.Cycles(k.Key) / 67000} ms ({k.Value.Ins / 1000}k ins, {k.Value.Main / 1000}k main)")), true);
                }
                for (int i = 0; i < 5; i++) m.RunFrame();
                bool worked = V("ok") != 0;
                Shot(m, "picfile-" + name);

                // The file on the PC, every pixel with its see-through value.
                var dec = BitmapDecoder.Create(new Uri(file), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                var src = new FormatConvertedBitmap(dec.Frames[0], PixelFormats.Bgra32, null, 0);
                int w = src.PixelWidth, h = src.PixelHeight;
                int tw = 256, th = (int)((long)h * 256 / w);
                if (th > 192) { th = 192; tw = (int)((long)w * 192 / h); }
                tw = Math.Max(1, tw); th = Math.Max(1, th);
                int left = (256 - tw) >> 1, top = (192 - th) >> 1;
                int Screen(int x, int y) => NdsMachine.R16(m.MainRam, 0x00440000 + ((top + y) * 256 + left + x) * 2);
                double err = 0;
                if (name.EndsWith(".png"))
                {
                    var px = new byte[w * 4];
                    for (int y = 0; y < th; y++)
                    {
                        int sy = (int)((long)y * h / th);
                        src.CopyPixels(new System.Windows.Int32Rect(0, sy, w, 1), px, w * 4, 0);
                        for (int x = 0; x < tw; x++)
                        {
                            int sx = (int)((long)x * w / tw), i = sx * 4, a = px[i + 3];
                            int c = Screen(x, y);
                            err += Math.Abs((c & 31) - (px[i + 2] * a / 255 >> 3)) + Math.Abs((c >> 5 & 31) - (px[i + 1] * a / 255 >> 3)) + Math.Abs((c >> 10 & 31) - (px[i] * a / 255 >> 3));
                        }
                    }
                    err /= tw * th * 3;
                    Check($"picture files: {name} ({w} x {h}) {(worked ? "shown" : "NOT shown")} at {tw} x {th} after {frames} pictures, {err:0.00} of 31 off on average from the PC's", worked && err < 0.6);
                }
                else
                {
                    var small = new TransformedBitmap(src, new ScaleTransform((double)tw / w, (double)th / h));
                    var conv = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
                    int sw = Math.Min(tw, conv.PixelWidth), sh = Math.Min(th, conv.PixelHeight);
                    var px = new byte[conv.PixelWidth * conv.PixelHeight * 4];
                    conv.CopyPixels(px, conv.PixelWidth * 4, 0);
                    for (int y = 0; y < sh; y++)
                        for (int x = 0; x < sw; x++)
                        {
                            int c = Screen(x, y), i = (y * conv.PixelWidth + x) * 4;
                            err += Math.Abs((c & 31) * 255 / 31 - px[i + 2]) + Math.Abs((c >> 5 & 31) * 255 / 31 - px[i + 1]) + Math.Abs((c >> 10 & 31) * 255 / 31 - px[i]);
                        }
                    err /= sw * sh * 3;
                    Check($"picture files: {name} ({w} x {h}) {(worked ? "shown" : "NOT shown")} at {tw} x {th} after {frames} pictures, {err:0.0} of 255 off on average from how a PC makes it smaller", worked && err < 14);
                }
            }
            catch (Exception e) { Check($"picture files: {name}: {e.GetType().Name}: {e.Message}", false); }
            finally { Directory.Delete(cardDir, true); }
        }

        // Not a picture, and a broken one: "did it work?" says no, and the game goes on.
        foreach (var (what, bytes) in new[] { ("a text file", System.Text.Encoding.ASCII.GetBytes("hello, this is not a picture at all")), ("a PNG that stops in the middle", File.ReadAllBytes(Path.Combine(dir, "p_rgb8.png"))[..3000]) })
        {
            string cardDir = Path.Combine(Path.GetTempPath(), "nbpicfile" + Environment.ProcessId);
            Directory.CreateDirectory(cardDir);
            try
            {
                File.WriteAllBytes(Path.Combine(cardDir, "pic"), bytes);
                var card = new MemoryCard(64L << 20);
                FatDisk.Format(card, true).Fill(cardDir);
                var m = new NdsMachine { Card = card, DsiMode = true, DsiChipReady = true };
                m.Boot(built.Rom);
                int V(string v) => (int)NdsMachine.R32(m.MainRam, (int)(built.Symbols!.Values.First(x => x.Name == v).Address - 0x02000000)) >> 12;
                int frames = 0;
                while (frames < 600 && V("done") == 0) { m.RunFrame(); frames++; }
                Check($"picture files: {what}: \"did it work?\" says {(V("ok") != 0 ? "yes" : "no")}, the game goes on ({frames} pictures)", V("done") == 1 && V("ok") == 0 && !m.Crashed(out _));
            }
            finally { Directory.Delete(cardDir, true); }
        }
    }
}
