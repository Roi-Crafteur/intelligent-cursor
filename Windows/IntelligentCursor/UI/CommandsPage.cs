using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace IntelligentCursor;

/// Réglages › Commandes : le déclencheur et le raccourci de chaque action.
/// Par défaut, les raccourcis sont « liés » au déclencheur : si Ctrl droit devient Ctrl gauche,
/// Copier passe de Ctrl droit + C à Ctrl gauche + C, et ainsi de suite.
internal sealed class CommandsPage : ContentControl
{
    private readonly Window window;
    private static KeyRecorder? active;

    public CommandsPage(Window window)
    {
        this.window = window;
        Build();
    }

    public static void StopRecording() => active?.Stop();

    private void Build()
    {
        KeyConfig.Shared.Reload();
        var trigger = KeyConfig.Shared.Trigger;
        var bindings = KeyConfig.Shared.Bindings;
        var conflicts = Conflicts(trigger, bindings);
        var col = new Stack(Orientation.Vertical, 0);

        // Déclencheur
        var hint = Theme.Text(trigger.UsageHint, 11.5, brush: Theme.SecondaryBrush);
        var rec = new KeyRecorder(window, trigger.Keycaps(), large: true, onKey: null);
        rec.OnShortcut = s =>
        {
            Shortcut.Current = s;
            Rebuild();
        };
        rec.OnMessage = (m, warn) => { hint.Text = m ?? KeyConfig.Shared.Trigger.UsageHint; hint.Foreground = warn ? Theme.Frozen(Theme.Orange) : Theme.SecondaryBrush; };
        var triggerRows = new List<UIElement> { Theme.Column(8, rec, hint) };
        if (trigger != Shortcut.Default)
            triggerRows.Add(Form.Link("Revenir à Ctrl droit", () => { Shortcut.Current = Shortcut.Default; Rebuild(); }, 12));
        col.Children.Add(Form.Section("Déclencheur",
            "Maintenir : parler · Double appui : écrire (ou envoyer le texte surligné). Les raccourcis marqués d'un lien utilisent ce déclencheur : si tu le changes, ils suivent.",
            triggerRows.ToArray()));

        if (trigger.Modifiers == Mods.None)
        {
            var warn = Theme.Row(8, Theme.Glyph(Icons.Warning, 13, Theme.Frozen(Theme.Orange)),
                Theme.Text("Ton déclencheur n'a pas de touche Ctrl, Alt, Maj ou Win : les raccourcis liés sont désactivés. Donne-leur une combinaison complète.", 12, brush: Theme.Frozen(Theme.Orange), wrap: true));
            col.Children.Add(Form.Section(null, null, warn));
        }

        foreach (var group in Enum.GetValues<CommandGroup>())
        {
            var rows = CommandInfo.All.Where(c => c.Group() == group)
                .Select(c => (UIElement)CommandRow(c, bindings.TryGetValue(c, out var b) ? b : c.DefaultBinding(), trigger, conflicts.GetValueOrDefault(c)))
                .ToArray();
            col.Children.Add(Form.Section(group.Title(), group.Footer(), rows));
        }

        var reset = Form.Button("Tout réinitialiser", () => { KeyConfig.ResetAll(); Rebuild(); });
        col.Children.Add(Form.Section(null, null, Form.Row(
            Theme.Text("Clique sur un raccourci puis appuie sur une touche : seule, elle s'ajoute au déclencheur ; avec Ctrl, Alt, Maj ou Win, la combinaison est utilisée telle quelle.", 11, brush: Theme.SecondaryBrush, wrap: true),
            reset)));
        Content = col;
    }

    private void Rebuild() => Dispatcher.BeginInvoke(Build);

    private FrameworkElement CommandRow(Command c, KeyBinding binding, Shortcut trigger, string? conflict)
    {
        var g = Theme.Glyph(c.Symbol(), 13);
        g.Width = 20;
        var title = Theme.Text(c.Title(), 13);
        var labels = Theme.Column(2, title);
        var note = Theme.Text("", 10.5, brush: Theme.Frozen(Theme.Orange));
        if (conflict != null) note.Text = $"Conflit : {conflict}";
        else if (!binding.IsNone && !binding.IsUsable(trigger)) note.Text = "Inactif : le déclencheur n'a pas de modificateur";
        if (note.Text.Length > 0) labels.Children.Add(note);

        var caps = binding.IsNone ? Array.Empty<string>() : binding.Keycaps(trigger);
        var rec = new KeyRecorder(window, caps, large: false, linked: binding.IsLinked && !binding.IsNone, onKey: null);
        var message = Theme.Text("", 10.5, brush: Theme.Frozen(Theme.Orange), wrap: true);
        message.MaxWidth = 220;
        message.HorizontalAlignment = HorizontalAlignment.Right;
        message.Visibility = Visibility.Collapsed;
        rec.OnMessage = (m, _) => { message.Text = m ?? ""; message.Visibility = m == null ? Visibility.Collapsed : Visibility.Visible; };
        rec.OnKey = (vk, held) =>
        {
            var b = MakeBinding(c, vk, held, trigger, out var error);
            if (b == null) return error;
            KeyConfig.SetBinding(b, c);
            Rebuild();
            return null;
        };

        var more = new Button { Content = Theme.Glyph(Icons.More, 12), Padding = new Thickness(6, 4, 6, 4), Background = Brushes.Transparent, BorderThickness = new Thickness(0), ToolTip = "Options" };
        var menu = new ContextMenu();
        if (!binding.IsNone)
        {
            var link = new MenuItem { Header = binding.IsLinked ? "Ne plus lier au déclencheur" : "Lier au déclencheur", IsEnabled = binding.IsLinked || trigger.Modifiers != Mods.None };
            link.Click += (_, _) =>
            {
                var nb = binding.IsLinked ? binding with { IsLinked = false, Modifiers = trigger.Modifiers } : binding with { IsLinked = true, Modifiers = Mods.None };
                KeyConfig.SetBinding(nb, c);
                Rebuild();
            };
            menu.Items.Add(link);
        }
        var def = new MenuItem { Header = "Raccourci par défaut" };
        def.Click += (_, _) => { KeyConfig.SetBinding(null, c); Rebuild(); };
        var none = new MenuItem { Header = "Aucun raccourci" };
        none.Click += (_, _) => { KeyConfig.SetBinding(KeyBinding.None, c); Rebuild(); };
        menu.Items.Add(def);
        menu.Items.Add(none);
        more.Click += (_, _) => { menu.PlacementTarget = more; menu.IsOpen = true; };

        var right = Theme.Row(6, Theme.Column(3, rec, message), more);
        foreach (FrameworkElement e in right.Children) e.VerticalAlignment = VerticalAlignment.Center;
        return Form.Row(Form.IconLabel(g, labels, 10), right);
    }

    /// Touches qui peuvent servir seules (sans modificateur).
    private static readonly HashSet<int> Standalone =
        [Vk.Escape, Vk.Return, Vk.Tab, Vk.Space, Vk.Back, Vk.Delete, Vk.Left, Vk.Right, Vk.Up, Vk.Down, Vk.Home, Vk.End, Vk.PageUp, Vk.PageDown];

    private static KeyBinding? MakeBinding(Command c, int vk, HashSet<int> held, Shortcut trigger, out string? error)
    {
        error = null;
        var flags = Mods.None;
        foreach (var m in held) flags |= Vk.ModOf(m);
        var name = Vk.Name(vk);
        bool alone = Standalone.Contains(vk) || Vk.IsFunctionKey(vk);
        if (flags == Mods.None)
        {
            if (alone)
            {
                // Une touche comme Entrée ou Échap seule n'est permise que dans un contexte limité (bulle visible…).
                if (c.Scope() == CommandScope.Global && !Vk.IsFunctionKey(vk))
                {
                    error = "Seule, cette touche bloquerait ta frappe partout : ajoute Ctrl, Alt, Maj ou Win.";
                    return null;
                }
                return KeyBinding.Plain(vk, name);
            }
            if (trigger.Modifiers == Mods.None)
            {
                error = "Ajoute Ctrl, Alt, Maj ou Win (ton déclencheur n'en a pas).";
                return null;
            }
            return KeyBinding.Linked(vk, name);   // déclencheur + touche
        }
        // Les mêmes modificateurs que le déclencheur (du même côté) : lié.
        bool sideOK = !(trigger.IsSingleModifier && trigger.ModifierKeyCode is int k && Vk.Side(k) != null) || held.Contains(trigger.ModifierKeyCode!.Value);
        if (flags == trigger.Modifiers && sideOK) return KeyBinding.Linked(vk, name);
        return new KeyBinding(false, vk, flags, name);
    }

    /// Commandes dont le raccourci est identique à celui d'une autre (dans un contexte qui peut se chevaucher),
    /// ou à celui du déclencheur.
    private static Dictionary<Command, string> Conflicts(Shortcut trigger, Dictionary<Command, KeyBinding> bindings)
    {
        var result = new Dictionary<Command, string>();
        var seen = new Dictionary<string, Command>();
        string? triggerSig = trigger.KeyCode is int k ? $"{(int)trigger.Modifiers}-0-{k}" : null;
        foreach (var c in CommandInfo.All)
        {
            var b = bindings.TryGetValue(c, out var x) ? x : c.DefaultBinding();
            if (b.Signature(trigger) is not string sig) continue;
            if (sig == triggerSig) result[c] = "identique au déclencheur";
            if (seen.TryGetValue(sig, out var other) && Overlap(other.Scope(), c.Scope()))
            {
                result[c] = $"même raccourci que « {other.Title()} »";
                result[other] = $"même raccourci que « {c.Title()} »";
            }
            else seen[sig] = c;
        }
        return result;
    }

    // Les contextes « réponse » et « validation de l'agent » ne sont jamais actifs en même temps.
    private static bool Overlap(CommandScope a, CommandScope b) =>
        !((a == CommandScope.Answer && b == CommandScope.Approval) || (a == CommandScope.Approval && b == CommandScope.Answer));

    /// Bouton « clique puis appuie sur ta combinaison » (déclencheur ou commande).
    private sealed class KeyRecorder : SmoothBorder
    {
        private readonly Window window;
        private readonly Stack caps;
        private readonly TextBlock prompt;
        private readonly TextBlock pencil;
        private readonly string[] current;
        private readonly bool large, linked;
        private bool recording;
        private readonly HashSet<int> held = new();
        private Mods peak;
        private int lastModifier;

        public Action<Shortcut>? OnShortcut;
        /// Commande : touche (non modificatrice) + modificateurs tenus → message d'erreur ou null si accepté.
        public Func<int, HashSet<int>, string?>? OnKey;
        public Action<string?, bool>? OnMessage;

        public KeyRecorder(Window window, string[] keycaps, bool large, Func<int, HashSet<int>, string?>? onKey, bool linked = false)
        {
            this.window = window;
            this.large = large;
            this.linked = linked;
            current = keycaps;
            OnKey = onKey;
            caps = new Stack(Orientation.Horizontal, 0) { VerticalAlignment = VerticalAlignment.Center };
            prompt = Theme.Text(large ? "Appuie sur ta combinaison…" : "Appuie sur une touche…", large ? 13 : 12, FontWeights.Medium, Theme.SecondaryBrush);
            prompt.VerticalAlignment = VerticalAlignment.Center;
            pencil = Theme.Glyph(large ? Icons.Scribble : "", 12);
            var dock = new DockPanel();
            DockPanel.SetDock(pencil, Dock.Right);
            pencil.Margin = new Thickness(12, 0, 0, 0);
            dock.Children.Add(pencil);
            dock.Children.Add(Theme.Row(0, caps, prompt));
            Child = dock;
            Padding = new Thickness(10, 0, 10, 0);
            Height = large ? 40 : 28;
            MinWidth = large ? 260 : 120;
            CornerRadius = new CornerRadius(large ? 10 : 8);
            Cursor = Cursors.Hand;
            BorderThickness = new Thickness(1);
            ToolTip = large ? null : "Cliquer pour changer le raccourci";
            MouseEnter += (_, _) => Paint();
            MouseLeave += (_, _) => Paint();
            MouseLeftButtonUp += (_, e) => { e.Handled = true; if (recording) Stop(); else Start(); };
            Unloaded += (_, _) => Stop();
            Show(current);
            Paint();
        }

        private void Paint()
        {
            Background = Theme.Fill(IsMouseOver || recording ? 0.07 : 0.035);
            BorderBrush = recording ? Theme.AccentBrush : Theme.Fill(0.1);
            BorderThickness = new Thickness(recording ? 1.5 : 1);
            pencil.Text = large ? (recording ? "" : Icons.Scribble) : "";
            pencil.Foreground = recording ? Theme.Frozen(Theme.Red) : Theme.SecondaryBrush;
        }

        private void Show(string[] keys)
        {
            caps.Children.Clear();
            prompt.Visibility = Visibility.Collapsed;
            if (recording && keys.Length == 0)
            {
                prompt.Visibility = Visibility.Visible;
                return;
            }
            if (keys.Length == 0)
            {
                caps.Children.Add(Theme.Text("Aucun", 12, brush: Theme.TertiaryBrush));
                return;
            }
            if (linked && !recording)
            {
                var l = Theme.Glyph(Icons.Link, 10, Theme.AccentBrush);
                l.Margin = new Thickness(0, 0, 5, 0);
                l.ToolTip = "Lié au déclencheur";
                caps.Children.Add(l);
            }
            foreach (var k in keys) caps.Children.Add(new Keycap(k, small: !large));
        }

        private void Start()
        {
            active?.Stop();
            active = this;
            recording = true;
            held.Clear();
            peak = Mods.None;
            lastModifier = 0;
            HotkeyMonitor.Recorder = OnHookKey;
            HotkeyMonitor.IsRecordingShortcut = true;
            window.PreviewKeyDown += OnRecKeyDown;
            window.PreviewKeyUp += OnRecKeyUp;
            window.Deactivated += OnDeactivated;
            OnMessage?.Invoke(large ? "Échap pour annuler" : null, false);
            Show([]);
            Paint();
            Focus();
        }

        public void Stop()
        {
            if (!recording) return;
            recording = false;
            if (active == this) active = null;
            HotkeyMonitor.IsRecordingShortcut = false;
            if (HotkeyMonitor.Recorder == OnHookKey) HotkeyMonitor.Recorder = null;
            window.PreviewKeyDown -= OnRecKeyDown;
            window.PreviewKeyUp -= OnRecKeyUp;
            window.Deactivated -= OnDeactivated;
            Show(current);
            Paint();
            if (large) OnMessage?.Invoke(null, false);
        }

        private void OnDeactivated(object? sender, EventArgs e) => Stop();

        // Les touches arrivent du crochet clavier bas niveau (vrais codes, côté, AltGr, touche Copilot).
        // Les événements WPF ne servent que si le crochet n'a pas pu être installé.

        private void OnHookKey(HotkeyMonitor.RecordedKey k)
        {
            if (!recording) return;
            held.Clear();
            foreach (var m in k.Held) held.Add(m);
            if (k.AltGr) peak &= ~Mods.Ctrl;   // AltGr = Alt droit, pas Ctrl + Alt
            if (k.Down) RecordDown(k.Vk, k.Repeat);
            else RecordUp(k.Vk);
        }

        private static int VkOf(KeyEventArgs e)
        {
            var key = e.Key switch
            {
                Key.System => e.SystemKey,
                Key.ImeProcessed => e.ImeProcessedKey,
                _ => e.Key,
            };
            return KeyInterop.VirtualKeyFromKey(key);
        }

        private void OnRecKeyDown(object sender, KeyEventArgs e)
        {
            e.Handled = true;
            if (HotkeyMonitor.HookActive) return;
            int vk = VkOf(e);
            if (vk == 0) return;
            if (Vk.IsModifier(vk)) held.Add(vk);
            RecordDown(vk, e.IsRepeat);
        }

        private void OnRecKeyUp(object sender, KeyEventArgs e)
        {
            e.Handled = true;
            if (HotkeyMonitor.HookActive) return;
            int vk = VkOf(e);
            if (Vk.IsModifier(vk)) held.Remove(vk);
            RecordUp(vk);
        }

        /// `held` est déjà à jour (modificateurs enfoncés après cet événement).
        private void RecordDown(int vk, bool repeat)
        {
            if (Vk.IsModifier(vk))
            {
                foreach (var m in held) peak |= Vk.ModOf(m);
                lastModifier = vk;
                if (large)
                {
                    var s = new Shortcut(null, peak, Vk.Symbols(peak).Length == 1 ? lastModifier : null, null);
                    Show(s.Keycaps());
                }
                return;
            }
            if (repeat) return;
            if (vk == Vk.Escape && held.Count == 0) { Stop(); return; }

            var mods = Mods.None;
            foreach (var m in held) mods |= Vk.ModOf(m);
            if (large)
            {
                // Touche Copilot : Win gauche + Maj gauche + F23, envoyés ensemble par le clavier.
                if (vk == Vk.F23 && mods == (Mods.Win | Mods.Shift))
                {
                    Stop();
                    OnShortcut?.Invoke(new Shortcut(vk, mods, null, Vk.CopilotName));
                    return;
                }
                if (mods == Mods.None && !Vk.IsFunctionKey(vk) && !IsSpecialKey(vk))
                {
                    OnMessage?.Invoke("Ajoute au moins une touche Ctrl, Alt, Maj ou Win (ou utilise une touche F, Copilot, Menu…).", true);
                    return;
                }
                var s = new Shortcut(vk, mods, null, Vk.Name(vk));
                Stop();
                OnShortcut?.Invoke(s);
                return;
            }
            var error = OnKey?.Invoke(vk, new HashSet<int>(held));
            if (error != null) { OnMessage?.Invoke(error, true); return; }
            Stop();
        }

        /// Touches qui ne servent pas à écrire : utilisables seules comme déclencheur.
        private static bool IsSpecialKey(int vk) => vk is Vk.Apps or 0x13 or 0x91 or 0x2C or (>= 0xA6 and <= 0xB7) or (>= 0x88 and <= 0x8F);

        private void RecordUp(int vk)
        {
            if (!Vk.IsModifier(vk)) return;
            // Tout est relâché sans autre touche : déclencheur « modificateurs seuls ».
            if (large && held.Count == 0 && peak != Mods.None)
            {
                bool single = Vk.Symbols(peak).Length == 1;
                var s = new Shortcut(null, peak, single ? lastModifier : null, null);
                Stop();
                OnShortcut?.Invoke(s);
            }
        }
    }
}
