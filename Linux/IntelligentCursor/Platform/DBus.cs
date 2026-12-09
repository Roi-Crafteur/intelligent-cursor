using Tmds.DBus.Protocol;

namespace IntelligentCursor;

/// Appels D-Bus de la session : portail de bureau (capture d'écran sous Wayland) et notifications.
internal static class DBus
{
    private static Connection? session;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static async Task<Connection> Session()
    {
        await Gate.WaitAsync();
        try
        {
            if (session != null) return session;
            var c = new Connection(Address.Session ?? throw new InvalidOperationException("pas de bus de session"));
            await c.ConnectAsync();
            return session = c;
        }
        finally { Gate.Release(); }
    }

    /// Capture de tout le bureau par le portail (org.freedesktop.portal.Screenshot, sans dialogue).
    /// GNOME demande une seule fois l'autorisation. Renvoie le chemin du fichier PNG.
    public static async Task<string> PortalScreenshot(CancellationToken ct = default)
    {
        var c = await Session();
        var token = "ic" + Guid.NewGuid().ToString("N")[..12];
        var sender = (c.UniqueName ?? "").TrimStart(':').Replace('.', '_');
        var requestPath = $"/org/freedesktop/portal/desktop/request/{sender}/{token}";
        var done = new TaskCompletionSource<(uint Code, string? Uri)>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var watch = await c.AddMatchAsync(
            new MatchRule { Type = MessageType.Signal, Interface = "org.freedesktop.portal.Request", Member = "Response", Path = requestPath },
            (Message m, object? _) =>
            {
                var r = m.GetBodyReader();
                uint code = r.ReadUInt32();
                var results = r.ReadDictionaryOfStringToVariantValue();
                return (code, results.TryGetValue("uri", out var v) ? v.GetString() : null);
            },
            (Exception? e, (uint, string?) value, object? _, object? _) =>
            {
                if (e != null) done.TrySetException(e); else done.TrySetResult(value);
            },
            ObserverFlags.None, null, null, false);

        MessageBuffer Call()
        {
            using var w = c.GetMessageWriter();
            w.WriteMethodCallHeader(destination: "org.freedesktop.portal.Desktop", path: "/org/freedesktop/portal/desktop",
                @interface: "org.freedesktop.portal.Screenshot", member: "Screenshot", signature: "sa{sv}", flags: MessageFlags.None);
            w.WriteString("");
            var dict = w.WriteDictionaryStart();
            w.WriteDictionaryEntryStart(); w.WriteString("handle_token"); w.WriteVariantString(token);
            w.WriteDictionaryEntryStart(); w.WriteString("interactive"); w.WriteVariantBool(false);
            w.WriteDictionaryEntryStart(); w.WriteString("modal"); w.WriteVariantBool(false);
            w.WriteDictionaryEnd(dict);
            return w.CreateMessage();
        }
        await c.CallMethodAsync(Call(), (Message m, object? _) => m.GetBodyReader().ReadObjectPathAsString(), null);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        using (timeout.Token.Register(() => done.TrySetCanceled()))
        {
            var (code, uri) = await done.Task;
            if (code != 0 || uri == null) throw new InvalidOperationException(code == 1 ? "capture refusée" : "capture impossible");
            return new Uri(uri).LocalPath;
        }
    }

    /// Le portail de capture existe-t-il ?
    public static async Task<bool> HasScreenshotPortal()
    {
        try
        {
            var c = await Session();
            MessageBuffer Call()
            {
                using var w = c.GetMessageWriter();
                w.WriteMethodCallHeader(destination: "org.freedesktop.portal.Desktop", path: "/org/freedesktop/portal/desktop",
                    @interface: "org.freedesktop.DBus.Properties", member: "Get", signature: "ss", flags: MessageFlags.None);
                w.WriteString("org.freedesktop.portal.Screenshot");
                w.WriteString("version");
                return w.CreateMessage();
            }
            var v = await c.CallMethodAsync(Call(), (Message m, object? _) => m.GetBodyReader().ReadVariantValue(), null);
            return true;
        }
        catch { return false; }
    }

    /// Notification du bureau (org.freedesktop.Notifications).
    public static async Task Notify(string title, string body)
    {
        try
        {
            var c = await Session();
            MessageBuffer Call()
            {
                using var w = c.GetMessageWriter();
                w.WriteMethodCallHeader(destination: "org.freedesktop.Notifications", path: "/org/freedesktop/Notifications",
                    @interface: "org.freedesktop.Notifications", member: "Notify", signature: "susssasa{sv}i", flags: MessageFlags.None);
                w.WriteString("Intelligent Cursor");
                w.WriteUInt32(0);
                w.WriteString(LinuxApp.IconPath ?? "");
                w.WriteString(title);
                w.WriteString(body);
                w.WriteArray(Array.Empty<string>());
                var d = w.WriteDictionaryStart();
                w.WriteDictionaryEnd(d);
                w.WriteInt32(8000);
                return w.CreateMessage();
            }
            await c.CallMethodAsync(Call());
        }
        catch (Exception e) { Log.Info($"Notification impossible : {e.Message}"); }
    }
}
