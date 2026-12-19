using System.IO;
using NitroBlocks.Nds;

namespace NitroBlocks.Images;

/// <summary>Finds every picture in a ROM (including inside archives) and pairs graphics with palettes.</summary>
public static class ImageScanner
{
    sealed record Entry(IFileSource Source, string Name, string Container, int Index, string Magic, byte[]? Data);

    static readonly HashSet<string> Interesting = new() { "RGCN", "RLCN", "RCSN", "RECN", "RNAN", "RTFN", "BTX0", "BMD0", "PNG" };

    public static List<ImageItem> Scan(NdsRom rom, ImageRenderer renderer, Action<int, int>? progress, CancellationToken ct)
    {
        var entries = new List<Entry>();
        var roots = new List<(IFileSource Src, string Name, string Folder, int Id)>();
        var overlayIds = rom.Overlays.Select(o => o.FileId).ToHashSet();
        var named = new HashSet<int>();
        foreach (var f in rom.NamedFiles)
        {
            if (f.Id < 0 || f.Id >= rom.FileCount) continue;
            named.Add(f.Id);
            roots.Add((new RomFileSource(rom, f.Id, f.Name, f.Path), f.Name, f.Dir.Path, f.Id));
        }
        for (int id = 0; id < rom.FileCount; id++)
            if (!named.Contains(id) && !overlayIds.Contains(id))
                roots.Add((new RomFileSource(rom, id, $"file_{id:0000}.bin", $"(unnamed)/file_{id:0000}.bin"), $"file_{id:0000}.bin", "(unnamed)", id));

        for (int i = 0; i < roots.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (i % 16 == 0) progress?.Invoke(i, roots.Count);
            var r = roots[i];
            try { Visit(entries, r.Src, rom.FileSpan(r.Id).ToArray(), r.Name, "dir:" + r.Folder, r.Id, 0); }
            catch { /* skip damaged files */ }
        }
        progress?.Invoke(roots.Count, roots.Count);
        return Pair(entries, rom, renderer);
    }

    static void Visit(List<Entry> list, IFileSource src, byte[] data, string name, string container, int index, int depth)
    {
        var lz = Lz.Detect(data);
        if (lz != LzType.None)
        {
            data = Lz.Decompress(data);
            src = new UnpackedSource(src, lz);
        }
        string magic = data.Length >= 4 ? data[0] == 0x89 && data[1] == 'P' ? "PNG" : System.Text.Encoding.ASCII.GetString(data, 0, 4) : "";

        if (magic == "NARC" && depth < 2)
        {
            var narc = Narc.Parse(data);
            for (int j = 0; j < narc.Files.Count; j++)
            {
                string memberName = narc.Names[j] is { } n ? Path.GetFileName(n) : $"{Path.GetFileNameWithoutExtension(name)}_{j}";
                var member = new NarcMemberSource(src, j, narc.Names[j] ?? $"{j}");
                try { Visit(list, member, narc.Files[j], memberName, src.Key, j, depth + 1); }
                catch { /* skip */ }
            }
            return;
        }
        if (Interesting.Contains(magic))
            list.Add(new Entry(src, name, container, index, magic, magic is "BTX0" or "BMD0" ? data : null));
    }

    static List<ImageItem> Pair(List<Entry> entries, NdsRom rom, ImageRenderer renderer)
    {
        var items = new List<ImageItem>();
        if (rom.Banner != null)
            items.Add(new ImageItem
            {
                Renderer = renderer, Kind = ImageKind.Icon, Name = "Game icon",
                Source = new RomRegionSource(rom, RegionKind.Banner, "banner.bin"),
            });

        var byContainer = entries.GroupBy(e => e.Container).ToDictionary(g => g.Key, g => g.ToList());
        static string Base(string n) => Path.GetFileNameWithoutExtension(n).ToLowerInvariant();

        Entry? Partner(Entry e, string magic)
        {
            var group = byContainer[e.Container].Where(x => x.Magic == magic).ToList();
            if (group.Count == 0) return null;
            var sameName = group.FirstOrDefault(x => Base(x.Name) == Base(e.Name));
            if (sameName != null) return sameName;
            // Otherwise the closest file in the same folder/archive (games usually keep them next to each other).
            return group.OrderBy(x => Math.Abs(x.Index - e.Index)).ThenBy(x => x.Index > e.Index ? 0 : 1).First();
        }

        foreach (var e in entries.OrderBy(e => e.Source.DisplayPath, StringComparer.OrdinalIgnoreCase))
        {
            switch (e.Magic)
            {
                case "RECN":
                case "RCSN":
                    items.Add(new ImageItem
                    {
                        Renderer = renderer, Kind = e.Magic == "RECN" ? ImageKind.Sprite : ImageKind.Background,
                        Name = e.Name, Source = e.Source,
                        TilesSource = Partner(e, "RGCN")?.Source, PaletteSource = Partner(e, "RLCN")?.Source,
                        AnimSource = e.Magic == "RECN" ? Partner(e, "RNAN")?.Source : null,
                    });
                    break;
                case "RGCN":
                    items.Add(new ImageItem
                    {
                        Renderer = renderer, Kind = ImageKind.TileSheet, Name = e.Name, Source = e.Source,
                        PaletteSource = Partner(e, "RLCN")?.Source,
                    });
                    break;
                case "RLCN":
                    items.Add(new ImageItem { Renderer = renderer, Kind = ImageKind.Palette, Name = e.Name, Source = e.Source });
                    break;
                case "RTFN":
                    items.Add(new ImageItem { Renderer = renderer, Kind = ImageKind.Font, Name = e.Name, Source = e.Source });
                    break;
                case "PNG":
                    items.Add(new ImageItem { Renderer = renderer, Kind = ImageKind.Picture, Name = e.Name, Source = e.Source });
                    break;
                case "BTX0":
                case "BMD0":
                    var tex = e.Data != null ? Tex0.Find(e.Data) : null;
                    if (tex == null) break;
                    for (int t = 0; t < tex.Textures.Count; t++)
                        items.Add(new ImageItem
                        {
                            Renderer = renderer, Kind = ImageKind.Texture, Name = tex.Textures[t].Name.Length > 0 ? tex.Textures[t].Name : $"{e.Name} #{t}",
                            Source = e.Source, TextureIndex = t,
                        });
                    break;
            }
        }
        return items;
    }
}
