using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace IntelligentCursor;

/// Modificateurs (indépendants du côté).
[Flags]
internal enum Mods { None = 0, Ctrl = 1, Alt = 2, Shift = 4, Win = 8 }

internal static class Vk
{
    public const int LShift = 0xA0, RShift = 0xA1, LCtrl = 0xA2, RCtrl = 0xA3, LAlt = 0xA4, RAlt = 0xA5,
        LWin = 0x5B, RWin = 0x5C, Shift = 0x10, Ctrl = 0x11, Alt = 0x12,
        Back = 0x08, Tab = 0x09, Return = 0x0D, Escape = 0x1B, Space = 0x20, PageUp = 0x21, PageDown = 0x22,
        End = 0x23, Home = 0x24, Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28, Insert = 0x2D, Delete = 0x2E,
        F1 = 0x70, F23 = 0x86, F24 = 0x87, Apps = 0x5D,
        /// Touche non attribuée envoyée pour « masquer » Alt ou Win : sans elle, relâcher Alt active le menu
        /// de l'app et relâcher Win ouvre le menu Démarrer.
        Mask = 0xE8;

    /// La touche Copilot des PC récents envoie Win gauche + Maj gauche + F23.
    public const string CopilotName = "Copilot";

    /// La disposition du clavier a-t-elle une touche AltGr (français, allemand…) ?
    public static bool HasAltGr
    {
        get
        {
            try
            {
                var hkl = Native.GetKeyboardLayout(0);
                foreach (var c in "@€#{[|\\~")
                {
                    short r = Native.VkKeyScanEx(c, hkl);
                    if (r != -1 && ((r >> 8) & 0x06) == 0x06) return true;
                }
            }
            catch { }
            return false;
        }
    }

    /// Libellé d'une touche modificatrice précise : « Ctrl droit », « Alt gauche », « AltGr »…
    public static string SidedLabel(int vk)
    {
        if (vk == RAlt && HasAltGr) return "AltGr";
        var sym = Symbols(ModOf(vk)).FirstOrDefault() ?? "";
        return Side(vk) is string side ? $"{sym} {side}" : sym;
    }

    public static bool IsModifier(int vk) => vk is LShift or RShift or LCtrl or RCtrl or LAlt or RAlt or LWin or RWin
        or Shift or Ctrl or Alt;

    public static Mods ModOf(int vk) => vk switch
    {
        LCtrl or RCtrl or Ctrl => Mods.Ctrl,
        LAlt or RAlt or Alt => Mods.Alt,
        LShift or RShift or Shift => Mods.Shift,
        LWin or RWin => Mods.Win,
        _ => Mods.None,
    };

    public static int Twin(int vk) => vk switch
    {
        LCtrl => RCtrl, RCtrl => LCtrl, LShift => RShift, RShift => LShift,
        LAlt => RAlt, RAlt => LAlt, LWin => RWin, RWin => LWin, _ => 0,
    };

    public static string? Side(int vk) => vk switch
    {
        RCtrl or RShift or RAlt or RWin => "droit",
        LCtrl or LShift or LAlt or LWin => "gauche",
        _ => null,
    };

    public static bool IsFunctionKey(int vk) => vk >= F1 && vk <= F24;

    public static string Name(int vk)
    {
        switch (vk)
        {
            case Space: return "Espace";
            case Return: return "Entrée";
            case Tab: return "Tab";
            case Back: return "Retour";
            case Delete: return "Suppr";
            case Insert: return "Inser";
            case Escape: return "Échap";
            case Left: return "←";
            case Right: return "→";
            case Up: return "↑";
            case Down: return "↓";
            case Home: return "Début";
            case End: return "Fin";
            case PageUp: return "Pg préc";
            case PageDown: return "Pg suiv";
            case Apps: return "Menu";
            case 0x14: return "Verr. Maj";
            case 0x13: return "Pause";
            case 0x2C: return "Impr. écran";
            case 0x91: return "Arrêt défil";
            case 0x90: return "Verr. Num";
            case 0x6A: return "Pavé *";
            case 0x6B: return "Pavé +";
            case 0x6D: return "Pavé -";
            case 0x6E: return "Pavé ,";
            case 0x6F: return "Pavé /";
            case 0xAD: return "Muet";
            case 0xAE: return "Volume -";
            case 0xAF: return "Volume +";
            case 0xB0: return "Piste suiv";
            case 0xB1: return "Piste préc";
            case 0xB2: return "Stop";
            case 0xB3: return "Lecture";
            case 0xB4: return "Mail";
            case 0xB5: return "Média";
            case 0xB6: return "App 1";
            case 0xB7: return "App 2";
            case 0xA6: return "Précédent";
            case 0xA7: return "Suivant";
            case 0xA8: return "Actualiser";
            case 0xAA: return "Rechercher";
            case 0xAB: return "Favoris";
            case 0xAC: return "Accueil";
            case 0x5F: return "Veille";
        }
        if (IsFunctionKey(vk)) return $"F{vk - F1 + 1}";
        if (vk is >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A) return ((char)vk).ToString();
        if (vk is >= 0x60 and <= 0x69) return $"Pavé {vk - 0x60}";
        // Touches de ponctuation : caractère de la disposition active (AZERTY, QWERTY…).
        uint ch = Native.MapVirtualKey((uint)vk, 2) & 0x7FFF;
        if (ch > 32) return char.ToUpperInvariant((char)ch).ToString();
        return $"#{vk}";
    }

    public static string[] Symbols(Mods m)
    {
        var s = new List<string>();
        if (m.HasFlag(Mods.Ctrl)) s.Add("Ctrl");
        if (m.HasFlag(Mods.Alt)) s.Add("Alt");
        if (m.HasFlag(Mods.Shift)) s.Add("Maj");
        if (m.HasFlag(Mods.Win)) s.Add("Win");
        return s.ToArray();
    }
}

/// Raccourci d'activation.
///  • Modificateurs seuls (ex. Ctrl droit) : maintenir = parler, double appui = barre de chat.
///  • Combinaison avec une touche (ex. Alt+Espace, F8) : maintenir = parler, appui bref = barre de chat.
internal sealed record Shortcut(int? KeyCode, Mods Modifiers, int? ModifierKeyCode, string? KeyName)
{
    /// Par défaut : Ctrl droit seul (Alt droit = AltGr sur les claviers français).
    public static readonly Shortcut Default = new(null, Mods.Ctrl, Vk.RCtrl, null);

    [JsonIgnore] public bool IsModifierOnly => KeyCode == null;
    [JsonIgnore] public bool IsSingleModifier => IsModifierOnly && Vk.Symbols(Modifiers).Length == 1;

    [JsonIgnore] public bool IsCopilot => KeyName == Vk.CopilotName;

    public string[] Keycaps()
    {
        if (IsCopilot) return [Vk.CopilotName];
        var caps = Vk.Symbols(Modifiers).ToList();
        if (IsSingleModifier && ModifierKeyCode is int code && Vk.Side(code) != null)
            caps = [Vk.SidedLabel(code)];
        if (KeyName != null) caps.Add(KeyName);
        return caps.ToArray();
    }

    public string Label => string.Join(" ", Keycaps());

    [JsonIgnore]
    public string UsageHint => IsModifierOnly
        ? "Maintenir : parler   ·   Double appui : écrire"
        : "Maintenir : parler   ·   Appui bref : écrire";

    public static Shortcut Current
    {
        get
        {
            try
            {
                if (Prefs.GetNode(PrefKey.Shortcut) is JsonNode n && n.Deserialize<Shortcut>() is Shortcut s) return s;
            }
            catch { }
            return Default;
        }
        set
        {
            Prefs.SetNode(PrefKey.Shortcut, JsonSerializer.SerializeToNode(value));
            KeyConfig.Shared.Reload();
        }
    }
}

/// Quand une commande est active.
internal enum CommandScope { Answer, Bubble, Approval, Agent, Silent, Global }

/// Toutes les actions configurables (Réglages › Commandes).
internal enum Command
{
    CopyAnswer, InsertAnswer, NewConversation, CloseBubble,
    ApproveAction, PauseAgent, StopAgent,
    QuickTranslate, QuickSummarize, QuickExplain, QuickCorrect, QuickHumanize,
    SilentAsk,
    OpenBar, OpenHistory, OpenSettings,
    ToggleHumanize, ToggleDiscreet, TogglePrivate, ToggleAgentMode,
}

internal enum CommandGroup { Answer, Agent, Quick, Silent, Open, Modes }

internal static class CommandInfo
{
    public static readonly Command[] All = Enum.GetValues<Command>();

    public static string Key(this Command c)
    {
        var s = c.ToString();
        return char.ToLowerInvariant(s[0]) + s[1..];
    }

    public static string Title(this CommandGroup g) => g switch
    {
        CommandGroup.Answer => "Réponse affichée",
        CommandGroup.Agent => "Mode Agent",
        CommandGroup.Quick => "Actions rapides",
        CommandGroup.Silent => "Question silencieuse",
        CommandGroup.Open => "Ouvrir",
        _ => "Modes",
    };

    public static string Footer(this CommandGroup g) => g switch
    {
        CommandGroup.Answer => "Actifs seulement quand une réponse est affichée (Fermer : dès que la bulle est visible ; arrête aussi l'agent).",
        CommandGroup.Agent => "Autoriser : quand l'agent attend ta validation. Pause / reprise : pendant une tâche (en pause, écris une précision dans la bulle avant de reprendre) ; après une tâche terminée ou arrêtée, la relance avec toute la conversation. Arrêter : garde la conversation pour la relancer.",
        CommandGroup.Quick => "Partout : sur le texte surligné, sinon sur ce qui est sous le curseur. La réponse arrive tout de suite.",
        CommandGroup.Silent => "Seulement si la question silencieuse est activée (Réglages › Discrétion) : envoie l'écran avec ta question préenregistrée, sans ouvrir de bulle. Échap annule.",
        CommandGroup.Open => "Partout.",
        _ => "Partout : active ou coupe le mode.",
    };

    public static CommandGroup Group(this Command c) => c switch
    {
        Command.CopyAnswer or Command.InsertAnswer or Command.NewConversation or Command.CloseBubble => CommandGroup.Answer,
        Command.ApproveAction or Command.PauseAgent or Command.StopAgent => CommandGroup.Agent,
        Command.QuickTranslate or Command.QuickSummarize or Command.QuickExplain or Command.QuickCorrect or Command.QuickHumanize => CommandGroup.Quick,
        Command.SilentAsk => CommandGroup.Silent,
        Command.OpenBar or Command.OpenHistory or Command.OpenSettings => CommandGroup.Open,
        _ => CommandGroup.Modes,
    };

    public static CommandScope Scope(this Command c) => c switch
    {
        Command.CopyAnswer or Command.InsertAnswer or Command.NewConversation => CommandScope.Answer,
        Command.CloseBubble => CommandScope.Bubble,
        Command.ApproveAction => CommandScope.Approval,
        Command.PauseAgent or Command.StopAgent => CommandScope.Agent,
        Command.SilentAsk => CommandScope.Silent,
        _ => CommandScope.Global,
    };

    public static string Title(this Command c) => c switch
    {
        Command.CopyAnswer => "Copier la réponse",
        Command.InsertAnswer => "Insérer la réponse dans le champ actif",
        Command.NewConversation => "Nouvelle conversation",
        Command.CloseBubble => "Fermer la bulle / arrêter l'agent",
        Command.ApproveAction => "Autoriser l'action proposée",
        Command.PauseAgent => "Pause / reprise / relance de l'agent",
        Command.StopAgent => "Arrêter l'agent",
        Command.QuickTranslate => "Traduire",
        Command.QuickSummarize => "Résumer",
        Command.QuickExplain => "Expliquer",
        Command.QuickCorrect => "Corriger",
        Command.QuickHumanize => "Humaniser",
        Command.SilentAsk => "Poser la question silencieuse",
        Command.OpenBar => "Écrire une question",
        Command.OpenHistory => "Historique",
        Command.OpenSettings => "Réglages",
        Command.ToggleHumanize => "Humanize",
        Command.ToggleDiscreet => "Mode discret",
        Command.TogglePrivate => "Mode privé",
        _ => "Mode Agent",
    };

    public static string Symbol(this Command c) => c switch
    {
        Command.CopyAnswer => Icons.Copy,
        Command.InsertAnswer => Icons.Insert,
        Command.NewConversation => Icons.Refresh,
        Command.CloseBubble => Icons.Close,
        Command.ApproveAction => Icons.CheckCircle,
        Command.PauseAgent => Icons.Pause,
        Command.StopAgent => Icons.Stop,
        Command.QuickTranslate => Icons.Translate,
        Command.QuickSummarize => Icons.Summarize,
        Command.QuickExplain => Icons.Lightbulb,
        Command.QuickCorrect => Icons.Seal,
        Command.QuickHumanize => Icons.Scribble,
        Command.SilentAsk => Icons.Dot,
        Command.OpenBar => Icons.TextCursor,
        Command.OpenHistory => Icons.History,
        Command.OpenSettings => Icons.Settings,
        Command.ToggleHumanize => Icons.Scribble,
        Command.ToggleDiscreet => Icons.Eye,
        Command.TogglePrivate => Icons.EyeOff,
        _ => Icons.Agent,
    };

    public static QuickAction? Quick(this Command c) => c switch
    {
        Command.QuickTranslate => QuickAction.Translate,
        Command.QuickSummarize => QuickAction.Summarize,
        Command.QuickExplain => QuickAction.Explain,
        Command.QuickCorrect => QuickAction.Correct,
        Command.QuickHumanize => QuickAction.Humanize,
        _ => null,
    };

    /// Par défaut : déclencheur + une lettre, Échap et Entrée seuls.
    public static KeyBinding DefaultBinding(this Command c) => c switch
    {
        Command.CopyAnswer => KeyBinding.Linked('C', "C"),
        Command.InsertAnswer => KeyBinding.Linked('I', "I"),
        Command.NewConversation => KeyBinding.Linked('N', "N"),
        Command.CloseBubble => KeyBinding.Plain(Vk.Escape, "Échap"),
        Command.ApproveAction => KeyBinding.Plain(Vk.Return, "Entrée"),
        Command.PauseAgent => KeyBinding.Linked('P', "P"),
        Command.StopAgent => KeyBinding.Linked('S', "S"),
        Command.QuickTranslate => KeyBinding.Linked('T', "T"),
        Command.QuickSummarize => KeyBinding.Linked('R', "R"),
        Command.QuickExplain => KeyBinding.Linked('E', "E"),
        Command.QuickCorrect => KeyBinding.Linked('G', "G"),
        Command.QuickHumanize => KeyBinding.Linked('H', "H"),
        Command.SilentAsk => KeyBinding.Linked('D', "D"),
        _ => KeyBinding.None,
    };

    /// Raccourci actuel, tel qu'affiché dans la bulle (ex. « Ctrl droit C »), ou null.
    public static string? ShortcutLabel(this Command c)
    {
        var config = KeyConfig.Shared;
        var b = config.Binding(c);
        return b.IsUsable(config.Trigger) ? b.Label(config.Trigger) : null;
    }

    /// Infobulle « Titre (raccourci) ».
    public static string HelpText(this Command c) => c.ShortcutLabel() is string l ? $"{c.Title()} ({l})" : c.Title();
}

/// Raccourci d'une commande.
///  • lié : les modificateurs du déclencheur (avec son côté) + une touche → suit le déclencheur s'il change ;
///  • personnalisé : une combinaison fixe (ou une touche seule comme Échap) ;
///  • aucun.
internal sealed record KeyBinding(bool IsLinked, int? KeyCode, Mods Modifiers, string? KeyName)
{
    public static readonly KeyBinding None = new(false, null, Mods.None, null);
    public static KeyBinding Linked(int code, string name) => new(true, code, Mods.None, name);
    public static KeyBinding Plain(int code, string name) => new(false, code, Mods.None, name);

    [JsonIgnore] public bool IsNone => KeyCode == null;

    public string[] Keycaps(Shortcut trigger)
    {
        if (KeyCode is not int code) return [];
        List<string> caps;
        if (IsLinked)
        {
            caps = Vk.Symbols(trigger.Modifiers).ToList();
            if (trigger.IsCopilot) caps = [Vk.CopilotName];
            else if (trigger.IsSingleModifier && trigger.ModifierKeyCode is int m && Vk.Side(m) != null)
                caps = [Vk.SidedLabel(m)];
        }
        else caps = Vk.Symbols(Modifiers).ToList();
        caps.Add(KeyName ?? Vk.Name(code));
        return caps.ToArray();
    }

    public string Label(Shortcut trigger) => string.Join(" ", Keycaps(trigger));

    /// Un raccourci lié n'a de sens que si le déclencheur comporte des modificateurs.
    public bool IsUsable(Shortcut trigger) => KeyCode != null && (!IsLinked || trigger.Modifiers != Mods.None);

    /// L'événement clavier correspond-il à ce raccourci ? `down` = touches modificatrices enfoncées (avec leur côté).
    public bool Matches(int code, Mods flags, IReadOnlySet<int> down, Shortcut trigger)
    {
        if (KeyCode != code || !IsUsable(trigger)) return false;
        if (IsLinked)
        {
            if (flags != trigger.Modifiers) return false;
            // Déclencheur sur une seule touche modificatrice : on exige ce côté-là précisément.
            if (trigger.IsSingleModifier && trigger.ModifierKeyCode is int key && Vk.Side(key) != null)
                return down.Contains(key) && !down.Contains(Vk.Twin(key));
            return true;
        }
        return flags == Modifiers;
    }

    /// Identité « physique » pour détecter les conflits entre commandes.
    public string? Signature(Shortcut trigger)
    {
        if (KeyCode is not int code || !IsUsable(trigger)) return null;
        if (IsLinked)
        {
            int side = trigger.IsSingleModifier ? trigger.ModifierKeyCode ?? 0 : 0;
            return $"{(int)trigger.Modifiers}-{side}-{code}";
        }
        return $"{(int)Modifiers}-0-{code}";
    }
}

/// Configuration clavier lue à chaque frappe par le crochet clavier : gardée en mémoire (thread-safe).
internal sealed class KeyConfig
{
    public static readonly KeyConfig Shared = new();
    private readonly object gate = new();
    private Shortcut trigger = Shortcut.Default;
    private Dictionary<Command, KeyBinding> bindings = new();

    private KeyConfig() { Reload(); }

    public Shortcut Trigger { get { lock (gate) return trigger; } }
    public Dictionary<Command, KeyBinding> Bindings { get { lock (gate) return new(bindings); } }
    public KeyBinding Binding(Command c) { lock (gate) return bindings.TryGetValue(c, out var b) ? b : c.DefaultBinding(); }

    public void Reload()
    {
        var t = Shortcut.Current;
        var stored = StoredBindings;
        var all = new Dictionary<Command, KeyBinding>();
        foreach (var c in CommandInfo.All) all[c] = stored.TryGetValue(c.Key(), out var b) ? b : c.DefaultBinding();
        lock (gate)
        {
            trigger = t;
            bindings = all;
        }
    }

    public static Dictionary<string, KeyBinding> StoredBindings
    {
        get
        {
            try
            {
                if (Prefs.GetNode(PrefKey.Bindings) is JsonNode n &&
                    n.Deserialize<Dictionary<string, KeyBinding>>() is { } d) return d;
            }
            catch { }
            return new();
        }
    }

    /// `b` null = raccourci par défaut.
    public static void SetBinding(KeyBinding? b, Command c)
    {
        var all = StoredBindings;
        if (b == null) all.Remove(c.Key()); else all[c.Key()] = b;
        Prefs.SetNode(PrefKey.Bindings, JsonSerializer.SerializeToNode(all));
        Shared.Reload();
    }

    public static void ResetAll()
    {
        Prefs.Remove(PrefKey.Bindings);
        Shared.Reload();
    }
}
