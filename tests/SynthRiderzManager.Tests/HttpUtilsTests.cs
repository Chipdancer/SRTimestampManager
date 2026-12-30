using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Trait("Category", "Network")]
    public class HttpUtilsTests
    {
        private readonly TestLogger _logger = new();

        [Fact]
        public async Task GetStringAsync_RetriesTransientStatusCodes()
        {
            using var server = new TestHttpServer();
            server.Enqueue(500, "boom");
            server.Enqueue(503, "busy");
            server.Enqueue(200, "payload");

            var result = await HttpUtils.Instance.GetStringAsync(new Uri(server.BaseUrl), 5, _logger);

            Assert.Equal("payload", result);
            Assert.Equal(3, server.RequestCount);
            Assert.Contains(_logger.WarningMessages, message => message.Contains("retrying"));
            Assert.Contains(_logger.DebugMessages, message => message.Contains("succeeded after retry"));
            Assert.Empty(_logger.ErrorMessages);
        }

        [Fact]
        public async Task GetStringAsync_DoesNotRetryPermanentStatusCodes()
        {
            using var server = new TestHttpServer();
            server.Enqueue(404, "missing");

            var result = await HttpUtils.Instance.GetStringAsync(new Uri(server.BaseUrl), 5, _logger);

            Assert.Null(result);
            Assert.Equal(1, server.RequestCount);
            Assert.Contains(_logger.ErrorMessages, message => message.Contains("404"));
        }

        [Fact]
        public async Task GetBytesAsync_RetriesAndReturnsTheBody()
        {
            using var server = new TestHttpServer();
            server.Enqueue(500, "");
            server.Enqueue(200, "bytes");

            var result = await HttpUtils.Instance.GetBytesAsync(new Uri(server.BaseUrl), 5, _logger);

            Assert.Equal(Encoding.UTF8.GetBytes("bytes"), result);
            Assert.Equal(2, server.RequestCount);
        }

        [Fact]
        public async Task DownloadToFileAsync_StreamsTheBodyToDisk()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, "payload");
            string path = Path.Combine(Path.GetTempPath(), "srtimestamp-download-" + Guid.NewGuid().ToString("N"));

            try
            {
                var result = await HttpUtils.Instance.DownloadToFileAsync(
                    new Uri(server.BaseUrl),
                    path,
                    5,
                    _logger);

                Assert.True(result.Success);
                Assert.Equal(HttpStatusCode.OK, result.StatusCode);
                Assert.Equal("payload", await File.ReadAllTextAsync(path));
                Assert.Equal(1, server.RequestCount);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public async Task DownloadToFileAsync_RetriesTransientStatusCodes()
        {
            using var server = new TestHttpServer();
            server.Enqueue(503, "busy");
            server.Enqueue(200, "payload");
            string path = Path.Combine(Path.GetTempPath(), "srtimestamp-download-" + Guid.NewGuid().ToString("N"));

            try
            {
                var result = await HttpUtils.Instance.DownloadToFileAsync(
                    new Uri(server.BaseUrl),
                    path,
                    5,
                    _logger);

                Assert.True(result.Success);
                Assert.Equal("payload", await File.ReadAllTextAsync(path));
                Assert.Equal(2, server.RequestCount);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public async Task DownloadToFileAsync_ReturnsPermanentStatusWithoutWritingAFile()
        {
            using var server = new TestHttpServer();
            server.Enqueue(404, "missing");
            string path = Path.Combine(Path.GetTempPath(), "srtimestamp-download-" + Guid.NewGuid().ToString("N"));

            try
            {
                var result = await HttpUtils.Instance.DownloadToFileAsync(
                    new Uri(server.BaseUrl),
                    path,
                    5,
                    _logger);

                Assert.False(result.Success);
                Assert.Equal(HttpStatusCode.NotFound, result.StatusCode);
                Assert.False(File.Exists(path));
                Assert.Equal(1, server.RequestCount);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public async Task DownloadToFileAsync_RefusesAnOversizedContentLength()
        {
            using var server = new TestHttpServer();
            server.EnqueueContentLength(200, (2L * 1024 * 1024 * 1024) + 1);
            string path = Path.Combine(Path.GetTempPath(), "srtimestamp-download-" + Guid.NewGuid().ToString("N"));

            try
            {
                var result = await HttpUtils.Instance.DownloadToFileAsync(
                    new Uri(server.BaseUrl),
                    path,
                    5,
                    _logger);

                Assert.False(result.Success);
                Assert.False(File.Exists(path));
                Assert.Contains(_logger.ErrorMessages, message => message.Contains("limit"));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public async Task DownloadToFileAsync_RemovesAPartialFileWhenTheBodyIsTruncated()
        {
            using var server = new TestHttpServer();
            for (int i = 0; i < 3; i++)
            {
                server.Enqueue(200, "short", contentLength: 1024);
            }

            string path = Path.Combine(Path.GetTempPath(), "srtimestamp-download-" + Guid.NewGuid().ToString("N"));
            try
            {
                await File.WriteAllTextAsync(path, "previous");
                var result = await HttpUtils.Instance.DownloadToFileAsync(
                    new Uri(server.BaseUrl),
                    path,
                    1,
                    _logger);

                Assert.False(result.Success);
                Assert.False(File.Exists(path));
            }
            finally
            {
                File.Delete(path);
            }
        }


        [Fact]
        public async Task GetStringAsync_ReturnsNullAfterExhaustingTransientRetries()
        {
            using var server = new TestHttpServer();
            server.Enqueue(500, "boom");
            server.Enqueue(502, "bad gateway");
            server.Enqueue(503, "busy");

            var result = await HttpUtils.Instance.GetStringAsync(new Uri(server.BaseUrl), 5, _logger);

            Assert.Null(result);
            Assert.Equal(3, server.RequestCount);
            Assert.Contains(_logger.ErrorMessages, message => message.Contains("503"));
            Assert.Contains(_logger.DebugMessages, message => message.Contains("failed after"));
        }

        [Fact]
        public async Task GetStringAsync_CancelledBeforeRequestReturnsNull()
        {
            using var server = new TestHttpServer();
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            var result = await HttpUtils.Instance.GetStringAsync(
                new Uri(server.BaseUrl),
                5,
                _logger,
                cancellation.Token);

            Assert.Null(result);
            Assert.Equal(0, server.RequestCount);
        }

        [Fact]
        public async Task GetBytesAsync_PermanentFailureReturnsNull()
        {
            using var server = new TestHttpServer();
            server.Enqueue(404, "missing");

            var result = await HttpUtils.Instance.GetBytesAsync(new Uri(server.BaseUrl), 5, _logger);

            Assert.Null(result);
            Assert.Equal(1, server.RequestCount);
        }

        [Fact]
        public async Task GetAsync_ReturnsPermanentStatusWithoutRetry()
        {
            using var server = new TestHttpServer();
            server.Enqueue(404, "missing");

            using var response = await HttpUtils.Instance.GetAsync(new Uri(server.BaseUrl), 5, _logger);

            Assert.NotNull(response);
            Assert.Equal(HttpStatusCode.NotFound, response!.StatusCode);
            Assert.Equal(1, server.RequestCount);
        }

        [Fact]
        public async Task DownloadToFileAsync_ExhaustsTransientRetriesWithoutWritingAFile()
        {
            using var server = new TestHttpServer();
            server.Enqueue(500, "boom");
            server.Enqueue(502, "bad gateway");
            server.Enqueue(503, "busy");
            string path = Path.Combine(Path.GetTempPath(), "srtimestamp-download-" + Guid.NewGuid().ToString("N"));

            try
            {
                var result = await HttpUtils.Instance.DownloadToFileAsync(
                    new Uri(server.BaseUrl),
                    path,
                    5,
                    _logger);

                Assert.False(result.Success);
                Assert.False(File.Exists(path));
                Assert.Equal(3, server.RequestCount);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public async Task DownloadToFileAsync_CancelledBeforeRequestReturnsFailure()
        {
            using var server = new TestHttpServer();
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            string path = Path.Combine(Path.GetTempPath(), "srtimestamp-download-" + Guid.NewGuid().ToString("N"));

            var result = await HttpUtils.Instance.DownloadToFileAsync(
                new Uri(server.BaseUrl),
                path,
                5,
                _logger,
                cancellation.Token);

            Assert.False(result.Success);
            Assert.False(File.Exists(path));
            Assert.Equal(0, server.RequestCount);
        }

        [Fact]
        public async Task GetAsync_ReturnsTheSuccessfulResponseAfterRetries()
        {
            using var server = new TestHttpServer();
            server.Enqueue(502, "");
            server.Enqueue(200, "ok");

            using var response = await HttpUtils.Instance.GetAsync(new Uri(server.BaseUrl), 5, _logger);

            Assert.NotNull(response);
            Assert.Equal(HttpStatusCode.OK, response!.StatusCode);
            Assert.Equal(2, server.RequestCount);
        }

    }
}
