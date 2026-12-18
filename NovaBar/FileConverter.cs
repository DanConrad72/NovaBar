using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NovaBar;

/// <summary>What a file can be turned into, shown as one slice of the convert wheel.</summary>
internal sealed record ConvertTarget(string Ext, string Label, string Sub);

internal sealed record ConvertResult(bool Ok, string Title, string Detail, string? NewPath = null);

/// <summary>
/// Turns a file into another type in place: report.pdf becomes report.docx in the same folder, and the original goes
/// to the Recycle Bin (never deleted outright, so a conversion that didn't come out right can always be undone).
/// Documents go through Word, spreadsheets through Excel and slides through PowerPoint (opened invisibly, read-only,
/// with macros switched off); pictures through Windows' own image codecs; audio and video through ffmpeg when it's
/// installed. Nothing is uploaded anywhere: it all happens on this PC.
/// </summary>
internal static class FileConverter
{
    enum Kind { None, Document, Pdf, Sheet, Slides, Image, Audio, Video }

    static readonly Dictionary<string, Kind> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        [".docx"] = Kind.Document, [".doc"] = Kind.Document, [".docm"] = Kind.Document, [".rtf"] = Kind.Document,
        [".odt"] = Kind.Document, [".txt"] = Kind.Document, [".htm"] = Kind.Document, [".html"] = Kind.Document,
        [".pdf"] = Kind.Pdf,
        [".xlsx"] = Kind.Sheet, [".xls"] = Kind.Sheet, [".xlsm"] = Kind.Sheet, [".csv"] = Kind.Sheet, [".ods"] = Kind.Sheet,
        [".pptx"] = Kind.Slides, [".ppt"] = Kind.Slides, [".pptm"] = Kind.Slides, [".ppsx"] = Kind.Slides, [".pps"] = Kind.Slides, [".odp"] = Kind.Slides,
        [".png"] = Kind.Image, [".jpg"] = Kind.Image, [".jpeg"] = Kind.Image, [".jfif"] = Kind.Image, [".bmp"] = Kind.Image,
        [".gif"] = Kind.Image, [".tif"] = Kind.Image, [".tiff"] = Kind.Image, [".ico"] = Kind.Image, [".webp"] = Kind.Image,
        [".heic"] = Kind.Image, [".heif"] = Kind.Image, [".avif"] = Kind.Image, [".jxr"] = Kind.Image, [".wdp"] = Kind.Image,
        [".mp3"] = Kind.Audio, [".wav"] = Kind.Audio, [".m4a"] = Kind.Audio, [".aac"] = Kind.Audio, [".flac"] = Kind.Audio,
        [".ogg"] = Kind.Audio, [".opus"] = Kind.Audio, [".wma"] = Kind.Audio,
        [".mp4"] = Kind.Video, [".mkv"] = Kind.Video, [".mov"] = Kind.Video, [".avi"] = Kind.Video, [".webm"] = Kind.Video,
        [".wmv"] = Kind.Video, [".flv"] = Kind.Video, [".m4v"] = Kind.Video, [".mpg"] = Kind.Video, [".mpeg"] = Kind.Video,
        [".3gp"] = Kind.Video, [".ts"] = Kind.Video,
    };

    static readonly Dictionary<Kind, ConvertTarget[]> TargetsOf = new()
    {
        [Kind.Document] = [new(".docx", "Word", ".docx"), new(".pdf", "PDF", ".pdf"), new(".txt", "Text", ".txt"), new(".rtf", "Rich text", ".rtf"),
                           new(".odt", "OpenDoc", ".odt"), new(".doc", "Word 97", ".doc"), new(".html", "Web page", ".html")],
        [Kind.Pdf] = [new(".docx", "Word", ".docx"), new(".txt", "Text", ".txt"), new(".rtf", "Rich text", ".rtf"), new(".odt", "OpenDoc", ".odt")],
        [Kind.Sheet] = [new(".xlsx", "Excel", ".xlsx"), new(".pdf", "PDF", ".pdf"), new(".csv", "CSV", ".csv"), new(".xls", "Excel 97", ".xls"), new(".ods", "OpenDoc", ".ods")],
        [Kind.Slides] = [new(".pptx", "PowerPoint", ".pptx"), new(".pdf", "PDF", ".pdf"), new(".ppt", "PowerPoint 97", ".ppt"), new(".odp", "OpenDoc", ".odp")],
        [Kind.Image] = [new(".png", "PNG", ".png"), new(".jpg", "JPEG", ".jpg"), new(".pdf", "PDF", ".pdf"), new(".bmp", "Bitmap", ".bmp"),
                        new(".gif", "GIF", ".gif"), new(".tiff", "TIFF", ".tiff"), new(".ico", "Icon", ".ico")],
        [Kind.Audio] = [new(".mp3", "MP3", ".mp3"), new(".wav", "WAV", ".wav"), new(".m4a", "M4A", ".m4a"), new(".flac", "FLAC", ".flac"), new(".ogg", "OGG", ".ogg")],
        [Kind.Video] = [new(".mp4", "MP4", ".mp4"), new(".mkv", "MKV", ".mkv"), new(".mov", "MOV", ".mov"), new(".webm", "WebM", ".webm"),
                        new(".avi", "AVI", ".avi"), new(".gif", "GIF", "animated"), new(".mp3", "MP3", "sound only")],
    };

    /// <summary>Extensions that are the same type (no point offering .jpg for a .jpeg).</summary>
    static string Family(string ext) => ext.ToLowerInvariant() switch
    {
        ".jpeg" or ".jfif" => ".jpg",
        ".tif" => ".tiff",
        ".htm" => ".html",
        ".mpeg" => ".mpg",
        ".heif" => ".heic",
        ".wdp" => ".jxr",
        var e => e,
    };

    /// <summary>
    /// The types this file can become, or null with the reason it can't be converted (an unknown type, or the app
    /// that's needed isn't installed).
    /// </summary>
    public static ConvertTarget[]? TargetsFor(string path, out string why)
    {
        why = "";
        string ext = Path.GetExtension(path);
        if (!Kinds.TryGetValue(ext, out var kind))
        {
            why = ext.Length > 1 ? $"{ext.TrimStart('.').ToUpperInvariant()} files can't be converted." : "This file can't be converted.";
            return null;
        }
        string? missing = kind switch
        {
            Kind.Document or Kind.Pdf when !HasOffice("Word.Application") => "Converting this needs Microsoft Word.",
            Kind.Sheet when !HasOffice("Excel.Application") => "Converting this needs Microsoft Excel.",
            Kind.Slides when !HasOffice("PowerPoint.Application") => "Converting this needs Microsoft PowerPoint.",
            Kind.Audio or Kind.Video when Ffmpeg == null => "Converting audio and video needs ffmpeg (winget install ffmpeg).",
            _ => null,
        };
        if (missing != null) { why = missing; return null; }
        return TargetsOf[kind].Where(t => Family(t.Ext) != Family(ext)).ToArray();
    }

    /// <summary>What's worth knowing before picking this target, or null.</summary>
    public static string? NoteFor(string src, ConvertTarget t)
    {
        var kind = Kinds.GetValueOrDefault(Path.GetExtension(src));
        return (kind, t.Ext) switch
        {
            (Kind.Document or Kind.Pdf, ".txt") => "Keeps only the words, without pictures or formatting.",
            (Kind.Pdf, _) => "Word rebuilds the pages, so the layout may shift a little.",
            (Kind.Sheet, ".csv") => "Keeps only the sheet that was open last, as plain values.",
            (Kind.Sheet or Kind.Slides, ".pdf") => "A PDF can be read anywhere but not edited.",
            (Kind.Video, ".gif") => "No sound, and long videos make big GIFs.",
            (Kind.Video, ".mp3") => "Keeps only the sound.",
            (Kind.Image, ".ico") => "Made square, up to 256 × 256.",
            (Kind.Image, ".jpg" or ".bmp") => "See-through parts become white.",
            _ => null,
        };
    }

    /// <summary>For the Customize window: what this PC can convert, one line per kind.</summary>
    public static IEnumerable<(string what, bool ok, string how)> Abilities()
    {
        bool word = HasOffice("Word.Application"), excel = HasOffice("Excel.Application"), ppt = HasOffice("PowerPoint.Application");
        yield return ("Documents and PDFs (Word, PDF, text, RTF…)", word, word ? "using Microsoft Word" : "needs Microsoft Word");
        yield return ("Spreadsheets (Excel, CSV, PDF…)", excel, excel ? "using Microsoft Excel" : "needs Microsoft Excel");
        yield return ("Slides (PowerPoint, PDF…)", ppt, ppt ? "using Microsoft PowerPoint" : "needs Microsoft PowerPoint");
        yield return ("Pictures (PNG, JPEG, PDF, icon…)", true, "built into Windows");
        yield return ("Audio and video (MP4, MP3, GIF…)", Ffmpeg != null, Ffmpeg != null ? "using ffmpeg" : "needs ffmpeg (winget install ffmpeg)");
    }

    static readonly Dictionary<string, bool> _office = new();
    static bool HasOffice(string progId)
    {
        lock (_office)
        {
            if (!_office.TryGetValue(progId, out bool has)) _office[progId] = has = Type.GetTypeFromProgID(progId) != null;
            return has;
        }
    }

    static string? _ffmpeg;
    static long _ffmpegCheckedAt = -1;
    /// <summary>ffmpeg.exe from PATH (or winget's links folder), re-checked at most once a minute.</summary>
    static string? Ffmpeg
    {
        get
        {
            if (_ffmpegCheckedAt >= 0 && Environment.TickCount64 - _ffmpegCheckedAt < 60_000) return _ffmpeg;
            _ffmpegCheckedAt = Environment.TickCount64;
            var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links"));
            _ffmpeg = null;
            foreach (var d in dirs)
            {
                try
                {
                    if (!Path.IsPathFullyQualified(d)) continue; // never a relative folder (it would depend on the current directory)
                    var f = Path.Combine(d, "ffmpeg.exe");
                    if (File.Exists(f)) { _ffmpeg = f; break; }
                }
                catch { }
            }
            return _ffmpeg;
        }
    }

    // ───────────────────────────── the conversion ─────────────────────────────

    /// <summary>
    /// Converts <paramref name="src"/> and puts the result where it was, under the same name with the new extension.
    /// <paramref name="progress"/> gets 0–1 when the converter can tell (audio and video); <paramref name="ct"/> stops it.
    /// </summary>
    public static async Task<ConvertResult> ConvertAsync(string src, ConvertTarget target, IProgress<double>? progress, CancellationToken ct)
    {
        src = Path.GetFullPath(src); // Office wants plain backslashes
        string name = Path.GetFileName(src);
        string dir = Path.GetDirectoryName(src) ?? "";
        string newName = Path.GetFileNameWithoutExtension(src) + target.Ext;
        string dest = Path.Combine(dir, newName);
        if (!File.Exists(src)) return new(false, "Couldn't convert", $"{name} isn't there any more.");
        if (File.Exists(dest) || Directory.Exists(dest))
            return new(false, "Couldn't convert", $"There's already a file named {newName} here. Rename or move it first.");
        if (InUse(src))
            return new(false, "Couldn't convert", $"{name} is open in another app. Close it there, then try again.");

        // so the new file can take the original's place exactly: its dates (Explorer sorted by date doesn't move it)
        // and its desktop icon's spot
        var created = File.GetCreationTimeUtc(src);
        var modified = File.GetLastWriteTimeUtc(src);
        Native.POINT? iconAt = null;
        try { iconAt = await StaThread.Run(() => DesktopOrganizer.IconPosition(src)).ConfigureAwait(false); }
        catch (Exception ex) { App.Log("convert icon spot: " + ex.Message); }

        // Office still can't open a path longer than 259 characters, so the working copies get a short folder and a
        // name cut to 60 characters (the converted file gets its full name back when it's put in place)
        string work = Path.Combine(Path.GetTempPath(), "NovaBar-convert", Guid.NewGuid().ToString("N")[..8]);
        string shortName = Path.GetFileNameWithoutExtension(src);
        if (shortName.Length > 60) shortName = shortName[..60].TrimEnd(' ', '.');
        string tmp = Path.Combine(work, shortName + target.Ext);
        try
        {
            Directory.CreateDirectory(work);
            var kind = Kinds[Path.GetExtension(src)];
            // Office works on a private copy: your file is never opened by it, and if Office has to be stopped, its
            // "this file caused a serious error" memory points at the throwaway copy, not at your file
            string copy = Path.Combine(work, "in", shortName + Path.GetExtension(src));
            if (kind is Kind.Document or Kind.Pdf or Kind.Sheet or Kind.Slides)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                await Task.Run(() => File.Copy(src, copy), ct).ConfigureAwait(false);
            }
            switch (kind)
            {
                case Kind.Document or Kind.Pdf:
                    using (kind == Kind.Pdf ? new PdfNoticeOff() : null)
                        await Office.Run("Word.Application", "WINWORD", "Word", work, app => Office.Word(app, copy, tmp, target.Ext), ct);
                    break;
                case Kind.Sheet: await Office.Run("Excel.Application", "EXCEL", "Excel", work, app => Office.Excel(app, copy, tmp, target.Ext), ct); break;
                case Kind.Slides: await Office.Run("PowerPoint.Application", "POWERPNT", "PowerPoint", work, app => Office.PowerPoint(app, copy, tmp, target.Ext), ct); break;
                case Kind.Image: await StaThread.Run(() => { Images.Convert(src, tmp, target.Ext); return true; }); break;
                case Kind.Audio or Kind.Video: await Media.Convert(Ffmpeg ?? throw new ConvertException("ffmpeg isn't installed any more."), src, tmp, target.Ext, progress, ct); break;
            }
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(tmp) || new FileInfo(tmp).Length == 0) throw new ConvertException("The converter didn't produce a file.");

            // in place: the new file takes the original's spot, and the original goes to the Recycle Bin
            if (File.Exists(dest)) return new(false, "Couldn't convert", $"A file named {newName} appeared here meanwhile, so nothing was changed.");
            File.Move(tmp, dest);
            try { File.SetCreationTimeUtc(dest, created); File.SetLastWriteTimeUtc(dest, modified); }
            catch (Exception ex) { App.Log("convert dates: " + ex.Message); }
            // a file moved in from elsewhere isn't always noticed by Explorer or the desktop; tell them it's there
            SHChangeNotify(0x0002 /* SHCNE_CREATE */, 0x0005 /* SHCNF_PATHW */, dest, IntPtr.Zero);
            Replaced?.Invoke(src, dest); // the drawer moves its groups and favorites over
            string? kept = Recycle(src);
            _ = KeepPlaceAsync(dest, iconAt);
            return kept == null
                ? new(true, $"Now {newName}", "The original is in the Recycle Bin if you need it back.", dest)
                : new(true, $"Saved as {newName}", $"The original {name} is still here: {kept}", dest);
        }
        catch (OperationCanceledException) { return new(false, "Stopped", "Nothing was changed."); }
        catch (ConvertException ex) { return new(false, "Couldn't convert", ex.Message); }
        catch (Exception ex)
        {
            App.Log("convert: " + ex);
            return new(false, "Couldn't convert", Friendly(ex));
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { }
        }
    }

    /// <summary>A file was converted: (original path, new path). Raised on a background thread.</summary>
    public static event Action<string, string>? Replaced;

    /// <summary>
    /// Puts the new file's desktop icon where the original's was, and selects it in any Explorer window showing its
    /// folder. Explorer and the desktop need a moment to list a new file, so this keeps trying for a few seconds.
    /// </summary>
    static async Task KeepPlaceAsync(string dest, Native.POINT? iconAt)
    {
        try
        {
            if (iconAt is { } pt)
                for (int i = 0; i < 16; i++)
                {
                    await Task.Delay(250).ConfigureAwait(false);
                    if (await StaThread.Run(() => DesktopOrganizer.PlaceIcon(dest, pt)).ConfigureAwait(false)) break;
                }
            await ShellFileAt.SelectInExplorerAsync(dest).ConfigureAwait(false);
        }
        catch (Exception ex) { App.Log("convert keep place: " + ex.Message); }
    }

    static string Friendly(Exception ex)
    {
        if (ex is COMException && ex.Message.Contains("couldn't find", StringComparison.OrdinalIgnoreCase))
            return "Office couldn't open the file. Its name or folder may be too long: try a shorter name.";
        if (ex is COMException or System.Reflection.TargetInvocationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            return "The file couldn't be opened. It may be damaged or protected with a password.";
        if (ex is UnauthorizedAccessException) return "Windows didn't allow writing in that folder.";
        if (ex is NotSupportedException or FileFormatException) return "This file's contents couldn't be read.";
        return ex.Message;
    }

    // ───────────────────────────── replacing the original ─────────────────────────────

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

    /// <summary>True when another app holds the file in a way that would stop it going to the Recycle Bin.</summary>
    static bool InUse(string path)
    {
        const uint DELETE = 0x00010000, SHARE_ALL = 7, OPEN_EXISTING = 3;
        var h = CreateFileW(path, DELETE, SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h == new IntPtr(-1)) return Marshal.GetLastWin32Error() is 32 or 33; // sharing / lock violation
        Native.CloseHandle(h);
        return false;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperationW(ref SHFILEOPSTRUCT op);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern void SHChangeNotify(int eventId, uint flags, string item1, IntPtr item2);

    /// <summary>
    /// Sends the original to the Recycle Bin. On a drive without one, Windows itself asks before deleting it for good
    /// (no "don't ask" flag here), so a file is never silently lost. Null on success, else why it's still there.
    /// </summary>
    static string? Recycle(string path)
    {
        const uint FO_DELETE = 3;
        const ushort FOF_SILENT = 0x4, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400;
        var op = new SHFILEOPSTRUCT { wFunc = FO_DELETE, pFrom = path + "\0", fFlags = FOF_ALLOWUNDO | FOF_SILENT | FOF_NOERRORUI };
        int rc = SHFileOperationW(ref op);
        if (rc == 0 && !op.fAnyOperationsAborted && !File.Exists(path)) return null;
        if (op.fAnyOperationsAborted) return "you chose to keep it.";
        return "Windows couldn't move it to the Recycle Bin.";
    }

    sealed class ConvertException(string message) : Exception(message);

    /// <summary>
    /// Opening a PDF, Word shows "Word will now convert your PDF…" and waits for OK, which nobody can click in an
    /// invisible Word. Word's own setting for skipping that notice is switched on for the conversion only, then put
    /// back exactly as it was.
    /// </summary>
    sealed class PdfNoticeOff : IDisposable
    {
        const string Key = @"Software\Microsoft\Office\16.0\Word\Options", Name = "DisableConvertPdfWarning";
        readonly object? _before;

        public PdfNoticeOff()
        {
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key);
                _before = k.GetValue(Name);
                k.SetValue(Name, 1, Microsoft.Win32.RegistryValueKind.DWord);
            }
            catch (Exception ex) { App.Log("convert pdf notice: " + ex.Message); }
        }

        public void Dispose()
        {
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key);
                if (_before == null) k.DeleteValue(Name, false);
                else k.SetValue(Name, _before, Microsoft.Win32.RegistryValueKind.DWord);
            }
            catch (Exception ex) { App.Log("convert pdf notice: " + ex.Message); }
        }
    }

    // ───────────────────────────── Word, Excel, PowerPoint ─────────────────────────────

    static class Office
    {
        /// <summary>
        /// Runs <paramref name="work"/> against an Office app on its own STA thread. If NovaBar started the app it
        /// quits it after (or ends it, if it stops answering); an Office app you already had open is left as it was.
        /// </summary>
        public static async Task Run(string progId, string exe, string appName, string workDir, Action<dynamic> work, CancellationToken ct)
        {
            int ourPid = 0;
            var task = StaThread.Run(() =>
            {
                var before = Pids(exe);
                var type = Type.GetTypeFromProgID(progId) ?? throw new ConvertException("Microsoft Office isn't installed any more.");
                dynamic app = Activator.CreateInstance(type)!;
                var started = Pids(exe).Except(before).ToList();
                if (started.Count == 1) ourPid = started[0];
                try { work(app); }
                finally
                {
                    if (ourPid != 0 || IdleAndHidden(app)) { try { app.Quit(); } catch { } }
                    Marshal.FinalReleaseComObject(app);
                }
                return true;
            });
            var done = await Task.WhenAny(task, Task.Delay(TimeSpan.FromMinutes(5), ct)).ConfigureAwait(false);
            if (done != task)
            {
                // stuck (a dialog nobody can see) or stopped: end our own copy of the app, never one that was already open
                if (ourPid != 0)
                {
                    try { using var p = Process.GetProcessById(ourPid); p.Kill(); p.WaitForExit(3000); } catch { }
                    ForgetCrash(appName, workDir);
                }
                ct.ThrowIfCancellationRequested();
                throw new ConvertException("Office took too long, so it was stopped.");
            }
            await task.ConfigureAwait(false);
        }

        /// <summary>Office remembers a file it was stopped on and asks about it next time: drop that note for our copy.</summary>
        static void ForgetCrash(string appName, string workDir)
        {
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Office\16.0\{appName}\Resiliency\DisabledItems", true);
                if (k == null) return;
                string needle = workDir.ToLowerInvariant();
                foreach (var name in k.GetValueNames())
                    if (k.GetValue(name) is byte[] b && Encoding.Unicode.GetString(b).ToLowerInvariant().Contains(needle)) k.DeleteValue(name, false);
            }
            catch (Exception ex) { App.Log("convert forget: " + ex.Message); }
        }

        /// <summary>
        /// An Office copy nobody can see and with nothing open is one automation started (ours, or one a script left
        /// behind): fine to close. One that's on screen, or has your files open, is never closed.
        /// </summary>
        static bool IdleAndHidden(dynamic app)
        {
            try
            {
                string n = app.Name;
                if (n.Contains("PowerPoint")) return (int)app.Visible == 0 && (int)app.Presentations.Count == 0;
                if (n.Contains("Excel")) return !(bool)app.Visible && (int)app.Workbooks.Count == 0;
                return !(bool)app.Visible && (int)app.Documents.Count == 0;
            }
            catch { return false; }
        }

        static HashSet<int> Pids(string exe)
        {
            var set = new HashSet<int>();
            foreach (var p in Process.GetProcessesByName(exe)) { set.Add(p.Id); p.Dispose(); }
            return set;
        }

        static readonly object M = Type.Missing;
        // passed as the password: a file without one opens normally, one with a password fails instead of showing a prompt
        const string NoPassword = "\u0001novabar";

        public static void Word(dynamic app, string src, string dst, string ext)
        {
            int alerts = app.DisplayAlerts;
            app.DisplayAlerts = 0;            // wdAlertsNone
            int security = app.AutomationSecurity;
            app.AutomationSecurity = 3;       // msoAutomationSecurityForceDisable: macros never run
            dynamic? doc = null;
            try
            {
                // FileName, ConfirmConversions, ReadOnly, AddToRecentFiles, PasswordDocument, PasswordTemplate, Revert,
                // WritePasswordDocument, WritePasswordTemplate, Format, Encoding, Visible, OpenAndRepair, DocumentDirection, NoEncodingDialog
                doc = app.Documents.Open(src, false, true, false, NoPassword, NoPassword, M, M, M, M, M, false, M, M, true);
                int format = ext switch
                {
                    ".docx" => 16, ".doc" => 0, ".pdf" => 17, ".rtf" => 6, ".txt" => 7, ".odt" => 23, ".html" => 10,
                    _ => throw new ConvertException("Word can't save that type."),
                };
                // FileName, FileFormat, LockComments, Password, AddToRecentFiles, WritePassword, ReadOnlyRecommended,
                // EmbedTrueTypeFonts, SaveNativePictureFormat, SaveFormsData, SaveAsAOCELetter, Encoding (UTF-8 for text)
                doc.SaveAs2(dst, format, M, M, false, M, M, M, M, M, M, ext == ".txt" ? 65001 : M);
            }
            finally
            {
                if (doc != null) { try { doc.Close(0); } catch { } Marshal.FinalReleaseComObject(doc); }
                try { app.DisplayAlerts = alerts; app.AutomationSecurity = security; } catch { } // as it was (it may be your own open copy)
            }
        }

        public static void Excel(dynamic app, string src, string dst, string ext)
        {
            bool alerts = app.DisplayAlerts;
            app.DisplayAlerts = false;
            int security = app.AutomationSecurity;
            app.AutomationSecurity = 3;
            dynamic? book = null;
            try
            {
                // Filename, UpdateLinks (never), ReadOnly, Format, Password, WriteResPassword, IgnoreReadOnlyRecommended,
                // Origin, Delimiter, Editable, Notify, Converter, AddToMru
                book = app.Workbooks.Open(src, 0, true, M, NoPassword, M, true, M, M, false, false, M, false);
                if (ext == ".pdf") book.ExportAsFixedFormat(0, dst);
                else
                {
                    int format = ext switch
                    {
                        ".xlsx" => 51, ".xls" => 56, ".csv" => 62 /* CSV UTF-8 */, ".ods" => 60,
                        _ => throw new ConvertException("Excel can't save that type."),
                    };
                    book.SaveAs(dst, format);
                }
            }
            finally
            {
                if (book != null) { try { book.Close(false); } catch { } Marshal.FinalReleaseComObject(book); }
                try { app.DisplayAlerts = alerts; app.AutomationSecurity = security; } catch { } // as it was (it may be your own open copy)
            }
        }

        public static void PowerPoint(dynamic app, string src, string dst, string ext)
        {
            int alerts = app.DisplayAlerts;
            app.DisplayAlerts = 1;            // ppAlertsNone
            int security = app.AutomationSecurity;
            app.AutomationSecurity = 3;
            dynamic? pres = null;
            try
            {
                // FileName, ReadOnly (msoTrue), Untitled (msoFalse), WithWindow (msoFalse: never shown)
                pres = app.Presentations.Open(src, -1, 0, 0);
                if (ext == ".pdf")
                {
                    try { pres.SaveAs(dst, 32 /* ppSaveAsPDF */); }
                    catch (COMException)
                    {
                        object o = pres;
                        o.GetType().InvokeMember("ExportAsFixedFormat", System.Reflection.BindingFlags.InvokeMethod, null, o, [dst, 2 /* ppFixedFormatTypePDF */]);
                    }
                }
                else
                {
                    int format = ext switch
                    {
                        ".pptx" => 24, ".ppt" => 1, ".odp" => 35,
                        _ => throw new ConvertException("PowerPoint can't save that type."),
                    };
                    pres.SaveAs(dst, format);
                }
            }
            finally
            {
                if (pres != null) { try { pres.Close(); } catch { } Marshal.FinalReleaseComObject(pres); }
                try { app.DisplayAlerts = alerts; app.AutomationSecurity = security; } catch { } // as it was (it may be your own open copy)
            }
        }
    }

    // ───────────────────────────── pictures ─────────────────────────────

    static class Images
    {
        public static void Convert(string src, string dst, string ext)
        {
            BitmapSource img;
            double dpiX, dpiY;
            using (var fs = File.OpenRead(src))
            {
                BitmapDecoder dec;
                try { dec = BitmapDecoder.Create(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad); }
                catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException)
                {
                    throw new ConvertException(Path.GetExtension(src).ToLowerInvariant() is ".webp" or ".heic" or ".heif" or ".avif"
                        ? "Windows can't read this picture type yet. Install the matching image extension from the Microsoft Store."
                        : "This picture couldn't be read. It may be damaged.");
                }
                var frame = dec.Frames[0];
                dpiX = frame.DpiX > 1 ? frame.DpiX : 96;
                dpiY = frame.DpiY > 1 ? frame.DpiY : 96;
                img = Upright(frame);
            }
            var bgra = new FormatConvertedBitmap(img, PixelFormats.Bgra32, null, 0);
            bgra.Freeze();
            switch (ext)
            {
                case ".png": Save(new PngBitmapEncoder(), bgra, dst); break;
                case ".tiff": Save(new TiffBitmapEncoder { Compression = TiffCompressOption.Lzw }, bgra, dst); break;
                case ".gif": Save(new GifBitmapEncoder(), bgra, dst); break;
                case ".bmp": Save(new BmpBitmapEncoder(), OnWhite(bgra), dst); break;
                case ".jpg": Save(new JpegBitmapEncoder { QualityLevel = 92 }, OnWhite(bgra), dst); break;
                case ".ico": WriteIcon(bgra, dst); break;
                case ".pdf": WritePdf(OnWhite(bgra), dpiX, dpiY, dst); break;
                default: throw new ConvertException("That picture type can't be made.");
            }
        }

        static void Save(BitmapEncoder enc, BitmapSource img, string dst)
        {
            enc.Frames.Add(BitmapFrame.Create(img));
            using var f = File.Create(dst);
            enc.Save(f);
        }

        /// <summary>Phone photos are often stored sideways with a "rotate me" tag that other types don't carry: apply it.</summary>
        static BitmapSource Upright(BitmapFrame frame)
        {
            int orientation = 1;
            if (frame.Metadata is BitmapMetadata md)
            {
                foreach (var q in new[] { "/app1/ifd/{ushort=274}", "/ifd/{ushort=274}" })
                {
                    try { if (md.GetQuery(q) is ushort o) { orientation = o; break; } } catch { }
                }
            }
            Transform? t = orientation switch
            {
                2 => new ScaleTransform(-1, 1),
                3 => new RotateTransform(180),
                4 => new ScaleTransform(1, -1),
                5 => new TransformGroup { Children = { new RotateTransform(90), new ScaleTransform(-1, 1) } },
                6 => new RotateTransform(90),
                7 => new TransformGroup { Children = { new RotateTransform(270), new ScaleTransform(-1, 1) } },
                8 => new RotateTransform(270),
                _ => null,
            };
            return t == null ? frame : new TransformedBitmap(frame, t);
        }

        /// <summary>JPEG, BMP and PDF have no see-through parts: put transparent pixels on white (not black).</summary>
        static BitmapSource OnWhite(BitmapSource bgra)
        {
            int w = bgra.PixelWidth, h = bgra.PixelHeight, stride = w * 4;
            var px = new byte[stride * h];
            bgra.CopyPixels(px, stride, 0);
            var rgb = new byte[w * 3 * h];
            for (int i = 0, j = 0; i < px.Length; i += 4, j += 3)
            {
                int a = px[i + 3], inv = 255 - a;
                rgb[j] = (byte)((px[i] * a + 255 * inv) / 255);
                rgb[j + 1] = (byte)((px[i + 1] * a + 255 * inv) / 255);
                rgb[j + 2] = (byte)((px[i + 2] * a + 255 * inv) / 255);
            }
            var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr24, null, rgb, w * 3);
            bmp.Freeze();
            return bmp;
        }

        /// <summary>A Windows icon with 256, 48, 32 and 16 px sizes (each a PNG inside), the picture centred on a square.</summary>
        static void WriteIcon(BitmapSource bgra, string dst)
        {
            var sizes = new[] { 256, 48, 32, 16 };
            var images = sizes.Select(s => Png(Square(bgra, s))).ToList();
            using var f = File.Create(dst);
            using var w = new BinaryWriter(f);
            w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)0); w.Write((byte)0); w.Write((ushort)1); w.Write((ushort)32);
                w.Write(images[i].Length); w.Write(offset);
                offset += images[i].Length;
            }
            foreach (var img in images) w.Write(img);
        }

        static BitmapSource Square(BitmapSource src, int size)
        {
            double scale = Math.Min((double)size / src.PixelWidth, (double)size / src.PixelHeight);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                double w = src.PixelWidth * scale, h = src.PixelHeight * scale;
                RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
                dc.DrawImage(src, new System.Windows.Rect((size - w) / 2, (size - h) / 2, w, h));
            }
            var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        static byte[] Png(BitmapSource img)
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(img));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return ms.ToArray();
        }

        /// <summary>A one-page PDF holding the picture (as a JPEG), at its own size but never bigger than an A4 page.</summary>
        static void WritePdf(BitmapSource rgb, double dpiX, double dpiY, string dst)
        {
            var enc = new JpegBitmapEncoder { QualityLevel = 90 };
            enc.Frames.Add(BitmapFrame.Create(rgb));
            byte[] jpeg;
            using (var ms = new MemoryStream()) { enc.Save(ms); jpeg = ms.ToArray(); }

            double pw = rgb.PixelWidth * 72.0 / dpiX, ph = rgb.PixelHeight * 72.0 / dpiY;
            double fit = Math.Min(1, 842.0 / Math.Max(pw, ph));
            pw = Math.Round(pw * fit, 2); ph = Math.Round(ph * fit, 2);
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            string W = pw.ToString(inv), H = ph.ToString(inv);
            string content = $"q {W} 0 0 {H} 0 0 cm /Im0 Do Q";

            using var f = File.Create(dst);
            var offsets = new List<long>();
            void Write(string s) { var b = Encoding.ASCII.GetBytes(s); f.Write(b, 0, b.Length); }
            void Obj(string body) { offsets.Add(f.Position); Write(body); }
            Write("%PDF-1.4\n");
            f.Write([0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A]); // marks the file as binary
            Obj("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
            Obj("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
            Obj($"3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {W} {H}] /Resources << /XObject << /Im0 4 0 R >> >> /Contents 5 0 R >>\nendobj\n");
            offsets.Add(f.Position);
            Write($"4 0 obj\n<< /Type /XObject /Subtype /Image /Width {rgb.PixelWidth} /Height {rgb.PixelHeight} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpeg.Length} >>\nstream\n");
            f.Write(jpeg, 0, jpeg.Length);
            Write("\nendstream\nendobj\n");
            Obj($"5 0 obj\n<< /Length {content.Length} >>\nstream\n{content}\nendstream\nendobj\n");
            long xref = f.Position;
            var sb = new StringBuilder($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
            foreach (var o in offsets) sb.Append(o.ToString("D10", inv)).Append(" 00000 n \n");
            sb.Append($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
            Write(sb.ToString());
        }
    }

    // ───────────────────────────── audio and video ─────────────────────────────

    static class Media
    {
        public static async Task Convert(string ffmpeg, string src, string dst, string ext, IProgress<double>? progress, CancellationToken ct)
        {
            var info = await Probe(ffmpeg, src, ct).ConfigureAwait(false);
            bool hasVideo = info.Video != null, hasAudio = info.Audio != null;
            if (ext is ".mp3" or ".wav" or ".m4a" or ".flac" or ".ogg" && !hasAudio) throw new ConvertException("This file has no sound to keep.");
            if (ext is ".mp4" or ".mkv" or ".mov" or ".webm" or ".avi" or ".gif" && !hasVideo) throw new ConvertException("This file has no picture to keep.");

            // changing only the container is instant and loses nothing; try that first where the streams fit
            bool canCopy = ext switch
            {
                ".mkv" => true,
                ".mp4" or ".mov" => info.Video is null or "h264" or "hevc" && info.Audio is null or "aac" or "mp3",
                _ => false,
            };
            if (canCopy)
            {
                var copy = new List<string> { "-map", "0:v:0?", "-map", "0:a?", "-c", "copy" };
                if (ext is ".mp4" or ".mov") copy.AddRange(["-movflags", "+faststart"]);
                if (await Run(ffmpeg, src, dst, copy, info.Duration, progress, ct).ConfigureAwait(false) == 0) return;
                try { File.Delete(dst); } catch { }
            }

            List<string> args = ext switch
            {
                ".mp4" or ".mov" or ".mkv" => ["-map", "0:v:0?", "-map", "0:a?", "-c:v", "libx264", "-preset", "veryfast", "-crf", "21", "-pix_fmt", "yuv420p",
                                               "-c:a", "aac", "-b:a", "192k", .. (ext == ".mkv" ? Array.Empty<string>() : ["-movflags", "+faststart"])],
                ".webm" => ["-map", "0:v:0?", "-map", "0:a?", "-c:v", "libvpx-vp9", "-b:v", "0", "-crf", "33", "-deadline", "good", "-cpu-used", "5", "-row-mt", "1",
                            "-c:a", "libopus", "-b:a", "128k"],
                ".avi" => ["-map", "0:v:0?", "-map", "0:a?", "-c:v", "mpeg4", "-q:v", "4", "-c:a", "libmp3lame", "-q:a", "3"],
                ".gif" => ["-an", "-vf", "fps=12,scale='min(640,iw)':-2:flags=lanczos,split[a][b];[a]palettegen[p];[b][p]paletteuse", "-loop", "0"],
                ".mp3" => ["-vn", "-c:a", "libmp3lame", "-q:a", "2"],
                ".wav" => ["-vn", "-c:a", "pcm_s16le"],
                ".m4a" => ["-vn", "-c:a", "aac", "-b:a", "192k"],
                ".flac" => ["-vn", "-c:a", "flac"],
                ".ogg" => ["-vn", "-c:a", "libvorbis", "-q:a", "5"],
                _ => throw new ConvertException("ffmpeg can't make that type."),
            };
            int rc = await Run(ffmpeg, src, dst, args, info.Duration, progress, ct).ConfigureAwait(false);
            if (rc != 0) throw new ConvertException("ffmpeg couldn't convert this file.");
        }

        sealed record Info(string? Video, string? Audio, double Duration);

        static readonly Regex DurationRx = new(@"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.CultureInvariant);
        static readonly Regex StreamRx = new(@"Stream #\d+:\d+[^:]*:\s*(Video|Audio):\s*([A-Za-z0-9_]+)", RegexOptions.CultureInvariant);

        /// <summary>What's inside: ffmpeg prints the streams and length when given only an input.</summary>
        static async Task<Info> Probe(string ffmpeg, string src, CancellationToken ct)
        {
            using var p = Start(ffmpeg, ["-hide_banner", "-nostdin", "-i", "file:" + src]);
            string err = await p.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
            string? video = null, audio = null;
            foreach (Match m in StreamRx.Matches(err))
            {
                if (m.Groups[1].Value == "Video" && video == null && m.Groups[2].Value is not ("mjpeg" or "png")) video = m.Groups[2].Value; // cover art isn't video
                if (m.Groups[1].Value == "Audio" && audio == null) audio = m.Groups[2].Value;
            }
            var d = DurationRx.Match(err);
            double dur = d.Success
                ? int.Parse(d.Groups[1].Value) * 3600 + int.Parse(d.Groups[2].Value) * 60 + double.Parse(d.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture)
                : 0;
            if (video == null && audio == null) throw new ConvertException("ffmpeg couldn't read this file.");
            return new(video, audio, dur);
        }

        static async Task<int> Run(string ffmpeg, string src, string dst, List<string> args, double duration, IProgress<double>? progress, CancellationToken ct)
        {
            var all = new List<string> { "-hide_banner", "-nostdin", "-y", "-i", "file:" + src };
            all.AddRange(args);
            all.AddRange(["-progress", "pipe:1", "-nostats", "file:" + dst]);
            using var p = Start(ffmpeg, all);
            try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { } // keep the PC responsive meanwhile
            var errTask = p.StandardError.ReadToEndAsync(CancellationToken.None);
            try
            {
                while (await p.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
                {
                    if (duration > 0 && line.StartsWith("out_time_us=", StringComparison.Ordinal)
                        && long.TryParse(line.AsSpan(12), out long us) && us > 0)
                        progress?.Report(Math.Clamp(us / 1e6 / duration, 0, 1));
                }
                await p.WaitForExitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                throw;
            }
            string err = await errTask.ConfigureAwait(false);
            if (p.ExitCode != 0) App.Log("convert ffmpeg: " + (err.Length > 600 ? err[^600..] : err));
            return p.ExitCode;
        }

        static Process Start(string ffmpeg, IEnumerable<string> args)
        {
            var psi = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardErrorEncoding = Encoding.UTF8, StandardOutputEncoding = Encoding.UTF8,
            };
            foreach (var a in args) psi.ArgumentList.Add(a); // each argument quoted by .NET: file names can't inject options
            return Process.Start(psi) ?? throw new ConvertException("ffmpeg didn't start.");
        }
    }
}

/// <summary>Runs work on a fresh STA thread (Office, the shell and WPF imaging all want one).</summary>
internal static class StaThread
{
    public static Task<T> Run<T>(Func<T> work)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            try { tcs.SetResult(work()); }
            catch (Exception ex) { tcs.SetException(ex); }
        }) { IsBackground = true, Name = "NovaBar STA work" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return tcs.Task;
    }
}
