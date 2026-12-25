// The ExifTool jobs behind the viewer's menus. Each Op describes its form and the ExifTool arguments it runs; ToolForm shows and runs any of them.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

enum Kind { Text, Area, Pick, Combo, Check, Open, Save, Folder }

class Field
{
    public string Name, Default = "";
    public Kind Kind;
    public string[] Choices;
    public bool Short; // shares a row with the short fields next to it

    public Field(string name, Kind kind = Kind.Text, string value = "", params string[] choices)
    {
        Name = name; Kind = kind; Choices = choices;
        Default = value == "" && kind == Kind.Pick ? choices[0] : value;
    }
}

class Op
{
    public string Title, Hint, Confirm, SaveTo, Verb = "Save";
    public Field[] Fields = new Field[0];
    public Func<Func<string, string>, IEnumerable<string>> Args; // gets field values by name; a ticked box is "yes"
    public bool Writes;           // changes file contents: offers the backup option
    public bool Renames;          // always previewed first
    public bool NoFilter;
    public bool Raw;              // the answer is ExifTool's own text
    public bool Changes { get { return Writes || Renames || Confirm != null || this == Ops.Command || this == Ops.Restore || this == Ops.FileDates; } }
}

static class Ops
{
    const string Sep = "; ";

    static readonly Field TagField = new Field("Tag"), ValueField = new Field("Value", Kind.Area);

    public static readonly Op Details = new Op
    {
        Title = "Edit common details", Writes = true,
        Hint = "Empty boxes are left as they are. Separate authors or keywords with a semicolon.",
        Fields = new[] { new Field("Title"), new Field("Author"), new Field("Description", Kind.Area), new Field("Keywords"), new Field("Copyright") { Short = true },
            new Field("Rating", Kind.Pick, "", "No change", "0", "1", "2", "3", "4", "5") { Short = true } },
        Args = get =>
        {
            var tags = new[] { "Title:Title", "Author:MWG:Creator", "Description:MWG:Description", "Keywords:MWG:Keywords", "Copyright:MWG:Copyright", "Rating:MWG:Rating" }
                .Select(p => p.Split(new[] { ':' }, 2)).Where(p => get(p[0]) != "" && get(p[0]) != "No change")
                .Select(p => "-" + p[1] + "=" + Esc(get(p[0]))).ToList();
            if (tags.Count == 0) throw new InvalidDataException("Fill in at least one box.");
            return new[] { "-use", "MWG", "-ec", "-sep", Sep }.Concat(tags);
        }
    };

    public static readonly Op SetTag = new Op
    {
        Title = "Set any tag", Writes = true,
        Hint = "Name a tag, such as Artist or XMP-dc:Creator. Separate list items with a semicolon and a space.",
        Fields = new[] { TagField, ValueField,
            new Field("Action", Kind.Pick, "", "Replace the value", "Add to the list", "Remove from the list", "Set only if missing") },
        Args = get =>
        {
            string action = get("Action"), sign = action == "Add to the list" ? "+=" : action == "Remove from the list" ? "-=" : "=";
            if (get("Value") == "") throw new InvalidDataException("Type a value. To remove a tag, use Delete a tag or group.");
            var args = new List<string> { "-ec", "-sep", Sep };
            if (action == "Set only if missing") args.AddRange(new[] { "-wm", "cg" });
            args.Add("-" + TagName(get("Tag")) + sign + Esc(get("Value")));
            return args;
        }
    };

    public static readonly Op SetFromFile = new Op
    {
        Title = "Set a tag from a file", Writes = true,
        Hint = "Stores a file's contents in a tag, for example a thumbnail, a cover image or a color profile.",
        Fields = new[] { new Field("Tag", Kind.Combo, "ThumbnailImage", "ThumbnailImage", "PreviewImage", "CoverArt", "ICC_Profile", "XMP"), new Field("File", Kind.Open) },
        Args = get => new[] { "-" + TagName(get("Tag")) + "<=" + PlainPath(Need(get, "File")) }
    };

    public static readonly Op DeleteTag = new Op
    {
        Title = "Delete a tag or group", Verb = "Delete", Writes = true,
        Hint = "Use a tag name such as Artist, or a whole group such as XMP:all.",
        Fields = new[] { TagField },
        Args = get => new[] { "-" + TagName(get("Tag")) + "=" }
    };

    public static readonly Op CopyFrom = new Op
    {
        Title = "Copy metadata from another file", Verb = "Copy", Writes = true,
        Hint = "Leave Tags as all, or list the ones to copy, such as Artist, Copyright, GPS:all.",
        Fields = new[] { new Field("Copy from", Kind.Open), new Field("Tags", Kind.Text, "all") },
        Args = get => new[] { "-TagsFromFile", PlainPath(Need(get, "Copy from")) }
            .Concat(get("Tags").ToLowerInvariant() == "all" ? new[] { "-all:all" } : TagList(get("Tags")))
    };

    public static readonly Op RemoveAll = new Op
    {
        Title = "Remove all metadata", Verb = "Remove", Writes = true,
        Hint = "In a PDF, removed metadata can still be recovered. For camera RAW files, removing everything is not recommended.",
        Fields = new[] { new Field("Keep color information", Kind.Check, "yes"), new Field("Keep photo rotation", Kind.Check, "yes") },
        Args = get =>
        {
            var args = new List<string> { "-all=" };
            if (get("Keep color information") != "") args.AddRange(new[] { "-TagsFromFile", "@", "-ColorSpaceTags", "-ICC_Profile" });
            if (get("Keep photo rotation") != "") args.AddRange(new[] { "-TagsFromFile", "@", "-Orientation" });
            return args;
        }
    };

    public static readonly Op RemoveLocation = new Op
    {
        Title = "Remove location", Verb = "Remove", Writes = true,
        Hint = "Removes GPS data and place names. Location text typed into a title, caption or file name stays.",
        Args = get => new[] { "-gps*=", "-XMP:Geotag=", "-QuickTime:LocationInformation=", "-Location=", "-LocationName=", "-Sub-location=", "-City=", "-State=", "-Province-State=",
            "-Country=", "-CountryCode=", "-Country-PrimaryLocationName=", "-Country-PrimaryLocationCode=", "-XMP-iptcExt:LocationShown=", "-XMP-iptcExt:LocationCreated=" }
    };

    public static readonly Op Restore = new Op
    {
        Title = "Restore originals from backups", Verb = "Restore", NoFilter = true,
        Hint = "Puts back each file's _original backup, undoing every edit made since that backup. Files without a backup are left alone.",
        Args = get => new[] { "-restore_original" }
    };

    public static readonly Op DeleteBackups = new Op
    {
        Title = "Delete backups", Verb = "Delete", NoFilter = true, Confirm = "Permanently delete the _original backups of these files? This cannot be undone.",
        Hint = "Deletes the _original backup files and keeps the edited files.",
        Args = get => new[] { "-delete_original!" }
    };

    public static readonly Op ShiftDates = new Op
    {
        Title = "Shift dates", Verb = "Shift", Writes = true,
        Hint = "Moves dates by a fixed amount, for example when the camera clock was an hour off.",
        Fields = new[] { new Field("Dates", Kind.Pick, "", "Taken, created and modified dates in the file", "All dates inside a video", "The file's modified date in Windows"),
            new Field("Direction", Kind.Pick, "", "Later", "Earlier"),
            new Field("Days", Kind.Text, "0") { Short = true }, new Field("Hours", Kind.Text, "0") { Short = true }, new Field("Minutes", Kind.Text, "0") { Short = true }, new Field("Seconds", Kind.Text, "0") { Short = true } },
        Args = get =>
        {
            var n = new[] { "Days", "Hours", "Minutes", "Seconds" }.Select(f => Whole(get, f)).ToArray();
            if (n.All(v => v == 0)) throw new InvalidDataException("Enter how far to move the dates.");
            string tag = get("Dates").StartsWith("All") ? "QuickTime:Time:All" : get("Dates").StartsWith("The") ? "FileModifyDate" : "AllDates";
            return new[] { "-" + tag + (get("Direction") == "Later" ? "+=" : "-=") + string.Format("0:0:{0} {1}:{2}:{3}", n[0], n[1], n[2], n[3]) };
        }
    };

    public static readonly Op SetDates = new Op
    {
        Title = "Set the date taken", Writes = true,
        Hint = "Sets the taken, created and modified dates stored in the file.",
        Fields = new[] { new Field("Date and time", Kind.Text, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)) },
        Args = get =>
        {
            DateTime d;
            if (!DateTime.TryParseExact(get("Date and time"), new[] { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
                throw new InvalidDataException("Type the date like 2026-12-24 15:30:00.");
            return new[] { "-AllDates=" + d.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture) };
        }
    };

    public static readonly Op FileDates = new Op
    {
        Title = "Match Windows dates to the date taken", Verb = "Set dates",
        Hint = "Changes the created and modified dates that File Explorer shows. Files without a taken date are left alone.",
        Args = get => new[] { "-FileModifyDate<CreateDate", "-FileCreateDate<CreateDate", "-FileModifyDate<DateTimeOriginal", "-FileCreateDate<DateTimeOriginal" }
    };

    public static readonly Op SetLocation = new Op
    {
        Title = "Set location", Writes = true,
        Hint = "Type coordinates as latitude, longitude, the way Google Maps copies them: 48.8584, 2.2945",
        Fields = new[] { new Field("Coordinates"), new Field("Altitude in meters (optional)") },
        Args = get =>
        {
            var c = get("Coordinates").Split(',').Select(s => s.Trim()).ToArray();
            double lat, lon, alt = 0;
            if (c.Length != 2 || !Number(c[0], out lat) || !Number(c[1], out lon) || Math.Abs(lat) > 90 || Math.Abs(lon) > 180)
                throw new InvalidDataException("Type coordinates like 48.8584, 2.2945.");
            string a = get("Altitude in meters (optional)");
            if (a != "" && !Number(a, out alt)) throw new InvalidDataException("Type the altitude as a number, such as 35.");
            var args = new List<string> { "-GPSLatitude=" + c[0], "-GPSLatitudeRef=" + c[0], "-GPSLongitude=" + c[1], "-GPSLongitudeRef=" + c[1],
                "-QuickTime:GPSCoordinates=" + c[0] + ", " + c[1] + (a == "" ? "" : ", " + a) };
            if (a != "") args.AddRange(new[] { "-GPSAltitude=" + a.TrimStart('-'), "-GPSAltitudeRef=" + a });
            return args;
        }
    };

    public static readonly Op Geotag = new Op
    {
        Title = "Geotag from a GPS track", Verb = "Add locations", Writes = true,
        Hint = "Matches the time each photo was taken to a track recorded by a phone, watch or GPS (GPX, KML, NMEA, IGC, FIT and others).",
        Fields = new[] { new Field("Track file", Kind.Open), new Field("Camera time zone", Kind.Text, DateTime.Now.ToString("zzz", CultureInfo.InvariantCulture)) { Short = true },
            new Field("Clock slow by (seconds)", Kind.Text, "0") { Short = true } },
        Args = get =>
        {
            string zone = get("Camera time zone");
            if (!Regex.IsMatch(zone, @"^[+-]\d\d:\d\d$")) throw new InvalidDataException("Type the time zone like +01:00 or -05:00.");
            int slow;
            if (!int.TryParse(get("Clock slow by (seconds)"), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out slow))
                throw new InvalidDataException("Type whole seconds. Use a minus sign if the camera clock was fast.");
            return new[] { "-geotag", Need(get, "Track file"), "-geosync=" + slow.ToString(CultureInfo.InvariantCulture), "-Geotime<${DateTimeOriginal}" + zone };
        }
    };

    public static readonly Op ExportTrack = new Op
    {
        Title = "Export a GPS track", Verb = "Export", SaveTo = "Save as",
        Hint = "Makes a GPX track from geotagged photos, or from videos that recorded GPS.",
        Fields = new[] { new Field("Save as", Kind.Save, "", "GPX track|*.gpx") },
        Args = get => new[] { "-ee3", "-api", "LargeFileSupport=1", "-fileOrder", "GPSDateTime", "-if", "defined $GPSLatitude", "-p", GpxFormat() }
    };

    public static readonly Op Rename = new Op
    {
        Title = "Rename files", Verb = "Rename", Renames = true,
        Hint = "Use {date} {time} {name} {camera} {number}, or any tag such as {Artist}. Extensions stay the same.",
        Fields = new[] { new Field("New name", Kind.Combo, "{date}_{time}", "{date}_{time}", "{date}_{time}_{name}", "{date}_{camera}_{number}"),
            new Field("If there is no taken date, use the modified date", Kind.Check) },
        Args = get =>
        {
            string name = Need(get, "New name");
            if (name.IndexOfAny("\\/:*?\"<>|".ToCharArray()) >= 0) throw new InvalidDataException("A file name can't contain \\ / : * ? \" < > |");
            return Dated("-FileName<%d" + Template(name) + "%-c.%e", get("If there is no taken date, use the modified date") != "");
        }
    };

    public static readonly Op Sort = new Op
    {
        Title = "Sort into folders", Verb = "Move", Renames = true,
        Hint = "Use {year} {month} {day} {date} {camera}, or any tag such as {Artist}.",
        Fields = new[] { new Field("Destination", Kind.Folder), new Field("Folders", Kind.Combo, "{year}\\{year}-{month}", "{year}\\{year}-{month}", "{year}\\{date}", "{camera}", "{camera}\\{year}"),
            new Field(ToolForm.CopyBox, Kind.Check), new Field("If there is no taken date, use the modified date", Kind.Check) },
        Args = get =>
        {
            string folders = Need(get, "Folders").Trim('\\', '/');
            if (folders.IndexOfAny(":*?\"<>|".ToCharArray()) >= 0 || folders.Split('\\', '/').Contains("..")) throw new InvalidDataException("A folder name can't contain : * ? \" < > | or ..");
            string to = Literal(Need(get, "Destination").Replace('\\', '/').TrimEnd('/')) + "/" + Template(folders.Replace('\\', '/')) + "/%f%-c.%e";
            return (get(ToolForm.CopyBox) != "" ? new[] { "-o", "." } : new string[0])
                .Concat(Dated("-FileName<" + to, get("If there is no taken date, use the modified date") != ""));
        }
    };

    public static readonly Op Report = new Op
    {
        Title = "Export metadata", Verb = "Export", SaveTo = "Save as",
        Hint = "Saves everything to one file. To export only some tags, list them, such as Model, DateTimeOriginal.",
        Fields = new[] { new Field("Format", Kind.Pick, "", "CSV (spreadsheet)", "JSON", "XML", "HTML", "Text"), new Field("Tags"),
            new Field("Save as", Kind.Save, "", "All files|*.*") },
        Args = get =>
        {
            string f = get("Format");
            return (f[0] == 'C' ? new[] { "-csv", "-G1" } : f == "JSON" ? new[] { "-j", "-G1", "-struct" } : f == "XML" ? new[] { "-X" } : f == "HTML" ? new[] { "-h", "-a", "-G1" } : new[] { "-a", "-G1" })
                .Concat(TagList(get("Tags")));
        }
    };

    public static readonly Op Import = new Op
    {
        Title = "Import edits from CSV or JSON", Verb = "Import", Writes = true,
        Hint = "Export first, edit the values, then import. Files are matched by the SourceFile column. Read-only values and file names are skipped.",
        Fields = new[] { new Field("CSV or JSON file", Kind.Open) },
        Args = get =>
        {
            string file = Need(get, "CSV or JSON file");
            return new[] { (Path.GetExtension(file).ToLowerInvariant() == ".json" ? "-json=" : "-csv=") + file, "--File:all", "--System:all", "--Composite:all" };
        }
    };

    public static readonly Op Extract = new Op
    {
        Title = "Extract embedded content", Verb = "Extract",
        Hint = "Saves content stored inside the files. Existing files are never overwritten.",
        Fields = new[] { new Field("What", Kind.Pick, "", "Previews, thumbnails and cover art", "Color profile", "XMP block"), new Field("Save in", Kind.Folder) },
        Args = get => new[] { "-a", "-b", "-W", PlainPath(Need(get, "Save in")).Replace('\\', '/').TrimEnd('/') + "/%f_%t%-c.%s",
            get("What")[0] == 'P' ? "-Preview:All" : get("What")[0] == 'C' ? "-ICC_Profile" : "-XMP" }
    };

    public static readonly Op Sidecar = new Op
    {
        Title = "Create XMP sidecar files", Verb = "Create",
        Hint = "Makes a .xmp file with the same name next to each file. Existing .xmp files are never overwritten.",
        Args = get => new[] { "-o", "%d%f.xmp", "-TagsFromFile", "@", "-all>XMP:all" }
    };

    public static readonly Op Compare = new Op
    {
        Title = "Compare metadata", Verb = "Compare", Raw = true, Hint = "Lists only the differences. Lines with < are from your file, and lines with > are from the other file.",
        Fields = new[] { new Field("Compare with", Kind.Open) },
        Args = get => new[] { "-a", "-G1", "-diff", PlainPath(Need(get, "Compare with")) }
    };

    public static readonly Op Validate = new Op
    {
        Title = "Check for metadata problems", Verb = "Check", Raw = true, Hint = "Changes nothing. Minor warnings are common and usually harmless.",
        Args = get => new[] { "-validate", "-warning", "-error", "-a", "-s3" }
    };

    public static readonly Op Repair = new Op
    {
        Title = "Rebuild damaged metadata (JPEG)", Verb = "Rebuild", Writes = true,
        Hint = "Rebuilds a JPEG's metadata from what can still be read. Anything unreadable is lost, so keep the backup.",
        Args = get => new[] { "-ext", "jpg", "-ext", "jpeg", "-all=", "-TagsFromFile", "@", "-all:all", "-unsafe", "-ICC_Profile" }
    };

    public static readonly Op Command = new Op
    {
        Title = "Run any ExifTool command", Verb = "Run", Raw = true,
        Hint = "Type options as in the ExifTool manual, without the word exiftool. This can change files, and ExifTool only skips its backup if you add -overwrite_original.",
        Fields = new[] { new Field("Options", Kind.Area), new Field("Add the chosen files to the command", Kind.Check, "yes") },
        Args = get => Split(get("Options"))
    };

    // Every argument is one line of ExifTool's argument file, so text values travel escaped (-ec).
    internal static string Esc(string s)
    {
        return s.Replace("\\", "\\\\").Replace("\r\n", "\n").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t");
    }

    internal static string Unesc(string s)
    {
        return Regex.Replace(s, @"\\(x[0-9a-fA-F]{2}|.)", m =>
        {
            string c = m.Groups[1].Value;
            return c == "n" ? "\n" : c == "r" ? "\r" : c == "t" ? "\t" : c.Length == 3 ? ((char)Convert.ToInt32(c.Substring(1), 16)).ToString() : c;
        });
    }

    static string TagName(string tag)
    {
        if (!Regex.IsMatch(tag, @"^[\w*?][\w:*?-]*#?$")) throw new InvalidDataException("Type a tag name such as Artist or XMP-dc:Creator.");
        return tag;
    }

    static string[] TagList(string tags)
    {
        return tags.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(t => "-" + TagName(t)).ToArray();
    }

    static string Need(Func<string, string> get, string field)
    {
        if (get(field) == "") throw new InvalidDataException("Fill in: " + field);
        return get(field);
    }

    static int Whole(Func<string, string> get, string field)
    {
        int n;
        if (!int.TryParse(get(field), NumberStyles.None, CultureInfo.InvariantCulture, out n)) throw new InvalidDataException(field + " must be a whole number, 0 or more.");
        return n;
    }

    static bool Number(string s, out double n)
    {
        return double.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out n);
    }

    static string Literal(string s) { return PlainPath(s).Replace("$", "$$"); }

    // ExifTool expands codes such as %d in these paths and has no way to escape them.
    static string PlainPath(string s)
    {
        var m = Regex.Match(s, @"%[-+]?\d*[.:]?\d*[lun]?[dDfFeEtgsocC]");
        if (m.Success) throw new InvalidDataException("ExifTool can't use \"" + m.Value + "\" in this name, because it has a special meaning. Choose or rename to something without it.");
        return s;
    }

    // {date} and friends to ExifTool syntax. DATE stands for the date tag, filled in by Dated.
    internal static string Template(string s)
    {
        var dates = new Dictionary<string, string> { { "date", "%Y-%m-%d" }, { "time", "%H%M%S" }, { "year", "%Y" }, { "month", "%m" }, { "day", "%d" } };
        return Regex.Replace(s, @"\{([^{}]*)\}|[^{]+|\{", m =>
        {
            string key = m.Groups[1].Value, format;
            if (!m.Groups[1].Success) return Literal(m.Value);
            if (dates.TryGetValue(key, out format)) return "${DATE;DateFmt(\"" + format + "\")}";
            return key == "name" ? "%f" : key == "number" ? "%.3nC" : "${" + (key == "camera" ? "Model" : TagName(key)) + ";}";
        });
    }

    // ExifTool uses the last of these whose tag exists.
    static IEnumerable<string> Dated(string arg, bool modified)
    {
        if (!arg.Contains("${DATE;")) return new[] { arg };
        return new[] { modified ? "FileModifyDate" : null, "CreateDate", "DateTimeOriginal" }.Where(t => t != null).Select(t => arg.Replace("${DATE;", "${" + t + ";"));
    }

    internal static List<string> Split(string line)
    {
        var args = Regex.Matches(line, "(?:\"[^\"]*\"|'[^']*'|[^\\s\"'])+").Cast<Match>()
            .Select(m => Regex.Replace(m.Value, "\"([^\"]*)\"|'([^']*)'", q => q.Groups[1].Value + q.Groups[2].Value).Replace("\r", "").Replace("\n", " ")).ToList();
        if (args.Count > 0 && Regex.IsMatch(args[0], @"^exiftool(\.exe)?$", RegexOptions.IgnoreCase)) args.RemoveAt(0);
        if (args.Count == 0) throw new InvalidDataException("Type at least one option.");
        return args;
    }

    // Text is sent as \x{..} bytes, so nothing the user types can run as part of the Perl expression.
    internal static IEnumerable<string> Filter(string tag, string text)
    {
        if (tag == "" && text == "") return new string[0];
        if (!Regex.IsMatch(tag, @"^\w[\w:-]*$")) throw new InvalidDataException("Type a tag name to filter by, such as Model.");
        return new[] { "-if", "${" + tag + "} =~ /" + string.Concat(Encoding.UTF8.GetBytes(text).Select(b => "\\x{" + b.ToString("x2") + "}")) + "/i" };
    }

    static string GpxFormat()
    {
        string file = Path.Combine(Path.GetTempPath(), "ExifToolMenu-gpx.fmt");
        File.WriteAllText(file, string.Join("\n", new[] {
            "#[HEAD]<?xml version=\"1.0\" encoding=\"utf-8\"?>",
            "#[HEAD]<gpx version=\"1.1\" creator=\"ExifTool Menu\" xmlns=\"http://www.topografix.com/GPX/1/1\">",
            "#[HEAD]<trk><trkseg>",
            "#[IF]  $GPSLatitude $GPSLongitude",
            "#[BODY]<trkpt lat=\"$GPSLatitude#\" lon=\"$GPSLongitude#\">",
            "#[BODY]  <ele>$GPSAltitude#</ele>",
            "#[BODY]  <time>${GPSDateTime#;DateFmt(\"%Y-%m-%dT%H:%M:%SZ\")}</time>",
            "#[BODY]</trkpt>",
            "#[TAIL]</trkseg></trk>",
            "#[TAIL]</gpx>", "" }));
        return file;
    }
}

class ToolForm : BaseForm
{
    readonly Op op;
    readonly List<string> files;
    readonly int current;
    readonly Dictionary<string, Func<string>> values = new Dictionary<string, Func<string>>();
    readonly StackPanel form = new StackPanel { Margin = new Thickness(24, 8, 24, 24) };
    readonly ComboBox scope = Named(new ComboBox(), "Apply to");
    readonly CheckBox subfolders = new CheckBox { Content = "Include subfolders", Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
    readonly CheckBox backup = new CheckBox { Content = "Keep a backup of the original", IsChecked = true, Margin = new Thickness(0, 12, 0, 0), ToolTip = "Saved next to the file, with _original added to its name." };
    readonly TextBox filterTag = Named(new TextBox { Tag = "Tag" }, "Filter tag"), filterText = Named(new TextBox { Tag = "Text" }, "Filter text");
    readonly CheckBox some = new CheckBox { Content = "Only files that match", Margin = new Thickness(0, 12, 0, 0) };
    readonly Grid filter = new Grid { Margin = new Thickness(26, 8, 0, 0) };
    readonly TextBox output = Named(new TextBox { IsReadOnly = true, AcceptsReturn = true, MaxHeight = 220, Margin = new Thickness(24, 0, 24, 24), Padding = new Thickness(6, 8, 0, 0), VerticalContentAlignment = VerticalAlignment.Top,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed }, "Result");
    readonly TextBlock status = Muted("");
    readonly Button run = Primary(""), close = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
    readonly StringBuilder pending = new StringBuilder();
    readonly DispatcherTimer flush = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
    readonly List<string> totals = new List<string>();
    List<string> planned; // the previewed rename, waiting for a go-ahead
    string folder;
    Process running;
    bool busy, stopped, told;
    int seen;

    public bool Changed;
    public string Result;
    public readonly Dictionary<string, string> Moved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public ToolForm(Window owner, Op op, List<string> files, int current, Dictionary<string, string> preset = null)
    {
        this.op = op; this.files = files; this.current = current;
        bool one = op == Ops.SetTag && preset != null; // editing a value from the list: only that value is needed
        Title = one ? "Edit value" : op.Title;
        AsDialog(owner);
        Width = op.Raw && op != Ops.Validate ? 680 : 500;
        MinWidth = 420;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.CanResize;

        if (!one) form.Children.Add(Muted(op.Hint));
        UniformGrid shared = null;
        Control start = null;
        foreach (var field in op.Fields)
        {
            string value;
            if (preset == null || !preset.TryGetValue(field.Name, out value)) value = field.Default;
            Control input;
            var row = MakeField(field, value, out input);
            if (start == null || preset != null && field.Name == "Value") start = input;
            if (one && field.Name == "Value") ((TextBlock)((StackPanel)row).Children[0]).Text = preset["Label"];
            else if (one) continue; // keeps its preset value
            if (one)
            {
                input.MinHeight = 32;
                input.PreviewKeyDown += async (s, e) => { if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; await Go(); } }; // Shift+Enter starts a new line
            }
            if (!field.Short) { shared = null; form.Children.Add(row); continue; }
            if (shared == null) form.Children.Add(shared = new UniformGrid { Rows = 1, Margin = new Thickness(-6, 0, -6, 0) });
            row.Margin = new Thickness(6, row.Margin.Top, 6, 0);
            shared.Children.Add(row);
        }

        scope.Items.Add(Path.GetFileName(files[current]));
        if (files.Count > 1) scope.Items.Add("All " + files.Count + " open files");
        scope.Items.Add("A folder...");
        scope.SelectedIndex = files.Count > 1 && preset == null ? 1 : 0;
        scope.DropDownClosed += delegate { PickScope(); };
        scope.SelectionChanged += delegate { ShowScope(); };
        if (!one || files.Count > 1) form.Children.Add(Labelled("Apply to", scope));
        form.Children.Add(subfolders);
        foreach (var width in new[] { new GridLength(2, GridUnitType.Star), GridLength.Auto, new GridLength(3, GridUnitType.Star) }) filter.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        var word = Muted("contains");
        word.Margin = new Thickness(10, 0, 10, 0);
        word.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(word, 1);
        Grid.SetColumn(filterText, 2);
        foreach (var part in new UIElement[] { filterTag, word, filterText }) filter.Children.Add(part);
        some.Click += delegate { ShowScope(); if (some.IsChecked == true) filterTag.Focus(); };
        form.Children.Add(some);
        form.Children.Add(filter);
        if (op.Writes) form.Children.Add(backup);
        ShowScope();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(run);
        buttons.Children.Add(close);
        status.VerticalAlignment = VerticalAlignment.Center;
        status.Margin = new Thickness(0, 0, 16, 0);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var foot = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        foot.Children.Add(buttons);
        foot.Children.Add(status);
        if (op.Raw && op != Ops.Validate) output.FontFamily = new FontFamily("Cascadia Mono, Consolas"); // ExifTool lines its columns up with spaces
        output.FontSize = 13;

        var body = new DockPanel();
        var scroll = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, MaxHeight = SystemParameters.WorkArea.Height - 340 };
        DockPanel.SetDock(scroll, Dock.Top);
        foreach (var part in new UIElement[] { scroll, output }) body.Children.Add(part);
        Content = WithButtons(body, foot);

        run.Content = Verb;
        run.IsDefault = true;
        run.Click += async delegate { if (busy) Stop(); else await Go(); };
        form.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(delegate { Edited(); }));
        form.AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler(delegate { Edited(); }));
        form.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler(delegate { Edited(); }));
        form.AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler(delegate { Edited(); }));
        Loaded += delegate
        {
            if (start == null) { run.Focus(); return; }
            start.Focus();
            if (start is TextBox) ((TextBox)start).SelectAll();
        };
        Closing += (s, e) => { if (busy) { e.Cancel = true; Tell("Still working. Stop it first."); } };
        Closed += delegate { flush.Stop(); };
        flush.Tick += delegate { Flush(); };
        flush.Start();
    }

    string Verb { get { return op.Renames ? "Preview" : op.Verb; } }

    static StackPanel Labelled(string label, UIElement control)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 5), TextTrimming = TextTrimming.CharacterEllipsis });
        panel.Children.Add(control);
        return panel;
    }

    FrameworkElement MakeField(Field field, string value, out Control input)
    {
        if (field.Kind == Kind.Check)
        {
            var box = new CheckBox { Content = field.Name, IsChecked = value != "", Margin = new Thickness(0, 14, 0, 0) };
            values[field.Name] = () => box.IsChecked == true ? "yes" : "";
            input = box;
            return box;
        }
        if (field.Kind == Kind.Pick || field.Kind == Kind.Combo)
        {
            var combo = Named(new ComboBox { IsEditable = field.Kind == Kind.Combo, ItemsSource = field.Choices, Text = value }, field.Name);
            if (field.Kind == Kind.Pick) combo.SelectedItem = value;
            values[field.Name] = () => (combo.IsEditable ? combo.Text : (string)combo.SelectedItem).Trim();
            input = combo;
            return Labelled(field.Name, combo);
        }
        var text = Named(new TextBox { Text = value.Replace("\r\n", "\n").Replace("\n", "\r\n") }, field.Name);
        values[field.Name] = () => text.Text.Trim();
        input = text;
        if (field.Kind == Kind.Area)
        {
            text.AcceptsReturn = true;
            text.TextWrapping = TextWrapping.Wrap;
            text.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            text.VerticalContentAlignment = VerticalAlignment.Top;
            text.Padding = new Thickness(8, 6, 0, 6);
            text.MinHeight = 72;
            text.MaxHeight = 160;
        }
        if (field.Kind == Kind.Text || field.Kind == Kind.Area) return Labelled(field.Name, text);

        var browse = Named(new Button { Content = "Browse", Margin = new Thickness(8, 0, 0, 0) }, "Browse for " + field.Name);
        browse.Click += delegate { string picked = Browse(field); if (picked != null) text.Text = picked; };
        var line = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        line.Children.Add(browse);
        line.Children.Add(text);
        return Labelled(field.Name, line);
    }

    string Browse(Field field)
    {
        if (field.Kind == Kind.Folder) return PickFolder();
        string format = values.ContainsKey("Format") ? values["Format"]().Split(' ')[0].ToLowerInvariant().Replace("text", "txt") : null;
        var dialog = field.Kind == Kind.Open ? (FileDialog)new OpenFileDialog() : new SaveFileDialog();
        dialog.InitialDirectory = Path.GetDirectoryName(files[current]);
        dialog.Filter = field.Kind == Kind.Open ? "All files|*.*" : format != null ? format.ToUpperInvariant() + "|*." + format : field.Choices[0];
        if (field.Kind == Kind.Save) dialog.FileName = Path.GetFileNameWithoutExtension(files[current]) + "-metadata";
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    string PickFolder() { return Shell.PickFolder(this, folder ?? Path.GetDirectoryName(files[current])); }

    bool WholeFolder { get { return scope.SelectedIndex == scope.Items.Count - 1; } }
    bool Filtered { get { return !op.NoFilter && !OneFile && some.IsChecked == true; } }
    bool OneFile { get { return scope.SelectedIndex == 0; } }

    void PickScope()
    {
        if (!WholeFolder) return;
        string picked = PickFolder();
        if (picked != null) folder = picked;
        if (folder == null) { scope.SelectedIndex = 0; return; }
        scope.Items[scope.Items.Count - 1] = folder;
        scope.SelectedIndex = scope.Items.Count - 1;
    }

    // Subfolders and the filter only mean something for more than one file.
    void ShowScope()
    {
        subfolders.Visibility = WholeFolder ? Visibility.Visible : Visibility.Collapsed;
        some.Visibility = op.NoFilter || OneFile ? Visibility.Collapsed : Visibility.Visible;
        filter.Visibility = Filtered ? Visibility.Visible : Visibility.Collapsed;
    }

    internal static List<string> Build(Op op, Func<string, string> get, IEnumerable<string> filter, bool backup, bool recurse, IEnumerable<string> targets)
    {
        var own = op.Args(get).ToList();
        var args = new List<string>();
        if (op == Ops.Command && own[0].Equals("-config", StringComparison.OrdinalIgnoreCase) && own.Count > 1) // only valid first
        {
            args.AddRange(own.Take(2));
            own.RemoveRange(0, 2);
        }
        args.AddRange(new[] { "-charset", "filename=utf8" });
        if (op.Changes && op != Ops.Command) args.Add("-v0"); // names each file as it goes, and reports renames
        args.AddRange(own);
        args.AddRange(filter);
        if (op.Writes && !backup) args.Add("-overwrite_original");
        if (op == Ops.Command && get("Add the chosen files to the command") == "") return args;
        if (recurse) args.Add("-r");
        args.AddRange(targets);
        return args;
    }

    void Edited()
    {
        if (busy) return;
        planned = null;
        run.Content = Verb;
        Tell("");
    }

    void Tell(string text, bool error = false)
    {
        status.Text = text;
        status.SetResourceReference(TextBlock.ForegroundProperty, error ? "Error" : "Muted");
    }

    async Task Go()
    {
        List<string> args;
        string save = null;
        try
        {
            if (WholeFolder && folder == null) throw new InvalidDataException("Choose a folder.");
            var targets = OneFile ? new List<string> { files[current] } : files;
            if (op == Ops.Compare)
            {
                string other = values["Compare with"]();
                targets = targets.Where(f => !f.Equals(other, StringComparison.OrdinalIgnoreCase)).ToList(); // a file has no differences from itself
                if (targets.Count == 0) throw new InvalidDataException("Choose a different file to compare with.");
            }
            args = planned ?? Build(op, f => values[f](), Filtered ? Ops.Filter(filterTag.Text.Trim(), filterText.Text) : new string[0], backup.IsChecked == true, WholeFolder && subfolders.IsChecked == true,
                WholeFolder ? new List<string> { folder } : targets);
            if (op.SaveTo != null)
            {
                save = values[op.SaveTo]();
                if (save == "") throw new InvalidDataException("Choose where to save the file.");
                save = Path.GetFullPath(save);
            }
        }
        catch (Exception e)
        {
            if (!(e is InvalidDataException || e is ArgumentException || e is IOException || e is NotSupportedException)) throw;
            Tell(e.Message, true);
            return;
        }
        if (op.Confirm != null && !Message.Ask(this, op.Title, op.Confirm, op.Verb)) return;
        if (op.Writes && backup.IsChecked != true && !Message.Ask(this, "No backup",
            "Change " + (WholeFolder ? "every matching file in this folder" : OneFile ? "this file" : files.Count + " files") + " without keeping a backup? This cannot be undone.", op.Verb)) return;

        bool preview = op.Renames && planned == null;
        if (planned == null) { output.Clear(); output.Visibility = Visibility.Collapsed; }
        lock (pending) { totals.Clear(); pending.Clear(); }
        busy = true;
        stopped = told = false;
        seen = 0;
        form.IsEnabled = false;
        run.Content = "Stop";
        close.Visibility = Visibility.Collapsed;
        Tell("Working...");
        int moves = 0;
        try
        {
            if (preview)
            {
                await Execute(args.Where((a, i) => a != "-o" && !(i > 0 && args[i - 1] == "-o")).Select(a => a.Replace("-FileName<", "-TestName<")),
                    l => { var m = ParseMove(l); if (m == null) return Interesting(l); moves++; return true; }, null);
                Flush();
                if (stopped) Tell("Stopped. Nothing was changed.");
                else if (moves == 0) Tell("Nothing to change.");
                else { planned = args; Tell(""); }
                return;
            }
            Changed |= op.Changes;
            int code = await Execute(args, l =>
            {
                var m = ParseMove(l);
                if (m != null) lock (Moved) { Moved[m[0]] = m[1]; moves++; }
                return m == null && (op.Raw || Interesting(l));
            }, save);
            Flush();
            planned = null;
            string total = op.Renames ? Count(moves, "file") + (values.ContainsKey(CopyBox) && values[CopyBox]() != "" ? " copied" : op == Ops.Sort ? " moved" : " renamed") : Total();
            if (stopped) Tell("Stopped. Files already finished stay changed.");
            else if (code != 0) Tell(total == "" ? "That didn't work." : total, true);
            else if (save != null) Tell("Saved " + Path.GetFileName(save));
            else Tell(total == "" ? "Done" : total);
            // Nothing left to read, so get out of the way. The main window shows the total.
            if (!stopped && code == 0 && !told && op.Changes && !op.Raw && total != "" && !Regex.IsMatch(total, "^0|unchanged|error"))
            {
                Result = total;
                busy = false;
                Close();
            }
        }
        catch (Exception e) { planned = null; Tell(e.Message, true); }
        finally
        {
            busy = false;
            Flush();
            form.IsEnabled = true;
            run.Content = planned == null ? Verb : (values.ContainsKey(CopyBox) && values[CopyBox]() != "" ? "Copy " : op.Verb + " ") + Count(moves, "file");
            close.Visibility = Visibility.Visible;
            close.Content = Changed || !op.Changes ? "Close" : "Cancel";
        }
    }

    internal const string CopyBox = "Copy instead of moving";

    static string Count(int n, string what) { return n + " " + what + (n == 1 ? "" : "s"); }

    static readonly Regex Summary = new Regex(@"^\s+(\d+) (?:image |output |video )?(files?|directories|original files) (.+)$");

    // File names and totals are shown as progress and a final count; everything else is a message to read.
    static bool Interesting(string line) { return line.Trim() != "" && !line.StartsWith("======== ") && !Summary.IsMatch(line); }

    string Total()
    {
        lock (pending) return string.Join(", ", totals.Select(t => Summary.Match(t)).Where(m => m.Groups[2].Value != "directories" && m.Groups[3].Value != "found" && !(op.Changes && m.Groups[3].Value == "read")).Select(m =>
            Count(int.Parse(m.Groups[1].Value), "file") + " " + m.Groups[3].Value.Replace("failed condition", "didn't match").Replace("weren't updated due to errors", "not changed because of an error").Replace(" from original", "")));
    }

    internal static string[] ParseMove(string line)
    {
        var m = Regex.Match(line, "^'(.+)' --> '(.+)'$");
        return m.Success ? new[] { Path.GetFullPath(m.Groups[1].Value), Path.GetFullPath(m.Groups[2].Value) } : null;
    }

    // show says whether a line belongs in the message box.
    Task<int> Execute(IEnumerable<string> args, Func<string, bool> show, string save)
    {
        var list = args.ToList();
        return Task.Run(() => ExifTool.Stream(list, l =>
        {
            bool visible = show(l);
            lock (pending)
            {
                if (l.StartsWith("======== ")) seen++;
                if (Summary.IsMatch(l)) totals.Add(l);
                if (visible && told && l.StartsWith("======== ")) pending.Append("\r\n"); // a gap between files
                if (visible) { told = true; pending.Append(Readable(l)).Append("\r\n"); }
            }
        }, save, p => running = p));
    }

    // Long paths would push the new name out of view.
    static string Readable(string line)
    {
        var m = ParseMove(line);
        if (m == null) return line.StartsWith("======== ") ? Regex.Replace(line.Substring(9), @"(\s?)[^<>]*/", "$1") : line; // Compare names two files here
        bool same = Path.GetDirectoryName(m[0]).Equals(Path.GetDirectoryName(m[1]), StringComparison.OrdinalIgnoreCase);
        return Path.GetFileName(m[0]) + "  \u2192  " + (same ? Path.GetFileName(m[1]) : m[1]);
    }

    void Stop()
    {
        stopped = true;
        ExifTool.Kill(running);
    }

    void Flush()
    {
        string text;
        int done;
        lock (pending) { text = pending.ToString(); pending.Clear(); done = seen; }
        if (busy && done > 1 && !stopped) Tell("Working... " + done + " files");
        if (text == "") return;
        output.Visibility = Visibility.Visible;
        output.AppendText(text);
        if (op.Raw) return; // read from the top
        output.ScrollToEnd();
    }
}
