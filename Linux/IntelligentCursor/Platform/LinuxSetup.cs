using System.Diagnostics;

namespace IntelligentCursor;

/// État des accès propres à Linux (Réglages › Autorisations) et configuration de l'accès au clavier.
internal static class LinuxSetup
{
    public static string SessionLabel => $"{(Os.IsWayland ? "Wayland" : "X11")} · {Os.Desktop}";

    /// Distribution (« Ubuntu 24.04.1 LTS »…).
    public static string Distribution
    {
        get
        {
            try
            {
                foreach (var line in File.ReadLines("/etc/os-release"))
                    if (line.StartsWith("PRETTY_NAME=")) return line[12..].Trim('"');
            }
            catch { }
            return "Linux";
        }
    }

    /// Lecture directe des claviers (groupe « input »), indispensable sous Wayland.
    public static bool CanReadInput => HotkeyMonitor.CanReadDevices || !Os.IsWayland && X11.Available;

    /// Envoi de touches et de clics : partout via /dev/uinput, ou via XTest sous X11.
    public static bool CanInject => Os.IsWayland ? File.Exists("/dev/uinput") && Libc.Access("/dev/uinput", Libc.W_OK) == 0 : InputController.CanInject;

    public static string? RecorderTool => SpeechRecognizer.RecorderCommand()?.Tool;
    public static string? SpeakerTool => Speaker.Tool;
    public static string? ScreenshotMethod => ScreenCapturer.Method;

    /// Capture d'essai de l'écran sous la souris ; renvoie l'erreur, ou null si elle a réussi.
    public static async Task<string?> TestScreenshotAsync()
    {
        try
        {
            var frame = await ScreenCapturer.CaptureAsync(ScreenTarget.UnderMouse());
            Log.Info($"Capture d'essai réussie ({ScreenshotMethod})");
            return frame == null ? "aucune image" : null;
        }
        catch (Exception e)
        {
            Log.Error("Capture d'essai", e);
            return e.Message;
        }
    }

    /// Script exécuté en administrateur (pkexec) : groupe « input » pour le compte, accès de ce groupe à
    /// /dev/uinput (règle udev, module chargé au démarrage), et accès immédiat par ACL pour la session en cours.
    private const string Script = """
        set -e
        user="$1"
        getent group input >/dev/null || groupadd -r input
        usermod -aG input "$user"
        printf 'uinput\n' > /etc/modules-load.d/intelligent-cursor-uinput.conf
        printf 'KERNEL=="uinput", GROUP="input", MODE="0660", OPTIONS+="static_node=uinput"\n' > /etc/udev/rules.d/70-intelligent-cursor-uinput.rules
        modprobe uinput 2>/dev/null || true
        udevadm control --reload-rules 2>/dev/null || true
        udevadm trigger --subsystem-match=misc --sysname-match=uinput 2>/dev/null || true
        [ -e /dev/uinput ] && chgrp input /dev/uinput && chmod 0660 /dev/uinput
        if command -v setfacl >/dev/null 2>&1; then
          setfacl -m "u:$user:rw" /dev/uinput 2>/dev/null || true
          for f in /dev/input/event*; do setfacl -m "u:$user:r" "$f" 2>/dev/null || true; done
        fi
        """;

    /// Demande le mot de passe administrateur (fenêtre du bureau) et applique le script. Renvoie true si réussi.
    public static async Task<bool> ConfigureInputAccessAsync()
    {
        if (!Tools.Has("pkexec")) throw new InvalidOperationException("pkexec est introuvable : installe polkit, ou ajoute ton compte au groupe input à la main (sudo usermod -aG input $USER).");
        var psi = new ProcessStartInfo("pkexec") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in new[] { "sh", "-c", Script, "sh", Environment.UserName }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("pkexec n'a pas démarré.");
        var err = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        var e = (await err).Trim();
        if (p.ExitCode != 0)
        {
            Log.Error($"Configuration de l'accès au clavier : code {p.ExitCode} {e}");
            return false;
        }
        Log.Info("Accès au clavier et à /dev/uinput configuré");
        InputController.Reset();
        return true;
    }
}
