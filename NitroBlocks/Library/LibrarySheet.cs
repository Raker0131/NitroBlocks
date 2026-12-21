using NitroBlocks.Nds;

namespace NitroBlocks.Library;

/// <summary>--library-sheet &lt;png&gt;: every look of every library sprite on one picture, twice as big, to look them over.</summary>
public static class LibrarySheet
{
    /// <summary>--library-sounds &lt;folder&gt;: every library sound as a WAV file, to listen to and check.</summary>
    public static void WriteSounds(string folder)
    {
        System.IO.Directory.CreateDirectory(folder);
        foreach (var s in SoundLibrary.All)
            System.IO.File.WriteAllBytes(System.IO.Path.Combine(folder, $"{s.Category} - {s.Name}.wav"), s.MakeSound().Wav);
    }

    public static void Write(string path, string? category = null)
    {
        var looks = SpriteLibrary.All.Where(s => category == null || s.Category == category).SelectMany(s => Enumerable.Range(0, s.Looks.Count).Select(i => s.Picture(i))).ToList();
        const int cell = 136, across = 12;
        int rows = (looks.Count + across - 1) / across;
        var px = new uint[cell * across * cell * rows];
        Array.Fill(px, 0xFFD8DCE4);
        for (int k = 0; k < looks.Count; k++)
        {
            var img = looks[k];
            int scale = img.Width <= 32 ? 4 : 2, ox = k % across * cell + (cell - img.Width * scale) / 2, oy = k / across * cell + (cell - img.Height * scale) / 2;
            for (int y = 0; y < img.Height * scale; y++)
                for (int x = 0; x < img.Width * scale; x++)
                {
                    uint p = img.Pixels[y / scale * img.Width + x / scale];
                    if (p >> 24 != 0) px[(oy + y) * cell * across + ox + x] = p;
                }
        }
        System.IO.File.WriteAllBytes(path, Game.GameProject.ToPng(new Img(cell * across, cell * rows, px)));
    }
}
