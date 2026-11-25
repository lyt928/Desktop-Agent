using System.IO;
using System.Security.Cryptography;
using DesktopAgent.Features.Recording;
using NAudio.Wave;
using Xunit;

namespace DesktopAgent.Tests;

// Importing a dropped audio file makes a processable copy and never changes the source or sends anything.
public class AudioImportTests
{
    [Fact]
    public void Import_copies_to_processable_wav_once_and_leaves_source_unchanged()
    {
        string dir = Directory.CreateTempSubdirectory("da-audio-").FullName;
        try
        {
            string source = Path.Combine(dir, "meeting.wav");
            WriteTone(source, 44100, 2, seconds: 3);
            string before = Hash(source);
            var store = new RecordingStore(Path.Combine(dir, "store"));

            var first = store.Import(source);
            Assert.Equal(AudioImportStatus.Ready, first.Status);
            var info = first.Recording!;
            Assert.Equal("Saved", info.State);
            Assert.InRange(info.DurationSeconds, 2.9, 3.1);
            store.CheckProcessingSource(info);                       // what transcription checks before sending
            using (var copy = new WaveFileReader(store.AudioPath(info.Id)))
                Assert.Equal(new WaveFormat(16000, 16, 1), copy.WaveFormat);
            Assert.Equal(before, Hash(source));

            var again = store.Import(source);
            Assert.True(again.AlreadyImported);
            Assert.Equal(info.Id, again.Recording!.Id);
            Assert.Single(store.List());
            Assert.False(Directory.Exists(Path.Combine(dir, "store", ".imports")) && Directory.EnumerateFileSystemEntries(Path.Combine(dir, "store", ".imports")).Any());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Too_long_unreadable_or_unsupported_audio_is_not_imported()
    {
        string dir = Directory.CreateTempSubdirectory("da-audio-").FullName;
        try
        {
            string longFile = Path.Combine(dir, "long.wav");
            WriteTone(longFile, 8000, 1, seconds: 301);
            string broken = Path.Combine(dir, "broken.mp3");
            File.WriteAllBytes(broken, new byte[] { 1, 2, 3, 4, 5 });
            string ogg = Path.Combine(dir, "voice.ogg");
            File.WriteAllBytes(ogg, new byte[] { 0x4F, 0x67, 0x67, 0x53 });
            var store = new RecordingStore(Path.Combine(dir, "store"));

            Assert.Equal(AudioImportStatus.TooLong, store.Import(longFile).Status);
            Assert.Equal(AudioImportStatus.Unsupported, store.Import(broken).Status);
            Assert.Equal(AudioImportStatus.Unsupported, store.Import(ogg).Status);
            Assert.Empty(store.List());
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void WriteTone(string path, int rate, int channels, int seconds)
    {
        using var writer = new WaveFileWriter(path, new WaveFormat(rate, 16, channels));
        for (int i = 0; i < rate * seconds; i++)
        {
            float sample = (float)(0.1 * Math.Sin(2 * Math.PI * 440 * i / rate));
            for (int c = 0; c < channels; c++) writer.WriteSample(sample);
        }
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
