// One exe: installer, right-click viewer and ExifTool updater. C# 5 / .NET Framework, so Windows' own csc.exe builds it.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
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
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("ExifTool Menu")]
[assembly: AssemblyProduct("ExifTool Menu")]
[assembly: AssemblyDescription("View file metadata from the right-click menu")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.7.2")]

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string mode = args.Length > 0 ? args[0] : "";
        bool quiet = args.Contains("--quiet");
        try
        {
            if (mode == "--view" && args.Length > 1) View(Path.GetFullPath(args[1]));
            else if (mode == "--install") { Setup.Install(delegate { }); Tell(quiet, "Installed."); }
            else if (mode == "--update") Tell(quiet, ExifTool.Update(delegate { }));
            else if (mode == "--uninstall") { Setup.Uninstall(); Tell(quiet, "ExifTool Menu was removed."); }
            else Application.Run(new SetupForm());
            return 0;
        }
        catch (Exception e)
        {
            if (!quiet) MessageBox.Show(e.Message, "ExifTool Menu", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    static void Tell(bool quiet, string text)
    {
        if (!quiet) MessageBox.Show(text, "ExifTool Menu", MessageBoxButtons.OK, MessageBoxIcon.Information);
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
            Application.Run(new ViewerForm(file, owner ? first : null));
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
    public string Group, Name, Value;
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

    static WebClient Web()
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

    // The working version stays in place until the new one has matched its checksum and run.
    internal static void InstallZip(string zip, string version, string sha256)
    {
        using (var sha = SHA256.Create())
        using (var f = File.OpenRead(zip))
            if (!BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").Equals(sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The ExifTool download did not match its published checksum, so it was not installed.");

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

    public static List<Tag> Read(string file)
    {
        // Same tags as plain "exiftool file", plus duplicates; the path goes via stdin so any Unicode name survives.
        return Parse(Run(Exe(Current()), "-a", "-G1", "-t", "-charset", "filename=utf8", file));
    }

    internal static List<Tag> Parse(string text)
    {
        return text.Split('\n').Select(l => l.TrimEnd('\r').Split(new[] { '\t' }, 3)).Where(p => p.Length == 3)
            .Select(p => new Tag { Group = p[0], Name = p[1], Value = p[2] }).ToList();
    }

    static string Run(string exe, params string[] args)
    {
        var info = new ProcessStartInfo(exe, "-@ -")
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe),
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        using (var p = Process.Start(info))
        {
            var errors = p.StandardError.ReadToEndAsync();
            byte[] input = new UTF8Encoding(false).GetBytes(string.Join("\n", args) + "\n");
            p.StandardInput.BaseStream.Write(input, 0, input.Length);
            p.StandardInput.BaseStream.Close();
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            if (output.Trim() == "") throw new InvalidDataException("ExifTool could not read this file. " + errors.Result.Trim());
            return output;
        }
    }
}

static class Setup
{
    internal static string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "ExifToolMenu");
    static string Exe { get { return Path.Combine(Dir, "ExifToolMenu.exe"); } }
    const string Assoc = @"Software\Classes\SystemFileAssociations\";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ExifToolMenu";

    // Add or remove file types here, then rebuild and reinstall.
    internal static readonly string[] Extensions = (
        "jpg jpeg jpe jfif png gif bmp dib tif tiff webp heic heif hif avif jxl jp2 j2k jxr wdp hdp psd psb ico svg eps ai xcf exr hdr tga " +
        "dng cr2 cr3 crw nef nrw arw srf sr2 raf orf rw2 rwl pef srw x3f 3fr fff iiq erf mrw mef mos kdc dcr k25 raw gpr insp xmp " +
        "mp4 m4v mov qt avi mkv webm wmv asf flv f4v mpg mpeg m2ts mts m2t ts vob 3gp 3g2 mxf dv insv lrv braw r3d " +
        "mp3 m4a m4b aac flac wav ogg oga opus wma aif aiff ape wv mka dsf " +
        "pdf doc docx docm dot dotx xls xlsx xlsm xlsb ppt pptx pptm pps ppsx odt ods odp odg rtf epub mobi azw azw3 djvu indd vsd " +
        "ttf otf ttc woff woff2 pfb").Split(' ');

    public static bool Installed { get { return File.Exists(Exe); } }

    static bool RunningInstalled { get { return Application.ExecutablePath.Equals(Exe, StringComparison.OrdinalIgnoreCase); } }

    public static void Install(Action<string> say)
    {
        Directory.CreateDirectory(Dir);
        if (!RunningInstalled)
        {
            try { File.WriteAllBytes(Exe, File.ReadAllBytes(Application.ExecutablePath)); }
            catch (IOException) { throw new IOException("Close any open metadata windows, then try again."); }
        }
        ExifTool.Update(say);
        say("Adding the right-click menu...");
        foreach (string ext in Extensions)
            using (var verb = Registry.CurrentUser.CreateSubKey(Assoc + "." + ext + @"\shell\ExifToolMenu"))
            {
                verb.SetValue("", "View Metadata (ExifTool)");
                verb.SetValue("Icon", "\"" + Exe + "\",0");
                verb.SetValue("MultiSelectModel", "Player"); // without it Explorer hides the entry above 15 files
                using (var command = verb.CreateSubKey("command")) command.SetValue("", "\"" + Exe + "\" --view \"%1\"");
            }
        using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", "ExifTool Menu");
            key.SetValue("DisplayVersion", "1.0.0");
            key.SetValue("DisplayIcon", Exe);
            key.SetValue("InstallLocation", Dir);
            key.SetValue("UninstallString", "\"" + Exe + "\" --uninstall");
            key.SetValue("QuietUninstallString", "\"" + Exe + "\" --uninstall --quiet");
            key.SetValue("NoModify", 1);
            key.SetValue("NoRepair", 1);
        }
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); // SHCNE_ASSOCCHANGED
    }

    public static void Uninstall()
    {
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
        Application.ApplicationExit += delegate { DeleteSelf(); };
        AppDomain.CurrentDomain.ProcessExit += delegate { DeleteSelf(); };
    }

    static bool deleting;

    // A running exe cannot delete itself, so cmd does it just after exit.
    static void DeleteSelf()
    {
        if (deleting) return;
        deleting = true;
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

class BaseForm : Form
{
    protected BaseForm()
    {
        Font = SystemFonts.MessageBoxFont;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
    }

    // From a worker thread; the window may already be gone.
    protected void Ui(Action action)
    {
        try { BeginInvoke(action); }
        catch (InvalidOperationException) { }
    }
}

class SetupForm : BaseForm
{
    readonly Label text = new Label { AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(3, 3, 3, 16) };
    readonly Button install = new Button { AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
    readonly Button remove = new Button { AutoSize = true, Padding = new Padding(8, 2, 8, 2), Text = "&Uninstall" };

    public SetupForm()
    {
        Text = "ExifTool Menu";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        var buttons = new FlowLayoutPanel { AutoSize = true };
        buttons.Controls.AddRange(new Control[] { install, remove });
        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Padding = new Padding(16), Dock = DockStyle.Fill };
        layout.Controls.Add(text);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        AcceptButton = install;
        install.Click += async delegate
        {
            await Work(delegate { Setup.Install(s => Ui(delegate { text.Text = s; })); });
        };
        remove.Click += delegate
        {
            if (MessageBox.Show(this, "Remove the menu entry and its copy of ExifTool?", Text, MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            try { Setup.Uninstall(); }
            catch (Exception e) { MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
            MessageBox.Show(this, "ExifTool Menu was removed.", Text);
            Close();
        };
        ShowState();
    }

    void ShowState()
    {
        string version = ExifTool.Current();
        bool ready = Setup.Installed && version != null;
        text.Text = ready
            ? "Installed, with ExifTool " + version + ".\n\nRight-click a photo, video, audio file, PDF, document or font and choose View Metadata (ExifTool). On Windows 11 it is under Show more options."
            : "Adds View Metadata (ExifTool) to the right-click menu for photos, videos, audio, PDFs, documents and fonts.\n\nThis downloads ExifTool (about 11 MB) from its official site and keeps it updated. No admin rights needed.";
        install.Text = ready ? "&Check for updates" : "&Install";
        remove.Visible = Setup.Installed;
    }

    async Task Work(Action job)
    {
        install.Enabled = remove.Enabled = false;
        try { await Task.Run(job); }
        catch (Exception e) { MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
        install.Enabled = remove.Enabled = true;
        ShowState();
    }
}

// Without double buffering, rows can stay blank after the list refills.
class SmoothList : ListView
{
    public SmoothList() { DoubleBuffered = true; }
}

class ViewerForm : BaseForm
{
    readonly ComboBox files = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList, Visible = false, AccessibleName = "File" };
    readonly TextBox filter = new TextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right, AccessibleName = "Filter tags" };
    readonly ListView list = new SmoothList { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, ShowItemToolTips = true, HideSelection = false, AccessibleName = "Metadata" };
    readonly ToolStripStatusLabel count = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly ToolStripStatusLabel version = new ToolStripStatusLabel();
    readonly Dictionary<string, List<Tag>> cache = new Dictionary<string, List<Tag>>();
    readonly List<string> paths = new List<string>();
    List<Tag> tags = new List<Tag>();
    Task ready;

    public ViewerForm(string file, Mutex first)
    {
        ClientSize = new Size(760, 640);
        MinimumSize = new Size(420, 300);
        KeyPreview = true;

        var copyAll = new Button { Text = "Copy &All", AutoSize = true };
        var bar = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 3, Padding = new Padding(4) };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.Controls.Add(new Label { Text = "&Filter:", AutoSize = true, Anchor = AnchorStyles.Left });
        bar.Controls.Add(filter);
        bar.Controls.Add(copyAll);
        var status = new StatusStrip();
        status.Items.AddRange(new ToolStripItem[] { count, version });
        Controls.AddRange(new Control[] { list, bar, files, status });

        list.Columns.Add("Tag");
        list.Columns.Add("Value");
        var menu = new ContextMenuStrip();
        menu.Items.Add("Copy value", null, delegate { CopySelected(false); });
        menu.Items.Add("Copy tag and value", null, delegate { CopySelected(true); });
        menu.Opening += (s, e) => e.Cancel = list.SelectedItems.Count == 0;
        list.ContextMenuStrip = menu;

        list.Resize += delegate { SizeColumns(); };
        list.KeyDown += (s, e) => { if (e.Control && e.KeyCode == Keys.C) CopySelected(false); };
        KeyDown += (s, e) =>
        {
            if (e.KeyCode == Keys.Escape && !files.DroppedDown) Close();
            if (e.Control && e.KeyCode == Keys.F) filter.Focus();
        };
        filter.TextChanged += delegate { Fill(); };
        copyAll.Click += delegate { Copy(string.Join(Environment.NewLine, tags.Select(t => "[" + t.Group + "]\t" + t.Name + "\t" + t.Value))); };
        files.SelectedIndexChanged += delegate { ShowFile(); };

        Shown += delegate
        {
            SizeColumns();
            ready = Prepare();
            AddFile(file);
            if (first == null) return;
            Task.Run(delegate
            {
                try { Collector.Listen(f => Ui(delegate { AddFile(f); })); }
                finally { Ui(delegate { first.ReleaseMutex(); }); }
            });
        };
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

    async void ShowUpdate(Task<string> update)
    {
        try { version.Text = await update; }
        catch (Exception e) { version.Text = "ExifTool " + ExifTool.Current() + " (update failed)"; version.ToolTipText = e.Message; }
    }

    void AddFile(string path)
    {
        if (paths.Contains(path)) return;
        paths.Add(path);
        files.Items.Add(Path.GetFileName(path));
        files.Visible = paths.Count > 1;
        if (paths.Count == 1) files.SelectedIndex = 0;
    }

    async void ShowFile()
    {
        string path = paths[files.SelectedIndex];
        Text = Path.GetFileName(path) + " - Metadata";
        List<Tag> found;
        if (!cache.TryGetValue(path, out found))
        {
            tags = new List<Tag>();
            Fill();
            count.Text = "Reading...";
            try
            {
                await ready;
                found = await Task.Run(() => ExifTool.Read(path));
                cache[path] = found;
            }
            catch (Exception e)
            {
                if (path == paths[files.SelectedIndex]) count.Text = e.Message;
                return;
            }
            if (IsDisposed || path != paths[files.SelectedIndex]) return;
        }
        tags = found;
        Fill();
    }

    void Fill()
    {
        string want = filter.Text.Trim();
        var shown = tags.Where(t => (t.Group + " " + t.Name + " " + t.Value).IndexOf(want, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
        list.BeginUpdate();
        list.Items.Clear();
        list.Groups.Clear();
        var groups = shown.Select(t => t.Group).Distinct().ToDictionary(g => g, g => new ListViewGroup(g));
        list.Groups.AddRange(groups.Values.ToArray());
        list.Items.AddRange(shown.Select(t => new ListViewItem(new[] { t.Name, t.Value }, groups[t.Group]) { ToolTipText = t.Value }).ToArray());
        list.EndUpdate();
        count.Text = shown.Count == tags.Count ? tags.Count + " tags" : shown.Count + " of " + tags.Count + " tags";
    }

    void SizeColumns()
    {
        list.Columns[0].Width = list.ClientSize.Width * 2 / 5;
        list.Columns[1].Width = list.ClientSize.Width - list.Columns[0].Width - SystemInformation.VerticalScrollBarWidth;
    }

    void CopySelected(bool names)
    {
        Copy(string.Join(Environment.NewLine, list.SelectedItems.Cast<ListViewItem>()
            .Select(i => names ? i.Text + "\t" + i.SubItems[1].Text : i.SubItems[1].Text)));
    }

    void Copy(string text)
    {
        if (text == "") return;
        try { Clipboard.SetText(text); }
        catch (ExternalException) { count.Text = "Another program is using the clipboard. Try again."; }
    }
}
