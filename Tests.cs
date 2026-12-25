// Built and run by build.ps1. Usage: Tests.exe <official exiftool zip> <version> <sha256>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

static class Tests
{
    static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "ok    " : "FAIL  ") + what);
        if (!ok) Environment.ExitCode = 1;
    }

    static bool Throws(Action a)
    {
        try { a(); return false; }
        catch (InvalidDataException) { return true; }
    }

    [ThreadStatic] static List<string> Said; // per thread, because the groups run side by side

    // Runs an operation exactly as ToolForm does. Fields are given as name, value, name, value...
    static int Do(Op op, string[] fields, string target, bool backup = false, string save = null, string filterTag = "", string filterText = "")
    {
        var given = new Dictionary<string, string>();
        foreach (var f in op.Fields) given[f.Name] = f.Default;
        for (int i = 0; i < fields.Length; i += 2) { if (!given.ContainsKey(fields[i])) throw new Exception("No field " + fields[i]); given[fields[i]] = fields[i + 1]; }
        var args = ToolForm.Build(op, n => given[n], Ops.Filter(filterTag, filterText), backup, true, new[] { target });
        var said = Said = new List<string>();
        return ExifTool.Stream(args, l => { lock (said) said.Add(l); }, save, p => { });
    }

    static string Get(string file, string tag) { return ExifTool.Value(file, tag); }

    static string Picture(string path, int size = 8)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        using (var bmp = new System.Drawing.Bitmap(size, size)) bmp.Save(path, System.Drawing.Imaging.ImageFormat.Jpeg);
        return path;
    }

    static readonly string[] none = new string[0];

    static void Editing(string temp)
    {
        string dir = Path.Combine(temp, "caf\u00e9 100% $HOME"), a = Picture(Path.Combine(dir, "a.jpg"));
        string text = "Line 1 \u65e5\u672c\r\nC:\\new \"q\" $x -y=z";
        Do(Ops.Details, new[] { "Title", "T", "Author", "Ann; Bo", "Description", text, "Keywords", "one, two; three", "Rating", "4" }, a, true);
        Check(Get(a, "Description") == text.Replace("\r\n", "\n") && Get(a, "XMP:Creator") == "Ann; Bo" && Get(a, "Rating") == "4", "common details round trip");
        Do(Ops.SetTag, new[] { "Tag", "Subject", "Value", "four; five", "Action", "Add to the list" }, a, true);
        Do(Ops.SetTag, new[] { "Tag", "Subject", "Value", "five", "Action", "Remove from the list" }, a, true);
        Check(Get(a, "Subject") == "one, two; three; four", "list items add and remove");
        Do(Ops.SetTag, new[] { "Tag", "Title", "Value", "other", "Action", "Set only if missing" }, a, true);
        Check(Get(a, "Title") == "T", "set only if missing keeps the value");
        Check(ExifTool.Read(a).Any(t => t.Name == "Creator" && t.Id == "Creator") && ExifTool.Read(a).Any(t => t.Name == "File Name" && t.Id == "FileName"), "tag names are paired");
        Check(File.Exists(a + "_original"), "backup is made");
        string sum = new string('a', 64);
        var release = AppUpdate.Parse("{\"tag_name\": \"v1.10.2\", \"assets\": [{\"digest\": \"sha256:" + sum + "\"}], \"body\": \"\\\"tag_name\\\": \\\"v9.9.9\\\"\"}");
        Check(release[0] == "1.10.2" && release[1] == sum, "a GitHub release is read");
        ExifTool.LoadWritable();
        Func<string, string, string, bool> can = (file, group, id) => ExifTool.CanWrite(file, new Tag { Group = group, Id = id });
        Check(can(a, "IFD0", "Model") && can(a, "System", "FileName") && !can(a, "System", "FileSize") && !can(a, "File", "ImageWidth") && !can("x.mp3", "ID3v2_3", "Title"), "editable values are recognised");
        Do(Ops.DeleteTag, new[] { "Tag", "Title" }, a, true);
        Check(Get(a, "Title") == null, "delete tag");

        string b = Picture(Path.Combine(dir, "b 5%.jpg"));
        Do(Ops.CopyFrom, new[] { "Copy from", a }, b);
        Check(Get(b, "Rating") == "4" && !File.Exists(b + "_original"), "copy from another file, no backup when off");
        Do(Ops.CopyFrom, new[] { "Copy from", b, "Tags", "Rating" }, Picture(Path.Combine(dir, "b2.jpg")));
        Check(Get(Path.Combine(dir, "b2.jpg"), "Rating") == "4" && Get(Path.Combine(dir, "b2.jpg"), "Subject") == null, "copy chosen tags, percent in source name");
        Check(Throws(() => Do(Ops.CopyFrom, new[] { "Copy from", "C:\\50%done.jpg" }, a)), "a path ExifTool would misread is refused");

        Do(Ops.Restore, none, a);
        Check(Get(a, "Rating") == null && !File.Exists(a + "_original"), "restore original");
        Do(Ops.SetTag, new[] { "Tag", "Artist", "Value", "X" }, a, true);
        Do(Ops.DeleteBackups, none, a);
        Check(Get(a, "Artist") == "X" && !File.Exists(a + "_original"), "delete backups keeps the edit");
    }

    static void Places(string temp)
    {
        string dir = Path.Combine(temp, "places 100% $HOME"), a = Picture(Path.Combine(dir, "a.jpg"));
        Do(Ops.SetTag, new[] { "Tag", "Artist", "Value", "X" }, a);
        Do(Ops.SetLocation, new[] { "Coordinates", "-33.5, 151.25", "Altitude in meters (optional)", "-12" }, a);
        Check(Get(a, "GPSPosition#") == "-33.5 151.25" && Get(a, "GPSAltitude#") == "-12", "set location");
        Do(Ops.SetTag, new[] { "Tag", "City", "Value", "Paris" }, a);
        Do(Ops.SetTag, new[] { "Tag", "XMP-iptcExt:LocationShownCity", "Value", "Paris" }, a);
        string track = Path.Combine(temp, "out.gpx");
        Do(Ops.SetTag, new[] { "Tag", "GPSDateStamp", "Value", "2024:01:02" }, a);
        Do(Ops.SetTag, new[] { "Tag", "GPSTimeStamp", "Value", "03:04:05" }, a);
        Do(Ops.ExportTrack, none, dir, false, track);
        var gpx = new System.Xml.XmlDocument();
        gpx.Load(track);
        Check(gpx.GetElementsByTagName("trkpt").Count == 1 && gpx.GetElementsByTagName("time")[0].InnerText == "2024-01-02T03:04:05Z", "export track");
        Do(Ops.RemoveLocation, none, a);
        Check(!ExifTool.Read(a).Any(t => t.Id.StartsWith("GPS") || t.Value.Contains("Paris")) && Get(a, "Artist") == "X", "remove location only");

        Do(Ops.SetDates, new[] { "Date and time", "2024-01-31 23:30:00" }, a);
        Do(Ops.ShiftDates, new[] { "Hours", "1", "Days", "1" }, a);
        Check(Get(a, "DateTimeOriginal") == "2024:02:02 00:30:00", "shift dates");
        Do(Ops.FileDates, none, a);
        Check(File.GetLastWriteTime(a) == new DateTime(2024, 2, 2, 0, 30, 0) && File.GetCreationTime(a) == new DateTime(2024, 2, 2, 0, 30, 0), "file dates from date taken");
        string log = Path.Combine(temp, "log.gpx");
        File.WriteAllText(log, "<gpx><trk><trkseg><trkpt lat=\"10\" lon=\"20\"><time>2024-02-01T23:30:00Z</time></trkpt><trkpt lat=\"11\" lon=\"21\"><time>2024-02-01T23:31:00Z</time></trkpt></trkseg></trk></gpx>");
        Do(Ops.Geotag, new[] { "Track file", log, "Camera time zone", "+01:00", "Clock slow by (seconds)", "30" }, a);
        Check(Get(a, "GPSLatitude#") == "10.5", "geotag with time zone and clock offset");
    }

    static void Exporting(string temp)
    {
        string dir = Path.Combine(temp, "export caf\u00e9 100% $HOME"), a = Picture(Path.Combine(dir, "a.jpg")), b = Picture(Path.Combine(dir, "b.jpg"));
        Do(Ops.SetTag, new[] { "Tag", "Artist", "Value", "X" }, a);
        string csv = Path.Combine(temp, "x.csv"), json = Path.Combine(temp, "x.json");
        Do(Ops.Report, none, dir, false, csv);
        Do(Ops.Report, new[] { "Format", "JSON", "Tags", "Artist, Model" }, dir, false, json);
        File.WriteAllText(csv, File.ReadAllText(csv).Replace(",X,", ",Zo\u00eb,"), new System.Text.UTF8Encoding(true));
        Do(Ops.Import, new[] { "CSV or JSON file", csv }, dir);
        Check(Get(a, "Artist") == "Zo\u00eb" && File.Exists(a), "CSV export, edit, import");
        Do(Ops.Import, new[] { "CSV or JSON file", json }, dir);
        Check(Get(a, "Artist") == "X", "JSON export and import");
        foreach (string f in new[] { "XML", "HTML", "Text" }) { Do(Ops.Report, new[] { "Format", f }, dir, false, json); Check(File.ReadAllText(json).Contains("Artist"), f + " export"); }
        Check(Throws(() => Do(Ops.ExportTrack, none, b, false, csv)) && File.ReadAllText(csv).Contains("Zo"), "nothing to export keeps the old file");

        Do(Ops.SetFromFile, new[] { "File", b }, a);
        string saved = Path.Combine(temp, "out 100% $x");
        Do(Ops.Extract, new[] { "Save in", saved }, a);
        Check(File.ReadAllBytes(Path.Combine(saved, "a_ThumbnailImage.jpg")).SequenceEqual(File.ReadAllBytes(b)), "thumbnail set and extracted");
        Do(Ops.Sidecar, none, a);
        Check(Get(Path.Combine(dir, "a.xmp"), "Artist") == "X" || Get(Path.Combine(dir, "a.xmp"), "XMP-tiff:Artist") == "X", "sidecar");
        Do(Ops.Compare, new[] { "Compare with", b }, a);
        Check(Said.Any(l => l.StartsWith("<")) && Said.Any(l => l.StartsWith(">")), "compare");
        Do(Ops.Validate, none, a);
        Check(Said.Any(l => l.Contains("Warning") || l == "OK"), "validate");
        Do(Ops.Repair, none, a);
        Check(Get(a, "Artist") == "X", "rebuild keeps tags");

        Do(Ops.Command, new[] { "Options", "exiftool -Artist=\"Q R\" -overwrite_original" }, a, true);
        Do(Ops.Command, new[] { "Options", "-s3 -Artist" }, a);
        Check(Said.Contains("Q R"), "any command");
        Do(Ops.Command, new[] { "Options", "-ver", "Add the chosen files to the command", "" }, a);
        Check(Said.Single() == ExifTool.Current(), "command without files");
        string config = Path.Combine(temp, "my config.cfg");
        File.WriteAllText(config, "%Image::ExifTool::UserDefined = ('Image::ExifTool::Composite' => { MyTag => { Require => 'Artist', ValueConv => '\"my $val[0]\"' } }); 1;");
        Do(Ops.Command, new[] { "Options", "-config \"" + config + "\" -s3 -MyTag" }, a);
        Check(Said.Contains("my Q R"), "command with a config file");

        Do(Ops.SetTag, new[] { "Tag", "Copyright", "Value", "me" }, dir, false, null, "Artist", "q r");
        Check(Get(a, "Copyright") == "me" && Get(b, "Copyright") != "me", "filter limits the change");
        Do(Ops.SetTag, new[] { "Tag", "Copyright", "Value", "no" }, a, false, null, "Artist", "/;die;$x@y'\"\\");
        Check(Get(a, "Copyright") == "me", "filter text is never run as code");

        Do(Ops.SetDates, none, a);
        Do(Ops.RemoveAll, none, a);
        Check(Get(a, "Artist") == null && Get(a, "DateTimeOriginal") == null, "remove all");
    }

    static void Sorting(string temp)
    {
        string dir = Path.Combine(temp, "to sort 100% $HOME"), a = Picture(Path.Combine(dir, "a.jpg"));
        Do(Ops.SetDates, new[] { "Date and time", "2024-03-04 05:06:07" }, dir);
        Do(Ops.SetTag, new[] { "Tag", "Model", "Value", "Cam/1" }, dir);
        string box = Path.Combine(temp, "sort 5% $a");
        Do(Ops.Sort, new[] { "Destination", box, "Folders", "{camera}\\{year}-{month}", "Copy instead of moving", "yes" }, a);
        var copy = Directory.Exists(box) ? Directory.GetFiles(box, "*", SearchOption.AllDirectories) : none;
        Check(copy.Length == 1 && copy[0].EndsWith("\\2024-03\\a.jpg") && File.Exists(a), "sort by copying: " + string.Join("|", copy) + " " + string.Join("|", Said));
        Do(Ops.Sort, new[] { "Destination", box, "Folders", "{year}" }, a);
        Check(File.Exists(Path.Combine(box, "2024", "a.jpg")) && !File.Exists(a), "sort by moving");
        Check(Said.Select(ToolForm.ParseMove).Any(m => m != null && m[0] == a && m[1] == Path.Combine(box, "2024", "a.jpg")), "moves are reported");
    }

    static void Renaming(string temp)
    {
        string many = Path.Combine(temp, "many");
        for (int i = 0; i < 3; i++) Picture(Path.Combine(many, i + ".jpg"));
        Do(Ops.SetDates, new[] { "Date and time", "2024-03-04 05:06:07" }, many);
        Do(Ops.Rename, none, many);
        Check(Directory.GetFiles(many).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).SequenceEqual(new[] { "2024-03-04_050607-1.jpg", "2024-03-04_050607-2.jpg", "2024-03-04_050607.jpg" }), "same names never overwrite: " + string.Join("|", Directory.GetFiles(many).Select(Path.GetFileName)));
        Do(Ops.Rename, new[] { "New name", "Trip 5% $x {number}" }, many);
        Check(File.Exists(Path.Combine(many, "Trip 5% $x 001.jpg")) && File.Exists(Path.Combine(many, "Trip 5% $x 003.jpg")), "numbered names: " + string.Join("|", Directory.GetFiles(many).Select(Path.GetFileName)));
        File.SetLastWriteTime(Picture(Path.Combine(many, "z", "n.jpg")), new DateTime(2020, 1, 2));
        Do(Ops.Rename, new[] { "New name", "{date}", "If there is no taken date, use the modified date", "yes" }, Path.Combine(many, "z"));
        Check(File.Exists(Path.Combine(many, "z", "2020-01-02.jpg")), "modified date as fallback");
    }

    static void Stopping(string temp)
    {
        System.Diagnostics.Process started = null;
        var slow = System.Threading.Tasks.Task.Run(() => ExifTool.Stream(new[] { "-if", "sleep 60", "-filename", temp }, l => { }, null, p => started = p));
        System.Threading.Thread.Sleep(2500);
        ExifTool.Kill(started);
        Check(slow.Wait(8000), "stop ends the command");
    }

    static void Main(string[] args)
    {
        string zip = args[0], version = args[1], sha = args[2];
        string temp = Path.Combine(Path.GetTempPath(), "exiftool-menu-test-" + Guid.NewGuid().ToString("N"));
        ExifTool.Root = Path.Combine(temp, "exiftool");
        Directory.CreateDirectory(ExifTool.Root);
        try
        {
            string a = new string('a', 64), b = new string('b', 64);
            string sums = "SHA2-256(exiftool-1.0_32.zip)= " + a + "\nSHA2-256(exiftool-1.0_64.zip)= " + b + "\n";
            Check(ExifTool.Checksum(sums, "exiftool-1.0_64.zip") == b, "picks the right checksum");
            Check(Throws(() => ExifTool.Checksum(sums, "exiftool-2.0_64.zip")), "missing checksum is refused");
            Check(ExifTool.Parse("G\tName\ta\tb\r\njunk\r\n").Single().Value == "a\tb", "tab inside a value is kept");
            Check(Setup.Extensions.Distinct().Count() == Setup.Extensions.Length, "no duplicate file types");

            string old = Path.Combine(ExifTool.Root, "9.99");
            Directory.CreateDirectory(old);
            File.WriteAllText(Path.Combine(old, "exiftool.exe"), "old");
            Check(Throws(() => ExifTool.InstallZip(zip, version, a)) && ExifTool.Current() == "9.99", "bad checksum keeps the old version");
            Check(Throws(() => ExifTool.InstallZip(zip, "99.99", sha)) && ExifTool.Current() == "9.99", "wrong version keeps the old version");
            ExifTool.InstallZip(zip, version, sha);
            Check(ExifTool.Current() == version && !Directory.Exists(old), "upgrade replaces the old version");

            string odd = Path.Combine(temp, "caf\u00e9 \u65e5\u672c \ud83d\ude00 100% & 'x' [1].png");
            using (var bmp = new System.Drawing.Bitmap(3, 2)) bmp.Save(odd);
            var tags = ExifTool.Read(odd);
            Check(tags.Any(t => t.Name == "File Name" && t.Value == Path.GetFileName(odd)), "awkward file name is read back intact");
            Check(tags.Any(t => t.Name == "Image Size" && t.Value == "3x2"), "image size is read");
            System.Threading.Tasks.Parallel.Invoke(() => Editing(temp), () => Places(temp), () => Exporting(temp), () => Sorting(temp), () => Renaming(temp), () => Stopping(temp));
        }
        finally { Directory.Delete(temp, true); }
    }
}
