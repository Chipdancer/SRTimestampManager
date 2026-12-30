using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SynthRiderzManager.Core;

#if UNITY_2021_3_OR_NEWER
using UnityEngine.Networking;
#endif

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Content
{
    public class HttpUtils
    {
        public static HttpUtils Instance { get; } = new();

        private const int MaxAttempts = 3;
        private const long MaxDownloadBytes = 2L * 1024 * 1024 * 1024;
        private static readonly TimeSpan InitialRetryDelay = TimeSpan.FromMilliseconds(500);

        private readonly HttpClient _httpClient = new()
        {
            // Each request has its own linked cancellation token with the caller's timeout.
            Timeout = System.Threading.Timeout.InfiniteTimeSpan
        };

        /// <summary>
        /// Status codes worth another attempt: the request timed out, was rate limited,
        /// or the server failed. Other 4xx responses are permanent and are not retried.
        /// </summary>
        private static bool IsTransient(HttpStatusCode statusCode) =>
            statusCode == HttpStatusCode.RequestTimeout ||
            statusCode == HttpStatusCode.TooManyRequests ||
            (int)statusCode >= 500;

        private sealed class RetryNotice
        {
            private readonly ILogHandler _logger;
            private readonly Uri _requestUri;
            private ProgressReporter? _progress;
            private int _attempt;

            public RetryNotice(ILogHandler logger, Uri requestUri)
            {
                _logger = logger;
                _requestUri = requestUri;
            }

            public void Warning(string reason, int attempt)
            {
                _attempt = attempt;
                _progress ??= new ProgressReporter(
                    _logger,
                    liveProgress: !Console.IsOutputRedirected,
                    infoWhenNotLive: true);
                if (attempt == 1)
                {
                    _progress.Start($"Requesting {_requestUri}...");
                }

                string message =
                    $"Request to {_requestUri} {reason}; retrying ({attempt}/{MaxAttempts})...";
                if (_progress.IsLive)
                {
                    _progress.Detail(message);
                }
                else if (_logger is IWarningLogHandler warnings)
                {
                    warnings.WarningLog(message);
                }
                else
                {
                    _progress.Status(message);
                }
            }

            public void Success()
            {
                if (_attempt == 0)
                {
                    return;
                }

                _progress?.Complete(
                    $"Request to {_requestUri} succeeded after retry ({_attempt}/{MaxAttempts})",
                    includeElapsed: true);
                Reset();
            }

            public void Failure(string reason)
            {
                if (_attempt == 0)
                {
                    return;
                }

                _progress?.Complete(
                    $"Request to {_requestUri} failed after {_attempt} attempt(s): {reason}",
                    includeElapsed: true);
                Reset();
            }

            public void Cancel()
            {
                _progress?.SuppressCompletion();
                Reset();
            }

            private void Reset()
            {
                _progress?.Dispose();
                _progress = null;
                _attempt = 0;
            }
        }

        private static async Task<bool> DelayBeforeRetryAsync(int attempt, CancellationToken cancellationToken)
        {
            var delay = TimeSpan.FromMilliseconds(
                InitialRetryDelay.TotalMilliseconds * Math.Pow(2, attempt - 1));
            try
            {
                await Task.Delay(delay, cancellationToken);
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        /// <summary>
        /// GETs a URI and reads its content, retrying transient failures up to
        /// <see cref="MaxAttempts"/> times with an increasing delay.
        /// </summary>
        private async Task<T?> GetContentWithRetryAsync<T>(
            Uri requestUri,
            int timeoutSec,
            ILogHandler logger,
            CancellationToken cancellationToken,
            Func<HttpResponseMessage, CancellationToken, Task<T>> readContent)
            where T : class
        {
            var retry = new RetryNotice(logger, requestUri);
            for (int attempt = 1; attempt <= MaxAttempts; attempt++)
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
                    using var response = await _httpClient.SendAsync(request, timeoutCts.Token);
                    if (!response.IsSuccessStatusCode)
                    {
                        if (IsTransient(response.StatusCode) && attempt < MaxAttempts)
                        {
                            retry.Warning($"returned {(int)response.StatusCode}", attempt);
                            if (!await DelayBeforeRetryAsync(attempt, cancellationToken))
                            {
                                return null;
                            }
                            continue;
                        }
                        retry.Failure($"returned {(int)response.StatusCode}");
                        logger.ErrorLog($"Error getting request: {(int)response.StatusCode} {response.ReasonPhrase}");
                        return null;
                    }
                    T? result = await readContent(response, timeoutCts.Token);
                    retry.Success();
                    return result;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    retry.Cancel();
                    return null;
                }
                catch (OperationCanceledException)
                {
                    if (attempt == MaxAttempts)
                    {
                        retry.Failure("timed out");
                        logger.ErrorLog($"Timed out getting {requestUri} after {MaxAttempts} attempts");
                        return null;
                    }
                    retry.Warning("timed out", attempt);
                    if (!await DelayBeforeRetryAsync(attempt, cancellationToken))
                    {
                        return null;
                    }
                }
                catch (HttpRequestException e)
                {
                    if (attempt == MaxAttempts)
                    {
                        retry.Failure(e.Message);
                        logger.ErrorLog("Error getting request: " + e.Message);
                        return null;
                    }
                    retry.Warning($"failed ({e.Message})", attempt);
                    if (!await DelayBeforeRetryAsync(attempt, cancellationToken))
                    {
                        return null;
                    }
                }
                catch (Exception e)
                {
                    if (attempt == MaxAttempts)
                    {
                        retry.Failure(e.Message);
                        logger.ErrorLog($"Failed to get web page: {e.Message}");
                        return null;
                    }
                    retry.Warning($"failed ({e.Message})", attempt);
                    if (!await DelayBeforeRetryAsync(attempt, cancellationToken))
                    {
                        return null;
                    }
                }
            }
            return null;
        }

        /// <summary>
        /// GETs a URI and returns the response for the caller to read and dispose,
        /// retrying transient failures up to <see cref="MaxAttempts"/> times.
        /// </summary>
        private async Task<HttpResponseMessage?> SendGetWithRetryAsync(
            Uri requestUri,
            int timeoutSec,
            ILogHandler logger,
            CancellationToken cancellationToken,
            HttpCompletionOption completionOption)
        {
            var retry = new RetryNotice(logger, requestUri);
            for (int attempt = 1; attempt <= MaxAttempts; attempt++)
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
                    var response = await _httpClient.SendAsync(request, completionOption, timeoutCts.Token);
                    if (IsTransient(response.StatusCode) && attempt < MaxAttempts)
                    {
                        retry.Warning($"returned {(int)response.StatusCode}", attempt);
                        response.Dispose();
                        if (!await DelayBeforeRetryAsync(attempt, cancellationToken))
                        {
                            return null;
                        }
                        continue;
                    }
                    if (response.IsSuccessStatusCode)
                    {
                        retry.Success();
                    }
                    else
                    {
                        retry.Failure($"returned {(int)response.StatusCode}");
                    }
                    return response;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    retry.Cancel();
                    return null;
                }
                catch (OperationCanceledException)
                {
                    if (attempt == MaxAttempts)
                    {
                        retry.Failure("timed out");
                        logger.ErrorLog($"Timed out getting {requestUri} after {MaxAttempts} attempts");
                        return null;
                    }
                    retry.Warning("timed out", attempt);
                    if (!await DelayBeforeRetryAsync(attempt, cancellationToken))
                    {
                        return null;
                    }
                }
                catch (HttpRequestException e)
                {
                    if (attempt == MaxAttempts)
                    {
                        retry.Failure(e.Message);
                        logger.ErrorLog("Error getting request: " + e.Message);
                        return null;
                    }
                    retry.Warning($"failed ({e.Message})", attempt);
                    if (!await DelayBeforeRetryAsync(attempt, cancellationToken))
                    {
                        return null;
                    }
                }
                catch (Exception e)
                {
                    if (attempt == MaxAttempts)
                    {
                        retry.Failure(e.Message);
                        logger.ErrorLog($"Failed to get web page: {e.Message}");
                        return null;
                    }
                    retry.Warning($"failed ({e.Message})", attempt);
                    if (!await DelayBeforeRetryAsync(attempt, cancellationToken))
                    {
                        return null;
                    }
                }
            }
            return null;
        }

#if UNITY_2021_3_OR_NEWER
        /// <summary>
        /// UnityWebRequest equivalent of <see cref="GetContentWithRetryAsync{T}"/>.
        /// </summary>
        private static async Task<T?> GetUnityContentWithRetryAsync<T>(
            Uri requestUri,
            int timeoutSec,
            ILogHandler logger,
            Func<UnityWebRequest, T> readContent)
            where T : class
        {
            var retry = new RetryNotice(logger, requestUri);
            for (int attempt = 1; attempt <= MaxAttempts; attempt++)
            {
                try
                {
                    using var getRequest = UnityWebRequest.Get(requestUri);
                    getRequest.timeout = timeoutSec;
                    var asyncOp = getRequest.SendWebRequest();
                    var timeoutTime = DateTime.Now.AddSeconds(timeoutSec);
                    while (!asyncOp.isDone)
                    {
                        if (DateTime.Now > timeoutTime)
                        {
                            break;
                        }
                        await Task.Delay(10);
                    }
                    if (!asyncOp.isDone || !string.IsNullOrEmpty(getRequest.error))
                    {
                        if (attempt < MaxAttempts)
                        {
                            retry.Warning("failed", attempt);
                            if (!await DelayBeforeRetryAsync(attempt, CancellationToken.None))
                            {
                                return null;
                            }
                            continue;
                        }
                        retry.Failure(getRequest.error ?? "timed out");
                        logger.ErrorLog("Error getting request: " + (getRequest.error ?? "timed out"));
                        return null;
                    }
                    T? result = readContent(getRequest);
                    retry.Success();
                    return result;
                }
                catch (Exception e)
                {
                    if (attempt == MaxAttempts)
                    {
                        retry.Failure(e.Message);
                        logger.ErrorLog($"Failed to get web page: {e.Message}");
                        return null;
                    }
                    retry.Warning($"failed ({e.Message})", attempt);
                    if (!await DelayBeforeRetryAsync(attempt, CancellationToken.None))
                    {
                        return null;
                    }
                }
            }
            return null;
        }
#endif

        /// <summary>
        /// Does an HTTP GET and returns the endpoint's response as a raw byte array
        /// </summary>
        /// <param name="requestUri"></param>
        /// <param name="timeoutSec"></param>
        /// <param name="logger"></param>
        /// <param name="cancellationToken"></param>
        /// <returns></returns>
        public async Task<byte[]?> GetBytesAsync(Uri requestUri, int timeoutSec, ILogHandler logger, CancellationToken cancellationToken = default)
        {
#if UNITY_2021_3_OR_NEWER
            return await GetUnityContentWithRetryAsync(
                requestUri,
                timeoutSec,
                logger,
                getRequest => getRequest.downloadHandler.data);
#else
            return await GetContentWithRetryAsync(
                requestUri,
                timeoutSec,
                logger,
                cancellationToken,
                (response, token) => response.Content.ReadAsByteArrayAsync(token));
#endif
        }

        public Task<HttpResponseMessage?> GetAsync(Uri requestUri, int timeoutSec, ILogHandler logger, CancellationToken cancellationToken = default) =>
            SendGetWithRetryAsync(
                requestUri,
                timeoutSec,
                logger,
                cancellationToken,
                HttpCompletionOption.ResponseContentRead);

        /// <summary>
        /// Streams a GET response body directly to a file, retrying transient failures.
        /// Returns the HTTP status and the server-provided file name when available.
        /// </summary>
        public async Task<(bool Success, HttpStatusCode? StatusCode, string? FileName)> DownloadToFileAsync(
            Uri requestUri,
            string filePath,
            int timeoutSec,
            ILogHandler logger,
            CancellationToken cancellationToken = default)
        {
            var retry = new RetryNotice(logger, requestUri);
#if UNITY_2021_3_OR_NEWER
            byte[]? bytes = await GetBytesAsync(requestUri, timeoutSec, logger, cancellationToken);
            if (bytes == null || bytes.Length == 0)
            {
                return (false, null, null);
            }

            try
            {
                await File.WriteAllBytesAsync(filePath, bytes, cancellationToken);
                retry.Success();
                return (true, HttpStatusCode.OK, null);
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to write download to {Path.GetFileName(filePath)}: {e.Message}");
                return (false, null, null);
            }
#else
            bool destinationOpened = false;
            for (int attempt = 1; attempt <= MaxAttempts; attempt++)
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
                    using var response = await _httpClient.SendAsync(
                        request,
                        HttpCompletionOption.ResponseHeadersRead,
                        timeoutCts.Token);
                    if (!response.IsSuccessStatusCode)
                    {
                        if (IsTransient(response.StatusCode) && attempt < MaxAttempts)
                        {
                            retry.Warning($"returned {(int)response.StatusCode}", attempt);
                            if (!await DelayBeforeRetryAsync(attempt, cancellationToken))
                            {
                                return (false, response.StatusCode, null);
                            }
                            continue;
                        }

                        retry.Failure($"returned {(int)response.StatusCode}");
                        return (false, response.StatusCode, GetResponseFileName(response));
                    }

                    string? fileName = GetResponseFileName(response);
                    long? contentLength = response.Content.Headers.ContentLength;
                    if (contentLength > MaxDownloadBytes)
                    {
                        retry.Failure("download limit exceeded");
                        logger.ErrorLog(
                            $"Refusing download of {contentLength} bytes; the limit is {MaxDownloadBytes} bytes.");
                        return (false, response.StatusCode, fileName);
                    }

                    using var source = await response.Content.ReadAsStreamAsync(timeoutCts.Token);
                    using var destination = new FileStream(
                        filePath,
                        FileMode.Create,
                        FileAccess.Write,
                        FileShare.None,
                        bufferSize: 81920,
                        FileOptions.Asynchronous);
                    destinationOpened = true;
                    byte[] buffer = new byte[81920];
                    long totalBytes = 0;
                    while (true)
                    {
                        int bytesRead = await source.ReadAsync(buffer.AsMemory(), timeoutCts.Token);
                        if (bytesRead == 0)
                        {
                            break;
                        }

                        totalBytes += bytesRead;
                        if (totalBytes > MaxDownloadBytes)
                        {
                            retry.Failure("download limit exceeded");
                            logger.ErrorLog(
                                $"Refusing download that exceeds {MaxDownloadBytes} bytes.");
                            DeletePartialDownload(filePath, logger);
                            destinationOpened = false;
                            return (false, response.StatusCode, fileName);
                        }

                        await destination.WriteAsync(buffer.AsMemory(0, bytesRead), timeoutCts.Token);
                    }
                    await destination.FlushAsync(timeoutCts.Token);
                    retry.Success();
                    return (true, response.StatusCode, fileName);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    retry.Cancel();
                    if (destinationOpened)
                    {
                        DeletePartialDownload(filePath, logger);
                    }
                    return (false, null, null);
                }
                catch (OperationCanceledException)
                {
                    if (destinationOpened)
                    {
                        DeletePartialDownload(filePath, logger);
                        destinationOpened = false;
                    }
                    if (attempt == MaxAttempts)
                    {
                        retry.Failure("timed out");
                        logger.ErrorLog($"Timed out downloading {requestUri} after {MaxAttempts} attempts");
                        return (false, null, null);
                    }
                    retry.Warning("timed out", attempt);
                    if (!await DelayBeforeRetryAsync(attempt, cancellationToken))
                    {
                        return (false, null, null);
                    }
                }
                catch (HttpRequestException e)
                {
                    if (destinationOpened)
                    {
                        DeletePartialDownload(filePath, logger);
                        destinationOpened = false;
                    }
                    if (attempt == MaxAttempts)
                    {
                        retry.Failure(e.Message);
                        logger.ErrorLog("Error downloading request: " + e.Message);
                        return (false, null, null);
                    }
                    retry.Warning($"failed ({e.Message})", attempt);
                    if (!await DelayBeforeRetryAsync(attempt, cancellationToken))
                    {
                        return (false, null, null);
                    }
                }
                catch (Exception e)
                {
                    if (destinationOpened)
                    {
                        DeletePartialDownload(filePath, logger);
                        destinationOpened = false;
                    }
                    if (attempt == MaxAttempts)
                    {
                        retry.Failure(e.Message);
                        logger.ErrorLog($"Failed to download request: {e.Message}");
                        return (false, null, null);
                    }
                    retry.Warning($"failed ({e.Message})", attempt);
                    if (!await DelayBeforeRetryAsync(attempt, cancellationToken))
                    {
                        return (false, null, null);
                    }
                }
            }
            return (false, null, null);
#endif
        }

        private static void DeletePartialDownload(string filePath, ILogHandler logger)
        {
            try
            {
                if (File.Exists(filePath))
                {
                    File.Delete(filePath);
                }
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to delete partial download {Path.GetFileName(filePath)}: {e.Message}");
            }
        }

        private static string? GetResponseFileName(HttpResponseMessage response)
        {
            string? fileName = response.Content.Headers.ContentDisposition?.FileNameStar
                ?? response.Content.Headers.ContentDisposition?.FileName;
            fileName = fileName?.Trim('"');
            return string.IsNullOrWhiteSpace(fileName) ? null : fileName;
        }

        public Task<HttpResponseMessage?> GetHeadersOnlyAsync(
            Uri requestUri,
            int timeoutSec,
            ILogHandler logger,
            CancellationToken cancellationToken = default) =>
            SendGetWithRetryAsync(
                requestUri,
                timeoutSec,
                logger,
                cancellationToken,
                HttpCompletionOption.ResponseHeadersRead);

        /// <summary>
        /// Does an HTTP GET and returns the endpoint's response as a string
        /// </summary>
        /// <param name="requestUri"></param>
        /// <param name="timeoutSec"></param>
        /// <param name="logger"></param>
        /// <param name="cancellationToken"></param>
        /// <returns></returns>
        public async Task<string?> GetStringAsync(Uri requestUri, int timeoutSec, ILogHandler logger, CancellationToken cancellationToken = default)
        {
#if UNITY_2021_3_OR_NEWER
            return await GetUnityContentWithRetryAsync(
                requestUri,
                timeoutSec,
                logger,
                getRequest => getRequest.downloadHandler.text);
#else
            string? result = await GetContentWithRetryAsync(
                requestUri,
                timeoutSec,
                logger,
                cancellationToken,
                (response, token) => response.Content.ReadAsStringAsync(token));
            if (result == null)
            {
                return null;
            }
            if (result.Length == 0)
            {
                logger.ErrorLog("No result for request!");
                return null;
            }
            return result;
#endif
        }
    }
}
