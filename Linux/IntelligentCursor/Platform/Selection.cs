using System.Text;

namespace IntelligentCursor;

/// Application au premier plan (via X11 : _NET_ACTIVE_WINDOW → _NET_WM_PID → /proc). Sous Wayland, seules
/// les applications X11 sont connues ; pour les autres, le nom est « ? ».
internal static class ActiveApp
{
    public static (int Pid, string Name) Current()
    {
        var w = X11.ActiveWindow();
        if (w == 0) return (0, "?");
        int pid = X11.With(d => X11.WordsProperty(d, w, "_NET_WM_PID") is { Length: > 0 } a ? (int)a[0] : 0, 0);
        return (pid, NameOf(pid));
    }

    public static string NameOf(int pid)
    {
        if (pid <= 0) return "?";
        try { return File.ReadAllText($"/proc/{pid}/comm").Trim().ToLowerInvariant(); }
        catch { return "?"; }
    }

    /// Terminaux : Ctrl+C y interrompt le programme et Ctrl+V n'y colle pas (c'est Ctrl+Maj+C / V).
    private static readonly string[] Terminals =
    [
        "gnome-terminal-", "gnome-terminal", "konsole", "xterm", "uxterm", "alacritty", "kitty", "wezterm-gui", "wezterm",
        "tilix", "terminator", "xfce4-terminal", "foot", "footclient", "urxvt", "rxvt", "st", "terminology", "guake",
        "yakuake", "ptyxis", "kgx", "qterminal", "lxterminal", "mate-terminal", "deepin-terminal", "cool-retro-term",
        "tilda", "sakura", "warp", "blackbox", "ghostty", "contour", "rio",
    ];

    public static bool IsTerminal(string name) => Terminals.Any(t => name == t || name.StartsWith(t) && t.EndsWith('-'));
}

/// Lit le texte surligné dans l'app au premier plan.
///  1. la sélection « primaire » de Linux (le texte surligné, sans rien copier), si elle est nouvelle ;
///  2. sinon, copie simulée (Ctrl+C), puis le presse-papiers d'origine est remis.
internal static class SelectionReader
{
    /// Éditeurs de code qui copient toute la ligne quand rien n'est sélectionné : pas de Ctrl+C simulé.
    private static readonly string[] NoCopyFallback =
    [
        "code", "cursor", "code-insiders", "codium", "vscodium", "sublime_text", "zed", "zeditor", "idea", "pycharm", "webstorm",
        "rider", "clion", "goland", "phpstorm", "rubymine", "datagrip", "studio", "kate", "gedit", "gnome-text-edit",
    ];

    private static nint lastPrimaryStamp = -1;
    private static string? lastPrimaryText;

    /// `allowCopy` : false si notre bulle a le clavier (le Ctrl+C simulé arriverait chez nous).
    public static async Task<string?> ReadAsync(bool allowCopy = true)
    {
        var (pid, name) = ActiveApp.Current();
        if (pid == Environment.ProcessId) return null;

        // Sélection primaire : seulement si elle a changé depuis la dernière lecture (elle reste disponible
        // après que le texte n'est plus surligné ; une sélection déjà utilisée n'est pas reprise).
        var primary = await Task.Run(() => XSelection.ReadPrimary());
        if (primary is { } p && !string.IsNullOrWhiteSpace(p.Text) && (p.Stamp != lastPrimaryStamp || p.Stamp == 0 && p.Text != lastPrimaryText))
        {
            lastPrimaryStamp = p.Stamp;
            lastPrimaryText = p.Text;
            Log.Info($"Sélection lue (sélection primaire, {name}, {p.Text.Length} car.)");
            return Clamp(p.Text.Trim());
        }
        // Application inconnue (application Wayland) ou terminal : Ctrl+C pourrait interrompre un programme.
        if (!allowCopy || name == "?" || ActiveApp.IsTerminal(name) || NoCopyFallback.Any(n => name == n || name.StartsWith(n + "-")))
        {
            Log.Info($"Pas de sélection lisible dans {name}");
            return null;
        }
        var copied = await CopyFallback();
        Log.Info($"Sélection {(copied == null ? "absente" : "lue par copie")} ({name})");
        return copied == null ? null : Clamp(copied);
    }

    private static string Clamp(string t) => t.Length > 20000 ? t[..20000] : t;

    private static async Task<string?> CopyFallback()
    {
        var saved = ClipboardHelper.Snapshot();
        // On prend le presse-papiers (vide) : si l'app copie, elle le reprend, et on le sait.
        int gen = XSelection.Clipboard.Own(new Dictionary<string, byte[]>());
        await InputController.CtrlChord('C');
        for (int i = 0; i < 10; i++)
        {
            await Task.Delay(25);
            if (!XSelection.Clipboard.StillOurs(gen)) break;
        }
        if (XSelection.Clipboard.StillOurs(gen)) { ClipboardHelper.Restore(saved); return null; }   // rien n'était sélectionné
        await Task.Delay(20);
        var text = ClipboardHelper.GetText();
        ClipboardHelper.Restore(saved);
        text = text?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }
}

/// Presse-papiers : lecture, écriture, sauvegarde et restauration (via X11, que Wayland relaie aussi).
internal static class ClipboardHelper
{
    public static string? GetText() => XSelection.ReadText("CLIPBOARD");

    public static bool SetText(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        XSelection.Clipboard.Own(new Dictionary<string, byte[]>
        {
            ["UTF8_STRING"] = bytes, ["text/plain;charset=utf-8"] = bytes, ["text/plain"] = bytes,
            ["STRING"] = Encoding.Latin1.GetBytes(text), ["TEXT"] = bytes,
        });
        return XSelection.Clipboard.Ready;
    }

    public static Dictionary<string, byte[]>? Snapshot() => XSelection.Snapshot("CLIPBOARD");

    public static void Restore(Dictionary<string, byte[]>? saved)
    {
        if (saved == null || saved.Count == 0) return;
        XSelection.Clipboard.Own(saved);
    }
}

/// Colle un texte dans le champ actif de l'app au premier plan (Ctrl+V simulé, Ctrl+Maj+V dans un terminal),
/// puis rend au presse-papiers son contenu d'origine.
internal static class Paster
{
    public static async Task Paste(string text)
    {
        var saved = ClipboardHelper.Snapshot();
        if (!ClipboardHelper.SetText(text)) { Log.Error("Insertion : presse-papiers indisponible"); return; }
        int ours = XSelection.Clipboard.Generation;
        await Task.Delay(30);
        if (ActiveApp.IsTerminal(ActiveApp.Current().Name)) await InputController.KeyCombo("ctrl+shift+v");
        else await InputController.CtrlChord('V');
        Log.Info("Réponse insérée dans l'app au premier plan");
        // Laisse l'app lire le presse-papiers, puis restaure (sauf si quelqu'un a copié entre-temps).
        await Task.Delay(500);
        if (XSelection.Clipboard.StillOurs(ours)) ClipboardHelper.Restore(saved);
    }
}

/// Sélections X11 (CLIPBOARD, PRIMARY) : lecture par une connexion à part, et service des données quand
/// l'app est propriétaire (un thread qui répond aux demandes des autres applications).
internal static unsafe class XSelection
{
    private const int Timeout = 800;

    // MARK: Lecture

    public static string? ReadText(string selection)
    {
        foreach (var target in new[] { "UTF8_STRING", "text/plain;charset=utf-8", "STRING" })
        {
            var b = Read(selection, target);
            if (b != null) return target == "STRING" ? Encoding.Latin1.GetString(b) : Encoding.UTF8.GetString(b).TrimEnd('\0');
        }
        return null;
    }

    /// Texte de la sélection primaire et horodatage de sa prise (0 si inconnu).
    public static (string Text, nint Stamp)? ReadPrimary()
    {
        bool none = X11.With(d => X11.XGetSelectionOwner(d, X11.Atom(d, "PRIMARY")) == 0, true);
        if (none) return null;
        var text = ReadText("PRIMARY");
        if (text == null) return null;
        nint stamp = 0;
        if (Read("PRIMARY", "TIMESTAMP") is { Length: >= 4 } t) stamp = t.Length >= 8 ? (nint)BitConverter.ToInt64(t) : BitConverter.ToInt32(t);
        return (text, stamp);
    }

    /// Formats gardés lors d'une sauvegarde du presse-papiers.
    private static readonly string[] Kept =
    [
        "UTF8_STRING", "text/plain;charset=utf-8", "text/plain", "STRING", "TEXT", "text/html", "text/uri-list",
        "x-special/gnome-copied-files", "application/x-kde-cutselection", "image/png", "text/rtf",
    ];

    public static Dictionary<string, byte[]>? Snapshot(string selection)
    {
        if (X11.With(d => X11.XGetSelectionOwner(d, X11.Atom(d, selection)) == 0, true)) return null;
        if (Clipboard.Owns && selection == "CLIPBOARD") return Clipboard.Current();
        var targets = Targets(selection);
        var saved = new Dictionary<string, byte[]>();
        var start = Environment.TickCount64;
        foreach (var t in Kept)
        {
            if (!targets.Contains(t)) continue;
            if (Environment.TickCount64 - start > 1500) break;
            if (Read(selection, t) is { } b) saved[t] = b;
        }
        return saved;
    }

    private static HashSet<string> Targets(string selection)
    {
        var set = new HashSet<string>();
        var raw = Read(selection, "TARGETS", raw: true);
        if (raw == null) return set;
        X11.With(d =>
        {
            for (int i = 0; i + 8 <= raw.Length; i += 8)
            {
                var atom = (nint)BitConverter.ToInt64(raw, i);
                var p = X11.XGetAtomName(d, atom);
                if (p == 0) continue;
                set.Add(new string((sbyte*)p));
                X11.XFree(p);
            }
        });
        return set;
    }

    /// Demande la sélection dans un format et attend la réponse (avec transfert « INCR » pour les gros contenus).
    /// `raw` : données 32 bits rendues telles quelles (8 octets par élément, comme Xlib).
    public static byte[]? Read(string selection, string target, bool raw = false)
    {
        var d = X11.OpenPrivate();
        if (d == 0) return null;
        try
        {
            var root = X11.XDefaultRootWindow(d);
            var win = X11.XCreateSimpleWindow(d, root, -10, -10, 1, 1, 0, 0, 0);
            X11.XSelectInput(d, win, X11.PropertyChangeMask);
            var sel = X11.Atom(d, selection);
            var tgt = X11.Atom(d, target);
            var prop = X11.Atom(d, "IC_SELECTION");
            var incr = X11.Atom(d, "INCR");
            X11.XConvertSelection(d, sel, tgt, prop, win, 0);
            X11.XFlush(d);

            byte* ev = stackalloc byte[192];
            if (!WaitFor(d, ev, e => *(int*)e == X11.SelectionNotify)) return null;
            if (*(nint*)(ev + 56) == 0) return null;   // refusé

            var (type, data) = Take(d, win, prop, raw);
            if (type != incr) return data;

            // Transfert par morceaux : chaque nouveau morceau arrive dans la propriété.
            using var all = new MemoryStream();
            while (true)
            {
                if (!WaitFor(d, ev, e => *(int*)e == X11.PropertyNotify && *(nint*)(e + 40) == prop && *(int*)(e + 56) == 0)) return null;
                var (_, chunk) = Take(d, win, prop, raw);
                if (chunk == null || chunk.Length == 0) break;
                all.Write(chunk);
                if (all.Length > 64 * 1024 * 1024) return null;
            }
            return all.ToArray();
        }
        catch (Exception e) { Log.Error($"Lecture de la sélection {selection}/{target}", e); return null; }
        finally { X11.XCloseDisplay(d); }
    }

    private static bool WaitFor(nint d, byte* ev, Func<nint, bool> match)
    {
        var until = Environment.TickCount64 + Timeout;
        int fd = X11.XConnectionNumber(d);
        while (Environment.TickCount64 < until)
        {
            while (X11.XPending(d) > 0)
            {
                X11.XNextEvent(d, ev);
                if (match((nint)ev)) return true;
            }
            var pfd = new Libc.PollFd { Fd = fd, Events = Libc.POLLIN };
            Libc.Poll(&pfd, 1, (int)Math.Max(1, until - Environment.TickCount64));
        }
        return false;
    }

    private static (nint Type, byte[]? Data) Take(nint d, nint win, nint prop, bool raw)
    {
        if (X11.XGetWindowProperty(d, win, prop, 0, 0x1FFFFFFF, 1, 0, out var type, out int format, out ulong n, out _, out nint p) != 0)
            return (0, null);
        try
        {
            if (p == 0) return (type, []);
            int unit = format switch { 8 => 1, 16 => 2, 32 => raw ? 8 : 8, _ => 1 };
            var bytes = new byte[(int)n * unit];
            new ReadOnlySpan<byte>((void*)p, bytes.Length).CopyTo(bytes);
            return (type, bytes);
        }
        finally { if (p != 0) X11.XFree(p); }
    }

    // MARK: Propriétaire

    public static readonly Owner Clipboard = new("CLIPBOARD");

    /// Garde une sélection et sert ses données aux autres applications (thread dédié).
    internal sealed class Owner(string selection)
    {
        private readonly object gate = new();
        private nint display, window, selAtom;
        private Thread? thread;
        private Dictionary<string, byte[]> data = new();
        private volatile bool owned;
        private int generation;

        public bool Ready => display != 0;
        public bool Owns => owned;
        public int Generation => generation;

        /// Encore propriétaire depuis la prise numéro `gen` (personne n'a copié depuis) ?
        public bool StillOurs(int gen) => owned && generation == gen;

        public Dictionary<string, byte[]> Current() { lock (gate) return new(data); }

        private bool Start()
        {
            if (display != 0) return true;
            display = X11.OpenPrivate();
            if (display == 0) return false;
            window = X11.XCreateSimpleWindow(display, X11.XDefaultRootWindow(display), -10, -10, 1, 1, 0, 0, 0);
            selAtom = X11.Atom(display, selection);
            thread = new Thread(Loop) { IsBackground = true, Name = $"Intelligent Cursor — {selection}" };
            thread.Start();
            return true;
        }

        /// Devient propriétaire avec ces données (format → octets). Renvoie le numéro de la prise.
        public int Own(Dictionary<string, byte[]> content)
        {
            lock (gate)
            {
                if (!Start()) return -1;
                data = new Dictionary<string, byte[]>(content);
                // Les synonymes du texte, pour toutes les applications.
                var text = data.GetValueOrDefault("UTF8_STRING") ?? data.GetValueOrDefault("text/plain;charset=utf-8");
                if (text != null)
                    foreach (var t in new[] { "UTF8_STRING", "text/plain;charset=utf-8", "TEXT", "text/plain" })
                        data.TryAdd(t, text);
                if (text != null && !data.ContainsKey("STRING")) data["STRING"] = Encoding.Latin1.GetBytes(Encoding.UTF8.GetString(text));
                generation++;
                owned = true;
                X11.XSetSelectionOwner(display, selAtom, window, 0);
                X11.XFlush(display);
                return generation;
            }
        }

        private void Loop()
        {
            byte* ev = stackalloc byte[192];
            int fd = X11.XConnectionNumber(display);
            while (true)
            {
                bool any;
                lock (gate) any = X11.XPending(display) > 0;
                if (!any)
                {
                    var pfd = new Libc.PollFd { Fd = fd, Events = Libc.POLLIN };
                    Libc.Poll(&pfd, 1, 500);
                    continue;
                }
                lock (gate)
                {
                    X11.XNextEvent(display, ev);
                    int type = *(int*)ev;
                    try
                    {
                        if (type == X11.SelectionClear && *(nint*)(ev + 40) == selAtom) { owned = false; generation++; }
                        else if (type == X11.SelectionRequest) Answer(ev);
                    }
                    catch (Exception e) { Log.Error($"Service de la sélection {selection}", e); }
                }
            }
        }

        private void Answer(byte* req)
        {
            var d = display;
            nint requestor = *(nint*)(req + 40), sel = *(nint*)(req + 48), target = *(nint*)(req + 56), property = *(nint*)(req + 64);
            nint time = *(nint*)(req + 72);
            if (property == 0) property = target;
            string name = "";
            var p = X11.XGetAtomName(d, target);
            if (p != 0) { name = new string((sbyte*)p); X11.XFree(p); }

            bool ok = false;
            if (owned && sel == selAtom)
            {
                if (name == "TARGETS")
                {
                    var atoms = data.Keys.Append("TARGETS").Append("TIMESTAMP").Select(k => (long)X11.Atom(d, k)).ToArray();
                    fixed (long* a = atoms) X11.XChangeProperty(d, requestor, property, 4 /* XA_ATOM */, 32, X11.PropModeReplace, (byte*)a, atoms.Length);
                    ok = true;
                }
                else if (name == "TIMESTAMP")
                {
                    long t = 0;
                    X11.XChangeProperty(d, requestor, property, 19 /* XA_INTEGER */, 32, X11.PropModeReplace, (byte*)&t, 1);
                    ok = true;
                }
                else if (data.TryGetValue(name, out var bytes))
                {
                    fixed (byte* b = bytes.Length == 0 ? new byte[1] : bytes)
                        X11.XChangeProperty(d, requestor, property, target, 8, X11.PropModeReplace, b, bytes.Length);
                    ok = true;
                }
            }

            byte* ev = stackalloc byte[192];
            new Span<byte>(ev, 192).Clear();
            *(int*)ev = X11.SelectionNotify;
            *(int*)(ev + 16) = 1;
            *(nint*)(ev + 24) = d;
            *(nint*)(ev + 32) = requestor;
            *(nint*)(ev + 40) = sel;
            *(nint*)(ev + 48) = target;
            *(nint*)(ev + 56) = ok ? property : 0;
            *(nint*)(ev + 64) = time;
            X11.XSendEvent(d, requestor, 0, 0, ev);
            X11.XFlush(d);
        }
    }
}

/// Actions en un clic, sur la sélection si elle existe, sinon sur ce qui est sous le curseur.
internal enum QuickAction { Translate, Summarize, Explain, Correct, Humanize }

internal static class QuickActionExt
{
    public static readonly QuickAction[] All = Enum.GetValues<QuickAction>();

    public static string Title(this QuickAction a) => a switch
    {
        QuickAction.Translate => "Traduire",
        QuickAction.Summarize => "Résumer",
        QuickAction.Explain => "Expliquer",
        QuickAction.Correct => "Corriger",
        _ => "Humaniser",
    };

    public static string Symbol(this QuickAction a) => a switch
    {
        QuickAction.Translate => Icons.Translate,
        QuickAction.Summarize => Icons.Summarize,
        QuickAction.Explain => Icons.Lightbulb,
        QuickAction.Correct => Icons.Seal,
        _ => Icons.Scribble,
    };

    /// Question envoyée à Claude.
    public static string Prompt(this QuickAction a, bool hasSelection)
    {
        var target = hasSelection ? "le texte sélectionné" : "ce qui est sous mon curseur (ou le contenu principal visible)";
        return a switch
        {
            QuickAction.Translate => $"Traduis {target}. S'il est en français, traduis-le en anglais ; sinon, en français. Mets uniquement la traduction dans <answer>.",
            QuickAction.Summarize => $"Résume {target} en quelques points essentiels.",
            QuickAction.Explain => $"Explique {target} simplement et clairement.",
            QuickAction.Correct => $"Corrige l'orthographe, la grammaire et la ponctuation de {target}, sans changer le sens ni le ton. Mets uniquement le texte corrigé dans <answer>, puis liste brièvement les corrections importantes.",
            _ => $"Réécris {target} dans le style Humanize ci-dessous, sans changer le fond. Mets uniquement le texte réécrit dans <answer>, sans rien d'autre.\n\nStyle Humanize : {Prompts.HumanizeStyle}",
        };
    }
}
