using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace IntelligentCursor;

/// Lit le texte surligné dans l'app au premier plan.
///  1. UI Automation : sélection de l'élément actif, puis de ses parents (pages web, éditeurs) ;
///  2. en dernier recours, copie simulée (Ctrl+C), puis le presse-papiers d'origine est remis.
internal static class SelectionReader
{
    /// Éditeurs de code qui copient toute la ligne quand rien n'est sélectionné : pas de Ctrl+C simulé.
    private static readonly string[] NoCopyFallback =
    [
        "code", "cursor", "code - insiders", "vscodium", "sublime_text", "zed", "idea64", "pycharm64", "webstorm64",
        "rider64", "clion64", "goland64", "phpstorm64", "rubymine64", "datagrip64", "studio64", "devenv", "notepad++",
        "windowsterminal", "cmd", "powershell", "pwsh", "conhost", "wt",
    ];

    /// `allowCopy` : false si notre bulle a le clavier (le Ctrl+C simulé arriverait chez nous).
    public static async Task<string?> ReadAsync(bool allowCopy = true)
    {
        var fg = Native.GetForegroundWindow();
        if (fg == 0) return null;
        Native.GetWindowThreadProcessId(fg, out var pid);
        if (pid == 0 || pid == Environment.ProcessId) return null;
        string name = "?";
        try { name = Process.GetProcessById((int)pid).ProcessName.ToLowerInvariant(); } catch { }

        // UI Automation : appels inter-processus, sur un thread à part et avec un délai maximal.
        var uia = Task.Run(() => AutomationText(fg));
        var done = await Task.WhenAny(uia, Task.Delay(700));
        if (done == uia && uia.Result is string text)
        {
            Log.Info($"Sélection lue (UI Automation, {name}, {text.Length} car.)");
            return Clamp(text);
        }
        if (!allowCopy || NoCopyFallback.Contains(name))
        {
            Log.Info($"Pas de sélection lisible dans {name}");
            return null;
        }
        var copied = await CopyFallback();
        Log.Info($"Sélection {(copied == null ? "absente" : "lue par copie")} ({name})");
        return copied == null ? null : Clamp(copied);
    }

    private static string Clamp(string t) => t.Length > 20000 ? t[..20000] : t;

    private static string? AutomationText(nint fg)
    {
        try
        {
            var focused = AutomationElement.FocusedElement;
            if (focused == null) return null;
            // L'élément actif doit appartenir à la fenêtre au premier plan.
            Native.GetWindowThreadProcessId(fg, out var pid);
            if (focused.Current.ProcessId != pid) return null;
            var walker = TreeWalker.RawViewWalker;
            var current = focused;
            // L'élément actif, puis jusqu'à 8 parents (zone de texte → document → fenêtre).
            for (int i = 0; i < 9 && current != null; i++)
            {
                if (current.TryGetCurrentPattern(TextPattern.Pattern, out var p) && p is TextPattern tp)
                {
                    var ranges = tp.GetSelection();
                    var text = string.Join("\n", ranges.Select(r => r.GetText(20000))).Trim();
                    if (text.Length > 0) return text;
                }
                if (current == AutomationElement.RootElement) break;
                current = walker.GetParent(current);
            }
        }
        catch (Exception e) { Log.Info($"UI Automation : {e.GetType().Name}"); }
        return null;
    }

    // MARK: Copie simulée

    private static async Task<string?> CopyFallback()
    {
        var saved = ClipboardHelper.Snapshot();
        uint before = Native.GetClipboardSequenceNumber();
        await InputController.CtrlChord('C');
        // L'app met parfois quelques dizaines de ms à remplir le presse-papiers.
        for (int i = 0; i < 10; i++)
        {
            await Task.Delay(25);
            if (Native.GetClipboardSequenceNumber() != before) break;
        }
        if (Native.GetClipboardSequenceNumber() == before) return null;   // rien n'était sélectionné
        await Task.Delay(20);
        var text = ClipboardHelper.GetText();
        ClipboardHelper.Restore(saved);
        text = text?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }
}

/// Presse-papiers : accès avec nouvelles tentatives (une autre app peut l'avoir ouvert), sauvegarde et restauration.
internal static class ClipboardHelper
{
    private static T? Retry<T>(Func<T> f)
    {
        for (int i = 0; i < 6; i++)
        {
            try { return f(); }
            catch (System.Runtime.InteropServices.COMException) { Thread.Sleep(30); }
            catch (System.Runtime.InteropServices.ExternalException) { Thread.Sleep(30); }
            catch (Exception) { return default; }
        }
        return default;
    }

    public static string? GetText() => Retry(() => Clipboard.ContainsText() ? Clipboard.GetText() : null);

    public static bool SetText(string text) => Retry(() => { Clipboard.SetDataObject(text, true); return true; });

    public static Dictionary<string, object>? Snapshot() => Retry(() =>
    {
        var data = Clipboard.GetDataObject();
        if (data == null) return null;
        var saved = new Dictionary<string, object>();
        foreach (var f in data.GetFormats(false))
        {
            try { if (data.GetData(f, false) is object o) saved[f] = o; } catch { }
        }
        return saved;
    });

    public static void Restore(Dictionary<string, object>? saved)
    {
        if (saved == null || saved.Count == 0) return;
        Retry(() =>
        {
            var obj = new DataObject();
            foreach (var (f, o) in saved)
            {
                try { obj.SetData(f, o, false); } catch { }
            }
            Clipboard.SetDataObject(obj, true);
            return true;
        });
    }
}

/// Colle un texte dans le champ actif de l'app au premier plan (Ctrl+V simulé),
/// puis rend au presse-papiers son contenu d'origine.
internal static class Paster
{
    public static async Task Paste(string text)
    {
        var saved = ClipboardHelper.Snapshot();
        if (!ClipboardHelper.SetText(text)) { Log.Error("Insertion : presse-papiers indisponible"); return; }
        uint ours = Native.GetClipboardSequenceNumber();
        await InputController.CtrlChord('V');
        Log.Info("Réponse insérée dans l'app au premier plan");
        // Laisse l'app lire le presse-papiers, puis restaure (sauf si quelqu'un a copié entre-temps).
        await Task.Delay(500);
        if (Native.GetClipboardSequenceNumber() == ours) ClipboardHelper.Restore(saved);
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
