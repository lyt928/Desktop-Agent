using System.Security.Cryptography;
using System.Text;

namespace DesktopAgent.AiRelay;

public sealed class RelaySecrets
{
    private readonly string directory;
    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent", "AiRelay");

    public RelaySecrets(string directory) => this.directory = Path.GetFullPath(directory);

    public string ReadKey() => Read("openai-key.dpapi");
    public string ReadClientToken() => Read("client-token.dpapi");
    public string EnsureClientToken()
    {
        string path = Path.Combine(directory, "client-token.dpapi");
        if (File.Exists(path)) return ReadClientToken();
        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        Write("client-token.dpapi", token);
        return token;
    }

    public void Write(string name, string value)
    {
        if (name is not ("openai-key.dpapi" or "client-token.dpapi")) throw new ArgumentException("Invalid secret name.");
        Directory.CreateDirectory(directory);
        var bytes = Encoding.UTF8.GetBytes(value);
        try { File.WriteAllBytes(Path.Combine(directory, name), ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private string Read(string name)
    {
        var clear = ProtectedData.Unprotect(File.ReadAllBytes(Path.Combine(directory, name)), null, DataProtectionScope.CurrentUser);
        try
        {
            string value = Encoding.UTF8.GetString(clear);
            if (string.IsNullOrWhiteSpace(value) || value.Length > 512 || value.Any(c => c < 33 || c > 126))
                throw new InvalidDataException("Invalid credential.");
            return value;
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }
}
