using System.Xml;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;

namespace NitroBlocks.Services;

/// <summary>Registers extra syntax-highlighting languages on top of AvalonEdit's built-in ones.</summary>
public static class HighlightingSetup
{
    public static void Register()
    {
        Load("ARM Assembly", "ArmAsm.xshd", new[] { ".s", ".asm", ".arm", ".inc" });
        Load("INI", "Ini.xshd", new[] { ".ini", ".cfg", ".conf", ".toml" });
        if (HighlightingManager.Instance.GetDefinition("Json") == null)
            Load("JSON", "Json.xshd", new[] { ".json" });
    }

    static void Load(string name, string resource, string[] extensions)
    {
        try
        {
            using var stream = typeof(HighlightingSetup).Assembly.GetManifestResourceStream("Highlighting." + resource);
            if (stream == null) return;
            using var reader = new XmlTextReader(stream);
            var def = HighlightingLoader.Load(reader, HighlightingManager.Instance);
            HighlightingManager.Instance.RegisterHighlighting(name, extensions, def);
        }
        catch (Exception ex)
        {
            // A broken color definition must never stop the app from starting.
            System.Diagnostics.Debug.WriteLine($"Highlighting '{name}' failed: {ex.Message}");
        }
    }
}
