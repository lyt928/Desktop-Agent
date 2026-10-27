using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace DesktopAgent.Common.Services;

// Local app/relay authentication only. Never reads the provider billing key.
public static class LocalAiRelayToken
{
    public static string Ensure(string directory)
    {
        string path = Path.Combine(Path.GetFullPath(directory), "client-token.dpapi");
        if (File.Exists(path)) return Read(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        byte[] clear = Encoding.UTF8.GetBytes(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
        try
        {
            File.WriteAllBytes(temporary, ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser));
            // Publish complete ciphertext once; concurrent first connections keep the same token.
            try { File.Move(temporary, path); }
            catch (IOException) when (File.Exists(path)) { }
            return Read(path);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static string Read(string path)
    {
        byte[] clear = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        try
        {
            string token = Encoding.UTF8.GetString(clear);
            if (token.Length != 64 || !token.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F'))
                throw new InvalidDataException("Invalid local relay credential.");
            return token;
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }
}
