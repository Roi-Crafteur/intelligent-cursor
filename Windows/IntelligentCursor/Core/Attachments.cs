using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

namespace IntelligentCursor;

/// Fichier ou dossier joint à une question (glissé sur la bulle, choisi avec le trombone, ou sélectionné
/// dans l'Explorateur au moment où l'on appelle l'app).
internal sealed record Attachment(string Path, bool IsFolder)
{
    public string Name => System.IO.Path.GetFileName(Path.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : Path;

    public static Attachment? From(string path)
    {
        try
        {
            if (Directory.Exists(path)) return new Attachment(System.IO.Path.GetFullPath(path), true);
            if (File.Exists(path)) return new Attachment(System.IO.Path.GetFullPath(path), false);
        }
        catch { }
        return null;
    }

    public string Glyph => IsFolder ? Icons.Folder
        : Attachments.ImageExtensions.Contains(Ext) ? Icons.Photo
        : Icons.Document;

    private string Ext => System.IO.Path.GetExtension(Path).ToLowerInvariant();
}

/// Contenu des pièces jointes, prêt à envoyer : texte, images et PDF.
internal abstract record AttachmentPart
{
    public sealed record Text(string Value) : AttachmentPart;
    public sealed record Image(string Name, string Mime, byte[] Data) : AttachmentPart;
    public sealed record Pdf(string Name, byte[] Data) : AttachmentPart;
}

internal static class Attachments
{
    public static readonly HashSet<string> ImageExtensions = [".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp"];

    private static readonly HashSet<string> TextExtensions =
    [
        ".txt", ".md", ".markdown", ".csv", ".tsv", ".json", ".xml", ".yaml", ".yml", ".ini", ".cfg", ".conf", ".config",
        ".log", ".toml", ".properties", ".env", ".c", ".h", ".cpp", ".hpp", ".cc", ".cs", ".java", ".kt", ".swift", ".py",
        ".rb", ".go", ".rs", ".php", ".js", ".mjs", ".cjs", ".ts", ".tsx", ".jsx", ".vue", ".svelte", ".html", ".htm",
        ".css", ".scss", ".sass", ".less", ".sh", ".bash", ".zsh", ".ps1", ".psm1", ".bat", ".cmd", ".sql", ".r", ".m",
        ".lua", ".pl", ".dart", ".scala", ".gradle", ".cmake", ".mk", ".tex", ".bib", ".srt", ".vtt", ".rtf", ".svg",
        ".ipynb", ".csproj", ".sln", ".plist", ".gitignore", ".dockerfile", ".tf", ".hcl", ".nix", ".asm", ".s", ".v",
        ".vhd", ".vhdl", ".ino", ".pde", ".lisp", ".clj", ".ex", ".exs", ".erl", ".hs", ".ml", ".fs", ".vb", ".pas",
    ];

    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".svn", ".hg", "node_modules", "bin", "obj", ".vs", ".idea", ".vscode", "__pycache__", ".venv", "venv",
        "env", ".build", "build", "dist", "target", "DerivedData", "Pods", ".gradle", ".next", ".nuxt", ".cache",
        "packages", "vendor", ".terraform",
    };

    // Limites (une requête Claude fait au plus 32 Mo).
    private const int MaxFileChars = 250_000, MaxTextChars = 700_000, MaxTreeEntries = 400, MaxWalk = 4000;
    private const int MaxImages = 8, MaxPdfs = 5;
    private const long MaxPdfBytes = 20_000_000, MaxBinaryBytes = 22_000_000;

    private sealed class Budget
    {
        public int TextChars, Images, Pdfs;
        public long Binary;
    }

    /// Lit les pièces jointes (disque) : à appeler hors du thread de l'interface.
    public static List<AttachmentPart> Read(IReadOnlyList<Attachment> items)
    {
        var parts = new List<AttachmentPart>();
        if (items.Count == 0) return parts;
        var b = new Budget();
        parts.Add(new AttachmentPart.Text(
            "The user attached the following " + (items.Count > 1 ? "files/folders" : items[0].IsFolder ? "folder" : "file") +
            " (\"this file\", \"ce dossier\", \"le PDF\"… refers to them). Paths are on the user's computer:\n" +
            string.Join("\n", items.Select(i => $"- {i.Path}{(i.IsFolder ? "\\ (folder)" : "")}"))));
        foreach (var item in items)
        {
            try
            {
                if (item.IsFolder) ReadFolder(item.Path, parts, b);
                else ReadFile(item.Path, item.Path, parts, b, explicitly: true);
            }
            catch (Exception e)
            {
                Log.Error($"Pièce jointe {item.Name}", e);
                parts.Add(new AttachmentPart.Text($"<file path=\"{item.Path}\">(could not be read: {e.Message})</file>"));
            }
        }
        return parts;
    }

    private static void ReadFolder(string root, List<AttachmentPart> parts, Budget b)
    {
        var files = new List<FileInfo>();
        var tree = new StringBuilder();
        int entries = 0, walked = 0;
        bool truncated = false;

        void Walk(DirectoryInfo dir, int depth)
        {
            IEnumerable<FileSystemInfo> children;
            try { children = dir.EnumerateFileSystemInfos().OrderBy(c => c is FileInfo).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList(); }
            catch { return; }
            foreach (var c in children)
            {
                if (++walked > MaxWalk) { truncated = true; return; }
                if ((c.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 && c.Name.StartsWith('.')) continue;
                var indent = new string(' ', depth * 2);
                if (c is DirectoryInfo d)
                {
                    bool skip = SkippedFolders.Contains(d.Name) || (d.Attributes & FileAttributes.ReparsePoint) != 0;
                    if (entries++ < MaxTreeEntries) tree.Append($"{indent}{d.Name}/{(skip ? " (skipped)" : "")}\n");
                    else truncated = true;
                    if (!skip && depth < 12) Walk(d, depth + 1);
                }
                else if (c is FileInfo f)
                {
                    if (entries++ < MaxTreeEntries) tree.Append($"{indent}{f.Name} ({Size(f.Length)})\n");
                    else truncated = true;
                    files.Add(f);
                }
            }
        }
        Walk(new DirectoryInfo(root), 0);
        if (truncated) tree.Append("… (more entries not listed)\n");
        parts.Add(new AttachmentPart.Text($"<folder path=\"{root}\">\n{tree}</folder>"));

        // Contenu : d'abord les petits fichiers texte (README, config…), puis le reste dans la limite du budget.
        var omitted = new List<string>();
        foreach (var f in files.OrderBy(f => Priority(f)).ThenBy(f => f.Length))
        {
            if (!ReadFile(f.FullName, Path.GetRelativePath(root, f.FullName), parts, b, explicitly: false)) omitted.Add(Path.GetRelativePath(root, f.FullName));
        }
        if (omitted.Count > 0)
            parts.Add(new AttachmentPart.Text($"Contents not included (binary, too large or over the size budget): {string.Join(", ", omitted.Take(60))}{(omitted.Count > 60 ? $"… (+{omitted.Count - 60})" : "")}. Ask the user, or (in agent mode) open them, if you need them."));
    }

    private static int Priority(FileInfo f)
    {
        var n = f.Name.ToLowerInvariant();
        if (n.StartsWith("readme") || n.StartsWith("consigne") || n.StartsWith("enonce") || n.StartsWith("énoncé") || n.StartsWith("tp")) return 0;
        var ext = f.Extension.ToLowerInvariant();
        if (ext is ".pdf" or ".docx") return 1;
        if (TextExtensions.Contains(ext)) return 2;
        return 3;
    }

    /// Ajoute le contenu d'un fichier. Renvoie false s'il n'a pas été inclus.
    private static bool ReadFile(string path, string label, List<AttachmentPart> parts, Budget b, bool explicitly)
    {
        var info = new FileInfo(path);
        var ext = info.Extension.ToLowerInvariant();
        if (ImageExtensions.Contains(ext))
        {
            if (b.Images >= MaxImages || b.Binary > MaxBinaryBytes) return Skip(path, "image limit reached", parts, explicitly);
            var (mime, data) = PrepareImage(path, ext);
            if (data == null) return Skip(path, "unreadable image", parts, explicitly);
            b.Images++;
            b.Binary += data.Length;
            parts.Add(new AttachmentPart.Text($"Image {label}:"));
            parts.Add(new AttachmentPart.Image(info.Name, mime, data));
            return true;
        }
        if (ext == ".pdf")
        {
            if (b.Pdfs >= MaxPdfs || info.Length > MaxPdfBytes || b.Binary + info.Length > MaxBinaryBytes)
                return Skip(path, $"PDF too large or too many PDFs ({Size(info.Length)})", parts, explicitly);
            var data = File.ReadAllBytes(path);
            b.Pdfs++;
            b.Binary += data.Length;
            parts.Add(new AttachmentPart.Text($"PDF {label}:"));
            parts.Add(new AttachmentPart.Pdf(info.Name, data));
            return true;
        }
        string? text = null;
        if (ext == ".docx") text = DocxText(path);
        else if (TextExtensions.Contains(ext) || (info.Length < 2_000_000 && LooksLikeText(path))) text = ReadText(path);
        if (text == null) return Skip(path, $"binary file, {Size(info.Length)}", parts, explicitly);
        if (b.TextChars >= MaxTextChars) return Skip(path, "text budget reached", parts, explicitly);
        int room = Math.Min(MaxFileChars, MaxTextChars - b.TextChars);
        bool cut = text.Length > room;
        if (cut) text = text[..room];
        b.TextChars += text.Length;
        parts.Add(new AttachmentPart.Text($"<file path=\"{label}\">\n{text}{(cut ? "\n… (truncated)" : "")}\n</file>"));
        return true;
    }

    private static bool Skip(string path, string reason, List<AttachmentPart> parts, bool explicitly)
    {
        if (explicitly) parts.Add(new AttachmentPart.Text($"<file path=\"{path}\">(content not included: {reason})</file>"));
        return false;
    }

    private static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} o",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} Ko",
        _ => $"{bytes / 1048576.0:0.#} Mo",
    };

    private static bool LooksLikeText(string path)
    {
        try
        {
            using var s = File.OpenRead(path);
            var buf = new byte[8192];
            int n = s.Read(buf, 0, buf.Length);
            if (n == 0) return true;
            for (int i = 0; i < n; i++) if (buf[i] == 0) return false;
            try { new UTF8Encoding(false, true).GetString(buf, 0, n - Math.Min(3, n - 1)); return true; }
            catch { return false; }
        }
        catch { return false; }
    }

    private static string? ReadText(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('﻿'); }
            catch { return Encoding.Latin1.GetString(bytes); }
        }
        catch { return null; }
    }

    /// Texte d'un document Word (.docx) : paragraphes de word/document.xml.
    private static string? DocxText(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.GetEntry("word/document.xml");
            if (entry == null) return null;
            using var s = entry.Open();
            var doc = XDocument.Load(s);
            XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            var sb = new StringBuilder();
            foreach (var p in doc.Descendants(w + "p"))
            {
                foreach (var el in p.Descendants())
                {
                    if (el.Name == w + "t") sb.Append(el.Value);
                    else if (el.Name == w + "tab") sb.Append('\t');
                    else if (el.Name == w + "br") sb.Append('\n');
                }
                sb.Append('\n');
            }
            return sb.ToString();
        }
        catch { return null; }
    }

    /// Image telle quelle si elle est petite, sinon réduite (1600 px) et recompressée en JPEG.
    private static (string Mime, byte[]? Data) PrepareImage(string path, string ext)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            string? mime = ext switch { ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".webp" => "image/webp", _ => null };
            using var ms = new MemoryStream(bytes);
            var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            if (mime != null && bytes.Length < 3_500_000 && frame.PixelWidth <= 2000 && frame.PixelHeight <= 2000) return (mime, bytes);
            double scale = Math.Min(1, 1600.0 / Math.Max(frame.PixelWidth, frame.PixelHeight));
            BitmapSource src = scale < 1 ? new TransformedBitmap(frame, new System.Windows.Media.ScaleTransform(scale, scale)) : frame;
            var enc = new JpegBitmapEncoder { QualityLevel = 85 };
            enc.Frames.Add(BitmapFrame.Create(src));
            using var outMs = new MemoryStream();
            enc.Save(outMs);
            return ("image/jpeg", outMs.ToArray());
        }
        catch (Exception e)
        {
            Log.Error($"Image jointe {Path.GetFileName(path)}", e);
            return ("", null);
        }
    }

    // MARK: Formats d'envoi

    /// Blocs pour l'API Claude (texte, image, document PDF).
    public static IEnumerable<JsonObject> ClaudeBlocks(List<AttachmentPart> parts)
    {
        foreach (var p in parts)
        {
            switch (p)
            {
                case AttachmentPart.Text t:
                    yield return new JsonObject { ["type"] = "text", ["text"] = t.Value };
                    break;
                case AttachmentPart.Image i:
                    yield return new JsonObject
                    {
                        ["type"] = "image",
                        ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = i.Mime, ["data"] = Convert.ToBase64String(i.Data) },
                    };
                    break;
                case AttachmentPart.Pdf d:
                    yield return new JsonObject
                    {
                        ["type"] = "document",
                        ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = "application/pdf", ["data"] = Convert.ToBase64String(d.Data) },
                        ["title"] = d.Name,
                    };
                    break;
            }
        }
    }

    /// Pour les autres fournisseurs : tout le texte (les PDF ne sont pas lus), et les images à part.
    public static (string Text, List<(string Mime, byte[] Data)> Images) CompatParts(List<AttachmentPart> parts)
    {
        var sb = new StringBuilder();
        var images = new List<(string, byte[])>();
        foreach (var p in parts)
        {
            switch (p)
            {
                case AttachmentPart.Text t: sb.Append(t.Value).Append("\n\n"); break;
                case AttachmentPart.Image i: images.Add((i.Mime, i.Data)); sb.Append("(image attached below)\n\n"); break;
                case AttachmentPart.Pdf d: sb.Append($"(PDF {d.Name}: this provider cannot read PDFs here — switch to Claude to read it.)\n\n"); break;
            }
        }
        return (sb.ToString().TrimEnd(), images);
    }
}

/// Fichiers et dossiers sélectionnés dans l'Explorateur (ou sur le Bureau) au premier plan.
internal static class ExplorerSelection
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hWnd, StringBuilder name, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint hWnd, StringBuilder text, int max);

    private static string ClassOf(nint h)
    {
        var sb = new StringBuilder(64);
        GetClassName(h, sb, sb.Capacity);
        return sb.ToString();
    }

    /// À appeler sur le thread de l'interface (STA), avant que la bulle prenne le premier plan.
    public static List<string> Read()
    {
        var result = new List<string>();
        try
        {
            var fg = Native.GetForegroundWindow();
            if (fg == 0) return result;
            var cls = ClassOf(fg);
            bool explorer = cls is "CabinetWClass" or "ExploreWClass";
            bool desktop = cls is "Progman" or "WorkerW";
            if (!explorer && !desktop) return result;
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type == null) return result;
            dynamic shell = Activator.CreateInstance(type)!;
            try
            {
                if (explorer) ReadExplorer(shell, fg, result);
                else ReadDesktop(shell, result);
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }
        catch (Exception e) { Log.Error("Sélection de l'Explorateur", e); }
        if (result.Count > 0) Log.Info($"Sélection de l'Explorateur : {result.Count} élément(s)");
        return result;
    }

    private static void ReadExplorer(dynamic shell, nint fg, List<string> result)
    {
        var titleSb = new StringBuilder(512);
        GetWindowText(fg, titleSb, titleSb.Capacity);
        var title = titleSb.ToString();
        // Windows 11 : un onglet = une entrée, toutes avec la même fenêtre. L'onglet actif donne son nom au titre.
        var candidates = new List<(string Location, List<string> Paths)>();
        foreach (dynamic w in shell.Windows())
        {
            try
            {
                if (w == null || (nint)(long)w.HWND != fg) continue;
                var paths = new List<string>();
                foreach (dynamic it in w.Document.SelectedItems())
                {
                    if (it?.Path is string p && p.Length > 0) paths.Add(p);
                }
                candidates.Add(((string?)w.LocationName ?? "", paths));
            }
            catch { }
        }
        if (candidates.Count == 0) return;
        var pick = candidates.Count == 1 ? candidates[0]
            : candidates.FirstOrDefault(c => c.Location.Length > 0 && title.StartsWith(c.Location, StringComparison.OrdinalIgnoreCase)) is { Paths: not null } byTitle ? byTitle
            : candidates.FirstOrDefault(c => c.Paths.Count > 0) is { Paths: not null } withSel ? withSel
            : candidates[0];
        result.AddRange(pick.Paths.Take(50));
    }

    private static void ReadDesktop(dynamic shell, List<string> result)
    {
        dynamic windows = shell.Windows();
        object loc = 0, root = Type.Missing;
        int hwnd;
        // SWC_DESKTOP = 8, SWFO_NEEDDISPATCH = 1
        dynamic? desk = windows.FindWindowSW(ref loc, ref root, 8, out hwnd, 1);
        if (desk == null) return;
        foreach (dynamic it in desk.Document.SelectedItems())
        {
            if (it?.Path is string p && p.Length > 0) result.Add(p);
            if (result.Count >= 50) break;
        }
    }
}
