// Writes NitroBlocksStudio.msi, with the installer library that's part of Windows. build.ps1 compiles this with the C# compiler
// that's part of Windows too, so it only uses C# 5. Nothing else is needed.
//   MakeMsi <app.exe> <app.ico> <out.msi> [test]      "test" makes one with other names, that doesn't touch the real NitroBlocks
// It installs for the current user only, so nobody needs administrator rights.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

static class MakeMsi
{
    // ================================================================ the Windows Installer library

    const string Dll = "msi.dll";
    [DllImport(Dll, CharSet = CharSet.Unicode)] static extern int MsiOpenDatabase(string path, IntPtr how, out IntPtr db);
    [DllImport(Dll, CharSet = CharSet.Unicode)] static extern int MsiDatabaseOpenView(IntPtr db, string sql, out IntPtr view);
    [DllImport(Dll)] static extern int MsiViewExecute(IntPtr view, IntPtr record);
    [DllImport(Dll)] static extern int MsiDatabaseCommit(IntPtr db);
    [DllImport(Dll)] static extern int MsiCloseHandle(IntPtr h);
    [DllImport(Dll)] static extern IntPtr MsiCreateRecord(int n);
    [DllImport(Dll, CharSet = CharSet.Unicode)] static extern int MsiRecordSetString(IntPtr r, int i, string s);
    [DllImport(Dll)] static extern int MsiRecordSetInteger(IntPtr r, int i, int v);
    [DllImport(Dll, CharSet = CharSet.Unicode)] static extern int MsiRecordSetStream(IntPtr r, int i, string path);
    [DllImport(Dll, CharSet = CharSet.Unicode)] static extern int MsiGetSummaryInformation(IntPtr db, string path, int updates, out IntPtr info);
    [DllImport(Dll, CharSet = CharSet.Unicode)] static extern int MsiSummaryInfoSetProperty(IntPtr info, int id, int type, int v, IntPtr time, string s);
    [DllImport(Dll)] static extern int MsiSummaryInfoPersist(IntPtr info);
    [DllImport(Dll, CharSet = CharSet.Unicode)] static extern IntPtr MsiGetLastErrorRecord();
    [DllImport(Dll, CharSet = CharSet.Unicode)] static extern int MsiFormatRecord(IntPtr install, IntPtr r, StringBuilder s, ref int n);

    static IntPtr _db;

    static void Ok(int result, string what)
    {
        if (result == 0) return;
        var s = new StringBuilder(1000);
        int n = s.Capacity;
        var r = MsiGetLastErrorRecord();
        if (r != IntPtr.Zero) MsiFormatRecord(IntPtr.Zero, r, s, ref n);
        throw new InvalidOperationException("Error " + result + " at: " + what + "\n" + s);
    }

    /// <summary>A file's content, to put in a table.</summary>
    sealed class Content { public string Path; public Content(string path) { Path = path; } }

    static void Sql(string sql, params object[] values)
    {
        IntPtr view, record = IntPtr.Zero;
        Ok(MsiDatabaseOpenView(_db, sql, out view), sql);
        if (values.Length > 0)
        {
            record = MsiCreateRecord(values.Length);
            for (int i = 0; i < values.Length; i++)
            {
                var v = values[i];
                if (v == null) continue;
                if (v is int) Ok(MsiRecordSetInteger(record, i + 1, (int)v), sql);
                else if (v is Content) Ok(MsiRecordSetStream(record, i + 1, ((Content)v).Path), sql);
                else Ok(MsiRecordSetString(record, i + 1, (string)v), sql);
            }
        }
        Ok(MsiViewExecute(view, record), sql + " " + string.Join(", ", Array.ConvertAll(values, delegate(object o) { return o == null ? "-" : o.ToString(); })));
        if (record != IntPtr.Zero) MsiCloseHandle(record);
        MsiCloseHandle(view);
    }

    static readonly Dictionary<string, string> _columns = new Dictionary<string, string>();

    /// <summary>Makes a table. Columns: "Name type" with s = text, l = text people read, i = number, j = big number, v = a file; "!" = part of the key, "?" = may be empty.</summary>
    static void Table(string name, params string[] columns)
    {
        var make = new List<string>(); var names = new List<string>(); var keys = new List<string>();
        foreach (var c in columns)
        {
            var p = c.Split(' ');
            char kind = p[1][0];
            var size = p[1].Trim('!', '?').Substring(1);
            var type = kind == 'i' ? "SHORT" : kind == 'j' ? "LONG" : kind == 'v' ? "OBJECT" : size == "0" ? "LONGCHAR" : "CHAR(" + size + ")";
            make.Add("`" + p[0] + "` " + type + (p[1].Contains("?") ? "" : " NOT NULL") + (kind == 'l' ? " LOCALIZABLE" : ""));
            names.Add("`" + p[0] + "`");
            if (p[1].Contains("!")) keys.Add("`" + p[0] + "`");
        }
        Sql("CREATE TABLE `" + name + "` (" + string.Join(", ", make) + " PRIMARY KEY " + string.Join(", ", keys) + ")");
        var marks = new string[columns.Length];
        for (int i = 0; i < marks.Length; i++) marks[i] = "?";
        _columns[name] = "INSERT INTO `" + name + "` (" + string.Join(", ", names) + ") VALUES (" + string.Join(", ", marks) + ")";
    }

    static void Row(string table, params object[] values) { Sql(_columns[table], values); }

    // ================================================================ what's installed

    static string _app, _publisher = "NitroBlocks community", _exe = "NitroBlocksStudio.exe", _about = "Make and change Nintendo DS games";

    static int Main(string[] args)
    {
        try { Make(Path.GetFullPath(args[0]), Path.GetFullPath(args[1]), Path.GetFullPath(args[2]), args.Length > 3 && args[3] == "test"); return 0; }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.Message);
            if (_db != IntPtr.Zero) MsiCloseHandle(_db);
            if (args.Length > 2) File.Delete(args[2]); // not a half one
            return 1;
        }
    }

    static void Make(string exe, string icon, string msi, bool test)
    {
        _app = test ? "NitroBlocks Test" : "NitroBlocks Studio";
        var info = FileVersionInfo.GetVersionInfo(exe);
        var full = info.FileMajorPart + "." + info.FileMinorPart + "." + info.FileBuildPart + "." + info.FilePrivatePart;
        var version = info.FileMajorPart + "." + info.FileMinorPart + "." + info.FileBuildPart;
        // This one stays the same forever: it's how Windows knows that a new version belongs to an old one.
        var family = test ? "{0C0B4B0E-6C1B-4F0C-9C39-6E1B7E0B7E57}" : "{6A3B5D0E-93C1-4B1C-8F57-2D1E0C7A4B11}";
        string own = @"Software\" + _app, oldKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + (test ? "NitroBlocksTest" : "NitroBlocksStudio");
        var types = test ? new[] { new[] { ".nbgametest", "NitroBlocksTest.Game", "NitroBlocks game" }, new[] { ".nbmodtest", "NitroBlocksTest.Mod", "NitroBlocks mod" } }
            : new[] { new[] { ".nbgame", "NitroBlocks.Game", "NitroBlocks game" }, new[] { ".nbmod", "NitroBlocks.Mod", "NitroBlocks mod" } };

        var temp = Path.Combine(Path.GetTempPath(), "nb_msi_" + Process.GetCurrentProcess().Id);
        Directory.CreateDirectory(temp);
        try
        {
            if (File.Exists(msi)) File.Delete(msi);
            Ok(MsiOpenDatabase(msi, (IntPtr)4, out _db), "making " + msi); // 4: a new file, written when it's finished
            Sql("SELECT * FROM `_Tables`");

            Table("Property", "Property s72!", "Value l0");
            Action<string, string> set = delegate(string k, string v) { Row("Property", k, v); };
            set("ProductName", _app);
            set("ProductCode", Guid.NewGuid().ToString("B").ToUpperInvariant());
            set("ProductVersion", version);
            set("ProductLanguage", "1033");
            set("Manufacturer", _publisher);
            set("UpgradeCode", family);
            set("ARPPRODUCTICON", "app.ico");
            set("ARPCOMMENTS", _about);
            set("ARPNOMODIFY", "1");
            set("DESKTOPLINK", "1");
            set("OPENFILES", "1");
            set("REINSTALLMODE", "amus"); // a newer build may have the same version number, and goes over the old one
            set("MSIRESTARTMANAGERCONTROL", "Disable"); // ask to close NitroBlocks instead of closing it: there may be unsaved work in it
            set("SecureCustomProperties", "INSTALLDIR;OLDDIR;OLDVERSION;NEWERVERSION;DESKTOPLINK;OPENFILES");
            set("DefaultUIFont", "Normal");
            set("ErrorDialog", "ErrorDlg");

            // ---- folders
            Table("Directory", "Directory s72!", "Directory_Parent s72?", "DefaultDir l255");
            Row("Directory", "TARGETDIR", null, "SourceDir");
            Row("Directory", "LocalAppDataFolder", "TARGETDIR", ".");
            Row("Directory", "ProgramsDir", "LocalAppDataFolder", "Programs");
            Row("Directory", "INSTALLDIR", "ProgramsDir", "NITROB~1|" + _app);
            Row("Directory", "ProgramMenuFolder", "TARGETDIR", ".");
            Row("Directory", "DesktopFolder", "TARGETDIR", ".");

            // ---- parts
            Table("Feature", "Feature s38!", "Feature_Parent s38?", "Title l64?", "Description l255?", "Display i?", "Level i", "Directory_ s72?", "Attributes i");
            Row("Feature", "Main", null, _app, _about, 1, 1, "INSTALLDIR", 8);
            Table("Component", "Component s72!", "ComponentId s38?", "Directory_ s72", "Attributes i", "Condition s255?", "KeyPath s72?");
            Table("FeatureComponents", "Feature_ s38!", "Component_ s72!");
            Table("Registry", "Registry s72!", "Root i", "Key l255", "Name l255?", "Value l0?", "Component_ s72");
            int part = 0;
            // Each part is remembered by a value under the app's own key, as Windows wants for things in a user's folders.
            Action<string, string, string> component = delegate(string name, string folder, string condition)
            {
                var id = family.Substring(0, 35) + (0x10 + part++).ToString("X2") + "}";
                Row("Component", name, id, folder, 4 + 256, condition, "Reg" + name);
                Row("FeatureComponents", "Main", name);
                Row("Registry", "Reg" + name, 1, own, name, name == "App" ? "[INSTALLDIR]" : "1", name);
            };
            component("App", "INSTALLDIR", null);
            component("Menu", "ProgramMenuFolder", null);
            component("Desktop", "DesktopFolder", "DESKTOPLINK");
            component("Files", "INSTALLDIR", "OPENFILES");
            component("OldSetup", "INSTALLDIR", "OLDDIR");

            Table("File", "File s72!", "Component_ s72", "FileName l255", "FileSize j", "Version s72?", "Language s20?", "Attributes i?", "Sequence j");
            Row("File", "AppExe", "App", "NITROB~1.EXE|" + _exe, (int)new FileInfo(exe).Length, full, "0", 512, 1);
            Table("Media", "DiskId i!", "LastSequence j", "DiskPrompt l64?", "Cabinet s255?", "VolumeLabel s32?", "Source s72?");
            Row("Media", 1, 1, null, "#app.cab", null, null);
            Sql("INSERT INTO `_Streams` (`Name`, `Data`) VALUES (?, ?)", "app.cab", new Content(Cabinet(exe, temp)));

            Table("Icon", "Name s72!", "Data v");
            Row("Icon", "app.ico", new Content(icon));
            Table("Shortcut", "Shortcut s72!", "Directory_ s72", "Name l128", "Component_ s72", "Target s72", "Arguments s255?", "Description l255?", "Hotkey i?", "Icon_ s72?", "IconIndex i?", "ShowCmd i?", "WkDir s72?");
            Row("Shortcut", "MenuLink", "ProgramMenuFolder", "NITROB~1|" + _app, "Menu", "[#AppExe]", null, _about, null, null, null, 1, "INSTALLDIR");
            Row("Shortcut", "DesktopLink", "DesktopFolder", "NITROB~1|" + _app, "Desktop", "[#AppExe]", null, _about, null, null, null, 1, "INSTALLDIR");
            foreach (var t in types)
            {
                var key = "Type" + t[1].Split('.')[1];
                Row("Registry", key + "1", 1, @"Software\Classes\" + t[0], null, t[1], "Files");
                Row("Registry", key + "2", 1, @"Software\Classes\" + t[1], null, t[2], "Files");
                Row("Registry", key + "3", 1, @"Software\Classes\" + t[1] + @"\DefaultIcon", null, "\"[#AppExe]\",0", "Files");
                Row("Registry", key + "4", 1, @"Software\Classes\" + t[1] + @"\shell\open\command", null, "\"[#AppExe]\" \"%1\"", "Files");
            }

            // ---- versions from before: from an .msi, and from the Setup.exe there was until December 2026
            Table("Upgrade", "UpgradeCode s38!", "VersionMin s20?!", "VersionMax s20?!", "Language s255?!", "Attributes j!", "Remove s255?", "ActionProperty s72");
            Row("Upgrade", family, "0.0.0", version, null, 256 + 512, null, "OLDVERSION");
            Row("Upgrade", family, version, null, null, 2, null, "NEWERVERSION");
            Table("Signature", "Signature s72!", "FileName s255", "MinVersion s20?", "MaxVersion s20?", "MinSize j?", "MaxSize j?", "MinDate j?", "MaxDate j?", "Languages s255?");
            Table("RegLocator", "Signature_ s72!", "Root i", "Key s255", "Name s255?", "Type i?");
            Row("RegLocator", "OldFolder", 1, oldKey, "InstallLocation", 2);
            Row("RegLocator", "OwnFolder", 1, own, "App", 2);
            Table("AppSearch", "Property s72!", "Signature_ s72!");
            Row("AppSearch", "OLDDIR", "OldFolder");
            Row("AppSearch", "INSTALLDIR", "OldFolder");
            Row("AppSearch", "INSTALLDIR", "OwnFolder");
            Table("RemoveFile", "FileKey s72!", "Component_ s72", "FileName l255?", "DirProperty s72", "InstallMode i");
            Row("RemoveFile", "OldApp", "OldSetup", "NITROB~1.EXE|" + _exe, "OLDDIR", 1);
            Row("RemoveFile", "OldUninstall", "OldSetup", "UNINST~1.EXE|Uninstall.exe", "OLDDIR", 1);
            Row("RemoveFile", "OldEmpty", "OldSetup", null, "OLDDIR", 1);
            Table("RemoveRegistry", "RemoveRegistry s72!", "Root i", "Key l255", "Name l255?", "Component_ s72");
            Row("RemoveRegistry", "OldEntry", 1, oldKey, "-", "OldSetup");

            Table("LaunchCondition", "Condition s255!", "Description l255");
            Row("LaunchCondition", "Installed OR VersionNT64", "NitroBlocks Studio needs a 64-bit Windows 10 or 11.");
            Table("CustomAction", "Action s72!", "Type i", "Source s72?", "Target s255?");
            Row("CustomAction", "Newer", 19, null, "A newer version of " + _app + " is installed already. Remove it first if you want this one.");
            Row("CustomAction", "Location", 51, "ARPINSTALLLOCATION", "[INSTALLDIR]");
            Row("CustomAction", "Start", 34 + 64, "INSTALLDIR", "\"[WindowsFolder]explorer.exe\" \"[INSTALLDIR]" + _exe + "\""); // Explorer starts it and ends right away, so this can wait for that

            // ---- what happens, in this order
            Steps("InstallExecuteSequence", "AppSearch 50", "LaunchConditions 100", "FindRelatedProducts 200", "Newer 210 NEWERVERSION AND NOT Installed", "ValidateProductID 700", "CostInitialize 800", "FileCost 900", "CostFinalize 1000",
                "Location 1010 NOT Installed", "InstallValidate 1400", "InstallInitialize 1500", "RemoveExistingProducts 1525", "ProcessComponents 1600", "UnpublishFeatures 1800", "RemoveRegistryValues 2600", "RemoveShortcuts 3200",
                "RemoveFiles 3500", "RemoveFolders 3600", "CreateFolders 3700", "InstallFiles 4000", "CreateShortcuts 4500", "WriteRegistryValues 5000", "RegisterUser 6000", "RegisterProduct 6100", "PublishFeatures 6300", "PublishProduct 6400", "InstallFinalize 6600");
            Steps("InstallUISequence", "FailedDlg -3", "StoppedDlg -2", "DoneDlg -1", "AppSearch 50", "LaunchConditions 100", "FindRelatedProducts 200", "Newer 210 NEWERVERSION AND NOT Installed", "ValidateProductID 700", "CostInitialize 800",
                "FileCost 900", "CostFinalize 1000", "InstallDlg 1230 NOT Installed", "ChangeDlg 1250 Installed", "ProgressDlg 1280", "ExecuteAction 1300");
            Steps("AdminExecuteSequence", "CostInitialize 800", "FileCost 900", "CostFinalize 1000", "InstallValidate 1400", "InstallInitialize 1500", "InstallAdminPackage 3900", "InstallFiles 4000", "InstallFinalize 6600");
            Steps("AdminUISequence", "CostInitialize 800", "FileCost 900", "CostFinalize 1000", "ExecuteAction 1300");
            Table("CreateFolder", "Directory_ s72!", "Component_ s72!");

            Windows(icon, temp, version);

            IntPtr sum;
            Ok(MsiGetSummaryInformation(_db, null, 12, out sum), "about this file");
            Action<int, string> say = delegate(int id, string s) { Ok(MsiSummaryInfoSetProperty(sum, id, 30, 0, IntPtr.Zero, s), "about this file"); };
            Ok(MsiSummaryInfoSetProperty(sum, 1, 2, 1252, IntPtr.Zero, null), "about this file");
            say(2, "Installation Database"); say(3, _app + " " + version); say(4, _publisher); say(5, "Installer"); say(6, _about);
            say(7, "x64;1033"); say(9, Guid.NewGuid().ToString("B").ToUpperInvariant()); say(18, "NitroBlocks");
            Ok(MsiSummaryInfoSetProperty(sum, 14, 3, 500, IntPtr.Zero, null), "about this file"); // needs Windows Installer 5
            Ok(MsiSummaryInfoSetProperty(sum, 15, 3, 2 + 8, IntPtr.Zero, null), "about this file"); // compressed, and never asks for administrator rights
            Ok(MsiSummaryInfoSetProperty(sum, 19, 3, 2, IntPtr.Zero, null), "about this file");
            Ok(MsiSummaryInfoPersist(sum), "about this file");
            MsiCloseHandle(sum);
            Ok(MsiDatabaseCommit(_db), "saving " + msi);
            MsiCloseHandle(_db);
        }
        finally { Directory.Delete(temp, true); }
    }

    static void Steps(string table, params string[] steps)
    {
        Table(table, "Action s72!", "Condition s255?", "Sequence i?");
        foreach (var s in steps)
        {
            var p = s.Split(new[] { ' ' }, 3);
            Row(table, p[0], p.Length > 2 ? p[2] : null, int.Parse(p[1]));
        }
    }

    static string Cabinet(string exe, string temp)
    {
        var list = Path.Combine(temp, "cab.ddf");
        File.WriteAllLines(list, new[]
        {
            ".OPTION EXPLICIT", ".Set Cabinet=on", ".Set Compress=on", ".Set CompressionType=MSZIP", ".Set MaxDiskSize=0", ".Set CabinetNameTemplate=app.cab", ".Set UniqueFiles=off",
            ".Set DiskDirectoryTemplate=\"" + temp + "\"", ".Set RptFileName=\"" + Path.Combine(temp, "cab.rpt") + "\"", ".Set InfFileName=\"" + Path.Combine(temp, "cab.inf") + "\"", "\"" + exe + "\" AppExe",
        }, Encoding.Default);
        var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "makecab.exe"), "/F \"" + list + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
        var said = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException("makecab: " + said);
        return Path.Combine(temp, "app.cab");
    }

    // ================================================================ its windows

    const int W = 370, H = 234;

    static void Dialog(string name, int w, int h, int attributes, string first, string ok, string cancel) { Row("Dialog", name, 50, 50, w, h, attributes, "[ProductName] Setup", first, ok, cancel); }
    static void Control(string dialog, string name, string type, int x, int y, int w, int h, int attributes, string property, string text, string next) { Row("Control", dialog, name, type, x, y, w, h, attributes, property, text, next, null); }
    static void Text(string dialog, string name, int x, int y, int w, int h, string text) { Control(dialog, name, "Text", x, y, w, h, 3 + 0x10000, null, text, null); }
    static void Click(string dialog, string button, string what, string with, string when, int order) { Row("ControlEvent", dialog, button, what, with, when ?? "1", order); }

    /// <summary>A window with the red bar on top, and up to two buttons at the bottom.</summary>
    static void Page(string name, int attributes, string title, string says, string ok, string cancel, string first)
    {
        Dialog(name, W, H, attributes, first ?? (ok != null ? "Ok" : "Cancel"), ok != null ? "Ok" : "Cancel", cancel != null ? "Cancel" : "Ok");
        Control(name, "Bar", "Bitmap", 0, 0, W, 58, 1, null, "bar", null);
        Text(name, "Title", 62, 10, 290, 20, "{\\Title}" + title);
        Text(name, "Says", 62, 33, 290, 14, "{\\White}" + says);
    }

    /// <summary>The biggest picture in an icon file. They're PNG pictures, which Icon can't read.</summary>
    static Bitmap Biggest(string icon)
    {
        var d = File.ReadAllBytes(icon);
        int size = 0, at = 0;
        for (int i = 0; i < BitConverter.ToUInt16(d, 4); i++)
            if (BitConverter.ToInt32(d, 14 + i * 16) > size) { size = BitConverter.ToInt32(d, 14 + i * 16); at = BitConverter.ToInt32(d, 18 + i * 16); }
        return new Bitmap(new MemoryStream(d, at, size));
    }

    static void Windows(string icon, string temp, string version)
    {
        Table("Dialog", "Dialog s72!", "HCentering i", "VCentering i", "Width i", "Height i", "Attributes j?", "Title l128?", "Control_First s50", "Control_Default s50?", "Control_Cancel s50?");
        Table("Control", "Dialog_ s72!", "Control s50!", "Type s20", "X i", "Y i", "Width i", "Height i", "Attributes j?", "Property s50?", "Text l0?", "Control_Next s50?", "Help l50?");
        Table("ControlEvent", "Dialog_ s72!", "Control_ s50!", "Event s50!", "Argument s255!", "Condition s255?!", "Ordering i?");
        Table("ControlCondition", "Dialog_ s72!", "Control_ s50!", "Action s50!", "Condition s255!");
        Table("EventMapping", "Dialog_ s72!", "Control_ s50!", "Event s50!", "Attribute s50");
        Table("CheckBox", "Property s72!", "Value s64?");
        Table("ListBox", "Property s72!", "Order i!", "Value s64", "Text l64?");
        Table("TextStyle", "TextStyle s72!", "FaceName s32", "Size i", "Color j?", "StyleBits i?");
        Table("Binary", "Name s72!", "Data v");
        Table("UIText", "Key s72!", "Text l255?");
        Table("ActionText", "Action s72!", "Description l0?", "Template l0?");
        Table("Error", "Error i!", "Message l0?");
        Row("TextStyle", "Normal", "Segoe UI", 9, null, 0);
        Row("TextStyle", "White", "Segoe UI", 9, 0xFFFFFF, 0);
        Row("TextStyle", "Title", "Segoe UI", 15, 0xFFFFFF, 1);
        Row("CheckBox", "DESKTOPLINK", "1");
        Row("CheckBox", "OPENFILES", "1");
        var bar = Path.Combine(temp, "bar.bmp");
        using (var b = new Bitmap(W * 4 / 3, 58 * 4 / 3, PixelFormat.Format24bppRgb))
        {
            using (var g = Graphics.FromImage(b))
            using (var picture = Biggest(icon))
            {
                g.Clear(Color.FromArgb(0xFF, 0x4C, 0x4C));
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(picture, 20, 14, 48, 48);
            }
            b.Save(bar, ImageFormat.Bmp);
        }
        Row("Binary", "bar", new Content(bar));

        const int Button = 3;
        int low = H - 27, right = W - 18;

        // ---- everything on one page
        Page("InstallDlg", 39, "[ProductName]", "Version " + version + ". Make and change Nintendo DS games with blocks.", "&Install", "Cancel", "Ok");
        Text("InstallDlg", "Where", 18, 74, 330, 12, "Install it in this folder:");
        Control("InstallDlg", "Folder", "PathEdit", 18, 88, 262, 16, 3, "INSTALLDIR", null, "Browse");
        Control("InstallDlg", "Browse", "PushButton", 286, 87, 66, 18, Button, null, "&Browse...", "Desktop");
        Control("InstallDlg", "Desktop", "CheckBox", 18, 118, 330, 14, 3, "DESKTOPLINK", "Put a shortcut on the &desktop", "Files");
        Control("InstallDlg", "Files", "CheckBox", 18, 136, 330, 14, 3, "OPENFILES", "&Open NitroBlocks games and mods by double-clicking them", "Ok");
        Control("InstallDlg", "Ok", "PushButton", right - 134, low, 64, 19, Button, null, "&Install", "Cancel");
        Control("InstallDlg", "Cancel", "PushButton", right - 64, low, 64, 19, Button, null, "Cancel", "Folder");
        Click("InstallDlg", "Browse", "SpawnDialog", "BrowseDlg", null, 1);
        Click("InstallDlg", "Ok", "SetTargetPath", "INSTALLDIR", null, 1);
        Click("InstallDlg", "Ok", "SpawnWaitDialog", "WaitDlg", "CostingComplete = 1", 2);
        Click("InstallDlg", "Ok", "EndDialog", "Return", "OutOfDiskSpace <> 1", 3);
        Click("InstallDlg", "Ok", "SpawnDialog", "FullDlg", "OutOfDiskSpace = 1", 4);
        Click("InstallDlg", "Cancel", "EndDialog", "Exit", null, 1);

        Dialog("BrowseDlg", 300, 214, 3, "Folders", "Ok", "Cancel");
        Control("BrowseDlg", "Drive", "DirectoryCombo", 12, 12, 226, 80, 3 + 0x80000 + 0x20000 + 0x40000, "INSTALLDIR", null, "Up");
        Control("BrowseDlg", "Up", "PushButton", 244, 11, 44, 17, Button, null, "&Up", "Folders");
        Control("BrowseDlg", "Folders", "DirectoryList", 12, 34, 276, 116, 7, "INSTALLDIR", null, "Path");
        Control("BrowseDlg", "Path", "PathEdit", 12, 156, 276, 16, 3, "INSTALLDIR", null, "New");
        Control("BrowseDlg", "New", "PushButton", 12, 186, 70, 19, Button, null, "&New folder", "Ok");
        Control("BrowseDlg", "Ok", "PushButton", 154, 186, 64, 19, Button, null, "OK", "Cancel");
        Control("BrowseDlg", "Cancel", "PushButton", 224, 186, 64, 19, Button, null, "Cancel", "Drive");
        Click("BrowseDlg", "Up", "DirectoryListUp", "0", null, 1);
        Click("BrowseDlg", "New", "DirectoryListNew", "0", null, 1);
        Click("BrowseDlg", "Ok", "SetTargetPath", "INSTALLDIR", null, 1);
        Click("BrowseDlg", "Ok", "EndDialog", "Return", null, 2);
        Click("BrowseDlg", "Cancel", "Reset", "0", null, 1);
        Click("BrowseDlg", "Cancel", "EndDialog", "Return", null, 2);

        Dialog("WaitDlg", 220, 60, 3, "Cancel", "Cancel", "Cancel");
        Text("WaitDlg", "Says", 12, 12, 196, 14, "Looking how much room there is...");
        Control("WaitDlg", "Cancel", "PushButton", 78, 34, 64, 19, Button, null, "Cancel", null);
        Click("WaitDlg", "Cancel", "EndDialog", "Exit", null, 1);
        Dialog("FullDlg", 240, 72, 3, "Ok", "Ok", "Ok");
        Text("FullDlg", "Says", 12, 12, 216, 26, "There isn't enough room on this drive. Pick another folder, or free up some space.");
        Control("FullDlg", "Ok", "PushButton", 88, 46, 64, 19, Button, null, "OK", null);
        Click("FullDlg", "Ok", "EndDialog", "Return", null, 1);

        // ---- while it works
        Page("ProgressDlg", 5, "[ProductName]", "One moment...", null, "Cancel", "Cancel");
        Text("ProgressDlg", "Doing", 18, 82, 334, 14, "Working...");
        Control("ProgressDlg", "Progress", "ProgressBar", 18, 102, 334, 10, 1 + 0x10000, null, null, null);
        Control("ProgressDlg", "Cancel", "PushButton", right - 64, low, 64, 19, Button, null, "Cancel", null);
        Click("ProgressDlg", "Cancel", "SpawnDialog", "SureDlg", null, 1);
        Row("EventMapping", "ProgressDlg", "Progress", "SetProgress", "Progress");
        Row("EventMapping", "ProgressDlg", "Doing", "ActionText", "Text");
        Row("ActionText", "InstallValidate", "Getting ready...", null);
        Row("ActionText", "InstallFiles", "Copying NitroBlocks...", null);
        Row("ActionText", "CreateShortcuts", "Making shortcuts...", null);
        Row("ActionText", "RemoveFiles", "Removing old files...", null);
        Row("ActionText", "RemoveExistingProducts", "Removing the version from before...", null);
        Row("ActionText", "Rollback", "Putting everything back...", null);
        Dialog("SureDlg", 220, 66, 3, "No", "No", "No");
        Text("SureDlg", "Says", 12, 12, 196, 14, "Stop now? Everything goes back to how it was.");
        Control("SureDlg", "Yes", "PushButton", 42, 38, 64, 19, Button, null, "&Stop", "No");
        Control("SureDlg", "No", "PushButton", 114, 38, 64, 19, Button, null, "&Go on", "Yes");
        Click("SureDlg", "Yes", "EndDialog", "Exit", null, 1);
        Click("SureDlg", "No", "EndDialog", "Return", null, 1);

        // ---- the end
        Page("DoneDlg", 7, "[ProductName]", "Done!", "Ok", null, "Ok");
        Text("DoneDlg", "Added", 18, 78, 334, 30, "NitroBlocks is ready. You can find it in the Start menu.");
        Text("DoneDlg", "Gone", 18, 78, 334, 30, "NitroBlocks was removed. Your games, mods and settings are still there.");
        Control("DoneDlg", "Start", "PushButton", right - 134, low, 64, 19, Button, null, "&Start it", "Ok");
        Control("DoneDlg", "Ok", "PushButton", right - 64, low, 64, 19, Button, null, "&Close", "Start");
        Row("ControlCondition", "DoneDlg", "Added", "Hide", "GONE");
        Row("ControlCondition", "DoneDlg", "Start", "Hide", "GONE");
        Row("ControlCondition", "DoneDlg", "Gone", "Hide", "NOT GONE");
        Click("DoneDlg", "Start", "DoAction", "Start", null, 1);
        Click("DoneDlg", "Start", "EndDialog", "Return", null, 2);
        Click("DoneDlg", "Ok", "EndDialog", "Return", null, 1);
        foreach (var p in new[] { new[] { "StoppedDlg", "Stopped", "Nothing was changed. You can open this file again whenever you like." }, new[] { "FailedDlg", "That didn't work", "Something went wrong, so everything was put back to how it was. Restart your computer and try it again, or pick another folder." } })
        {
            Page(p[0], 7, "[ProductName]", p[1], "Ok", null, "Ok");
            Text(p[0], "Why", 18, 78, 334, 40, p[2]);
            Control(p[0], "Ok", "PushButton", right - 64, low, 64, 19, Button, null, "&Close", null);
            Click(p[0], "Ok", "EndDialog", "Exit", null, 1);
        }

        // ---- opening the same file again
        Page("ChangeDlg", 7, "[ProductName]", "It's installed already.", "Ok", "Cancel", "Cancel");
        Text("ChangeDlg", "What", 18, 78, 334, 30, "Repair puts missing files and shortcuts back. Remove takes NitroBlocks off this computer; your games, mods and settings stay.");
        Control("ChangeDlg", "Remove", "PushButton", right - 204, low, 64, 19, Button, null, "Re&move", "Ok");
        Control("ChangeDlg", "Ok", "PushButton", right - 134, low, 64, 19, Button, null, "&Repair", "Cancel");
        Control("ChangeDlg", "Cancel", "PushButton", right - 64, low, 64, 19, Button, null, "Close", "Remove");
        Click("ChangeDlg", "Remove", "Remove", "ALL", null, 1);
        Click("ChangeDlg", "Remove", "[GONE]", "1", null, 2); // for the last window
        Click("ChangeDlg", "Remove", "EndDialog", "Return", null, 3);
        Click("ChangeDlg", "Ok", "ReinstallMode", "amus", null, 1);
        Click("ChangeDlg", "Ok", "Reinstall", "ALL", null, 2);
        Click("ChangeDlg", "Ok", "EndDialog", "Return", null, 3);
        Click("ChangeDlg", "Cancel", "EndDialog", "Exit", null, 1);

        // ---- NitroBlocks is open, and Windows' own messages
        Page("FilesInUse", 7, "[ProductName]", "NitroBlocks is still open", "Ok", "Cancel", "Ok");
        Text("FilesInUse", "What", 18, 70, 334, 26, "Save your work and close these programs, then click Try again:");
        Control("FilesInUse", "List", "ListBox", 18, 98, 334, 90, 3, "FileInUseProcess", null, "Ok");
        Control("FilesInUse", "Ok", "PushButton", right - 134, low, 64, 19, Button, null, "&Try again", "Cancel");
        Control("FilesInUse", "Cancel", "PushButton", right - 64, low, 64, 19, Button, null, "Cancel", "List");
        Click("FilesInUse", "Ok", "EndDialog", "Retry", null, 1);
        Click("FilesInUse", "Cancel", "EndDialog", "Exit", null, 1);

        Dialog("ErrorDlg", 290, 100, 3 + 0x10000, "ErrorText", null, null);
        Control("ErrorDlg", "ErrorText", "Text", 14, 12, 262, 54, 3 + 0x10000, null, null, "O");
        var answers = new[] { "O OK ErrorOk", "Y Yes ErrorYes", "N No ErrorNo", "A Stop ErrorAbort", "C Cancel ErrorCancel", "I Ignore ErrorIgnore", "R Again ErrorRetry" };
        for (int i = 0; i < answers.Length; i++)
        {
            var a = answers[i].Split(' ');
            Control("ErrorDlg", a[0], "PushButton", 113, 74, 64, 19, Button, null, a[1], answers[(i + 1) % answers.Length].Split(' ')[0]);
            Click("ErrorDlg", a[0], "EndDialog", a[2], null, 1);
        }
        foreach (var t in new[] { "bytes|bytes", "KB|KB", "MB|MB", "GB|GB", "NewFolder|New folder|NewFolder" }) Row("UIText", t.Split('|')[0], t.Split('|')[1]);
    }
}
