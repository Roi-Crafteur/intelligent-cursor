using System.Runtime.InteropServices;
using System.Text;

namespace IntelligentCursor;

/// Appels Xlib / XTest / XShape / Xinerama. Sous Wayland, ils passent par XWayland : les fenêtres de l'app
/// (Avalonia en mode X11) se placent et s'empilent normalement, mais le pointeur et les touches ne sont
/// connus que quand une fenêtre X11 est sous la souris (voir Platform/Session.cs).
internal static unsafe partial class X11
{
    private const string Lib = "libX11.so.6", Tst = "libXtst.so.6", Ext = "libXext.so.6", Xin = "libXinerama.so.1";

    public const int KeyPress = 2, KeyRelease = 3, SelectionNotify = 31, ClientMessageEvent = 33, GrabModeAsync = 1;
    public const long KeyPressMask = 1, PropertyChangeMask = 1 << 22;
    public const int ZPixmap = 2;
    public const ulong AllPlanes = ~0UL;
    public const int ShapeInput = 2, ShapeSet = 0, Unsorted = 0;
    public const ulong CWOverrideRedirect = 1 << 9;
    public const uint ShiftMask = 1, LockMask = 2, ControlMask = 4, Mod1Mask = 8, Mod2Mask = 16, Mod4Mask = 64, Mod5Mask = 128;
    public const uint Button1Mask = 1 << 8, Button2Mask = 1 << 9, Button3Mask = 1 << 10;

    [LibraryImport(Lib)] public static partial int XInitThreads();
    [LibraryImport(Lib)] public static partial nint XOpenDisplay(nint name);
    [LibraryImport(Lib)] public static partial int XCloseDisplay(nint d);
    [LibraryImport(Lib)] public static partial nint XDefaultRootWindow(nint d);
    [LibraryImport(Lib)] public static partial int XDefaultScreen(nint d);
    [LibraryImport(Lib)] public static partial int XDisplayWidth(nint d, int screen);
    [LibraryImport(Lib)] public static partial int XDisplayHeight(nint d, int screen);
    [LibraryImport(Lib)] public static partial int XFlush(nint d);
    [LibraryImport(Lib)] public static partial int XSync(nint d, int discard);
    [LibraryImport(Lib)] public static partial int XFree(nint data);
    [LibraryImport(Lib)] public static partial int XPending(nint d);
    [LibraryImport(Lib)] public static partial int XNextEvent(nint d, byte* ev);
    [LibraryImport(Lib)] public static partial int XConnectionNumber(nint d);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool XQueryPointer(nint d, nint w, out nint root, out nint child, out int rootX, out int rootY, out int winX, out int winY, out uint mask);
    [LibraryImport(Lib)] public static partial int XQueryKeymap(nint d, byte* keys32);
    [LibraryImport(Lib)] public static partial nint XGetImage(nint d, nint drawable, int x, int y, uint w, uint h, ulong planes, int format);
    [LibraryImport(Lib)] public static partial int XDisplayKeycodes(nint d, out int min, out int max);
    [LibraryImport(Lib)] public static partial nint XGetKeyboardMapping(nint d, byte first, int count, out int keysymsPerKeycode);
    [LibraryImport(Lib)] public static partial int XChangeKeyboardMapping(nint d, int first, int keysymsPerCode, nint* keysyms, int count);
    [LibraryImport(Lib)] public static partial byte XKeysymToKeycode(nint d, nint keysym);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] public static partial nint XStringToKeysym(string s);
    [LibraryImport(Lib)] public static partial int XGrabKey(nint d, int keycode, uint modifiers, nint grabWindow, int ownerEvents, int pointerMode, int keyboardMode);
    [LibraryImport(Lib)] public static partial int XUngrabKey(nint d, int keycode, uint modifiers, nint grabWindow);
    [LibraryImport(Lib)] public static partial int XAllowEvents(nint d, int mode, nint time);
    public const int GrabModeSync = 0, AsyncKeyboard = 3, ReplayKeyboard = 5, AnyModifier = 1 << 15;
    [LibraryImport(Lib)] public static partial int XSelectInput(nint d, nint w, long mask);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] public static partial nint XInternAtom(nint d, string name, int onlyIfExists);
    [LibraryImport(Lib)]
    public static partial int XGetWindowProperty(nint d, nint w, nint property, long offset, long length, int delete, nint reqType,
        out nint actualType, out int actualFormat, out ulong nItems, out ulong bytesAfter, out nint prop);
    [LibraryImport(Lib)] public static partial int XSendEvent(nint d, nint w, int propagate, long mask, byte* ev);
    [LibraryImport(Lib)] public static partial int XGetInputFocus(nint d, out nint focus, out int revert);
    [LibraryImport(Lib)] public static partial int XSetInputFocus(nint d, nint focus, int revertTo, nint time);
    [LibraryImport(Lib)] public static partial int XRaiseWindow(nint d, nint w);
    [LibraryImport(Lib)] public static partial int XChangeWindowAttributes(nint d, nint w, ulong valueMask, byte* attributes);
    [LibraryImport(Lib)] public static partial int XQueryTree(nint d, nint w, out nint root, out nint parent, out nint children, out uint n);
    [LibraryImport(Lib)] public static partial nint XCreateSimpleWindow(nint d, nint parent, int x, int y, uint w, uint h, uint bw, ulong border, ulong bg);
    [LibraryImport(Lib)] public static partial int XDestroyWindow(nint d, nint w);
    [LibraryImport(Lib)] public static partial int XConvertSelection(nint d, nint selection, nint target, nint property, nint requestor, nint time);
    [LibraryImport(Lib)] public static partial nint XGetSelectionOwner(nint d, nint selection);
    [LibraryImport(Lib)] public static partial int XDeleteProperty(nint d, nint w, nint property);
    [LibraryImport(Lib)] public static partial int XSetSelectionOwner(nint d, nint selection, nint owner, nint time);
    [LibraryImport(Lib)] public static partial int XChangeProperty(nint d, nint w, nint property, nint type, int format, int mode, byte* data, int n);
    [LibraryImport(Lib)] public static partial nint XGetAtomName(nint d, nint atom);
    public const int SelectionClear = 29, SelectionRequest = 30, PropertyNotify = 28, PropModeReplace = 0;
    [LibraryImport(Lib)] public static partial nint XSetErrorHandler(nint handler);

    [LibraryImport(Tst)] public static partial int XTestQueryExtension(nint d, out int ev, out int err, out int major, out int minor);
    [LibraryImport(Tst)] public static partial int XTestFakeKeyEvent(nint d, uint keycode, int isPress, ulong delay);
    [LibraryImport(Tst)] public static partial int XTestFakeButtonEvent(nint d, uint button, int isPress, ulong delay);
    [LibraryImport(Tst)] public static partial int XTestFakeMotionEvent(nint d, int screen, int x, int y, ulong delay);

    [LibraryImport(Ext)] public static partial void XShapeCombineRectangles(nint d, nint w, int kind, int x, int y, nint rects, int n, int op, int ordering);
    [LibraryImport(Ext)] public static partial void XShapeCombineMask(nint d, nint w, int kind, int x, int y, nint mask, int op);

    [StructLayout(LayoutKind.Sequential)]
    public struct XineramaScreenInfo { public int Number; public short X, Y, Width, Height; }
    [LibraryImport(Xin)] public static partial int XineramaIsActive(nint d);
    [LibraryImport(Xin)] public static partial nint XineramaQueryScreens(nint d, out int count);

    // MARK: Connexion partagée

    private static readonly object Gate = new();
    private static nint shared;
    private static bool initialized, ignoreErrors, reportedFailure;

    /// Ignore les erreurs X (fenêtre disparue…) au lieu de quitter le processus.
    [UnmanagedCallersOnly]
    private static int OnError(nint d, nint ev) => 0;

    public static bool Available
    {
        get { lock (Gate) return Open() != 0; }
    }

    private static nint Open()
    {
        if (shared != 0) return shared;
        if (!initialized)
        {
            initialized = true;
            try
            {
                XInitThreads();
                if (!ignoreErrors) { XSetErrorHandler((nint)(delegate* unmanaged<nint, nint, int>)&OnError); ignoreErrors = true; }
            }
            catch (Exception e) { Log.Error("libX11 introuvable", e); return 0; }
        }
        try { shared = XOpenDisplay(0); } catch { shared = 0; }
        if (shared == 0 && !reportedFailure) { reportedFailure = true; Log.Error("Connexion X11 impossible (DISPLAY non défini ?)"); }
        return shared;
    }

    /// Exécute `f` avec la connexion partagée (protégée par un verrou). Renvoie `fallback` si X11 est absent.
    public static T With<T>(Func<nint, T> f, T fallback)
    {
        lock (Gate)
        {
            var d = Open();
            if (d == 0) return fallback;
            try { return f(d); }
            catch (Exception e) { Log.Error("X11", e); return fallback; }
        }
    }

    public static void With(Action<nint> f) => With(d => { f(d); return 0; }, 0);

    /// Nouvelle connexion (pour un thread qui attend des événements).
    public static nint OpenPrivate()
    {
        lock (Gate) { Open(); }
        try { return XOpenDisplay(0); } catch { return 0; }
    }

    // MARK: Aides

    public static (int X, int Y, uint Mask)? Pointer() => With<(int, int, uint)?>(d =>
        XQueryPointer(d, XDefaultRootWindow(d), out _, out _, out int x, out int y, out _, out _, out uint m) ? (x, y, m) : null, null);

    public static nint Atom(nint d, string name) => XInternAtom(d, name, 0);

    /// Propriété « tableau de mots » (Window, Atom, CARDINAL) d'une fenêtre.
    public static nint[] WordsProperty(nint d, nint w, string name)
    {
        if (XGetWindowProperty(d, w, Atom(d, name), 0, 4096, 0, 0, out _, out int format, out ulong n, out _, out nint p) != 0 || p == 0)
            return [];
        try
        {
            if (format != 32) return [];
            var r = new nint[n];
            for (ulong i = 0; i < n; i++) r[i] = ((nint*)p)[i];
            return r;
        }
        finally { XFree(p); }
    }

    public static string? StringProperty(nint d, nint w, string name)
    {
        if (XGetWindowProperty(d, w, Atom(d, name), 0, 4096, 0, 0, out _, out int format, out ulong n, out _, out nint p) != 0 || p == 0)
            return null;
        try { return format == 8 ? Encoding.UTF8.GetString((byte*)p, (int)n) : null; }
        finally { XFree(p); }
    }

    /// Message EWMH à la fenêtre racine (_NET_ACTIVE_WINDOW, _NET_WM_STATE…).
    public static void ClientMessage(nint d, nint window, string type, params long[] data)
    {
        var ev = stackalloc byte[192];
        new Span<byte>(ev, 192).Clear();
        *(int*)(ev + 0) = ClientMessageEvent;
        *(int*)(ev + 16) = 1;            // send_event
        *(nint*)(ev + 24) = d;
        *(nint*)(ev + 32) = window;
        *(nint*)(ev + 40) = Atom(d, type);
        *(int*)(ev + 48) = 32;
        for (int i = 0; i < Math.Min(5, data.Length); i++) *(long*)(ev + 56 + 8 * i) = data[i];
        const long SubstructureRedirect = 1 << 20, SubstructureNotify = 1 << 19;
        XSendEvent(d, XDefaultRootWindow(d), 0, SubstructureRedirect | SubstructureNotify, ev);
        XFlush(d);
    }

    /// Fenêtre de premier niveau active (_NET_ACTIVE_WINDOW), 0 si inconnue.
    public static nint ActiveWindow() => With(d => WordsProperty(d, XDefaultRootWindow(d), "_NET_ACTIVE_WINDOW") is { Length: > 0 } a ? a[0] : 0, (nint)0);

    /// Écrans (rectangles en pixels physiques).
    public static List<Native.RECT> Screens() => With(d =>
    {
        var list = new List<Native.RECT>();
        try
        {
            if (XineramaIsActive(d) != 0)
            {
                var p = XineramaQueryScreens(d, out int n);
                if (p != 0)
                {
                    for (int i = 0; i < n; i++)
                    {
                        var s = ((XineramaScreenInfo*)p)[i];
                        list.Add(new Native.RECT { Left = s.X, Top = s.Y, Right = s.X + s.Width, Bottom = s.Y + s.Height });
                    }
                    XFree(p);
                }
            }
        }
        catch { }
        if (list.Count == 0)
        {
            int sc = XDefaultScreen(d);
            list.Add(new Native.RECT { Left = 0, Top = 0, Right = XDisplayWidth(d, sc), Bottom = XDisplayHeight(d, sc) });
        }
        return list;
    }, [new Native.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 }]);

    /// La fenêtre ne reçoit plus la souris (clics traversants), ou de nouveau.
    public static void SetClickThrough(nint window, bool through) => With(d =>
    {
        if (through) XShapeCombineRectangles(d, window, ShapeInput, 0, 0, 0, 0, ShapeSet, Unsorted);
        else XShapeCombineMask(d, window, ShapeInput, 0, 0, 0, ShapeSet);
        XFlush(d);
    });

    /// Fenêtre « override-redirect » : ignorée du gestionnaire de fenêtres (pas de focus, pas de barre des tâches,
    /// placement exact, au-dessus). À appeler avant le premier affichage.
    public static void SetOverrideRedirect(nint window, bool on) => With(d =>
    {
        var attrs = stackalloc byte[112];
        new Span<byte>(attrs, 112).Clear();
        *(int*)(attrs + 88) = on ? 1 : 0;
        XChangeWindowAttributes(d, window, CWOverrideRedirect, attrs);
        XFlush(d);
    });

    /// Donne le clavier à une fenêtre (activation EWMH, puis focus direct).
    public static void Activate(nint window) => With(d =>
    {
        ClientMessage(d, window, "_NET_ACTIVE_WINDOW", 2, 0, 0);
        XRaiseWindow(d, window);
        XFlush(d);
    });

    /// Pixels de l'écran (BGRA, ligne par ligne), ou null.
    public static (byte[] Bgra, int Width, int Height)? CaptureRoot(int x, int y, int w, int h) => With<(byte[], int, int)?>(d =>
    {
        var img = XGetImage(d, XDefaultRootWindow(d), x, y, (uint)w, (uint)h, AllPlanes, ZPixmap);
        if (img == 0) return null;
        try
        {
            int width = *(int*)(img + 0), height = *(int*)(img + 4);
            byte* data = *(byte**)(img + 16);
            int bpl = *(int*)(img + 44), bpp = *(int*)(img + 48);
            if (bpp != 32 || data == null) return null;
            var px = new byte[width * height * 4];
            fixed (byte* dst = px)
                for (int row = 0; row < height; row++)
                    Buffer.MemoryCopy(data + (long)row * bpl, dst + (long)row * width * 4, width * 4, width * 4);
            // Alpha opaque (XGetImage laisse souvent 0).
            for (int i = 3; i < px.Length; i += 4) px[i] = 255;
            return (px, width, height);
        }
        finally
        {
            // XDestroyImage est une macro : image->f.destroy_image(image).
            var destroy = *(delegate* unmanaged<nint, int>*)(img + 96);
            destroy(img);
        }
    }, null);
}
