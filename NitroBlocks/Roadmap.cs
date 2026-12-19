namespace NitroBlocks;

public sealed record RoadmapStage(int Number, string Name, int Percent);

/// <summary>The build plan. Update <see cref="CompletedStages"/> as each stage ships.</summary>
public static class Roadmap
{
    public const int CompletedStages = 13;

    public static readonly IReadOnlyList<RoadmapStage> Stages = new[]
    {
        new RoadmapStage(1, "Main window, layout, Notepad++-style tabs, text and hex editor", 8),
        new RoadmapStage(2, "Open a .nds: Files tab with a friendly folder tree", 16),
        new RoadmapStage(3, "Images tab: view and export DS graphics", 23),
        new RoadmapStage(4, "Converter: images, animations and fonts", 30),
        new RoadmapStage(5, "Converter: audio, MIDI and text", 37),
        new RoadmapStage(6, "Emulator on the right side (run, pause, touch screen)", 45),
        new RoadmapStage(7, "Scratch blocks for 2D games, builds a real .nds", 56),
        new RoadmapStage(8, "3D extension: 3D blocks and engine", 65),
        new RoadmapStage(9, "3D model converter and budget meter", 71),
        new RoadmapStage(10, "Reverse engineering: code viewer, pseudocode, names and notes", 79),
        new RoadmapStage(11, "Memory finder and debugger in the emulator", 86),
        new RoadmapStage(12, "Mod blocks, code hooks and patch-file export", 94),
        new RoadmapStage(13, "Polish, example projects, icon, installer", 100),
    };

    public static int PercentDone => CompletedStages == 0 ? 0 : Stages[CompletedStages - 1].Percent;
}

