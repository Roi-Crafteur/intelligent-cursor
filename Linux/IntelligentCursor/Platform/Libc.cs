using System.Runtime.InteropServices;

namespace IntelligentCursor;

/// Quelques appels système (fichiers de périphériques, attente d'événements).
internal static unsafe partial class Libc
{
    public const int O_RDONLY = 0, O_WRONLY = 1, O_NONBLOCK = 0x800, O_CLOEXEC = 0x80000;
    public const short POLLIN = 1, POLLERR = 8, POLLHUP = 16, POLLNVAL = 32;
    public const int R_OK = 4, W_OK = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd { public int Fd; public short Events, Revents; }

    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    public static partial int Open(string path, int flags);
    [LibraryImport("libc", EntryPoint = "close")] public static partial int Close(int fd);
    [LibraryImport("libc", EntryPoint = "read", SetLastError = true)] public static partial nint Read(int fd, void* buf, nint count);
    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)] public static partial int Ioctl(int fd, ulong request, void* arg);
    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)] public static partial int Poll(PollFd* fds, nuint n, int timeoutMs);
    [LibraryImport("libc", EntryPoint = "access", StringMarshalling = StringMarshalling.Utf8)] public static partial int Access(string path, int mode);
    [LibraryImport("libc", EntryPoint = "geteuid")] public static partial uint GetEuid();

    // evdev : EVIOCGNAME(len), EVIOCGBIT(ev, len)
    public static ulong EVIOCGNAME(int len) => 0x80004506UL | ((ulong)len << 16);
    public static ulong EVIOCGBIT(int ev, int len) => 0x80004520UL + (ulong)ev | ((ulong)len << 16);
}
