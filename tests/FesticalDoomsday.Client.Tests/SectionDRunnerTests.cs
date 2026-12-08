using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using FesticalDoomsday.Client.Updates;

namespace FesticalDoomsday.Client.Tests;

// Section D repros: Il2CppDumperRunner temp-file cleanup and download bounds.
// Each fact fails against the pre-fix code.
public class SectionDRunnerTests
{
    private const long PinnedArchiveSize = 11_215_992;

    private static GameClientArtifacts FakeClient(string directory) => new(
        directory,
        Path.Combine(directory, "GameAssembly.dll"),
        Path.Combine(directory, "global-metadata.dat"),
        directory,
        []);

    [Fact]
    public async Task BundledConfigWriteFailure_DoesNotLeakTempConfigFile()
    {
        using var root = new TempRoot();
        var bundled = Path.Combine(root.Path, "bundled");
        var cache = Path.Combine(root.Path, "cache");
        Directory.CreateDirectory(bundled);
        Directory.CreateDirectory(cache);
        var systemCmd = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
        File.Copy(systemCmd, Path.Combine(bundled, "Il2CppDumper.exe"));
        // A directory where the config file belongs: writing the temp config
        // succeeds but moving it into place must fail.
        Directory.CreateDirectory(Path.Combine(bundled, "config.json"));

        var runner = new Il2CppDumperRunner(null, bundled, cache);
        var result = await runner.GenerateDumpAsync(FakeClient(root.Path));

        Assert.False(result.Succeeded);
        Assert.Empty(Directory.GetFiles(bundled, ".config-*.json"));
    }

    [Fact]
    public async Task Download_OversizedArchive_IsRejectedWithoutReadingItAll()
    {
        using var root = new TempRoot();
        var bundled = Path.Combine(root.Path, "bundled");
        var cache = Path.Combine(root.Path, "cache");
        Directory.CreateDirectory(cache);
        var stream = new ZeroStream(PinnedArchiveSize + 8 * 1024 * 1024);
        var handler = new StubHandler(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(stream)
        });
        var runner = new Il2CppDumperRunner(
            (_, _) => Task.FromResult(true),
            bundled,
            cache,
            handler);

        var result = await runner.GenerateDumpAsync(FakeClient(root.Path));

        Assert.False(result.Succeeded);
        Assert.True(
            stream.TotalRead <= PinnedArchiveSize + 64 * 1024,
            $"download consumed {stream.TotalRead} bytes; expected it to stop near the pinned {PinnedArchiveSize}");
        Assert.Empty(Directory.GetFiles(bundled, ".dumper-*.zip"));
    }

    [Fact]
    public async Task Download_FailedIntegrityCheck_PreservesExistingCachedExecutable()
    {
        using var root = new TempRoot();
        var bundledAsFile = Path.Combine(root.Path, "bundled-file");
        File.WriteAllText(bundledAsFile, "x");
        var cache = Path.Combine(root.Path, "cache");
        Directory.CreateDirectory(cache);
        var sentinel = Path.Combine(cache, "Il2CppDumper.exe");
        File.WriteAllText(sentinel, "sentinel-not-the-pinned-build");
        var handler = new StubHandler(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(Encoding.ASCII.GetBytes("bad archive"))
        });
        var runner = new Il2CppDumperRunner(
            (_, _) => Task.FromResult(true),
            bundledAsFile,
            cache,
            handler);

        var result = await runner.GenerateDumpAsync(FakeClient(root.Path));

        Assert.False(result.Succeeded);
        Assert.Equal("DumperIntegrityFailure", result.Error?.Code);
        Assert.True(File.Exists(sentinel),
            "a failed download must not delete the previously cached executable before verification");
        Assert.Equal("sentinel-not-the-pinned-build", File.ReadAllText(sentinel));
    }

    private sealed class TempRoot : IDisposable
    {
        public TempRoot()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "DlsSectionDRunnerTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpResponseMessage> _respond;

        public StubHandler(Func<HttpResponseMessage> respond) => _respond = respond;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_respond());
    }

    private sealed class ZeroStream : Stream
    {
        private readonly long _length;

        public ZeroStream(long length) => _length = length;

        public long TotalRead { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => _length;

        public override long Position
        {
            get => TotalRead;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            (int)Fill(buffer.AsSpan(offset, count));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult((int)Fill(buffer.Span));

        private long Fill(Span<byte> destination)
        {
            var remaining = _length - TotalRead;
            var count = (int)Math.Min(remaining, destination.Length);
            destination[..count].Clear();
            TotalRead += count;
            return count;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
