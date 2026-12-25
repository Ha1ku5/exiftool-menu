// One exe: installer, right-click viewer and ExifTool updater. C# 5 / .NET Framework, so Windows' own csc.exe builds it.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

[assembly: AssemblyTitle("ExifTool Menu")]
[assembly: AssemblyProduct("ExifTool Menu")]
[assembly: AssemblyDescription("View and edit file metadata from the right-click menu")]
[assembly: AssemblyVersion("1.3.0.0")]
[assembly: AssemblyFileVersion("1.3.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.7.2")]

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "";
        bool quiet = args.Contains("--quiet");
        try
        {
            if (mode == "--view" && args.Length > 1) View(Path.GetFullPath(args[1]));
            else if (mode == "--install") { Setup.Install(delegate { }); Tell(quiet, "Installed."); }
            else if (mode == "--update") Tell(quiet, ExifTool.Update(delegate { }));
            else if (mode == "--uninstall") { Setup.Uninstall(); Tell(quiet, "ExifTool Menu was removed."); }
            else Show(() => new SetupForm());
            return 0;
        }
        catch (Exception e)
        {
            if (!quiet) MessageBox.Show(e.Message, "ExifTool Menu", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }

    internal static readonly string Exe = Assembly.GetExecutingAssembly().Location;

    static void Show(Func<Window> window) // made after Start, because windows need its styles
    {
        var app = Theme.Start();
        app.ShutdownMode = ShutdownMode.OnMainWindowClose;
        app.Run(window());
    }

    static void Tell(bool quiet, string text)
    {
        if (quiet) return;
        Theme.Start();
        Message.Show(null, "ExifTool Menu", text);
    }

    // Explorer starts one process per selected file, so the first one collects the rest into its window.
    static void View(string file)
    {
        using (var first = new Mutex(false, @"Local\ExifToolMenu.View"))
        {
            bool owner = false;
            var clock = Stopwatch.StartNew();
            while (!owner && clock.ElapsedMilliseconds < 10000)
            {
                try { owner = first.WaitOne(0); }
                catch (AbandonedMutexException) { owner = true; }
                if (!owner && Collector.Send(file)) return;
            }
            Show(() => new ViewerForm(file, owner ? first : null));
        }
    }
}

static class Collector
{
    static readonly string Pipe = "ExifToolMenu." + Environment.UserName + "." + Process.GetCurrentProcess().SessionId;

    public static bool Send(string file)
    {
        try
        {
            using (var pipe = new NamedPipeClientStream(".", Pipe, PipeDirection.InOut))
            {
                pipe.Connect(500);
                var w = new BinaryWriter(pipe, Encoding.UTF8);
                w.Write(file);
                w.Flush();
                return pipe.ReadByte() == 1;
            }
        }
        catch (TimeoutException) { return false; }
        catch (IOException) { return false; }
    }

    // Runs until no file has arrived for 1.5 s; later right-clicks then get a window of their own.
    public static void Listen(Action<string> add)
    {
        while (true)
        {
            using (var pipe = new NamedPipeServerStream(Pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
            {
                var wait = pipe.BeginWaitForConnection(null, null);
                if (!wait.AsyncWaitHandle.WaitOne(1500)) return;
                try
                {
                    pipe.EndWaitForConnection(wait);
                    add(new BinaryReader(pipe, Encoding.UTF8).ReadString());
                    pipe.WriteByte(1);
                    pipe.WaitForPipeDrain();
                }
                catch (IOException) { } // that process gave up; it retries by itself
            }
        }
    }
}

class Tag
{
    public string Group { get; set; }
    public string Name { get; set; }
    public string Value { get; set; }
    public bool CanEdit { get; set; }
    public GroupName Heading { get { return new GroupName(Group); } }
    public string Id; // Name is the readable one, Id the one ExifTool writes with
}

// The heading over a group of tags: plain words, then ExifTool's own name for it. Equal by name, so tags group together.
class GroupName
{
    static readonly Dictionary<string, string> Plain = new Dictionary<string, string> {
        { "System", "File on disk" }, { "File", "File format" }, { "IFD0", "Image" }, { "ExifIFD", "Camera settings" }, { "GPS", "Location" }, { "IFD1", "Thumbnail" },
        { "InteropIFD", "Compatibility" }, { "Composite", "Calculated" }, { "ICC-header", "Color profile" }, { "ICC_Profile", "Color profile" }, { "IPTC", "Caption and credits" },
        { "XMP-dc", "Description and credits" }, { "XMP-x", "XMP version" }, { "Keys", "Video details" }, { "ItemList", "Media details" }, { "QuickTime", "Video" }, { "MPEG", "Audio" }, { "ID3v1", "Song details" }, { "ID3v2_2", "Song details" }, { "ID3v2_3", "Song details" }, { "ID3v2_4", "Song details" }, { "PDF", "Document" }, { "PNG", "Image" } };
    readonly string group;
    public GroupName(string group) { this.group = group; }
    public string Title { get { return Plain.ContainsKey(group) ? Plain[group] + "  " : group; } }
    public string Code { get { return Plain.ContainsKey(group) ? group : ""; } }
    public override bool Equals(object other) { return other is GroupName && ((GroupName)other).group == group; }
    public override int GetHashCode() { return group.GetHashCode(); }
}

// New versions of ExifTool Menu itself, from its GitHub releases.
static class AppUpdate
{
    const string Api = "https://api.github.com/repos/Ha1ku5/exiftool-menu/releases/latest";
    const string Download = "https://github.com/Ha1ku5/exiftool-menu/releases/download/v{0}/ExifToolMenu-Setup.exe";
    static string Kept { get { return Path.Combine(Setup.Dir, "latest-release.json"); } }

    // The number of a version newer than this one, or null. Asks GitHub once a day unless told to ask now.
    public static string Newer(bool now)
    {
        if (now || File.GetLastWriteTimeUtc(Kept) < DateTime.UtcNow.AddDays(-1)) File.WriteAllText(Kept, Ask());
        string latest = Parse(File.ReadAllText(Kept))[0];
        return Version.Parse(latest) > Version.Parse(Setup.AppVersion) ? latest : null;
    }

    static string Ask() { using (var web = ExifTool.Web()) return web.DownloadString(Api); }

    // Version and SHA-256 of the setup file.
    internal static string[] Parse(string json)
    {
        var version = Regex.Match(json, @"""tag_name"":\s*""v(\d+\.\d+\.\d+)""");
        var sha256 = Regex.Match(json, @"""digest"":\s*""sha256:([0-9a-f]{64})""");
        if (!version.Success || !sha256.Success) throw new InvalidDataException("GitHub returned an unexpected answer.");
        return new[] { version.Groups[1].Value, sha256.Groups[1].Value };
    }

    // The new setup file does the installing, so it can also change how things are installed.
    public static string Install()
    {
        var latest = Parse(Ask());
        string setup = Path.Combine(Path.GetTempPath(), "ExifToolMenu-" + Guid.NewGuid().ToString("N") + ".exe");
        try
        {
            using (var web = ExifTool.Web()) web.DownloadFile(string.Format(Download, latest[0]), setup);
            ExifTool.Verify(setup, latest[1]);
            using (var p = Process.Start(new ProcessStartInfo(setup, "--install --quiet") { UseShellExecute = false }))
            {
                p.WaitForExit();
                if (p.ExitCode != 0) throw new IOException("The update could not be installed. Close other metadata windows, then try again.");
            }
            return latest[0];
        }
        finally
        {
            try { File.Delete(setup); }
            catch (UnauthorizedAccessException) { } // antivirus can still hold it; it is only a temp file
            catch (IOException) { }
        }
    }
}

static class ExifTool
{
    const string Site = "https://exiftool.org/";
    internal static string Root = Path.Combine(Setup.Dir, "exiftool"); // holds one folder per version
    static string Stamp { get { return Path.Combine(Root, "last-check"); } }

    static string Exe(string version) { return Path.Combine(Root, version, "exiftool.exe"); }

    public static string Current()
    {
        if (!Directory.Exists(Root)) return null;
        return Directory.GetDirectories(Root).Select(Path.GetFileName)
            .Where(v => Regex.IsMatch(v, @"^\d+\.\d+$") && File.Exists(Exe(v)))
            .OrderByDescending(v => Version.Parse(v)).FirstOrDefault();
    }

    public static bool CheckDue()
    {
        return Current() == null || File.GetLastWriteTimeUtc(Stamp) < DateTime.UtcNow.AddDays(-7);
    }

    internal static WebClient Web()
    {
        var web = new WebClient();
        web.Headers[HttpRequestHeader.UserAgent] = "ExifToolMenu/1.0";
        return web;
    }

    public static string Update(Action<string> say)
    {
        using (var only = new Mutex(false, @"Local\ExifToolMenu.Update"))
        {
            try { only.WaitOne(); }
            catch (AbandonedMutexException) { }
            string zip = Path.GetTempFileName();
            try
            {
                say("Checking for ExifTool updates...");
                string latest, sums;
                using (var web = Web()) latest = web.DownloadString(Site + "ver.txt").Trim();
                if (!Regex.IsMatch(latest, @"^\d+\.\d+$")) throw new InvalidDataException("exiftool.org returned an unexpected version number.");
                Directory.CreateDirectory(Root);
                File.WriteAllText(Stamp, "");
                string have = Current();
                if (have != null && Version.Parse(latest) <= Version.Parse(have)) return "ExifTool " + have + " is up to date.";

                string name = "exiftool-" + latest + (Environment.Is64BitOperatingSystem ? "_64.zip" : "_32.zip");
                using (var web = Web()) sums = web.DownloadString(Site + "checksums.txt");
                say("Downloading ExifTool " + latest + "...");
                using (var web = Web()) web.DownloadFile("https://sourceforge.net/projects/exiftool/files/" + name + "/download", zip);
                InstallZip(zip, latest, Checksum(sums, name));
                LoadWritable();
                return "ExifTool was updated to " + latest + ".";
            }
            finally
            {
                File.Delete(zip);
                only.ReleaseMutex();
            }
        }
    }

    internal static string Checksum(string sums, string name)
    {
        var m = Regex.Match(sums, @"SHA2-256\(" + Regex.Escape(name) + @"\)\s*=\s*([0-9a-fA-F]{64})");
        if (!m.Success) throw new InvalidDataException("exiftool.org has no checksum for " + name + ".");
        return m.Groups[1].Value;
    }

    internal static void Verify(string file, string sha256)
    {
        using (var sha = SHA256.Create())
        using (var f = File.OpenRead(file))
            if (!BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").Equals(sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The download did not match its published checksum, so it was not installed.");
    }

    // The working version stays in place until the new one has matched its checksum and run.
    internal static void InstallZip(string zip, string version, string sha256)
    {
        Verify(zip, sha256);

        string stage = Path.Combine(Root, "staging");
        if (Directory.Exists(stage)) Directory.Delete(stage, true);
        try
        {
            ZipFile.ExtractToDirectory(zip, stage);
            string packed = Directory.GetFiles(stage, "exiftool(-k).exe", SearchOption.AllDirectories).Single();
            string folder = Path.GetDirectoryName(packed);
            string exe = Path.Combine(folder, "exiftool.exe");
            File.Move(packed, exe);
            string ran = Run(exe, "-ver").Trim();
            if (ran != version) throw new InvalidDataException("The downloaded ExifTool did not run correctly, so it was not installed.");

            string target = Path.Combine(Root, version);
            if (Directory.Exists(target)) Directory.Delete(target, true);
            for (int i = 0; ; i++) // antivirus can hold a freshly run exe for a moment
            {
                try { Directory.Move(folder, target); break; }
                catch (IOException) { if (i == 9) throw; Thread.Sleep(500); }
            }
        }
        finally { TryDelete(stage); }

        foreach (string old in Directory.GetDirectories(Root).Where(d => Path.GetFileName(d) != version)) TryDelete(old);
    }

    static void TryDelete(string dir)
    {
        try
        {
            File.Delete(Path.Combine(dir, "exiftool.exe")); // fails first if in use, leaving the rest intact
            Directory.Delete(dir, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // Two passes in one run: readable names, then tag names to edit by. The path goes via stdin so any Unicode name survives.
    public static List<Tag> Read(string file, params string[] options)
    {
        var read = new[] { "-a", "-G1", "-t", "-charset", "filename=utf8" }.Concat(options).ToArray();
        var rows = Parse(Run(Exe(Current()), read.Concat(new[] { file, "-execute", "-s" }).Concat(read).Concat(new[] { file }).ToArray()));
        int half = rows.Count / 2;
        var tags = rows.Take(half).ToList();
        for (int i = 0; i < half; i++) tags[i].Id = rows[half + i].Name;
        return tags;
    }

    static HashSet<string> writableTags, writableFiles;

    // What ExifTool can write. Asking takes seconds, so the answer is kept next to that version.
    public static void LoadWritable()
    {
        if (writableTags != null) return;
        string kept = Path.Combine(Root, Current(), "writable.txt");
        if (!File.Exists(kept)) File.WriteAllText(kept, Run(Exe(Current()), "-listw", "-execute", "-listwf"));
        var parts = File.ReadAllText(kept).Split(new[] { "extensions:" }, StringSplitOptions.None);
        writableFiles = new HashSet<string>(Regex.Split(parts[1].Trim(), @"\s+"), StringComparer.OrdinalIgnoreCase);
        writableTags = new HashSet<string>(Regex.Split(parts[0], @"\s+"), StringComparer.OrdinalIgnoreCase);
    }

    // Only for showing what can be edited. ExifTool itself has the last word.
    public static bool CanWrite(string file, Tag tag)
    {
        if (tag.Group == "System") return tag.Id == "FileName" || tag.Id == "Directory" || tag.Id == "FileModifyDate" || tag.Id == "FileCreateDate";
        if (tag.Group == "Composite" || tag.Group == "ExifTool" || tag.Group.StartsWith("ICC") || tag.Group == "File" && tag.Id != "Comment") return false;
        return writableTags.Contains(tag.Id) && writableFiles.Contains(Path.GetExtension(file).TrimStart('.'));
    }

    // The full value for editing: list items joined by "; ", line breaks kept. Null if ExifTool does not return it.
    public static string Value(string file, string tag)
    {
        try { return Ops.Unesc(Run(Exe(Current()), "-s3", "-ec", "-sep", "; ", "-charset", "filename=utf8", "-" + tag, file).TrimEnd('\r', '\n')); }
        catch (InvalidDataException) { return null; }
    }

    internal static List<Tag> Parse(string text)
    {
        return text.Split('\n').Select(l => l.TrimEnd('\r').Split(new[] { '\t' }, 3)).Where(p => p.Length == 3)
            .Select(p => new Tag { Group = p[0], Name = p[1], Value = p[2] }).ToList();
    }

    static string Run(string exe, params string[] args)
    {
        using (var p = Start(exe, args))
        {
            var errors = p.StandardError.ReadToEndAsync();
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            if (output.Trim() == "") throw new InvalidDataException("ExifTool could not read this file. " + errors.Result.Trim());
            return output;
        }
    }

    static Process Start(string exe, IList<string> args)
    {
        string first = "";
        if (args.Count > 1 && args[0].Equals("-config", StringComparison.OrdinalIgnoreCase)) // refused inside an argument file
        {
            first = "-config \"" + args[1] + "\" ";
            args = args.Skip(2).ToList();
        }
        var info = new ProcessStartInfo(exe, first + "-@ -")
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe),
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        var p = Process.Start(info);
        byte[] input = new UTF8Encoding(false).GetBytes(string.Join("\n", args) + "\n");
        p.StandardInput.BaseStream.Write(input, 0, input.Length);
        p.StandardInput.BaseStream.Close();
        return p;
    }

    // Reports each line as it arrives. With saveTo, normal output goes to that file, which is only replaced when there is something to save.
    public static int Stream(IList<string> args, Action<string> line, string saveTo, Action<Process> started)
    {
        using (var p = Start(Exe(Current()), args))
        {
            started(p);
            p.ErrorDataReceived += (s, e) => { if (e.Data != null) line(e.Data); };
            p.BeginErrorReadLine();
            if (saveTo == null)
            {
                string text;
                while ((text = p.StandardOutput.ReadLine()) != null) line(text);
                p.WaitForExit();
                return p.ExitCode;
            }
            string part = saveTo + ".part";
            try
            {
                long size;
                using (var f = File.Create(part))
                {
                    if (args.Contains("-csv")) f.Write(new byte[] { 0xEF, 0xBB, 0xBF }, 0, 3); // so Excel reads accents correctly
                    long before = f.Length;
                    p.StandardOutput.BaseStream.CopyTo(f);
                    size = f.Length - before;
                }
                p.WaitForExit();
                if (size == 0 || p.ExitCode < 0) throw new InvalidDataException("There was nothing to save.");
                File.Copy(part, saveTo, true);
                return p.ExitCode;
            }
            finally { File.Delete(part); }
        }
    }

    // exiftool.exe starts Perl as a child process, so the whole tree has to stop.
    public static void Kill(Process p)
    {
        try
        {
            if (p == null || p.HasExited) return;
            Process.Start(new ProcessStartInfo("taskkill.exe", "/T /F /PID " + p.Id) { UseShellExecute = false, CreateNoWindow = true }).Dispose();
        }
        catch (InvalidOperationException) { } // already finished
    }
}

static class Setup
{
    internal static string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "ExifToolMenu");
    static string Exe { get { return Path.Combine(Dir, "ExifToolMenu.exe"); } }
    const string Assoc = @"Software\Classes\SystemFileAssociations\";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ExifToolMenu";

    static readonly string Shortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "ExifTool Menu.lnk");

    // Add or remove file types here, then rebuild and reinstall.
    internal static readonly string[] Extensions = (
        "jpg jpeg jpe jfif png gif bmp dib tif tiff webp heic heif hif avif jxl jp2 j2k jxr wdp hdp psd psb ico svg eps ai xcf exr hdr tga " +
        "dng cr2 cr3 crw nef nrw arw srf sr2 raf orf rw2 rwl pef srw x3f 3fr fff iiq erf mrw mef mos kdc dcr k25 raw gpr insp xmp " +
        "mp4 m4v mov qt avi mkv webm wmv asf flv f4v mpg mpeg m2ts mts m2t ts vob 3gp 3g2 mxf dv insv lrv braw r3d " +
        "mp3 m4a m4b aac flac wav ogg oga opus wma aif aiff ape wv mka dsf " +
        "pdf doc docx docm dot dotx xls xlsx xlsm xlsb ppt pptx pptm pps ppsx odt ods odp odg rtf epub mobi azw azw3 djvu indd vsd " +
        "ttf otf ttc woff woff2 pfb").Split(' ');

    public static bool Installed { get { return File.Exists(Exe); } }

    public static string AppVersion { get { return Assembly.GetExecutingAssembly().GetName().Version.ToString(3); } }

    // This is a setup file newer than the installed copy.
    public static bool IsUpdate { get { return Installed && Version.Parse(FileVersionInfo.GetVersionInfo(Exe).FileVersion) < Assembly.GetExecutingAssembly().GetName().Version; } }

    public static bool RunningInstalled { get { return Program.Exe.Equals(Exe, StringComparison.OrdinalIgnoreCase); } }

    public static void Install(Action<string> say)
    {
        bool update = IsUpdate; // ExifTool has its own weekly check, so its site being down should not stop an update
        Directory.CreateDirectory(Dir);
        if (!RunningInstalled)
        {
            File.WriteAllBytes(Exe + ".new", File.ReadAllBytes(Program.Exe));
            if (File.Exists(Exe)) File.Move(Exe, Path.Combine(Dir, Guid.NewGuid().ToString("N") + ".old")); // a running exe can be renamed but not replaced
            File.Move(Exe + ".new", Exe);
            foreach (string old in Directory.GetFiles(Dir, "*.old"))
            {
                try { File.Delete(old); }
                catch (UnauthorizedAccessException) { } // still open, so the next update removes it
            }
        }
        if (!update || ExifTool.Current() == null) ExifTool.Update(say);
        say("Adding the right-click menu...");
        foreach (string ext in Extensions)
            using (var verb = Registry.CurrentUser.CreateSubKey(Assoc + "." + ext + @"\shell\ExifToolMenu"))
            {
                verb.SetValue("", "View/Edit Metadata (ExifTool)");
                verb.SetValue("Icon", "\"" + Exe + "\",0");
                verb.SetValue("MultiSelectModel", "Player"); // without it Explorer hides the entry above 15 files
                using (var command = verb.CreateSubKey("command")) command.SetValue("", "\"" + Exe + "\" --view \"%1\"");
            }
        AddShortcut();
        using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", "ExifTool Menu");
            key.SetValue("DisplayVersion", AppVersion);
            key.SetValue("DisplayIcon", Exe);
            key.SetValue("InstallLocation", Dir);
            key.SetValue("UninstallString", "\"" + Exe + "\" --uninstall");
            key.SetValue("QuietUninstallString", "\"" + Exe + "\" --uninstall --quiet");
            key.SetValue("NoModify", 1);
            key.SetValue("NoRepair", 1);
        }
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); // SHCNE_ASSOCCHANGED
    }

    // In the Start menu, so people can find the window that updates and uninstalls.
    static void AddShortcut()
    {
        var type = Type.GetTypeFromProgID("WScript.Shell");
        object shell = Activator.CreateInstance(type);
        object link = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { Shortcut });
        link.GetType().InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { Exe });
        link.GetType().InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { "Update or uninstall ExifTool Menu" });
        link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
    }

    public static void Uninstall()
    {
        File.Delete(Shortcut);
        foreach (string ext in Extensions)
        {
            Registry.CurrentUser.DeleteSubKeyTree(Assoc + "." + ext + @"\shell\ExifToolMenu", false);
            DeleteIfEmpty(Assoc + "." + ext + @"\shell");
            DeleteIfEmpty(Assoc + "." + ext);
        }
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        if (!Directory.Exists(Dir)) return;
        if (!RunningInstalled) { Directory.Delete(Dir, true); return; }
        AppDomain.CurrentDomain.ProcessExit += delegate { DeleteSelf(); };
    }

    // A running exe cannot delete itself, so cmd does it just after exit.
    static void DeleteSelf()
    {
        Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul & rmdir /s /q \"" + Dir + "\"")
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath()
        });
    }

    static void DeleteIfEmpty(string path)
    {
        using (var key = Registry.CurrentUser.OpenSubKey(path))
            if (key == null || key.SubKeyCount > 0 || key.ValueCount > 0) return;
        Registry.CurrentUser.DeleteSubKey(path, false);
    }

    [DllImport("shell32.dll")]
    static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}

class SetupForm : BaseForm
{
    readonly TextBlock heading = new TextBlock { FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
    readonly TextBlock text = Muted("");
    readonly Button install = Primary(""), remove = new Button { Content = "Uninstall", Margin = new Thickness(8, 0, 0, 0) };

    public SetupForm()
    {
        Title = "ExifTool Menu";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.CanMinimize;
        install.IsDefault = true;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(install);
        buttons.Children.Add(remove);
        var body = new StackPanel { Margin = new Thickness(24, 12, 24, 24) };
        body.Children.Add(heading);
        body.Children.Add(text);
        Content = WithButtons(body, buttons);
        install.Click += async delegate
        {
            string updated = null;
            await Work(delegate
            {
                Action<string> say = s => Ui(delegate { text.Text = s; });
                if (Setup.Installed && !Setup.IsUpdate)
                {
                    say("Checking for updates...");
                    if (AppUpdate.Newer(true) != null) { say("Updating ExifTool Menu..."); updated = AppUpdate.Install(); return; }
                }
                Setup.Install(say);
            });
            if (updated == null) return;
            Message.Show(this, Title, "ExifTool Menu was updated to version " + updated + ".");
            Close(); // this window is still the old version
        };
        remove.Click += delegate
        {
            if (!Message.Ask(this, "Uninstall ExifTool Menu", "This removes the right-click entry and its copy of ExifTool. Your files are not touched.", "Uninstall")) return;
            try { Setup.Uninstall(); }
            catch (Exception e) { Message.Show(this, Title, e.Message); return; }
            Message.Show(this, Title, "ExifTool Menu was removed.");
            Close();
        };
        ShowState();
    }

    void ShowState()
    {
        string version = ExifTool.Current();
        bool ready = Setup.Installed && version != null, update = ready && Setup.IsUpdate;
        heading.Text = update ? "Update ExifTool Menu" : ready ? "ExifTool Menu is installed" : "Install ExifTool Menu";
        text.Text = update ? "This installs version " + Setup.AppVersion + " over the one you have."
            : ready
            ? "Right-click a photo, video, PDF or other file and choose View/Edit Metadata (ExifTool). On Windows 11 it is under Show more options.\n\nVersion " + Setup.AppVersion + ", using ExifTool " + version + ". You can open this window again from the Start menu."
            : "Adds View/Edit Metadata (ExifTool) to the right-click menu for photos, videos, audio, PDFs, documents and fonts.\n\nExifTool is downloaded from its official site (11 MB) and kept up to date.";
        install.Content = update ? "Update" : ready ? "Check for updates" : "Install";
        remove.Visibility = Setup.Installed ? Visibility.Visible : Visibility.Collapsed;
    }

    async Task Work(Action job)
    {
        install.IsEnabled = remove.IsEnabled = false;
        try { await Task.Run(job); }
        catch (Exception e) { Message.Show(this, Title, e.Message); }
        install.IsEnabled = remove.IsEnabled = true;
        ShowState();
    }
}

class FileRow
{
    public string Path { get; set; }
    public string Name { get { return System.IO.Path.GetFileName(Path); } }
}

class ViewerForm : BaseForm
{
    readonly ObservableCollection<FileRow> files = new ObservableCollection<FileRow>();
    readonly ListBox side = Named(new ListBox { Width = 200, Padding = new Thickness(8, 0, 0, 8), Visibility = Visibility.Collapsed }, "Files");
    readonly ListBox list = Named(new ListBox { SelectionMode = SelectionMode.Extended, Padding = new Thickness(9, 0, 0, 0) }, "Metadata");
    readonly TextBox search = Named(new TextBox { Tag = "Search tags", Width = 220, Padding = new Thickness(8, 0, 30, 0), VerticalAlignment = VerticalAlignment.Center }, "Search tags");
    readonly TextBlock name = new TextBlock { FontSize = 20, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly Border pane = new Border { BorderThickness = new Thickness(0, 1, 0, 1) };
    readonly Border frame = new Border { CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
    readonly TextBlock summary = Muted(""), message = Muted(""), count = Muted(""), version = Muted("");
    readonly Dictionary<string, List<Tag>> cache = new Dictionary<string, List<Tag>>();
    readonly List<string> view = new List<string>(); // extra reading options from the View menu
    List<Tag> tags = new List<Tag>();
    readonly Button update = new Button { Content = "Update available", Margin = new Thickness(0, 0, 16, 0), Visibility = Visibility.Collapsed };
    Task ready;
    string shownPath;
    bool closed;

    public ViewerForm(string file, Mutex first)
    {
        Width = 780;
        Height = 720;
        MinWidth = 620;
        MinHeight = 360;

        SetResourceReference(BackgroundProperty, "Base");
        var glass = new Button { Content = "\uE721", Width = 32, HorizontalAlignment = HorizontalAlignment.Right, IsHitTestVisible = false };
        glass.SetResourceReference(StyleProperty, "Icon");
        glass.Click += delegate { search.Clear(); search.Focus(); };
        var find = new Grid();
        find.Children.Add(search);
        find.Children.Add(glass);
        var top = Row(MenuBar(), find);
        top.Margin = new Thickness(6, 4, 16, 10);

        name.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        summary.TextWrapping = TextWrapping.NoWrap;
        summary.TextTrimming = TextTrimming.CharacterEllipsis;
        summary.Margin = new Thickness(0, 4, 0, 0);
        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(name);
        title.Children.Add(summary);
        var header = new DockPanel { Margin = new Thickness(24, 20, 24, 4), MinHeight = 64 };
        DockPanel.SetDock(frame, Dock.Left);
        header.Children.Add(frame);
        header.Children.Add(title);

        update.SetResourceReference(StyleProperty, "Link");
        update.Click += async delegate
        {
            update.IsEnabled = false;
            update.Content = "Updating...";
            try { update.Content = "Updated to " + await Task.Run(() => AppUpdate.Install()) + ". Reopen to use it."; }
            catch (Exception e) { update.Content = "Update available"; update.IsEnabled = true; Message.Show(this, "Update", e.Message); }
        };
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(update);
        right.Children.Add(version);
        var foot = Row(count, right);
        foot.Margin = new Thickness(16, 7, 16, 9);
        count.FontSize = version.FontSize = 12;
        message.HorizontalAlignment = HorizontalAlignment.Center;
        message.VerticalAlignment = VerticalAlignment.Center;
        message.TextAlignment = TextAlignment.Center;
        message.Margin = new Thickness(48);

        var middle = new Grid();
        middle.Children.Add(list);
        middle.Children.Add(message);
        var main = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        main.Children.Add(header);
        main.Children.Add(middle);
        pane.Child = main;
        pane.SetResourceReference(Border.BackgroundProperty, "Back");
        pane.SetResourceReference(Border.BorderBrushProperty, "Line");
        side.Padding = new Thickness(6, 8, 6, 8);
        var body = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(foot, Dock.Bottom);
        DockPanel.SetDock(side, Dock.Left);
        foreach (var part in new UIElement[] { top, foot, side, pane }) body.Children.Add(part);
        Content = body;

        list.SetResourceReference(ItemsControl.ItemTemplateProperty, "TagRow");
        list.GroupStyle.Add(new GroupStyle { HeaderTemplate = (DataTemplate)FindResource("TagGroup") });
        list.ContextMenu = new ContextMenu();
        list.ContextMenu.Items.Add(Item("Edit value...", EditTag));
        list.ContextMenu.Items.Add(Item("Delete tag...", DeleteTag));
        list.ContextMenu.Items.Add(new Separator());
        list.ContextMenu.Items.Add(Item("Copy value", delegate { CopySelected(false); }));
        list.ContextMenu.Items.Add(Item("Copy tag and value", delegate { CopySelected(true); }));
        list.ContextMenuOpening += (s, e) => e.Handled = list.SelectedItems.Count == 0;
        list.MouseDoubleClick += (s, e) => { if (e.ChangedButton == MouseButton.Left && ItemsControl.ContainerFromElement(list, (DependencyObject)e.OriginalSource) is ListBoxItem) EditTag(); };
        list.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((s, e) => { list.SelectedItem = ((Button)e.OriginalSource).DataContext; EditTag(); }));
        list.AddHandler(ToolTipOpeningEvent, new ToolTipEventHandler(OnlyIfCut));
        side.ItemsSource = files;
        side.SetResourceReference(ItemsControl.ItemTemplateProperty, "FileRow");
        side.SelectionChanged += delegate { ShowFile(); };
        search.TextChanged += delegate
        {
            glass.Content = search.Text == "" ? "\uE721" : "\uE711"; // becomes a clear button
            glass.IsHitTestVisible = search.Text != "";
            Fill();
        };
        AllowDrop = true;
        Drop += (s, e) =>
        {
            var dropped = e.Data.GetData(DataFormats.FileDrop) as string[] ?? new string[0];
            foreach (string f in dropped.Where(File.Exists)) AddFile(f);
        };
        PreviewKeyDown += Keys;

        Closed += delegate { closed = true; };
        Loaded += delegate
        {
            ready = Prepare();
            if (Setup.RunningInstalled) CheckApp();
            AddFile(file);
            list.Focus();
            if (first == null) return;
            Task.Run(delegate
            {
                try { Collector.Listen(f => Ui(delegate { AddFile(f); })); }
                finally { Ui(delegate { first.ReleaseMutex(); }); }
            });
        };
    }

    // Left part fills, right part keeps its size.
    static DockPanel Row(UIElement left, UIElement right)
    {
        var row = new DockPanel();
        DockPanel.SetDock(right, Dock.Right);
        row.Children.Add(right);
        row.Children.Add(left);
        return row;
    }

    void Keys(object sender, KeyEventArgs e)
    {
        bool control = Keyboard.Modifiers == ModifierKeys.Control;
        if (e.Key == Key.Escape && search.Text != "") search.Clear();
        else if (e.Key == Key.Escape && Keyboard.FocusedElement is MenuItem) return;
        else if (e.Key == Key.Escape) Close();
        else if (control && e.Key == Key.F) { search.Focus(); search.SelectAll(); }
        else if (control && e.Key == Key.O) PickFiles();
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.C) CopyAll();
        else if (list.IsKeyboardFocusWithin && control && e.Key == Key.C) CopySelected(false);
        else if (list.IsKeyboardFocusWithin && e.Key == Key.Enter) EditTag();
        else if (list.IsKeyboardFocusWithin && e.Key == Key.Delete) DeleteTag();
        else return;
        e.Handled = true;
    }

    static void OnlyIfCut(object sender, ToolTipEventArgs e)
    {
        var text = e.OriginalSource as TextBlock;
        if (text == null) return;
        var whole = new TextBlock { Text = text.Text, FontFamily = text.FontFamily, FontSize = text.FontSize };
        whole.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        e.Handled = whole.DesiredSize.Width <= text.ActualWidth + 1;
    }

    Menu MenuBar()
    {
        var bar = new Menu { VerticalAlignment = VerticalAlignment.Center };
        var file = AddMenu(bar, "_File", Ops.Rename, Ops.Sort, null, Ops.Report, Ops.Import, null, Ops.Extract, Ops.Sidecar);
        file.Items.Insert(0, Item("Add files...", PickFiles, "Ctrl+O"));
        file.Items.Insert(1, new Separator());
        var edit = AddMenu(bar, "_Edit", Ops.Details, Ops.SetTag, Ops.SetFromFile, Ops.CopyFrom, null, Ops.DeleteTag, Ops.RemoveAll, null, Ops.Restore, Ops.DeleteBackups);
        edit.Items.Add(new Separator());
        edit.Items.Add(Item("Copy all as text", CopyAll, "Ctrl+Shift+C"));
        AddMenu(bar, "_Dates", Ops.ShiftDates, Ops.SetDates, Ops.FileDates);
        AddMenu(bar, "_Location", Ops.SetLocation, Ops.RemoveLocation, null, Ops.Geotag, Ops.ExportTrack);
        var show = AddMenu(bar, "_View");
        Toggle(show, "Unknown tags", "-U");
        Toggle(show, "Raw values", "-n");
        Toggle(show, "Timed data in videos (slow)", "-ee3");
        var tools = AddMenu(bar, "_Tools", Ops.Compare, Ops.Validate, Ops.Repair, null, Ops.Command, null);
        tools.Items.Add(Item("ExifTool manual", delegate { Process.Start("https://exiftool.org/exiftool_pod.html"); }));
        tools.Items.Add(Item("List of tag names", delegate { Process.Start("https://exiftool.org/TagNames/index.html"); }));
        return bar;
    }

    static MenuItem Item(string title, Action action, string keys = "")
    {
        var item = new MenuItem { Header = title, InputGestureText = keys };
        item.Click += delegate { action(); };
        return item;
    }

    MenuItem AddMenu(Menu bar, string title, params Op[] ops)
    {
        var menu = new MenuItem { Header = title };
        foreach (var each in ops)
        {
            var op = each;
            menu.Items.Add(op == null ? (Control)new Separator() : Item(op.Title + "...", delegate { Open(op, null); }));
        }
        bar.Items.Add(menu);
        return menu;
    }

    void Toggle(MenuItem menu, string title, string option)
    {
        var item = new MenuItem { Header = title, IsCheckable = true };
        item.Click += delegate
        {
            if (item.IsChecked) view.Add(option); else view.Remove(option);
            cache.Clear();
            ShowFile();
        };
        menu.Items.Add(item);
    }

    void PickFiles()
    {
        var dialog = new OpenFileDialog { Multiselect = true, Filter = "All files|*.*" };
        if (dialog.ShowDialog(this) == true) foreach (string f in dialog.FileNames) AddFile(f);
    }

    Tag Selected { get { return (Tag)list.SelectedItem; } }
    string Current { get { return side.SelectedIndex < 0 ? null : files[side.SelectedIndex].Path; } }

    // With raw values shown, # makes ExifTool read and write the raw value too.
    string Spec(Tag t) { return t.Group + ":" + t.Id + (view.Contains("-n") ? "#" : ""); }

    async void EditTag()
    {
        var tag = Selected;
        if (tag == null) return;
        if (!tag.CanEdit) { count.Text = tag.Name + " can't be edited."; return; }
        string path = Current, spec = Spec(tag);
        string value = await Task.Run(() => ExifTool.Value(path, spec)) ?? tag.Value;
        if (!closed && path == Current) Open(Ops.SetTag, new Dictionary<string, string> { { "Tag", spec }, { "Label", tag.Name }, { "Value", value } });
    }

    void DeleteTag()
    {
        if (Selected != null) Open(Ops.DeleteTag, new Dictionary<string, string> { { "Tag", Spec(Selected) } });
    }

    void Open(Op op, Dictionary<string, string> preset)
    {
        if (ExifTool.Current() == null || Current == null) { count.Text = "ExifTool is still downloading. Try again in a moment."; return; }
        int at = side.SelectedIndex;
        var form = new ToolForm(this, op, files.Select(f => f.Path).ToList(), at, preset);
        form.ShowDialog();
        if (!form.Changed) return;
        for (int i = 0; i < files.Count; i++)
        {
            string now;
            if (form.Moved.TryGetValue(files[i].Path, out now) && !File.Exists(files[i].Path)) files[i] = new FileRow { Path = now }; // if it still exists it was copied
        }
        cache.Clear();
        if (side.SelectedIndex == at) ShowFile(form.Result); else side.SelectedIndex = at;
    }

    // Updates in the background, except when there is no ExifTool to read with yet.
    async Task Prepare()
    {
        bool missing = ExifTool.Current() == null;
        if (!missing) version.Text = "ExifTool " + ExifTool.Current();
        if (!ExifTool.CheckDue()) return;
        var update = Task.Run(() => ExifTool.Update(s => Ui(delegate { version.Text = s; })));
        if (missing) version.Text = await update;
        else ShowUpdate(update);
    }

    async void CheckApp()
    {
        try
        {
            string latest = await Task.Run(() => AppUpdate.Newer(false));
            if (latest == null) return;
            update.ToolTip = "Install ExifTool Menu " + latest + " from GitHub";
            update.Visibility = Visibility.Visible;
        }
        catch (Exception) { } // offline: asked again next time
    }

    async void ShowUpdate(Task<string> update)
    {
        try { version.Text = await update; }
        catch (Exception e) { version.Text = "ExifTool " + ExifTool.Current() + " (update failed)"; version.ToolTip = e.Message; }
    }

    void AddFile(string path)
    {
        if (files.Any(f => f.Path == path)) return;
        files.Add(new FileRow { Path = path });
        if (files.Count == 1) side.SelectedIndex = 0;
        if (files.Count != 2) return;
        side.Visibility = Visibility.Visible;
        pane.BorderThickness = new Thickness(1, 1, 0, 1);
        pane.CornerRadius = new CornerRadius(8, 0, 0, 0);
    }

    async void ShowFile(string note = null)
    {
        string path = Current;
        if (path == null) return;
        Title = Path.GetFileName(path) + " - Metadata";
        name.Text = Path.GetFileName(path);
        name.ToolTip = path;
        ShowPicture(path);
        List<Tag> found;
        if (!cache.TryGetValue(path, out found))
        {
            if (path == shownPath) count.Text = "Reading..."; // keep the list in place while it is read again
            else
            {
                tags = new List<Tag>();
                Fill();
                count.Text = "";
                message.Text = "Reading...";
            }
            try
            {
                await ready;
                var options = view.ToArray();
                var writable = Task.Run(() => ExifTool.LoadWritable());
                found = await Task.Run(() => ExifTool.Read(path, options));
                await writable;
                if (!options.SequenceEqual(view)) return; // the view changed meanwhile and is being read again
                found.RemoveAll(t => t.Id == "ExifToolVersion"); // already in the corner
                foreach (var t in found)
                {
                    t.CanEdit = ExifTool.CanWrite(path, t);
                    if (!options.Contains("-n")) t.Value = Regex.Replace(t.Value, @"^(\d{4}):(\d\d):(\d\d)(?= |$)", "$1-$2-$3");
                }
                found = found.OrderBy(t => t.Group == "System" ? 2 : t.Group == "File" ? 1 : 0).ToList(); // what the photo says comes before what the disk says
                cache[path] = found;
            }
            catch (Exception e)
            {
                if (path != Current) return;
                tags = new List<Tag>();
                Fill();
                count.Text = "";
                message.Text = e.Message;
                return;
            }
            if (closed || path != Current) return;
        }
        var scroll = (ScrollViewer)VisualTreeHelper.GetChild(list, 0);
        double offset = path == shownPath ? scroll.VerticalOffset : 0;
        var was = path == shownPath ? Selected : null;
        shownPath = path;
        tags = found;
        if (!view.Contains("-n")) summary.Text = Summary(found);
        Fill();
        if (was != null) list.SelectedItem = tags.FirstOrDefault(t => t.Group == was.Group && t.Id == was.Id);
        list.UpdateLayout();
        scroll.ScrollToVerticalOffset(offset);
        if (note != null) count.Text = note;
    }

    // The few things most people open the window for.
    static string Summary(List<Tag> tags)
    {
        Func<string, string> get = id => tags.Where(t => t.Id == id).Select(t => t.Value).FirstOrDefault() ?? "";
        DateTime taken;
        string date = new[] { "DateTimeOriginal", "CreateDate" }.Select(get).FirstOrDefault(d => d != "") ?? "";
        date = DateTime.TryParseExact(date.Length > 19 ? date.Substring(0, 19) : date, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out taken) ? taken.ToString("g") : "";
        return string.Join("\u2003", new[] { get("Model"), date, get("ImageSize").Replace("x", " \u00D7 "), get("Duration").Replace(" (approx)", ""), get("FileSize") }.Where(s => s != ""));
    }

    async void ShowPicture(string path)
    {
        BitmapSource image = null;
        try { image = await Task.Run(() => Shell.Thumbnail(path, 192)); }
        catch (Exception) { } // a broken thumbnail handler only costs the picture
        if (path != Current) return;
        frame.Visibility = image == null ? Visibility.Collapsed : Visibility.Visible;
        if (image == null) return;
        double scale = Math.Min(96.0 / image.PixelWidth, 64.0 / image.PixelHeight);
        frame.Width = image.PixelWidth * scale;
        frame.Height = image.PixelHeight * scale;
        frame.Background = new ImageBrush(image);
        RenderOptions.SetBitmapScalingMode(frame, BitmapScalingMode.HighQuality);
    }

    void Fill()
    {
        string want = search.Text.Trim();
        var shown = tags.Where(t => (t.Group + " " + t.Heading.Title + " " + t.Name + " " + t.Value).IndexOf(want, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
        var grouped = new ListCollectionView(shown);
        grouped.GroupDescriptions.Add(new PropertyGroupDescription("Heading"));
        list.ItemsSource = grouped;
        list.SelectedIndex = -1;
        message.Text = shown.Count > 0 || tags.Count == 0 ? "" : "No tags match \u201C" + want + "\u201D.";
        count.Text = shown.Count == tags.Count ? tags.Count + " tags" : shown.Count + " of " + tags.Count + " tags";
    }

    void CopySelected(bool names)
    {
        Copy(string.Join(Environment.NewLine, tags.Where(t => list.SelectedItems.Contains(t)).Select(t => names ? t.Name + "\t" + t.Value : t.Value)));
    }

    void CopyAll() { Copy(string.Join(Environment.NewLine, tags.Select(t => "[" + t.Group + "]\t" + t.Name + "\t" + t.Value))); }

    void Copy(string text)
    {
        if (text == "") return;
        try { Clipboard.SetText(text); count.Text = "Copied"; }
        catch (ExternalException) { count.Text = "Another program is using the clipboard. Try again."; }
    }
}
