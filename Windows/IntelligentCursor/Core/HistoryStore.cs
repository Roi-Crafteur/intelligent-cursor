using System.IO;
using System.Text.Json;

namespace IntelligentCursor;

internal sealed class HistoryEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime Date { get; set; } = DateTime.Now;
    /// "question" ou "agent".
    public string Kind { get; set; } = "question";
    public string Question { get; set; } = "";
    public string Answer { get; set; } = "";
    public string Model { get; set; } = "";
    public int Captures { get; set; }
    /// Nom du fichier miniature.
    public string? Thumbnail { get; set; }
    /// Conversation à laquelle appartient l'échange (null pour les anciennes entrées : échange isolé).
    public Guid? Conversation { get; set; }
}

/// Historique local : %LOCALAPPDATA%\IntelligentCursor\History (jamais envoyé ailleurs).
internal sealed class HistoryStore
{
    public static readonly HistoryStore Shared = new();
    public event Action? Changed;

    public List<HistoryEntry> Entries { get; private set; } = new();
    public readonly string Dir = Path.Combine(Log.Dir, "History");
    private string IndexPath => Path.Combine(Dir, "history.json");
    private const int Limit = 500;

    private HistoryStore()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            if (File.Exists(IndexPath))
                Entries = JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(IndexPath)) ?? new();
        }
        catch (Exception e) { Log.Error("Lecture de l'historique", e); }
    }

    public void Add(HistoryEntry e, byte[]? screenshot)
    {
        if (screenshot != null && ScreenCapturer.Thumbnail(screenshot) is byte[] thumb)
        {
            var name = $"{e.Id}.jpg";
            try { File.WriteAllBytes(Path.Combine(Dir, name), thumb); e.Thumbnail = name; } catch { }
        }
        Entries.Insert(0, e);
        while (Entries.Count > Limit)
        {
            RemoveFiles(Entries[^1]);
            Entries.RemoveAt(Entries.Count - 1);
        }
        Save();
    }

    /// Rattache une entrée (ancienne, sans conversation) à une conversation reprise.
    public void Link(Guid id, Guid conversation)
    {
        var e = Entries.Find(x => x.Id == id);
        if (e == null || e.Conversation != null) return;
        e.Conversation = conversation;
        Save();
    }

    public void Delete(Guid id)
    {
        var i = Entries.FindIndex(x => x.Id == id);
        if (i < 0) return;
        RemoveFiles(Entries[i]);
        Entries.RemoveAt(i);
        Save();
    }

    public void Clear()
    {
        foreach (var e in Entries) RemoveFiles(e);
        Entries.Clear();
        Save();
    }

    public string? ThumbnailPath(HistoryEntry e) =>
        e.Thumbnail is string n && File.Exists(Path.Combine(Dir, n)) ? Path.Combine(Dir, n) : null;

    private void RemoveFiles(HistoryEntry e)
    {
        if (e.Thumbnail is string n) try { File.Delete(Path.Combine(Dir, n)); } catch { }
    }

    private void Save()
    {
        try
        {
            var tmp = IndexPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Entries));
            File.Move(tmp, IndexPath, true);
        }
        catch (Exception e) { Log.Error("Écriture de l'historique", e); }
        Changed?.Invoke();
    }
}
