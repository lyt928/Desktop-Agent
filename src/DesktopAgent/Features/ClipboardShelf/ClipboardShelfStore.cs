using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Features.ClipboardShelf;

internal sealed record ShelfEntry(Guid Id, string Kind, string Text, DateTimeOffset SavedAt);
internal sealed record ShelfDocument(int Version, List<ShelfEntry> Items);

internal sealed class ClipboardShelfStore
{
    internal static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DesktopAgent", "clipboard-shelf.json");

    private readonly string path;
    private readonly SemaphoreSlim gate = new(1, 1);

    internal ClipboardShelfStore(string? path = null) => this.path = path ?? DefaultPath;

    internal async Task<IReadOnlyList<ShelfEntry>> ListAsync()
    {
        await gate.WaitAsync();
        try { return await Task.Run(Read); }
        finally { gate.Release(); }
    }

    internal async Task<(ShelfEntry Item, bool Added)> AddAsync(string text)
    {
        text = text.Trim();
        if (text.Length == 0) throw new ArgumentException("보관할 문장이 없어요.");
        if (text.Length > 10000) throw new ArgumentException("한 항목은 10,000자 이내로 보관해 주세요.");
        await gate.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                var items = Read();
                var existing = items.FirstOrDefault(item => item.Text == text);
                if (existing is not null) return (existing, false);
                if (items.Count >= 500) throw new InvalidOperationException("서랍이 가득 찼어요. 항목을 지운 뒤 다시 보관해 주세요.");
                var entry = new ShelfEntry(Guid.NewGuid(), Classify(text), text, DateTimeOffset.UtcNow);
                items.Insert(0, entry);
                Save(items);
                return (entry, true);
            });
        }
        finally { gate.Release(); }
    }

    internal async Task<bool> DeleteAsync(Guid id)
    {
        await gate.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                var items = Read();
                if (items.RemoveAll(item => item.Id == id) == 0) return false;
                Save(items);
                return true;
            });
        }
        finally { gate.Release(); }
    }

    internal static string Classify(string text)
    {
        string trimmed = text.Trim();
        if (LooksLikeWebAddress(trimmed)) return "링크";
        if (LooksLikeCommand(trimmed)) return "명령어";
        if (trimmed.Contains('\n') &&
            new[] { "def ", "import ", "class ", "function ", "const ", "public ", "=>", "</", "#include" }
                .Any(token => trimmed.Contains(token, StringComparison.Ordinal))) return "코드";
        return "텍스트";
    }

    private static bool LooksLikeCommand(string text)
    {
        // A command is one executable line, not a sentence mentioning a tool.
        if (text.Length == 0 || text.IndexOfAny(['\r', '\n']) >= 0) return false;
        if (text.StartsWith("& ", StringComparison.Ordinal) && text.Length > 4 &&
            text[2] is '\'' or '"')
        {
            char quote = text[2];
            int end = text.IndexOf(quote, 3);
            if (end > 3 && (end == text.Length - 1 || char.IsWhiteSpace(text[end + 1])))
            {
                string target = text[3..end];
                if (new[] { ".exe", ".cmd", ".bat", ".ps1", ".sh" }
                    .Any(extension => target.EndsWith(extension, StringComparison.OrdinalIgnoreCase))) return true;
            }
        }
        if ((text.StartsWith(".\\", StringComparison.Ordinal) || text.StartsWith("./", StringComparison.Ordinal)) &&
            new[] { ".exe", ".cmd", ".bat", ".ps1", ".sh" }
                .Any(extension => text.Split(' ', 2)[0].EndsWith(extension, StringComparison.OrdinalIgnoreCase))) return true;
        if (new[] { "dotnet", "git", "npm", "pnpm", "python", "python3", "pwsh", "powershell" }
            .Any(tool => text.StartsWith(tool + " -", StringComparison.OrdinalIgnoreCase))) return true;
        string[] commands =
        [
            "dotnet run", "dotnet build", "dotnet test", "dotnet restore", "dotnet publish",
            "git status", "git add", "git commit", "git push", "git pull", "git fetch",
            "git switch", "git checkout", "git merge", "git branch", "git log",
            "npm run", "npm install", "npm test", "pnpm run", "pnpm install",
            "pip install", "python -m", "python3 -m", "docker run", "docker build",
            "brew install", "winget install", "Test-Path", "Get-ChildItem"
        ];
        return commands.Any(command => text.Equals(command, StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith(command + " ", StringComparison.OrdinalIgnoreCase));
    }

    private static bool LooksLikeWebAddress(string text)
    {
        // The entire copied value must be one address, including optional path or query.
        if (text.Length == 0 || text.Any(char.IsWhiteSpace) ||
            text.IndexOfAny(['<', '>', '"', '\'']) >= 0) return false;
        bool hasScheme = text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                         text.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
        if (text.Contains("://", StringComparison.Ordinal) && !hasScheme) return false;
        string candidate = hasScheme ? text : "https://" + text;
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0) return false;
        string host = uri.IdnHost.TrimEnd('.');
        if (hasScheme) return host.Length > 0;
        string[] labels = host.Split('.');
        if (labels.Length < 2 || labels[^1].Length is < 2 or > 24 ||
            !labels[^1].All(char.IsLetter)) return false;
        return labels.All(label => label.Length is > 0 and <= 63 &&
            char.IsLetterOrDigit(label[0]) && char.IsLetterOrDigit(label[^1]) &&
            label.All(ch => char.IsLetterOrDigit(ch) || ch == '-'));
    }

    private List<ShelfEntry> Read()
    {
        if (!File.Exists(path)) return new List<ShelfEntry>();
        var document = JsonSerializer.Deserialize<ShelfDocument>(File.ReadAllText(path))
            ?? throw new InvalidDataException("클립보드 서랍을 읽을 수 없어요.");
        if (document.Version != 1 || document.Items is null)
            throw new InvalidDataException("지원하지 않는 클립보드 서랍 형식이에요. 원본 파일은 유지했습니다.");
        // Older saved entries use the current classification rules without changing their text.
        return document.Items.Select(item => item with { Kind = Classify(item.Text) }).ToList();
    }

    private void Save(List<ShelfEntry> items)
    {
        var directory = Path.GetDirectoryName(path) ?? throw new InvalidOperationException("저장 경로가 잘못됐어요.");
        Directory.CreateDirectory(directory);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(new ShelfDocument(1, items)));
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
