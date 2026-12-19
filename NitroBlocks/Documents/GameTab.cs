using System.IO;
using System.Windows;
using System.Windows.Media;
using NitroBlocks.Dialogs;
using NitroBlocks.Game;
using NitroBlocks.Services;
using NitroBlocks.Views;

namespace NitroBlocks.Documents;

/// <summary>The pinned "Code" tab: the game being made out of blocks.</summary>
public class GameTab : DocumentBase
{
    static readonly Brush Orange = Frozen(0xF2, 0x8C, 0x1E);
    static readonly Brush Red = Frozen(0xE0, 0x3A, 0x3A);
    const int UndoLimit = 100;

    readonly Stack<(GameProject Project, int Sprite)> _redo = new();
    readonly LinkedList<(GameProject Project, int Sprite)> _undo = new();
    (GameProject Project, int Sprite)? _before;
    BuildResult? _built;
    int _sprite; // 0 is the Stage

    public GameProject Project { get; private set; }
    /// <summary>Goes up with every change to the game.</summary>
    public int Version { get; private set; }
    /// <summary>Goes up when another game is opened.</summary>
    public int Loads { get; private set; }
    /// <summary>In the middle of a change, like dragging blocks.</summary>
    public bool IsChanging => _before != null;
    public GameView GameView { get; }
    /// <summary>Anything in the project, or the picked sprite, is different now.</summary>
    public event Action? Changed;
    /// <summary>Asks the window to open the generated code in a text tab.</summary>
    public event Action<string, string>? CodeRequested;
    /// <summary>The game in the emulator, for the budget page.</summary>
    public Func<Nds.Emu.NdsMachine?>? RunningGame;

    public GameTab() : this(SampleGames.Blank("My Game")) { }

    protected GameTab(GameProject p)
    {
        Project = p;
        Title = "Game";
        GameView = new GameView(this);
    }

    /// <summary>This isn't a game of its own, but blocks that change another game.</summary>
    public bool IsMod => Project.Mod != null;
    protected virtual string TabTitle => "Game";
    public virtual string Extension => GameProject.Extension;
    public virtual string FileFilter => GameProject.FileFilter;

    protected Window Owner => Window.GetWindow(GameView) ?? Application.Current.MainWindow;

    // ================================================================ the document

    public override bool IsPinned => true;
    public override bool CanSave => true;
    public override string IconGlyph => "";
    public override Brush IconBrush => IsModified ? Red : Orange;
    public override string ToolTip => FilePath ?? "Your game, made of blocks (not saved yet)";
    public override string SavePromptName => FilePath != null ? Path.GetFileName(FilePath) : Project.Title + " (your block game)";
    public override FrameworkElement View => GameView;
    public override string StatusType => $"Block game: {Project.Title}";
    public override string StatusSize => _built == null ? $"sprites : {Project.Sprites.Count - 1}" : $"game : {_built.Rom.Length / 1024:N0} KB    sprites : {Project.Sprites.Count - 1}";
    public override string StatusPosition => _built == null ? $"blocks : {Project.Sprites.Sum(s => s.AllBlocks().Count()):N0}"
        : $"costumes : {_built.CostumeBytes / 1024} of 128 KB    memory : {_built.MemoryBytes / 1048576.0:0.0} of 3 MB" + (_built.Uses3D ? $"    3D pictures : {_built.TextureBytes / 1024} of 128 KB" : "");

    public override void Save(string path)
    {
        GameView.FinishTyping();
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, Project.ToBytes());
        File.Move(tmp, path, true);
        FilePath = path;
        Title = TabTitle; // the Code tab keeps its name; the file name is in the tooltip
        IsModified = false;
        RaiseStatus();
    }

    /// <summary>Starts working on another game.</summary>
    public void Load(GameProject p, string? path)
    {
        p.AddBuiltInModels();
        Project = p;
        Loads++;
        Version++;
        _sprite = Math.Min(1, p.Sprites.Count - 1);
        _undo.Clear();
        _redo.Clear();
        _before = null;
        _built = null;
        FilePath = path;
        Title = TabTitle;
        IsModified = false;
        GameView.Tell(null);
        Raise();
    }

    public override void ZoomIn() => GameView.Canvas.Zoom *= 1.15;
    public override void ZoomOut() => GameView.Canvas.Zoom /= 1.15;
    public override void ZoomReset() => GameView.Canvas.Zoom = 1;
    public override void FocusEditor() => GameView.FocusCurrent();

    void Raise() { Changed?.Invoke(); RaiseStatus(); System.Windows.Input.CommandManager.InvalidateRequerySuggested(); }
    public void Tell(string? text) => GameView.Tell(text);

    // ================================================================ sprites

    public Sprite Sprite => Project.Sprites[_sprite];

    public void Select(Sprite s)
    {
        int i = Project.Sprites.IndexOf(s);
        if (i < 0 || i == _sprite) return;
        GameView.FinishTyping();
        _sprite = i;
        Raise();
    }

    /// <summary>The world the sprite strip shows; new sprites go there. Null: all of them.</summary>
    public string? NewSpritesWorld { get; set; }

    public void AddSprite(Sprite s)
    {
        Edit(() =>
        {
            s.Name = GameProject.FreshName(s.Name, Project.Sprites.Select(x => x.Name));
            if (NewSpritesWorld != null && Project.Worlds.Contains(NewSpritesWorld)) s.World = NewSpritesWorld;
            Project.Sprites.Add(s);
            _sprite = Project.Sprites.Count - 1;
        });
    }

    public void DeleteSprite(Sprite s)
    {
        if (s == Project.Stage) return;
        Edit(() =>
        {
            int i = Project.Sprites.IndexOf(s);
            Project.Sprites.Remove(s);
            if (_sprite >= i) _sprite = Math.Max(0, _sprite - 1);
            if (_sprite == 0 && Project.Sprites.Count > 1) _sprite = 1;
        });
    }

    public void DuplicateSprite(Sprite s)
    {
        var copy = s.Copy();
        copy.X += 16;
        AddSprite(copy);
    }

    public void RenameSprite(Sprite s, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name == s.Name) return;
        Edit(() =>
        {
            var old = s.Name;
            s.Name = GameProject.FreshName(name, Project.Sprites.Where(x => x != s).Select(x => x.Name).Concat(new[] { "edge", "stylus", "myself", "random position" }));
            Project.RenameInBlocks(old, s.Name, new[] { "sprite", "cloneof", "place", "target", "distance", "touching" });
            foreach (var w in Project.Watches) if (w.Sprite == old) w.Sprite = s.Name;
        });
    }

    // ================================================================ undo

    public bool CanUndo => _undo.Count > 0 && _before == null;
    public bool CanRedo => _redo.Count > 0 && _before == null;

    /// <summary>Remembers how things are now. Follow with <see cref="EndEdit"/> or <see cref="CancelEdit"/>.</summary>
    public void BeginEdit() => _before ??= (Project.Copy(), _sprite);

    public void EndEdit()
    {
        if (_before is { } b)
        {
            _undo.AddLast(b);
            if (_undo.Count > UndoLimit) _undo.RemoveFirst();
            _redo.Clear();
            _before = null;
        }
        Version++;
        IsModified = true;
        Raise();
    }

    public void CancelEdit()
    {
        if (_before is not { } b) return;
        _before = null;
        (Project, _sprite) = b;
        Raise();
    }

    public void Edit(Action change)
    {
        BeginEdit();
        change();
        EndEdit();
    }

    /// <summary>Like after an edit: there's something to save.</summary>
    internal void MarkChanged() { Version++; IsModified = true; RaiseStatus(); }

    public void Undo()
    {
        GameView.FinishTyping();
        if (!CanUndo) return;
        _redo.Push((Project, _sprite));
        (Project, _sprite) = _undo.Last!.Value;
        _undo.RemoveLast();
        Version++;
        IsModified = true;
        Raise();
    }

    public void Redo()
    {
        GameView.FinishTyping();
        if (!CanRedo) return;
        _undo.AddLast((Project, _sprite));
        (Project, _sprite) = _redo.Pop();
        Version++;
        IsModified = true;
        Raise();
    }

    // ================================================================ variables, lists, messages, custom blocks

    IEnumerable<string> VariableNames => Project.Variables.Concat(Project.Sprites.SelectMany(s => s.Variables)).Select(v => v.Name);

    public string? NewVariable()
    {
        var r = NewVariableDialog.Ask(Owner, Sprite == Project.Stage ? null : Sprite.Name);
        if (r is not { } v || v.Name.Trim().Length == 0) return null;
        var name = GameProject.FreshName(v.Name, VariableNames);
        Edit(() => (v.OnlyHere ? Sprite.Variables : Project.Variables).Add(new Variable { Name = name, Show = true }));
        return name;
    }

    public string? NewWorld()
    {
        var s = InputDialog.Ask(Owner, "New World", "Name of the world or level (like World 1-1, Castle or Menu):", GameProject.FreshName("World " + (Project.Worlds.Count + 1), Project.Worlds));
        if (string.IsNullOrWhiteSpace(s)) return null;
        var name = GameProject.FreshName(s.Trim(), Project.Worlds);
        Edit(() => Project.Worlds.Add(name));
        Tell(Project.Worlds.Count == 1
            ? $"Made \"{name}\". Sprites are in every world until you put them in one: pick a sprite, then its World box at the bottom. The first world in the list is where the game starts."
            : $"Made \"{name}\". Put sprites in it with the World box at the bottom, and go there with \"go to world\".");
        return name;
    }

    public void RenameWorld(string old)
    {
        var s = InputDialog.Ask(Owner, "Rename World", "New name:", old);
        if (string.IsNullOrWhiteSpace(s) || s.Trim() == old) return;
        var name = GameProject.FreshName(s.Trim(), Project.Worlds);
        Edit(() =>
        {
            Project.Worlds[Project.Worlds.IndexOf(old)] = name;
            foreach (var sp in Project.Sprites) if (sp.World == old) sp.World = name;
            Project.RenameInBlocks(old, name, new[] { "world" });
        });
    }

    /// <summary>Moves a world up or down the list. The first one is where the game starts.</summary>
    public void MoveWorld(string name, int by)
    {
        int i = Project.Worlds.IndexOf(name), j = i + by;
        if (i < 0 || j < 0 || j >= Project.Worlds.Count) return;
        Edit(() => { Project.Worlds.RemoveAt(i); Project.Worlds.Insert(j, name); });
    }

    public void DeleteWorld(string name, bool ask = true)
    {
        int sprites = Project.Sprites.Count(s => s.World == name);
        int uses = Project.Sprites.SelectMany(s => s.AllBlocks()).Count(b => Uses(b, "world", name));
        if (ask && sprites + uses > 0 && MessageBox.Show(Owner, $"\"{name}\" has {sprites} sprite(s), and {uses} block(s) use it. Delete the world anyway? Its sprites stay, and are in every world then.", "Delete World", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Edit(() =>
        {
            Project.Worlds.Remove(name);
            foreach (var sp in Project.Sprites) if (sp.World == name) sp.World = null;
        });
    }

    public string? NewList()
    {
        var s = InputDialog.Ask(Owner, "New List", "Name of the list (it holds up to 200 numbers):");
        if (string.IsNullOrWhiteSpace(s)) return null;
        var name = GameProject.FreshName(s, Project.Lists);
        Edit(() => Project.Lists.Add(name));
        return name;
    }

    public string? NewMessage()
    {
        var s = InputDialog.Ask(Owner, "New Message", "Name of the message:", GameProject.FreshName("message1", Project.Messages));
        if (string.IsNullOrWhiteSpace(s)) return null;
        var name = GameProject.FreshName(s, Project.Messages);
        Edit(() => Project.Messages.Add(name));
        return name;
    }

    public void RenameVariable(Variable v)
    {
        var s = InputDialog.Ask(Owner, "Rename Variable", "New name:", v.Name);
        if (string.IsNullOrWhiteSpace(s) || s.Trim() == v.Name) return;
        bool here = Sprite.Variables.Contains(v);
        var name = GameProject.FreshName(s, VariableNames);
        Edit(() =>
        {
            Project.RenameInBlocks(v.Name, name, new[] { "variable" }, "var", here ? Sprite : null);
            v.Name = name;
        });
    }

    public void DeleteVariable(Variable v)
    {
        int uses = Project.Sprites.SelectMany(s => s.AllBlocks()).Count(b => (b.Op == "var" && b.Name == v.Name) || Uses(b, "variable", v.Name));
        if (uses > 0 && MessageBox.Show(Owner, $"\"{v.Name}\" is used in {uses} block(s). Delete it anyway?", "Delete Variable", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Edit(() => { Project.Variables.Remove(v); Sprite.Variables.Remove(v); });
    }

    public void RenameList(string old)
    {
        var s = InputDialog.Ask(Owner, "Rename List", "New name:", old);
        if (string.IsNullOrWhiteSpace(s) || s.Trim() == old) return;
        var name = GameProject.FreshName(s, Project.Lists);
        Edit(() =>
        {
            Project.Lists[Project.Lists.IndexOf(old)] = name;
            Project.RenameInBlocks(old, name, new[] { "list" });
        });
    }

    public void DeleteList(string name)
    {
        int uses = Project.Sprites.SelectMany(s => s.AllBlocks()).Count(b => Uses(b, "list", name));
        if (uses > 0 && MessageBox.Show(Owner, $"\"{name}\" is used in {uses} block(s). Delete it anyway?", "Delete List", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Edit(() => Project.Lists.Remove(name));
    }

    static bool Uses(Block b, string menu, string name)
    {
        var slots = b.Def.Slots;
        for (int i = 0; i < slots.Count && i < b.Inputs.Count; i++)
            if (slots[i].Kind == SlotKind.Menu && slots[i].Menu == menu && b.Inputs[i].Value == name) return true;
        return false;
    }

    public void NewCustomBlock()
    {
        if (CustomBlockDialog.Ask(Owner, null, Sprite.Blocks.Select(b => b.Name)) is not { } c) return;
        Edit(() =>
        {
            Sprite.Blocks.Add(c);
            double y = Sprite.Scripts.Count == 0 ? 20 : Sprite.Scripts.Max(s => s.Y + BlockArt.Measure(BlockArt.LayoutStack(s.Blocks, 0, 0, Sprite)).Height) + 30;
            Sprite.Scripts.Add(new Script { X = 20, Y = y, Blocks = { Block.Create("define", c.Name) } });
        });
    }

    public void EditCustomBlock(Sprite sprite, string name)
    {
        int at = sprite.Blocks.FindIndex(b => b.Name == name);
        if (at < 0) return;
        var old = sprite.Blocks[at];
        if (CustomBlockDialog.Ask(Owner, old, sprite.Blocks.Where(b => b != old).Select(b => b.Name)) is not { } c) return;
        Edit(() =>
        {
            foreach (var b in sprite.AllBlocks().ToList())
            {
                if (b.Op is not ("call" or "define") || b.Name != old.Name) continue;
                b.Name = c.Name;
                if (b.Op == "define") continue;
                // Keep what was typed for inputs that still exist.
                b.Inputs = c.Inputs.Select((x, i) =>
                {
                    int was = old.Inputs.FindIndex(o => o.Name == x.Name && o.IsBool == x.IsBool);
                    if (was < 0 && i < old.Inputs.Count && old.Inputs[i].IsBool == x.IsBool && c.Inputs.Count == old.Inputs.Count) was = i;
                    return was >= 0 && was < b.Inputs.Count ? b.Inputs[was] : new BlockInput();
                }).ToList();
            }
            // Inputs that were only renamed keep working inside the definition.
            if (c.Inputs.Count == old.Inputs.Count)
                foreach (var d in sprite.Scripts.Where(s => s.Blocks[0].Op == "define" && s.Blocks[0].Name == c.Name).SelectMany(s => s.Blocks).SelectMany(b => b.Everything()))
                    if (d.Op is "arg" or "argbool" && old.Inputs.FindIndex(i => i.Name == d.Name) is >= 0 and var k) d.Name = c.Inputs[k].Name;
            sprite.Blocks[at] = c;
        });
    }

    /// <summary>Removes a custom block, its definition hat and every use of it. Call between BeginEdit and EndEdit.</summary>
    public void RemoveCustomBlock(Sprite sprite, string name)
    {
        sprite.Blocks.RemoveAll(b => b.Name == name);
        foreach (var s in sprite.Scripts.ToList())
        {
            Project.Repair(sprite, s.Blocks);
            if (s.Blocks.Count == 0) sprite.Scripts.Remove(s);
        }
    }

    // ================================================================ building

    /// <summary>The last build since the game was changed, or null.</summary>
    public BuildResult? LastBuild => _built;

    /// <summary>Makes the .nds. Shows what's wrong and returns null if it can't.</summary>
    public BuildResult? Build()
    {
        GameView.FinishTyping();
        try
        {
            _built = GameBuilder.Build(Project);
            Tell(_built.Warnings.Count == 0 ? null : string.Join("\n", _built.Warnings.Take(6)) + (_built.Warnings.Count > 6 ? $"\n…and {_built.Warnings.Count - 6} more" : ""));
            RaiseStatus();
            GameView.ShowMeter();
            return _built;
        }
        catch (Exception ex)
        {
            MessageBox.Show(Owner, ex is BuildError ? ex.Message : "Something went wrong while building the game.\n\n" + ex.Message, "Couldn't build the game", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }

    protected void ShowText(string title, string code) => CodeRequested?.Invoke(title, code);

    public virtual void ShowCode()
    {
        GameView.FinishTyping();
        ShowText(Project.Title + " (code)", new BlockCompiler(Project).Compile());
    }
}
