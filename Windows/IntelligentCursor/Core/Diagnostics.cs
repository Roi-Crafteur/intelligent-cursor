using System.IO;
using System.Text;

namespace IntelligentCursor;

/// En-tête du journal exporté : de quoi comprendre une panne sans rien de personnel
/// (ni clé API, ni question, ni réponse, ni texte tapé).
internal static class Diagnostics
{
    public static string Header(bool hookRunning)
    {
        static string Yes(bool b) => b ? "oui" : "non";
        var p = ProviderInfo.Current;
        var screens = string.Join(", ", System.Windows.Forms.Screen.AllScreens.Select(s => $"{s.Bounds.Width}×{s.Bounds.Height}"));
        var sb = new StringBuilder();
        sb.AppendLine("Intelligent Cursor — journal de diagnostic");
        sb.AppendLine($"Exporté le : {DateTime.Now:dddd d MMMM yyyy HH:mm:ss}");
        sb.AppendLine();
        sb.AppendLine($"Version : {Updater.CurrentVersion}");
        sb.AppendLine($"Windows : {Environment.OSVersion.Version} ({(Environment.Is64BitOperatingSystem ? "64" : "32")} bits) · .NET {Environment.Version}");
        sb.AppendLine($"PC : {Environment.ProcessorCount} cœurs · écrans : {screens}");
        sb.AppendLine();
        sb.AppendLine($"Raccourci clavier global : {Yes(hookRunning)} · micro : {Yes(SpeechRecognizer.MicrophoneAllowed)} · dictée en ligne : {Yes(SpeechRecognizer.OnlineSpeechAllowed)}");
        sb.AppendLine($"Fournisseur : {p.Label()} · clé enregistrée : {Yes(p.Key() != null)} · prêt : {Yes(ProviderInfo.HasCredentials)}");
        sb.AppendLine($"Modèle : {(p == Provider.Anthropic ? Prefs.Model.Label() : p.Model())}");
        sb.AppendLine($"Déclencheur : {KeyConfig.Shared.Trigger.Label}");
        sb.AppendLine($"Mode discret : {Yes(Prefs.Discreet)} (niveau {Prefs.DiscreetVisibility}) · mode privé : {Yes(Prefs.PrivateMode)}");
        sb.AppendLine($"Question silencieuse : {(Prefs.SilentEnabled ? $"oui, {Prefs.SilentDelivery.Label()}, raccourci {Command.SilentAsk.ShortcutLabel() ?? "aucun"}" : "non")}");
        sb.AppendLine($"Limite d'appels : {Yes(Prefs.RateLimitEnabled)} · journal détaillé : {Yes(Prefs.VerboseLog)}");
        sb.AppendLine(new string('─', 60));
        return sb.ToString();
    }

    /// Fenêtre « Enregistrer sous » puis écriture de l'en-tête + journal.
    public static void Export(System.Windows.Window owner, bool hookRunning)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"Intelligent Cursor - journal {DateTime.Now:yyyy-MM-dd}.txt",
            Filter = "Texte (*.txt)|*.txt",
            DefaultExt = ".txt",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        };
        if (dlg.ShowDialog(owner) != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, Header(hookRunning) + Log.Read(), new UTF8Encoding(true));
            Log.Info("Journal exporté");
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{dlg.FileName}\"");
        }
        catch (Exception e) { Log.Error("Export du journal", e); }
    }
}
