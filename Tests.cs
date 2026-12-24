// Built and run by build.ps1. Usage: Tests.exe <official exiftool zip> <version> <sha256>
using System;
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
        }
        finally { Directory.Delete(temp, true); }
    }
}
