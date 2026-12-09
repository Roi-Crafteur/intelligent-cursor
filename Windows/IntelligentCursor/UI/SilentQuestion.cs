using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace IntelligentCursor;

/// Question silencieuse (désactivée par défaut, Réglages › Général) : un raccourci envoie la capture de
/// l'écran avec une question préenregistrée, sans ouvrir de bulle. Selon le réglage, la réponse :
///  • s'affiche au survol d'un petit point (clic sur le point : copie) ;
///  • s'écrit à vitesse humaine dans le prochain champ cliqué ;
///  • est copiée dans le presse-papiers ;
///  • ou l'agent fait lui-même ce que demande l'écran, sans validation et sans rien envoyer à la fin.
/// Seul indice visible : un point de quelques pixels près du curseur, absent des captures et partages d'écran.
internal sealed class SilentQuestion
{
    private enum Phase { Hidden, Thinking, Ready, Armed, Typing, Agent, Done, Failed, Highlighted }

    private readonly AppState state;
    private readonly ClaudeClient client = new();
    private SilentDotWindow? window;
    private Phase phase = Phase.Hidden;
    private CancellationTokenSource? cts;
    private DispatcherTimer? hoverTimer;
    private int anchorX, anchorY;
    private string answer = "";
    private SilentDelivery delivery;
    private int generation;
    private DateTime armedAt;
    /// Surbrillance : une fenêtre très légère par élément à surligner (pixels physiques).
    private readonly List<HighlightWindow> highlights = new();
    private List<Native.RECT> pendingBoxes = new();
    /// Écrire à l'écran : zone (pixels physiques), texte et fond sombre ou non.
    private readonly List<NoteWindow> notes = new();
    private List<(Native.RECT Rect, string Text, bool Dark)> pendingNotes = new();
    private const int NotesLifetimeMs = 600_000;

    private const int LifetimeMs = 180_000;

    public SilentQuestion(AppState state) => this.state = state;

    public bool IsActive => phase != Phase.Hidden;

    // MARK: Déclenchement

    public async void Trigger()
    {
        if (!Prefs.SilentEnabled) return;
        Cancel();
        if (!ProviderInfo.HasCredentials) { Toast.Show("Question silencieuse : ajoute une clé API dans Réglages", Icons.Lock, 2200); return; }
        delivery = Prefs.SilentDelivery;
        if (delivery == SilentDelivery.Agent && Prefs.ApiKey == null)
        {
            Toast.Show("L'agent auto fonctionne avec Claude : ajoute une clé Anthropic", Icons.Lock, 2200);
            return;
        }
        int gen = ++generation;
        var c = Native.Cursor;
        anchorX = c.X;
        anchorY = c.Y;
        answer = "";
        var source = new CancellationTokenSource();
        cts = source;
        var ct = source.Token;
        SetPhase(Phase.Thinking);
        var question = Prefs.SilentQuestion;
        try
        {
            var target = ScreenTarget.UnderMouse();
            var frame = await ScreenCapturer.CaptureAsync(target);
            if (ct.IsCancellationRequested || gen != generation) return;
            if (delivery == SilentDelivery.Agent) await RunAgent(question, target, frame, gen, ct);
            else await Ask(question, frame, gen, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Log.Error("Question silencieuse", e);
            Fail(gen);
        }
    }

    /// Échap : annule ce qui est en cours (réflexion, frappe, agent) et efface le point.
    public bool Cancel()
    {
        if (!IsActive) return false;
        generation++;
        cts?.Cancel();
        cts = null;
        Hide();
        return true;
    }

    /// Clic n'importe où (crochet souris, pixels physiques). Sur le point : copie la réponse.
    /// Ailleurs, en mode « écrire au clic » : la réponse s'écrit dans le champ cliqué.
    public void MouseDown(int x, int y)
    {
        if (!IsActive) return;
        if (window is { IsVisible: true } && window.Contains(x, y, 0))
        {
            if (phase == Phase.Ready) CopyAndClose();
            else if (phase == Phase.Armed) Cancel();
            return;
        }
        // Surbrillance : le clic (sur l'option surlignée, en général) l'efface.
        // Écrire à l'écran : les clics servent à remplir la page, ils n'effacent rien (Échap le fait).
        if (phase == Phase.Highlighted && delivery == SilentDelivery.Annotate) return;
        if (phase == Phase.Highlighted) { DismissSoon(); return; }
        if (phase == Phase.Armed && (DateTime.Now - armedAt).TotalMilliseconds > 300) StartTyping();
    }

    private async void DismissSoon()
    {
        int gen = generation;
        await Task.Delay(350);
        if (gen != generation) return;
        generation++;
        Hide();
    }

    // MARK: Question

    private async Task Ask(string question, CapturedFrame frame, int gen, CancellationToken ct)
    {
        var provider = ProviderInfo.Current;
        var text = Context(question, frame);
        var system = SystemPrompt(Prefs.CustomInstructions, Prefs.Humanize, delivery == SilentDelivery.TypeOnClick,
            delivery == SilentDelivery.Highlight, delivery == SilentDelivery.Annotate);
        string raw, modelName;
        if (provider == Provider.Anthropic)
        {
            if (Prefs.ApiKey is not string key) { Fail(gen); return; }
            var m = Prefs.Model;
            modelName = m.ShortName();
            var content = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "image",
                    ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = "image/jpeg", ["data"] = Convert.ToBase64String(frame.Jpeg) },
                },
                new JsonObject { ["type"] = "text", ["text"] = text },
            };
            var r = await client.StreamAsync(key, m, Prefs.Effort, system,
                [new JsonObject { ["role"] = "user", ["content"] = content }], null, ct, _ => { });
            raw = string.Concat(r.Content.Where(b => b["type"]?.GetValue<string>() == "text")
                .Select(b => b["text"]?.GetValue<string>() ?? ""));
        }
        else
        {
            var model = provider.Model();
            if (model.Length == 0) { Fail(gen); return; }
            modelName = provider.ModelLabel();
            var dataUrl = "data:image/jpeg;base64," + Convert.ToBase64String(frame.Jpeg);
            // Mistral attend l'URL directement, les autres un objet { url }.
            JsonNode image = provider == Provider.Mistral ? JsonValue.Create(dataUrl) : new JsonObject { ["url"] = dataUrl };
            var content = new JsonArray
            {
                new JsonObject { ["type"] = "image_url", ["image_url"] = image },
                new JsonObject { ["type"] = "text", ["text"] = text },
            };
            var r = await CompatClient.StreamAsync(provider, provider.Key(), model, system,
                [new JsonObject { ["role"] = "user", ["content"] = content }], ct, _ => { });
            raw = r.Text;
        }
        if (ct.IsCancellationRequested || gen != generation) return;
        (var boxes, raw) = ExtractBoxes(raw);
        pendingBoxes = boxes.Select(b => ScreenRect(b, frame)).ToList();
        (var found, raw) = ExtractNotes(raw);
        var darkness = found.Count > 0 ? Darkness(frame.Jpeg, found.Select(n => n.Rect).ToList()) : [];
        pendingNotes = found.Select((n, i) => (ScreenRect(n.Rect, frame, pad: false), n.Text, darkness.ElementAtOrDefault(i))).ToList();
        var (tagged, _) = Prompts.Parse(raw);
        var (body, final) = Prompts.SplitAnswer(tagged);
        answer = (string.IsNullOrEmpty(final) ? Prompts.Plain(body) : final).Trim();
        if (answer.Length == 0 && pendingNotes.Count > 0) answer = string.Join("\n", pendingNotes.Select(n => n.Text));
        if (answer.Length == 0) { Fail(gen); return; }
        Record(question, answer, modelName, "question", frame.Jpeg);
        Deliver();
    }

    private static string Context(string question, CapturedFrame frame)
    {
        var s = $"Screenshot size: {frame.Width}x{frame.Height} px.";
        if (frame.CursorInImage is var (cx, cy))
            s += $" The user's mouse cursor is at ({cx}, {cy}) in it: the question they mean is most likely under or near it.";
        return s + "\n\nQuestion: " + question;
    }

    /// Rectangles `<box>x1,y1,x2,y2</box>` (pixels de la capture) retirés de la réponse.
    public static (List<System.Windows.Rect> Boxes, string Text) ExtractBoxes(string raw)
    {
        var re = new System.Text.RegularExpressions.Regex(@"<box>\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)\s*</box>");
        var boxes = new List<System.Windows.Rect>();
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        foreach (System.Text.RegularExpressions.Match m in re.Matches(raw))
        {
            var v = Enumerable.Range(1, 4).Select(i => double.TryParse(m.Groups[i].Value, System.Globalization.NumberStyles.Float, inv, out var d) ? d : double.NaN).ToArray();
            if (v.Any(double.IsNaN)) continue;
            var r = new System.Windows.Rect(Math.Min(v[0], v[2]), Math.Min(v[1], v[3]), Math.Abs(v[2] - v[0]), Math.Abs(v[3] - v[1]));
            if (r.Width >= 2 && r.Height >= 2) boxes.Add(r);
        }
        return (boxes.Take(6).ToList(), re.Replace(raw, ""));
    }

    /// Rectangle de la capture → rectangle écran (pixels physiques), avec une petite marge si `pad`.
    private static Native.RECT ScreenRect(System.Windows.Rect r, CapturedFrame frame, bool pad = true)
    {
        var (x1, y1) = frame.ScreenPoint(r.Left, r.Top);
        var (x2, y2) = frame.ScreenPoint(r.Right, r.Bottom);
        int px = pad ? 4 : 0, py = pad ? 3 : 0;
        return new Native.RECT { Left = Math.Min(x1, x2) - px, Top = Math.Min(y1, y2) - py, Right = Math.Max(x1, x2) + px, Bottom = Math.Max(y1, y2) + py };
    }

    /// Annotations `<write>x1,y1,x2,y2|texte</write>` (pixels de la capture) retirées de la réponse.
    public static (List<(System.Windows.Rect Rect, string Text)> Notes, string Text) ExtractNotes(string raw)
    {
        const string n = @"\s*(-?[\d.]+)\s*";
        var re = new System.Text.RegularExpressions.Regex("<write>" + n + "," + n + "," + n + "," + n + @"\|([\s\S]*?)</write>");
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var list = new List<(System.Windows.Rect, string)>();
        foreach (System.Text.RegularExpressions.Match m in re.Matches(raw))
        {
            var v = Enumerable.Range(1, 4).Select(i => double.TryParse(m.Groups[i].Value, System.Globalization.NumberStyles.Float, inv, out var d) ? d : double.NaN).ToArray();
            var text = m.Groups[5].Value.Trim();
            if (v.Any(double.IsNaN) || text.Length == 0) continue;
            var r = new System.Windows.Rect(Math.Min(v[0], v[2]), Math.Min(v[1], v[3]), Math.Abs(v[2] - v[0]), Math.Abs(v[3] - v[1]));
            if (r.Width >= 4 && r.Height >= 4) list.Add((r, text));
        }
        return (list.Take(60).ToList(), re.Replace(raw, ""));
    }

    /// Pour chaque zone de la capture : fond sombre ? (pour choisir une encre lisible)
    private static List<bool> Darkness(byte[] jpeg, List<System.Windows.Rect> rects)
    {
        var result = new List<bool>();
        try
        {
            using var ms = new System.IO.MemoryStream(jpeg);
            using var bmp = new System.Drawing.Bitmap(ms);
            foreach (var r in rects)
            {
                double sum = 0, count = 0;
                for (int i = 0; i < 6; i++)
                    for (int j = 0; j < 6; j++)
                    {
                        int x = (int)(r.Left + r.Width * (i + 0.5) / 6), y = (int)(r.Top + r.Height * (j + 0.5) / 6);
                        if (x < 0 || y < 0 || x >= bmp.Width || y >= bmp.Height) continue;
                        var c = bmp.GetPixel(x, y);
                        sum += (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;
                        count++;
                    }
                result.Add(count > 0 && sum / count < 0.45);
            }
        }
        catch (Exception e) { Log.Error("Lecture de la capture (encre)", e); }
        return result;
    }

    public static string SystemPrompt(string custom, bool humanize, bool typing, bool boxes = false, bool notes = false)
    {
        var s = "You see a screenshot of the user's screen. Answer their question about it.\n"
            + "Output ONLY the answer itself, ready to use as is: no preamble, no explanation, no Markdown, no quotes, "
            + "no point tags. Keep it as short as the question allows (a word, a letter, a number, a sentence). "
            + "If the screen asks for a longer text (an essay, a message to write), write that text and nothing else. "
            + "Answer in the language of the question shown on screen. Never describe the screen, the cursor or "
            + "your reasoning, and never say which question you picked: just the answer.";
        if (typing) s += "\nThe answer will be typed into a text field: one paragraph, no line breaks unless the text truly needs them.";
        if (humanize) s += "\nWrite like a person, naturally: no em dashes, no lists, no stock phrases.";
        if (boxes)
            s += "\n\nThe right answer will be lightly highlighted on the user's screen. After the answer, if it is visible on the "
                + "screenshot (a multiple-choice option, a checkbox, a word, a cell, a button…), add one tag per element to "
                + "highlight: <box>x1,y1,x2,y2</box>, the tight bounding box of that element (for an option: its whole label), "
                + "in screenshot pixels, origin at the top left. Several correct options: one box each. "
                + "If the answer is not shown on screen, add no box.";
        if (notes)
            s += "\n\nThe answers will be written directly on the user's screen, over what you see, as if by hand. "
                + "Find every place that needs an answer (each empty cell of a table, each blank, each field, each question "
                + "without its answer) and output one tag per place: <write>x1,y1,x2,y2|answer</write>, where x1,y1,x2,y2 is "
                + "the empty area where the answer must appear (the empty cell itself, the blank, or the free space right "
                + "next to the question), in screenshot pixels, origin at the top left. Keep each answer as short as it can "
                + "be (it must fit in its area). Fill every place you can, in reading order. "
                + "If the screen asks for a long text (a script, code, a paragraph, an essay), output it entirely in ONE tag "
                + "whose area is the free space where it should be written (it will grow downwards as needed), keeping its "
                + "line breaks and indentation. Never cut or summarize it. Output only these tags.";
        var c = custom.Trim();
        if (c.Length > 0) s += "\n\nUser's custom instructions:\n" + c;
        return s;
    }

    // MARK: Remise de la réponse

    private void Deliver()
    {
        switch (delivery)
        {
            case SilentDelivery.Hover:
                SetPhase(Phase.Ready);
                StartHoverTracking();
                Expire(LifetimeMs);
                break;
            case SilentDelivery.Copy:
                ClipboardHelper.SetText(answer);
                SetPhase(Phase.Done);
                Expire(900);
                break;
            case SilentDelivery.TypeOnClick:
                armedAt = DateTime.Now;
                SetPhase(Phase.Armed);
                Expire(LifetimeMs);
                break;
            case SilentDelivery.Highlight:
                var boxes = pendingBoxes;
                pendingBoxes = new();
                // Réponse absente de l'écran : le point au survol prend le relais.
                if (boxes.Count == 0) { delivery = SilentDelivery.Hover; Deliver(); return; }
                SetPhase(Phase.Highlighted);
                ShowHighlights(boxes);
                Expire(LifetimeMs);
                break;
            case SilentDelivery.Annotate:
                var found = pendingNotes;
                pendingNotes = new();
                if (found.Count == 0) { delivery = SilentDelivery.Hover; Deliver(); return; }
                SetPhase(Phase.Highlighted);
                ShowNotes(found);
                Expire(NotesLifetimeMs);
                break;
        }
    }

    /// Écrit les réponses sur l'écran, une à une, lettre par lettre (≈ 3 s au total quel que soit leur nombre).
    private void ShowNotes(List<(Native.RECT Rect, string Text, bool Dark)> found)
    {
        RemoveHighlights();
        int total = Math.Max(1, found.Sum(n => n.Text.Length));
        double perChar = Math.Min(45, 3000.0 / total);
        // Mode discret : un cran plus pâle.
        int strength = Math.Max(0, Prefs.SilentNoteStrength - (Prefs.Discreet ? 1 : 0));
        double delay = 0;
        foreach (var n in found)
        {
            var w = new NoteWindow(n.Text, n.Dark, strength, Prefs.SilentNoteHandwritten);
            w.ShowAt(n.Rect, (int)delay, perChar);
            notes.Add(w);
            delay += n.Text.Length * perChar + 80;
        }
    }

    private void ShowHighlights(List<Native.RECT> boxes)
    {
        RemoveHighlights();
        foreach (var r in boxes)
        {
            var w = new HighlightWindow();
            w.ShowAt(r);
            highlights.Add(w);
        }
    }

    private void RemoveHighlights()
    {
        foreach (var w in highlights) w.FadeOut();
        highlights.Clear();
        foreach (var w in notes) w.FadeOut();
        notes.Clear();
    }

    private void CopyAndClose()
    {
        ClipboardHelper.SetText(answer);
        StopHoverTracking();
        window?.SetExpanded(false, "");
        SetPhase(Phase.Done);
        Expire(700);
    }

    private async void StartTyping()
    {
        int gen = generation;
        var source = new CancellationTokenSource();
        cts = source;
        SetPhase(Phase.Typing);
        try
        {
            // Le champ cliqué prend le focus.
            await Task.Delay(Random.Shared.Next(280, 480), source.Token);
            await InputController.TypeHuman(answer, Prefs.SilentTypingSpeed.MeanDelay(), source.Token);
            if (gen != generation) return;
            SetPhase(Phase.Done);
            Expire(600);
        }
        catch (OperationCanceledException) { }
    }

    // MARK: Agent automatique

    private async Task RunAgent(string question, ScreenTarget target, CapturedFrame frame, int gen, CancellationToken ct)
    {
        if (Prefs.ApiKey is not string key) { Fail(gen); return; }
        var runner = new AgentRunner(target, frame, confirmEachAction: false);
        SetPhase(Phase.Agent);
        var task = question + "\n\n"
            + "Do it yourself on screen: type, select or check the answer in the right place. "
            + "Do NOT submit, send, validate or go to the next page afterwards, and do not click any button that sends the form. "
            + "Be quick and discreet: as few actions as possible, then stop.";
        var effort = Prefs.Effort == "low" ? "medium" : Prefs.Effort;
        var o = await runner.Run(task, [], key, Prefs.AgentModel, effort, Prefs.CustomInstructions, Prefs.AgentFast, ct);
        if (ct.IsCancellationRequested || gen != generation) return;
        Record(question, o.Summary.Length > 0 ? o.Summary : "C'est fait.", Prefs.AgentModel.ShortName(), "agent", frame.Jpeg);
        SetPhase(Phase.Done);
        Expire(800);
    }

    // MARK: Historique

    private void Record(string question, string text, string model, string kind, byte[]? screenshot)
    {
        if (Prefs.PrivateMode || state.PrivateMode) return;
        HistoryStore.Shared.Add(new HistoryEntry
        {
            Kind = kind, Question = "Question silencieuse · " + question, Answer = text, Model = model,
            Captures = 1, Conversation = Guid.NewGuid(),
        }, screenshot);
    }

    // MARK: Point

    private void SetPhase(Phase p)
    {
        phase = p;
        state.SilentActive = p != Phase.Hidden;
        if (p == Phase.Hidden) return;
        window ??= new SilentDotWindow();
        window.SetStyle(p switch
        {
            Phase.Thinking => SilentDotWindow.DotStyle.Pulse,
            Phase.Typing or Phase.Agent => SilentDotWindow.DotStyle.PulseFast,
            Phase.Ready => SilentDotWindow.DotStyle.Solid,
            Phase.Armed => SilentDotWindow.DotStyle.Ring,
            Phase.Done => SilentDotWindow.DotStyle.Check,
            Phase.Highlighted => SilentDotWindow.DotStyle.None,
            _ => SilentDotWindow.DotStyle.Cross,
        });
        // Le point ne capte la souris que quand on peut cliquer dessus (sinon les clics le traversent).
        window.SetClickable(p is Phase.Ready or Phase.Armed);
        window.ShowAt(anchorX, anchorY);
    }

    private void Hide()
    {
        StopHoverTracking();
        RemoveHighlights();
        phase = Phase.Hidden;
        state.SilentActive = false;
        window?.FadeOut();
    }

    private async void Expire(int ms)
    {
        int gen = generation;
        await Task.Delay(ms);
        if (gen != generation || phase is Phase.Typing or Phase.Agent or Phase.Hidden) return;
        // Réponse en cours de lecture : on attend que la souris s'en aille.
        if (window?.Expanded == true) { Expire(5000); return; }
        generation++;
        Hide();
    }

    private void Fail(int gen)
    {
        if (gen != generation) return;
        SetPhase(Phase.Failed);
        Expire(1200);
    }

    // MARK: Survol

    private void StartHoverTracking()
    {
        StopHoverTracking();
        hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        hoverTimer.Tick += (_, _) => UpdateHover();
        hoverTimer.Start();
    }

    private void StopHoverTracking()
    {
        hoverTimer?.Stop();
        hoverTimer = null;
    }

    private void UpdateHover()
    {
        if (phase != Phase.Ready || window == null) return;
        var c = Native.Cursor;
        bool inside = window.Contains(c.X, c.Y, 8);
        if (inside != window.Expanded) window.SetExpanded(inside, answer);
        if (window.Expanded) window.TickGlass();
    }
}

/// Le point (quelques pixels) et, au survol, la réponse dans un petit panneau de verre.
internal sealed class SilentDotWindow : FloatingWindow
{
    public enum DotStyle { Pulse, PulseFast, Solid, Ring, Check, Cross, None }

    private readonly Ellipse dot = new() { Width = 7, Height = 7, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock mark = Theme.Glyph("", 8);
    private readonly TextBlock text = Theme.Text("", 13, FontWeights.SemiBold, wrap: true);
    private readonly SmoothBorder card;
    private readonly LiveGlass glass;
    private int anchorX, anchorY;

    public bool Expanded { get; private set; }

    public SilentDotWindow()
    {
        SizeToContent = SizeToContent.WidthAndHeight;
        text.MaxWidth = 320;
        mark.HorizontalAlignment = HorizontalAlignment.Center;
        mark.VerticalAlignment = VerticalAlignment.Center;
        var dotHost = new Grid { Width = 13, Height = 13, HorizontalAlignment = HorizontalAlignment.Left, Background = Brushes.Transparent };
        dotHost.Children.Add(dot);
        dotHost.Children.Add(mark);
        card = Theme.Glass(text, 12, shadow: false, padding: new Thickness(11, 7, 11, 7));
        card.Margin = new Thickness(0, 4, 0, 0);
        card.Visibility = Visibility.Collapsed;
        var stack = new StackPanel();
        stack.Children.Add(dotHost);
        stack.Children.Add(card);
        Content = new Border { Padding = new Thickness(3), Child = stack };
        glass = new LiveGlass(this, () => [card]);
    }

    private static Brush Ink(double opacity)
    {
        var c = Theme.Dark ? Colors.White : Colors.Black;
        var b = new SolidColorBrush(Color.FromArgb((byte)(opacity * 255), c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    public void SetStyle(DotStyle style)
    {
        dot.BeginAnimation(OpacityProperty, null);
        dot.Opacity = 1;
        dot.Visibility = Visibility.Visible;
        mark.Visibility = Visibility.Collapsed;
        dot.Stroke = null;
        dot.StrokeThickness = 0;
        dot.RenderTransform = Transform.Identity;
        switch (style)
        {
            case DotStyle.Pulse or DotStyle.PulseFast:
                dot.Width = dot.Height = 6;
                dot.Fill = Ink(0.5);
                dot.BeginAnimation(OpacityProperty, new DoubleAnimation(0.3, 1, TimeSpan.FromMilliseconds(style == DotStyle.Pulse ? 900 : 450))
                {
                    AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                });
                break;
            case DotStyle.Solid:
                // Liseré contrasté (visible sur fond clair comme foncé) et petit « pop » à l'apparition.
                dot.Width = dot.Height = 8;
                dot.Fill = Ink(0.65);
                dot.Stroke = Theme.Dark ? new SolidColorBrush(Color.FromArgb(153, 0, 0, 0)) : new SolidColorBrush(Color.FromArgb(153, 255, 255, 255));
                dot.StrokeThickness = 1;
                dot.RenderTransformOrigin = new Point(0.5, 0.5);
                var pop = new ScaleTransform(1.6, 1.6);
                dot.RenderTransform = pop;
                var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 };
                pop.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.6, 1, TimeSpan.FromMilliseconds(350)) { EasingFunction = ease });
                pop.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.6, 1, TimeSpan.FromMilliseconds(350)) { EasingFunction = ease });
                break;
            case DotStyle.Ring:
                dot.Width = dot.Height = 7;
                dot.Fill = Brushes.Transparent;
                dot.Stroke = Ink(0.6);
                dot.StrokeThickness = 1.5;
                break;
            case DotStyle.None:
                dot.Visibility = Visibility.Collapsed;
                break;
            case DotStyle.Check:
                dot.Visibility = Visibility.Collapsed;
                mark.Visibility = Visibility.Visible;
                mark.Text = Icons.Check;
                mark.Foreground = Ink(0.6);
                break;
            default:
                dot.Visibility = Visibility.Collapsed;
                mark.Visibility = Visibility.Visible;
                mark.Text = Icons.Close;
                mark.Foreground = new SolidColorBrush(Color.FromArgb(180, 220, 50, 50));
                break;
        }
    }

    /// Clics : traversants (WS_EX_TRANSPARENT) sauf quand le point est cliquable.
    public void SetClickable(bool on)
    {
        IsHitTestVisible = on;
        if (Hwnd == 0) return;
        if (on) Native.SetExStyle(Hwnd, 0, Native.WS_EX_TRANSPARENT);
        else Native.SetExStyle(Hwnd, Native.WS_EX_TRANSPARENT, 0);
    }

    public void ShowAt(int x, int y)
    {
        anchorX = x;
        anchorY = y;
        bool appearing = !IsVisible || Opacity < 1;
        if (appearing)
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = 0;
        }
        EnsureShown();
        if (IsHitTestVisible) Native.SetExStyle(Hwnd, 0, Native.WS_EX_TRANSPARENT);
        Place();
        if (appearing) BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
    }

    /// Juste en bas à droite de l'endroit où était le curseur, sans sortir de l'écran.
    private void Place()
    {
        UpdateLayout();
        double s = Scale;
        int w = (int)Math.Ceiling(ActualWidth * s), h = (int)Math.Ceiling(ActualHeight * s);
        var (_, work, _) = Native.MonitorAt(anchorX, anchorY);
        int x = anchorX + (int)(8 * s), y = anchorY + (int)(8 * s);
        x = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - w));
        y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - h));
        MoveTo(x, y);
    }

    public bool Contains(int x, int y, int margin)
    {
        if (!IsVisible || Hwnd == 0) return false;
        var r = Rect;
        int m = (int)(margin * Scale);
        return x >= r.Left - m && x < r.Right + m && y >= r.Top - m && y < r.Bottom + m;
    }

    public void SetExpanded(bool on, string answer)
    {
        Expanded = on;
        if (on)
        {
            text.Text = answer;
            card.Visibility = Visibility.Visible;
            Place();
            glass.Attach(Hwnd, ExcludedFromCapture);
            glass.Level = Prefs.Discreet ? Math.Max(1, Prefs.DiscreetVisibility) : 2;
            glass.CaptureNow();
        }
        else
        {
            card.Visibility = Visibility.Collapsed;
            Place();
        }
    }

    public void TickGlass() => glass.Tick();

    public async void FadeOut()
    {
        if (!IsVisible) return;
        SetClickable(false);
        Expanded = false;
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(200)));
        await Task.Delay(210);
        if (Opacity < 0.05)
        {
            card.Visibility = Visibility.Collapsed;
            Hide();
        }
    }
}

/// Indicateur très léger posé sur la bonne réponse : voile à peine teinté, trait fin dessous ou point minuscule
/// à gauche (encore plus pâle en mode discret). Traversant pour la souris et absent des captures d'écran.
internal sealed class HighlightWindow : FloatingWindow
{
    private readonly int style = Prefs.SilentHighlightStyle;

    public HighlightWindow()
    {
        bool discreet = Prefs.Discreet;
        Color Tint(double a) => Color.FromArgb((byte)Math.Round(a * 255), 0xFF, 0xCC, 0x26);
        Content = style switch
        {
            1 => new Border { CornerRadius = new CornerRadius(1), Background = new SolidColorBrush(Tint(discreet ? 0.4 : 0.6)) },
            2 => new Border { CornerRadius = new CornerRadius(100), Background = new SolidColorBrush(Tint(discreet ? 0.45 : 0.7)) },
            _ => new Border { CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(Tint(discreet ? 0.06 : 0.1)) },
        };
    }

    /// `r` : zone de la bonne réponse, en pixels physiques. Chaque indicateur n'occupe que sa place.
    public void ShowAt(Native.RECT r)
    {
        Opacity = 0;
        EnsureShown();
        double s = Scale;
        int x = r.Left, y = r.Top, w = r.Width, h = r.Height;
        switch (style)
        {
            case 1: x += (int)(2 * s); w = Math.Max(4, w - (int)(4 * s)); y = r.Bottom - (int)(2 * s); h = (int)Math.Ceiling(2 * s); break;
            case 2: w = h = (int)Math.Ceiling(5 * s); x = r.Left - (int)(8 * s); y = (r.Top + r.Bottom) / 2 - h / 2; break;
        }
        Width = Math.Max(1, w / s);
        Height = Math.Max(1, h / s);
        UpdateLayout();
        MoveTo(x, y);
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300)));
    }

    public async void FadeOut()
    {
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(250)));
        await Task.Delay(260);
        Close();
    }
}

/// Réponse écrite sur l'écran, lettre par lettre, comme à la main. Encre bleue sur fond clair, bleu pâle sur fond
/// sombre ; plus ou moins appuyée selon l'intensité. Traversante pour la souris et absente des captures d'écran.
internal sealed class NoteWindow : FloatingWindow
{
    private readonly string text;
    private readonly TextBlock label;
    private readonly TextBlock ghost;
    private readonly bool long_;
    private int generation;

    /// Texte long ou sur plusieurs lignes : affiché en entier, la zone s'agrandit vers le bas.
    public static bool IsLong(string t) => t.Contains('\n') || t.Length > 90;
    /// Code (lignes indentées, accolades…) : police à chasse fixe pour garder l'indentation.
    public static bool IsCode(string t)
    {
        var lines = t.Replace("\r\n", "\n").Split('\n');
        return lines.Length > 1 && (lines.Any(l => l.StartsWith("  ") || l.StartsWith('\t')) || t.Contains('{') || t.Contains(";\n"));
    }

    public NoteWindow(string text, bool darkBackground, int strength, bool handwritten)
    {
        this.text = text.Replace("\r\n", "\n");
        long_ = IsLong(this.text);
        bool code = IsCode(this.text);
        double a = new[] { 0.38, 0.62, 0.88 }[Math.Clamp(strength, 0, 2)];
        var ink = darkBackground ? Color.FromRgb(0x9E, 0xC7, 0xFF) : Color.FromRgb(0x14, 0x45, 0xC7);
        label = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromArgb((byte)(a * 255), ink.R, ink.G, ink.B)),
            FontFamily = new FontFamily(code ? "Cascadia Mono, Consolas" : handwritten ? "Ink Free, Segoe Print, Segoe UI" : "Segoe UI"),
            FontWeight = handwritten && !code ? FontWeights.SemiBold : FontWeights.Medium,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = long_ ? VerticalAlignment.Top : VerticalAlignment.Center,
        };
        if (long_)
        {
            // Texte entier mis en page dès le départ (invisible), révélé lettre par lettre par-dessus :
            // la zone a tout de suite sa taille définitive.
            ghost = new TextBlock
            {
                Text = this.text, Foreground = Brushes.Transparent, FontFamily = label.FontFamily, FontWeight = label.FontWeight,
                TextWrapping = TextWrapping.Wrap,
            };
            var grid = new Grid();
            grid.Children.Add(ghost);
            grid.Children.Add(label);
            Content = new Border { Padding = new Thickness(3, 0, 0, 0), Child = grid };
        }
        else
        {
            ghost = new TextBlock();
            // Réponse trop longue pour sa case : réduite plutôt que de déborder sur la voisine.
            var box = new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left, Child = label };
            Content = new Border { Padding = new Thickness(3, 0, 0, 0), Child = box };
        }
    }

    /// `r` : la case, en pixels physiques ; l'écriture commence après `delayMs`.
    public async void ShowAt(Native.RECT r, int delayMs, double perCharMs)
    {
        EnsureShown();
        double s = Scale;
        double w = Math.Max(30, r.Width / s), h = Math.Max(14, r.Height / s);
        if (long_)
        {
            // Texte long (script, paragraphe) : largeur confortable, hauteur selon le texte, sans sortir de l'écran.
            w = Math.Max(w, 460);
            label.FontSize = ghost.FontSize = IsCode(text) ? 12.5 : 13.5;
            ghost.Width = w - 3;
            ghost.Measure(new Size(w - 3, double.PositiveInfinity));
            h = Math.Ceiling(ghost.DesiredSize.Height) + 2;
            var (_, work, _) = Native.MonitorAt(r.Left, r.Top);
            h = Math.Min(h, work.Height / s);
            Width = w;
            Height = h;
            UpdateLayout();
            int x = Math.Min(r.Left, Math.Max(work.Left, work.Right - (int)(w * s)));
            int y = Math.Min(r.Top, Math.Max(work.Top, work.Bottom - (int)(h * s)));
            MoveTo(x, y);
        }
        else
        {
            Width = w;
            Height = h;
            label.FontSize = Math.Clamp(h * 0.62, 10, 24);
            label.MaxWidth = w * 2;
            UpdateLayout();
            MoveTo(r.Left, r.Top);
        }
        int gen = ++generation;
        await Task.Delay(delayMs);
        // Minuteries Windows ≈ 16 ms : pour un long texte, plusieurs lettres à chaque pas (≈ 3 s au total).
        int step = Math.Max(1, (int)Math.Ceiling(16 / Math.Max(perCharMs, 0.1)));
        for (int i = step; ; i += step)
        {
            if (gen != generation) return;
            label.Text = text[..Math.Min(i, text.Length)];
            if (i >= text.Length) break;
            await Task.Delay(TimeSpan.FromMilliseconds(perCharMs * step));
        }
    }

    public async void FadeOut()
    {
        generation++;
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(250)));
        await Task.Delay(260);
        Close();
    }
}
