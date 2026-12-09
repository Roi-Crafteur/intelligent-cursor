namespace IntelligentCursor;

/// Limite facultative des appels à l'API (Réglages › Intelligence), désactivée par défaut et personnalisable :
/// N appels par période (secondes, minutes ou heures) et, si on veut, un écart minimal entre deux appels.
/// Au-delà, l'appel suivant attend qu'une place se libère (fenêtre glissante) au lieu d'échouer.
/// Compte tous les appels : questions, agent, tâches en arrière-plan, tous fournisseurs.
internal static class RateLimiter
{
    private static readonly List<DateTime> stamps = new();
    private static readonly object gate = new();
    /// Prévenu chaque seconde d'attente (secondes restantes), puis avec null quand l'appel repart. Thread quelconque.
    public static Action<int?>? OnWait;

    /// Secondes à attendre avant le prochain appel (0 : il peut partir). Sous verrou.
    private static double Delay(DateTime now)
    {
        double window = Prefs.RateLimitWindow, gap = Prefs.RateLimitMinGap;
        stamps.RemoveAll(t => (now - t).TotalSeconds >= Math.Max(window, gap));
        double wait = 0;
        var inWindow = stamps.Where(t => (now - t).TotalSeconds < window).ToList();
        if (inWindow.Count >= Prefs.RateLimitCount) wait = window - (now - inWindow[0]).TotalSeconds;
        if (gap > 0 && stamps.Count > 0) wait = Math.Max(wait, gap - (now - stamps[^1]).TotalSeconds);
        return wait;
    }

    public static async Task AcquireAsync(CancellationToken ct)
    {
        bool waited = false;
        while (true)
        {
            double wait;
            lock (gate)
            {
                var now = DateTime.UtcNow;
                wait = Prefs.RateLimitEnabled ? Delay(now) : 0;
                if (wait <= 0)
                {
                    stamps.Add(now);
                    break;
                }
            }
            if (!waited) Log.Info($"Limite d'appels atteinte : attente de {Math.Ceiling(wait)} s");
            waited = true;
            OnWait?.Invoke(Math.Max(1, (int)Math.Ceiling(wait)));
            // Revérifie chaque seconde (compte à rebours, réglage modifié entre-temps).
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(wait, 0.05, 1)), ct);
        }
        if (waited) OnWait?.Invoke(null);
    }

    /// « 42 s », « 3 min 05 s », « 1 h 12 min ».
    public static string Format(int s) =>
        s < 60 ? $"{s} s" : s < 3600 ? $"{s / 60} min {s % 60:00} s" : $"{s / 3600} h {s % 3600 / 60:00} min";
}
