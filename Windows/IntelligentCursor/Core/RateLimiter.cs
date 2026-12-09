namespace IntelligentCursor;

/// Limite facultative du nombre d'appels à l'API par minute (Réglages › Intelligence), désactivée par défaut.
/// Au-delà, l'appel suivant attend qu'une place se libère (fenêtre glissante de 60 s) au lieu d'échouer.
/// Compte tous les appels : questions, agent, tâches en arrière-plan, tous fournisseurs.
internal static class RateLimiter
{
    private static readonly Queue<DateTime> stamps = new();
    private static readonly object gate = new();
    /// Prévenu chaque seconde d'attente (secondes restantes), puis avec null quand l'appel repart. Thread quelconque.
    public static Action<int?>? OnWait;

    public static async Task AcquireAsync(CancellationToken ct)
    {
        bool waited = false;
        while (true)
        {
            double wait;
            lock (gate)
            {
                var now = DateTime.UtcNow;
                while (stamps.Count > 0 && (now - stamps.Peek()).TotalSeconds >= 60) stamps.Dequeue();
                if (!Prefs.RateLimitEnabled || stamps.Count < Prefs.RateLimitPerMinute)
                {
                    stamps.Enqueue(now);
                    break;
                }
                wait = 60 - (now - stamps.Peek()).TotalSeconds;
            }
            if (!waited) Log.Info($"Limite d'appels atteinte ({Prefs.RateLimitPerMinute}/min) : attente");
            waited = true;
            OnWait?.Invoke(Math.Max(1, (int)Math.Ceiling(wait)));
            // Revérifie chaque seconde (compte à rebours, réglage modifié entre-temps).
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(wait, 0.05, 1)), ct);
        }
        if (waited) OnWait?.Invoke(null);
    }
}
