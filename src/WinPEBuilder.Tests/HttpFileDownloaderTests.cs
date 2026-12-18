using System.Net;
using WinPEBuilder.Core.Adk;

namespace WinPEBuilder.Tests;

/// <summary>Download do instalador com transporte HTTP simulado (nada de rede): progresso, arquivo parcial e erros.</summary>
public sealed class HttpFileDownloaderTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "wpb-http-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_temp))
        {
            Directory.Delete(_temp, recursive: true);
        }
    }

    private sealed class StubHandler(Func<HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(response());
    }

    private sealed class ListProgress(List<double?> sink) : IProgress<double?>
    {
        public void Report(double? value) => sink.Add(value);
    }

    private static HttpFileDownloader Make(Func<HttpResponseMessage> response) => new(new HttpClient(new StubHandler(response)));

    [Fact]
    public async Task Download_WritesTheFile_ReportsProgressUpToOne_AndLeavesNoPartialFile()
    {
        var payload = new byte[300_000];
        new Random(7).NextBytes(payload);
        var progress = new List<double?>();
        var destination = Path.Combine(_temp, "sub", "adksetup.exe");
        var downloader = Make(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) });

        await downloader.DownloadAsync(new Uri("https://exemplo.invalid/adksetup.exe"), destination, new ListProgress(progress), CancellationToken.None);

        Assert.Equal(payload, await File.ReadAllBytesAsync(destination));
        Assert.False(File.Exists(destination + ".part"));
        Assert.NotEmpty(progress);
        Assert.Equal(1.0, progress[^1]);
        Assert.All(progress, p => Assert.InRange(p!.Value, 0.0, 1.0));
    }

    [Fact]
    public async Task Download_HttpError_ThrowsAndNeverCreatesTheDestination()
    {
        var destination = Path.Combine(_temp, "adksetup.exe");
        var downloader = Make(() => new HttpResponseMessage(HttpStatusCode.NotFound));

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            downloader.DownloadAsync(new Uri("https://exemplo.invalid/x"), destination, new ListProgress([]), CancellationToken.None));

        Assert.False(File.Exists(destination));
    }

    [Fact]
    public async Task Download_ReplacesAnExistingFile()
    {
        var destination = Path.Combine(_temp, "adksetup.exe");
        Directory.CreateDirectory(_temp);
        await File.WriteAllTextAsync(destination, "velho");
        var downloader = Make(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("novo") });

        await downloader.DownloadAsync(new Uri("https://exemplo.invalid/x"), destination, new ListProgress([]), CancellationToken.None);

        Assert.Equal("novo", await File.ReadAllTextAsync(destination));
    }
}
