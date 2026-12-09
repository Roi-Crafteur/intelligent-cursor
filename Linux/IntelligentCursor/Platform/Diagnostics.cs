using System.Text;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace IntelligentCursor;

/// En-tête du journal exporté : de quoi comprendre une panne sans rien de personnel
/// (ni clé API, ni question, ni réponse, ni texte tapé).
internal static class Diagnostics
{
    public static string Header(bool hookRunning)
    {
        static string Yes(bool b) => b ? "oui" : "non";
        var p = ProviderInfo.Current;
        var screens = string.Join(", ", X11.Screens().Select(s => $"{s.Width}×{s.Height}"));
        var sb = new StringBuilder();
        sb.AppendLine("Intelligent Cursor — journal de diagnostic");
        sb.AppendLine($"Exporté le : {DateTime.Now:dddd d MMMM yyyy HH:mm:ss}");
        sb.AppendLine();
        sb.AppendLine($"Version : {Updater.CurrentVersion} (Linux)");
        sb.AppendLine($"Système : {LinuxSetup.Distribution} · noyau {Environment.OSVersion.Version} · .NET {Environment.Version}");
        sb.AppendLine($"Session : {LinuxSetup.SessionLabel}");
        sb.AppendLine($"Ordinateur : {Environment.ProcessorCount} cœurs · écrans : {(screens.Length > 0 ? screens : "?")}");
        sb.AppendLine();
        sb.AppendLine($"Raccourci clavier global : {Yes(hookRunning)} (source : {HotkeyMonitor.SourceLabel}) · lecture du clavier : {Yes(LinuxSetup.CanReadInput)}");
        sb.AppendLine($"Clavier et souris simulés : {InputController.BackendLabel}");
        sb.AppendLine($"Capture d'écran : {LinuxSetup.ScreenshotMethod ?? "aucune"} · micro : {LinuxSetup.RecorderTool ?? "aucun"} · voix : {LinuxSetup.SpeakerTool ?? "aucune"}");
        sb.AppendLine($"Modèle vocal : {SpeechModel.Current} ({(SpeechModel.IsInstalled(SpeechModel.Current) ? "installé" : "non installé")})");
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
    public static async void Export(Window owner, bool hookRunning)
    {
        try
        {
            var desktop = await owner.StorageProvider.TryGetFolderFromPathAsync(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory) is { Length: > 0 } d && Directory.Exists(d)
                    ? d : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Exporter le journal",
                SuggestedFileName = $"Intelligent Cursor - journal {DateTime.Now:yyyy-MM-dd}.txt",
                DefaultExtension = "txt",
                SuggestedStartLocation = desktop,
                FileTypeChoices = [new FilePickerFileType("Texte") { Patterns = ["*.txt"] }],
            });
            if (file == null) return;
            await using (var s = await file.OpenWriteAsync())
            await using (var w = new StreamWriter(s, new UTF8Encoding(false)))
                await w.WriteAsync(Header(hookRunning) + Log.Read());
            Log.Info("Journal exporté");
            if (file.TryGetLocalPath() is string path) Form.Open(Path.GetDirectoryName(path) ?? path);
        }
        catch (Exception e) { Log.Error("Export du journal", e); }
    }
}
