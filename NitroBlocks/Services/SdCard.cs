using System.IO;

namespace NitroBlocks.Services;

/// <summary>Puts a built game straight on the DS memory card that's in the computer.</summary>
public static class SdCard
{
    /// <summary>Memory cards and USB sticks that are in the computer now.</summary>
    public static List<DriveInfo> Cards()
    {
        var list = new List<DriveInfo>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try { if (d.DriveType == DriveType.Removable && d.IsReady) list.Add(d); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return list;
    }

    /// <summary>Where the games go: TWiLight Menu++ and the DSi keep them in roms\nds, most flashcards on the card itself.</summary>
    public static string Folder(string root)
    {
        var roms = Path.Combine(root, "roms", "nds");
        return Directory.Exists(roms) ? roms : root;
    }

    /// <summary>Writes the game, a whole file or none at all, and gives back where it is.</summary>
    public static string Send(string root, string fileName, byte[] rom)
    {
        var path = Path.Combine(Folder(root), fileName);
        var part = path + ".part";
        File.WriteAllBytes(part, rom);
        File.Move(part, path, overwrite: true);
        return path;
    }
}
