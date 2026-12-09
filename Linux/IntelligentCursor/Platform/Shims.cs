using System.Security.Cryptography;
using System.Text;

// Mini-équivalents des quelques types WPF/Windows qu'utilise le code partagé (Windows/IntelligentCursor/Core),
// pour qu'il compile tel quel sur Linux.

namespace System.Windows.Threading
{
    /// Minuterie du thread de l'interface (Avalonia).
    internal class DispatcherTimer : Avalonia.Threading.DispatcherTimer { }
}

namespace System.Windows
{
    internal sealed class Application
    {
        public static Application? Current { get; } = new();
        public UiDispatcher Dispatcher { get; } = new();
        public void Shutdown() => IntelligentCursor.LinuxApp.Quit();
    }

    internal sealed class UiDispatcher
    {
        public void BeginInvoke(Action a) => Avalonia.Threading.Dispatcher.UIThread.Post(a);
        public void Invoke(Action a) => Avalonia.Threading.Dispatcher.UIThread.Invoke(a);
    }
}

namespace IntelligentCursor
{
    internal enum DataProtectionScope { CurrentUser, LocalMachine }

    /// Chiffrement des clés API pour l'utilisateur courant (l'équivalent de DPAPI) : AES-GCM, clé dérivée
    /// de l'identifiant de la machine, de l'utilisateur et d'un sel aléatoire gardé dans un fichier lisible
    /// par lui seul (~/.config/IntelligentCursor/.keysalt, droits 600).
    internal static class ProtectedData
    {
        private static byte[] Key(byte[]? entropy)
        {
            var dir = Prefs.Dir;
            Directory.CreateDirectory(dir);
            var saltPath = Path.Combine(dir, ".keysalt");
            byte[] salt;
            if (File.Exists(saltPath)) salt = File.ReadAllBytes(saltPath);
            else
            {
                salt = RandomNumberGenerator.GetBytes(32);
                File.WriteAllBytes(saltPath, salt);
                try { File.SetUnixFileMode(saltPath, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
            }
            string machine = "";
            foreach (var p in new[] { "/etc/machine-id", "/var/lib/dbus/machine-id" })
                try { if (File.Exists(p)) { machine = File.ReadAllText(p).Trim(); break; } } catch { }
            var info = Encoding.UTF8.GetBytes($"{machine}|{Environment.UserName}|{Convert.ToHexString(entropy ?? [])}");
            return HKDF.DeriveKey(HashAlgorithmName.SHA256, salt, 32, info: info);
        }

        public static byte[] Protect(byte[] data, byte[]? entropy, DataProtectionScope scope)
        {
            var key = Key(entropy);
            var nonce = RandomNumberGenerator.GetBytes(12);
            var cipher = new byte[data.Length];
            var tag = new byte[16];
            using var aes = new AesGcm(key, 16);
            aes.Encrypt(nonce, data, cipher, tag);
            return [.. "ICL1"u8, .. nonce, .. tag, .. cipher];
        }

        public static byte[] Unprotect(byte[] blob, byte[]? entropy, DataProtectionScope scope)
        {
            if (blob.Length < 32 || !blob.AsSpan(0, 4).SequenceEqual("ICL1"u8)) throw new CryptographicException("format inconnu");
            var key = Key(entropy);
            var nonce = blob.AsSpan(4, 12);
            var tag = blob.AsSpan(16, 16);
            var cipher = blob.AsSpan(32);
            var plain = new byte[cipher.Length];
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(nonce, cipher, tag, plain);
            return plain;
        }
    }
}
