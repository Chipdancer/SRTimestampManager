using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SynthRiderzManager.Core;

namespace SynthRiderzManager.Tests
{
    internal sealed class TestHttpServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly ConcurrentQueue<(int StatusCode, byte[] Body, long? ContentLength, string? ContentDisposition)> _responses = new();
        private readonly ConcurrentQueue<string> _requestUrls = new();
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

        public IReadOnlyCollection<string> RequestUrls => _requestUrls.ToArray();

        public void Enqueue(int statusCode, string body) =>
            Enqueue(statusCode, Encoding.UTF8.GetBytes(body));

        public void Enqueue(int statusCode, byte[] body) =>
            _responses.Enqueue((statusCode, body, null, null));

        public void EnqueueContentLength(int statusCode, long contentLength) =>
            _responses.Enqueue((statusCode, new byte[] { 0 }, contentLength, null));

        public void Enqueue(int statusCode, string body, long contentLength) =>
            _responses.Enqueue((statusCode, Encoding.UTF8.GetBytes(body), contentLength, null));

        public void EnqueueWithFileName(int statusCode, string body, string fileName) =>
            _responses.Enqueue((
                statusCode,
                Encoding.UTF8.GetBytes(body),
                null,
                $"attachment;filename=\"{fileName}\""));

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
                _requestUrls.Enqueue(context.Request.Url?.ToString() ?? string.Empty);
                var (statusCode, body, contentLength, contentDisposition) =
                    _responses.TryDequeue(out var queued)
                        ? queued
                        : (200, Encoding.UTF8.GetBytes("ok"), (long?)null, (string?)null);
                context.Response.StatusCode = statusCode;
                if (contentDisposition != null)
                {
                    context.Response.AddHeader("Content-Disposition", contentDisposition);
                }
                context.Response.ContentLength64 = contentLength ?? body.Length;
                await context.Response.OutputStream.WriteAsync(body);
                await context.Response.OutputStream.FlushAsync();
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
