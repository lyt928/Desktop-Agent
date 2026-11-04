using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using DesktopAgent.Common.Services;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace DesktopAgent.Features.Recording;

public enum AudioImportStatus { Ready, TooLong, Empty, Unsupported, Failed }
public sealed record AudioProbe(AudioImportStatus Status, double Seconds = 0);
public sealed record AudioImportResult(AudioImportStatus Status, RecordingInfo? Recording = null, bool AlreadyImported = false);

// Brings a dropped audio file into the recording store as a converted copy (16 kHz mono 16-bit WAV, the
// format processing sends). The source file is only read. Nothing is sent: transcription and summary still
// go through the recording window's transfer preview and cost notice.
public sealed partial class RecordingStore
{
    // Decoded by Windows Media Foundation. Other containers (ogg, opus, ...) are reported as unsupported.
    public static readonly string[] ImportExtensions = [".mp3", ".m4a", ".aac", ".wav", ".wma", ".flac"];
    internal const string ImportedPrefix = "가져온 파일 · ";
    private string ImportStaging => Path.Combine(root, ".imports");

    public static bool CanImport(string path) => ImportExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    // Length check before any copy. The limit is the processing limit (RecordingAiPolicy.MaximumSeconds).
    public static AudioProbe Probe(string path)
    {
        if (!CanImport(path)) return new(AudioImportStatus.Unsupported);
        try
        {
            using var reader = new MediaFoundationReader(path);
            double seconds = reader.TotalTime.TotalSeconds;
            if (!double.IsFinite(seconds) || seconds <= 0) return new(AudioImportStatus.Empty);
            if (seconds > RecordingAiPolicy.MaximumSeconds) return new(AudioImportStatus.TooLong, seconds);
            if (reader.WaveFormat.Channels is < 1 or > 2) return new(AudioImportStatus.Unsupported, seconds);
            return new(AudioImportStatus.Ready, seconds);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or InvalidDataException or ArgumentException)
        {
            // Media Foundation cannot open it: unknown codec or damaged file.
            return new(AudioImportStatus.Unsupported);
        }
    }

    public AudioImportResult Import(string sourcePath, CancellationToken stop = default)
    {
        var probe = Probe(sourcePath);
        if (probe.Status != AudioImportStatus.Ready) return new(probe.Status);
        string label = ImportedPrefix + Path.GetFileName(sourcePath);
        if (label.Length > 120) label = label[..120];
        var id = Guid.NewGuid().ToString("N");
        string staging = Path.Combine(ImportStaging, id);
        try
        {
            Directory.CreateDirectory(staging);
            string wavPath = Path.Combine(staging, "original.wav");
            double seconds;
            using (var reader = new MediaFoundationReader(sourcePath))
            {
                ISampleProvider samples = reader.ToSampleProvider();
                if (samples.WaveFormat.Channels == 2) samples = new StereoToMonoSampleProvider(samples) { LeftVolume = .5f, RightVolume = .5f };
                if (samples.WaveFormat.SampleRate != 16000) samples = new WdlResamplingSampleProvider(samples, 16000);
                var pcm = samples.ToWaveProvider16();
                using var writer = new WaveFileWriter(wavPath, new WaveFormat(16000, 16, 1));
                var buffer = new byte[16384];
                long remaining = (long)Math.Floor(probe.Seconds * 16000) * 2;
                while (remaining > 0)
                {
                    stop.ThrowIfCancellationRequested();
                    int n = pcm.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                    if (n == 0) break;
                    writer.Write(buffer, 0, n);
                    remaining -= n;
                }
            }
            string hash;
            using (var wav = new WaveFileReader(wavPath)) seconds = wav.TotalTime.TotalSeconds;
            using (var stream = File.OpenRead(wavPath)) hash = Convert.ToHexString(SHA256.HashData(stream));
            if (seconds <= 0) return new(AudioImportStatus.Empty);

            // The same file dropped again opens the copy made before instead of adding another one.
            var existing = List().FirstOrDefault(x => x.DeletedAt is null && x.Device == label && x.Sha256 == hash);
            if (existing is not null) return new(AudioImportStatus.Ready, existing, AlreadyImported: true);

            var info = new RecordingInfo(id, label, DateTimeOffset.UtcNow, false, "Saved", seconds, hash);
            File.WriteAllText(Path.Combine(staging, "recording.json"), JsonSerializer.Serialize(info));
            stop.ThrowIfCancellationRequested();
            // Appears in the store only when complete, so recovery never sees a half-written import.
            using (ManagementLock()) Directory.Move(staging, Folder(id));
            return new(AudioImportStatus.Ready, info);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or InvalidDataException)
        {
            return new(AudioImportStatus.Failed);
        }
        finally
        {
            // Only this import's own staging copy is removed; the source and stored recordings are untouched.
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
