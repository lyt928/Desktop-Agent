using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent.Character;

internal static class CharacterAssetTests
{
    public static async Task RunAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), "DesktopAgent-T02-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            Require((await CharacterAssets.LoadAsync(directory)).Idle is null, "missing manifest fallback");
            var manifest = new CharacterManifest { Source = "Synthetic test pixels", Usage = "Tests only" };
            manifest.Animations["idle"] = new[] { new CharacterFrame { File = "idle.png" } };
            void Save() => File.WriteAllText(Path.Combine(directory, "character.json"), JsonSerializer.Serialize(manifest));
            Save();
            Require((await CharacterAssets.LoadAsync(directory)).Idle is null, "missing PNG fallback");
            WritePng(directory, transparent: true);
            var valid = await CharacterAssets.LoadAsync(directory);
            Require(valid.Idle is { IsFrozen: true }, "transparent PNG decoded and frozen across threads");
            WritePng(directory, transparent: false);
            Require((await CharacterAssets.LoadAsync(directory)).Idle is null, "opaque concept-like image rejected");
            File.WriteAllText(Path.Combine(directory, "idle.png"), "broken png");
            Require((await CharacterAssets.LoadAsync(directory)).Idle is null, "corrupt PNG fallback");
            manifest.Animations["idle"][0].File = "../outside.png";
            Save();
            Require((await CharacterAssets.LoadAsync(directory)).Idle is null, "path outside asset directory rejected");
            manifest.Animations["idle"][0].File = "idle.png";
            WritePng(directory, transparent: true);
            manifest.Animations["walk"] = new[] { new CharacterFrame { File = "missing.png" } };
            Save();
            Require((await CharacterAssets.LoadAsync(directory)).Idle is null, "all animation frames validated");
            manifest.Scale = -1;
            Save();
            var invalidSize = await CharacterAssets.LoadAsync(directory);
            Require(invalidSize.Idle is null && invalidSize.Manifest.Scale == 1.0, "invalid dimensions use original-size default");
            File.WriteAllText(Path.Combine(directory, "character.json"), "{");
            Require((await CharacterAssets.LoadAsync(directory)).Idle is null, "malformed manifest fallback");
        }
        finally
        {
            // Delete only this test's uniquely named, resolved temporary directory.
            var full = Path.GetFullPath(directory);
            var root = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
                Path.GetFileName(full).StartsWith("DesktopAgent-T02-", StringComparison.Ordinal))
                Directory.Delete(full, recursive: true);
        }
    }

    private static void WritePng(string directory, bool transparent)
    {
        var pixels = new byte[4 * 4 * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i + 1] = 200;
            pixels[i + 3] = (byte)(transparent && i == 0 ? 0 : 255);
        }
        var bitmap = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgra32, null, pixels, 16);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(directory, "idle.png"));
        encoder.Save(stream);
    }

    private static void Require(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        Console.WriteLine($"PASS: {name}");
    }
}
