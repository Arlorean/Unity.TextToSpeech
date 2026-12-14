using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine.Networking;

namespace TextToSpeech.Editor
{
    public sealed class HttpResponse
    {
        public long Status;
        public byte[] Data;
        public string NetworkError;     // set when no HTTP response was received
        public long ElapsedMs;

        public bool IsSuccess => NetworkError == null && Status >= 200 && Status < 300;
        public string Text => Data == null ? "" : Encoding.UTF8.GetString(Data);

        /// <summary>The service's own error message if the body has one, else the status line.</summary>
        public string ErrorMessage
        {
            get
            {
                if (NetworkError != null) return NetworkError;
                try
                {
                    var root = Json.Parse(Text);
                    if (Json.Get(root, "error", "message") is string m) return $"HTTP {Status}: {m}";
                    if (Json.Get(root, "error") is string e) return $"HTTP {Status}: {e}";
                    if (Json.Get(root, "message") is string m2) return $"HTTP {Status}: {m2}";
                }
                catch (FormatException) { }
                var text = Text.Trim();
                if (text.Length > 300) text = text.Substring(0, 300) + "…";
                return text.Length > 0 ? $"HTTP {Status}: {text}" : $"HTTP {Status}";
            }
        }
    }

    public static class HttpUtil
    {
        public static async Task<HttpResponse> SendAsync(string method, string url, byte[] body, string contentType,
            IDictionary<string, string> headers, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var started = DateTime.UtcNow;
            using var request = new UnityWebRequest(url, method) { downloadHandler = new DownloadHandlerBuffer() };
            if (body != null)
            {
                request.uploadHandler = new UploadHandlerRaw(body);
                request.SetRequestHeader("Content-Type", contentType);
            }
            if (headers != null)
                foreach (var kv in headers) request.SetRequestHeader(kv.Key, kv.Value);

            // UnityWebRequestAsyncOperation has no awaiter of its own here, so bridge through a TCS.
            var done = new TaskCompletionSource<bool>();
            request.SendWebRequest().completed += _ => done.TrySetResult(true);
            using (ct.Register(() => { done.TrySetCanceled(); request.Abort(); }, useSynchronizationContext: true))
                await done.Task;

            return new HttpResponse
            {
                Status = request.responseCode,
                Data = request.downloadHandler.data,
                NetworkError = request.result is UnityWebRequest.Result.ConnectionError or UnityWebRequest.Result.DataProcessingError
                    ? $"Network error: {request.error}"
                    : null,
                ElapsedMs = (long)(DateTime.UtcNow - started).TotalMilliseconds,
            };
        }

        public static Task<HttpResponse> PostAsync(TtsRequest request, IDictionary<string, string> extraHeaders, CancellationToken ct)
        {
            var headers = new Dictionary<string, string>(request.Headers);
            foreach (var kv in extraHeaders) headers[kv.Key] = kv.Value;
            return SendAsync("POST", request.Url, Encoding.UTF8.GetBytes(request.Body), request.ContentType, headers, ct);
        }
    }
}
