using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SRCustomLib;
using Xunit;

namespace SRTimestampLib.Tests
{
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
            Assert.Contains(_logger.DebugMessages, message => message.Contains("retrying"));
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

        private sealed class TestHttpServer : IDisposable
        {
            private readonly HttpListener _listener = new();
            private readonly ConcurrentQueue<(int StatusCode, string Body)> _responses = new();
            private readonly Task _loop;
            private int _requestCount;

            public TestHttpServer()
            {
                BaseUrl = $"http://127.0.0.1:{GetFreePort()}/";
                _listener.Prefixes.Add(BaseUrl);
                _listener.Start();
                _loop = Task.Run(RunAsync);
            }

            public string BaseUrl { get; }

            public int RequestCount => Volatile.Read(ref _requestCount);

            public void Enqueue(int statusCode, string body) => _responses.Enqueue((statusCode, body));

            private async Task RunAsync()
            {
                while (_listener.IsListening)
                {
                    HttpListenerContext context;
                    try
                    {
                        context = await _listener.GetContextAsync();
                    }
                    catch (Exception)
                    {
                        return;
                    }

                    Interlocked.Increment(ref _requestCount);
                    var (statusCode, body) = _responses.TryDequeue(out var queued)
                        ? queued
                        : (200, "ok");
                    var bytes = Encoding.UTF8.GetBytes(body);
                    context.Response.StatusCode = statusCode;
                    context.Response.ContentLength64 = bytes.Length;
                    await context.Response.OutputStream.WriteAsync(bytes);
                    context.Response.Close();
                }
            }

            private static int GetFreePort()
            {
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                listener.Stop();
                return port;
            }

            public void Dispose()
            {
                _listener.Stop();
                _listener.Close();
                try
                {
                    _loop.Wait(TimeSpan.FromSeconds(5));
                }
                catch (AggregateException)
                {
                }
            }
        }
    }
}
