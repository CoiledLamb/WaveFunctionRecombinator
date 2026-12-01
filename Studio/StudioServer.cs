using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WfrQud.Export;

namespace WfrQud.Studio;

/// <summary>
/// Zero-dependency local drag-and-drop Web GUI (`wfr ui`) powered by System.Net.HttpListener.
/// This file is the http side only: binding, the host / origin / token checks, routing and
/// ndjson streaming. What each endpoint does lives in <see cref="StudioApi"/> (Wfr.Core), and the
/// page is Studio/web/ (index.html, studio.css, studio.js, studio-api.js), embedded in the exe.
/// </summary>
public static class StudioServer
{
    /// <summary>
    /// Per-process secret baked into the page and sent back as <c>X-Wfr-Token</c> on every POST.
    /// Another origin can't read the page, so it can't learn the token or forge a request.
    /// </summary>
    private static readonly string SessionToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    /// <summary>One compile at a time: a new one (or stop) cancels the one before it.</summary>
    private static readonly JobSlot CompileJobs = new();

    /// <summary>One size check at a time, kept apart so it never stops a compile's audit.</summary>
    private static readonly JobSlot SizeJobs = new();

    /// <summary>One room slice at a time; a new slice (or <c>/api/slice-stop</c>) cancels the one before it.</summary>
    private static readonly JobSlot SliceJobs = new();

    /// <summary>
    /// A single-flight job slot. <see cref="Begin"/> cancels whatever holds the slot, waits for it to
    /// let go, then takes it, so two heavy jobs never share the cores.
    /// Blocking, so it stays out of Wfr.Core (a browser has no thread to block).
    /// </summary>
    internal sealed class JobSlot
    {
        private readonly object _gate = new();
        private readonly SemaphoreSlim _running = new(1, 1);
        private CancellationTokenSource? _current;

        /// <summary>Throws <see cref="OperationCanceledException"/> if a newer job or a stop cancels this one while it waits.</summary>
        public Lease Begin()
        {
            var cts = new CancellationTokenSource();
            lock (_gate)
            {
                _current?.Cancel();
                _current = cts;
            }
            try
            {
                _running.Wait(cts.Token);
            }
            catch
            {
                Forget(cts);
                cts.Dispose();
                throw;
            }
            return new Lease(this, cts);
        }

        /// <summary>Cancels the job holding (or waiting for) the slot. False when there is none.</summary>
        public bool Stop()
        {
            lock (_gate)
            {
                if (_current is null) return false;
                _current.Cancel();
                return true;
            }
        }

        private void Forget(CancellationTokenSource cts)
        {
            lock (_gate)
                if (ReferenceEquals(_current, cts)) _current = null;
        }

        internal sealed class Lease(JobSlot slot, CancellationTokenSource cts) : IDisposable
        {
            private int _disposed;
            public CancellationToken Token => cts.Token;

            public void Cancel()
            {
                lock (slot._gate)
                    if (_disposed == 0) cts.Cancel();
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
                slot.Forget(cts);
                slot._running.Release();
                lock (slot._gate) cts.Dispose();
            }
        }
    }

    public static void Run(int port = 5050, string? inputsDir = null, string? presetsDir = null, string? assetsDir = null, bool openBrowser = false)
    {
        HttpListener? listener = null;
        string url = $"http://localhost:{port}/";
        for (int p = port; p < port + 10; p++)
        {
            var tryUrl = $"http://localhost:{p}/";
            var l = new HttpListener();
            l.Prefixes.Add(tryUrl);
            try
            {
                l.Start();
                listener = l;
                url = tryUrl;
                break;
            }
            catch (HttpListenerException)
            {
                l.Close();
            }
        }
        if (listener is null)
            throw new InvalidOperationException($"Could not bind to localhost ports {port}..{port + 9}. Try --port <num>.");

        using (listener)
        {
            Console.WriteLine($"============================================================");
            Console.WriteLine($"  WFR Studio running at:  {url}");
            Console.WriteLine($"  CPU Threads: {Environment.ProcessorCount} | Press Ctrl+C to stop");
            Console.WriteLine($"============================================================");

            if (openBrowser)
            {
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
                catch { }
            }

            while (true)
            {
                HttpListenerContext ctx;
                try { ctx = listener.GetContext(); }
                catch { break; }

                Task.Run(() => HandleRequest(ctx, inputsDir, presetsDir, assetsDir));
            }
        }
    }

    /// <summary>Studio/web/ files the page loads, besides index.html.</summary>
    private static readonly Dictionary<string, string> WebFiles = new()
    {
        ["/studio.css"] = "text/css; charset=utf-8",
        ["/studio.js"] = "text/javascript; charset=utf-8",
        ["/studio-api.js"] = "text/javascript; charset=utf-8",
    };

    private static void HandleRequest(HttpListenerContext ctx, string? inputsDir, string? presetsDir, string? assetsDir)
    {
        try
        {
            string path = ctx.Request.Url?.AbsolutePath ?? "/";
            string method = ctx.Request.HttpMethod.ToUpperInvariant();

            // DNS rebinding: a page on evil.example can re-point its own name at 127.0.0.1 and then
            // talk to us as "same origin". Its requests still carry its own Host, so only answer ours.
            if (!IsLocalHost(ctx.Request.Headers["Host"], ctx.Request.LocalEndPoint?.Port ?? 0))
            {
                WriteJson(ctx.Response, 403, new { error = "Host not allowed." });
                return;
            }

            // Browsers attach Origin to every cross-site POST. Without this check any web page the
            // user has open could drive the solver blind.
            if (method != "GET" && !IsLocalOrigin(ctx.Request.Headers["Origin"]))
            {
                WriteJson(ctx.Response, 403, new { error = "Cross-origin requests are not allowed." });
                return;
            }

            if (method == "POST" && path.StartsWith("/api/", StringComparison.Ordinal) && !HasSessionToken(ctx.Request.Headers["X-Wfr-Token"]))
            {
                WriteJson(ctx.Response, 403, new { error = "Studio token missing or stale. Reload the page." });
                return;
            }

            if (method == "GET" && path == "/")
            {
                int defIters = Environment.ProcessorCount >= 16 ? 640 : (Environment.ProcessorCount >= 8 ? 384 : 256);
                string page = Encoding.UTF8.GetString(StudioFiles.WebFile("index.html")!)
                    .Replace("__DEFAULT_ITERS__", defIters.ToString())
                    .Replace("__THREADS__", Environment.ProcessorCount.ToString())
                    .Replace("__WFR_TOKEN__", JsonSerializer.Serialize(SessionToken));
                WriteBytes(ctx.Response, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(page));
                return;
            }

            if (method == "GET" && WebFiles.TryGetValue(path, out var webType))
            {
                // no-cache: after an update the browser must not pair a new page with an old script
                ctx.Response.Headers["Cache-Control"] = "no-cache";
                WriteBytes(ctx.Response, 200, webType, StudioFiles.WebFile(path[1..])!);
                return;
            }

            if (method == "GET" && (path.StartsWith("/assets/", StringComparison.OrdinalIgnoreCase) || path == "/favicon.ico"))
            {
                (string fileName, string contentType) = path.ToLowerInvariant() switch
                {
                    "/assets/logo.png" => ("wfr_studio_logo.png", "image/png"),
                    "/assets/icon.png" => ("wfr_icon.png", "image/png"),
                    "/assets/badge.png" => ("wfr_badge.png", "image/png"),
                    "/assets/favicon.png" => ("wfr_favicon.png", "image/png"),
                    "/assets/medallion.png" => ("wfr_medallion.png", "image/png"),
                    "/assets/fonts/scp-400.ttf" => (Path.Combine("fonts", "SourceCodePro-Regular.ttf"), "font/ttf"),
                    "/assets/fonts/scp-600.ttf" => (Path.Combine("fonts", "SourceCodePro-Semibold.ttf"), "font/ttf"),
                    "/assets/fonts/scp-700.ttf" => (Path.Combine("fonts", "SourceCodePro-Bold.ttf"), "font/ttf"),
                    "/favicon.ico" => ("wfr_studio.ico", "image/x-icon"),
                    _ => ("", "")
                };
                string? assetPath = (assetsDir is not null && fileName.Length > 0) ? Path.Combine(assetsDir, fileName) : null;
                if (assetPath is not null && File.Exists(assetPath))
                {
                    WriteBytes(ctx.Response, 200, contentType, File.ReadAllBytes(assetPath));
                    return;
                }
                WriteBytes(ctx.Response, 404, "text/plain", "Asset not found"u8.ToArray());
                return;
            }

            if (method == "GET" && path == "/api/examples")
            {
                WriteJson(ctx.Response, 200, StudioFiles.BuildBuiltInExamples(inputsDir));
                return;
            }

            if (method == "GET" && path == "/api/snippets")
            {
                WriteJson(ctx.Response, 200, StudioFiles.BuildSnippetPresets(presetsDir));
                return;
            }

            if (method == "POST" && path == "/api/decode-png")
            {
                using var ms = new MemoryStream();
                ctx.Request.InputStream.CopyTo(ms);
                string name = Path.GetFileNameWithoutExtension(ctx.Request.QueryString["name"] ?? "uploaded");
                WriteJson(ctx.Response, 200, StudioApi.DecodePng(ms.ToArray(), name));
                return;
            }

            if (method == "POST" && path == "/api/junctions")
            {
                var req = ReadJson<StudioApi.JunctionCheckRequestDto>(ctx, "Invalid junction check request.");
                WriteJson(ctx.Response, 200, StudioApi.Junctions(req));
                return;
            }

            if (method == "POST" && path == "/api/collapse-trace")
            {
                var req = ReadJson<StudioApi.TraceRequestDto>(ctx, "Invalid collapse-trace request.");
                WriteJson(ctx.Response, 200, StudioApi.CollapseTrace(req));
                return;
            }

            if (method == "POST" && path == "/api/morph-step")
            {
                var req = ReadJson<StudioApi.MorphStepRequestDto>(ctx, "Invalid morph-step request.");
                WriteJson(ctx.Response, 200, StudioApi.MorphStep(req));
                return;
            }

            if (method == "POST" && path == "/api/reroll")
            {
                var req = ReadJson<StudioApi.RerollRequestDto>(ctx, "Invalid reroll request JSON.");
                WriteJson(ctx.Response, 200, StudioApi.Reroll(req));
                return;
            }

            if (method == "POST" && path == "/api/stop")
            {
                WriteJson(ctx.Response, 200, new { stopped = CompileJobs.Stop() });
                return;
            }

            if (method == "POST" && (path == "/api/compile" || path == "/api/compile-stream"))
            {
                var req = ReadJson<StudioApi.CompileRequestDto>(ctx, "Invalid compile request JSON.");

                // Starting a compile stops the previous one and waits for its cores to come back.
                using var job = CompileJobs.Begin();

                if (path == "/api/compile-stream")
                {
                    StartNdjson(ctx.Response);
                    ctx.Response.Headers["X-Accel-Buffering"] = "no";
                    try { StudioApi.CompileStream(req, LineSender(ctx.Response, job), job.Token); }
                    finally { try { ctx.Response.OutputStream.Close(); } catch { } }
                    return;
                }

                WriteJson(ctx.Response, 200, StudioApi.Compile(req, job.Token));
                return;
            }

            if (method == "POST" && path == "/api/export")
            {
                var req = ReadJson<StudioApi.CompileRequestDto>(ctx, "Invalid export request JSON.");
                var bundle = StudioApi.Export(req);
                ctx.Response.Headers["X-Wfr-Patterns"] = bundle.PatternCount.ToString();
                if (bundle.SizeClamped) ctx.Response.Headers["X-Wfr-Size-Clamped"] = $"{EngineExport.MinOutSize}..{EngineExport.MaxOutSize}";
                ctx.Response.Headers["Content-Disposition"] = $"attachment; filename=\"{bundle.BaseName}_export.zip\"";
                WriteBytes(ctx.Response, 200, "application/zip", EngineExport.ToZip(bundle));
                return;
            }

            if (method == "POST" && path == "/api/slice-stop")
            {
                WriteJson(ctx.Response, 200, new { stopped = SliceJobs.Stop() });
                return;
            }
            if (method == "POST" && path == "/api/slice")
            {
                // NDJSON: one "scan" line, then a "room" or "skip" line per shortlisted rectangle, then "done".
                using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                string body = reader.ReadToEnd();
                var req = JsonSerializer.Deserialize<StudioApi.CompileRequestDto>(body, StudioApi.JsonOpts)
                    ?? throw new InvalidDataException("Invalid slice request JSON.");
                var sliceReq = JsonSerializer.Deserialize<StudioApi.SliceRequestDto>(body, StudioApi.JsonOpts) ?? new StudioApi.SliceRequestDto();
                var slice = StudioApi.PrepareSlice(req, sliceReq);

                using var job = SliceJobs.Begin();
                StartNdjson(ctx.Response);
                try { slice.Run(LineSender(ctx.Response, job), job.Token); }
                finally { try { ctx.Response.OutputStream.Close(); } catch { } }
                return;
            }

            if (method == "POST" && path == "/api/size-curve")
            {
                var req = ReadJson<StudioApi.CompileRequestDto>(ctx, "Invalid size-curve request JSON.");
                var sizeCurve = StudioApi.PrepareSizeCurve(req);
                using var job = SizeJobs.Begin();
                WriteJson(ctx.Response, 200, sizeCurve(job.Token));
                return;
            }

            WriteBytes(ctx.Response, 404, "text/plain", "Not Found"u8.ToArray());
        }
        catch (Exception ex)
        {
            int status = ex is OperationCanceledException ? 409
                : ex is InvalidDataException or ArgumentException or JsonException or NotSupportedException ? 400 : 500;
            string msg = ex is OperationCanceledException ? "Cancelled." : ex.Message;
            try { WriteJson(ctx.Response, status, new { error = msg }); } catch { }
        }
    }

    private static T ReadJson<T>(HttpListenerContext ctx, string invalidMessage)
    {
        using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
        return JsonSerializer.Deserialize<T>(reader.ReadToEnd(), StudioApi.JsonOpts)
            ?? throw new InvalidDataException(invalidMessage);
    }

    private static void StartNdjson(HttpListenerResponse resp)
    {
        resp.StatusCode = 200;
        resp.ContentType = "application/x-ndjson; charset=utf-8";
        resp.SendChunked = true;
        resp.Headers["Cache-Control"] = "no-cache";
    }

    /// <summary>
    /// Writes one json line per call. HttpListener has no disconnect event, so a failed write is how we
    /// learn the tab went away: cancel the job then, nobody is left to read the rest.
    /// </summary>
    private static Action<object> LineSender(HttpListenerResponse resp, JobSlot.Lease job)
    {
        bool clientGone = false;
        return payload =>
        {
            if (clientGone) return;
            try
            {
                byte[] line = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload) + "\n");
                resp.OutputStream.Write(line, 0, line.Length);
                resp.OutputStream.Flush();
            }
            catch (Exception ex) when (ex is IOException or HttpListenerException or ObjectDisposedException)
            {
                clientGone = true;
                job.Cancel();
            }
        };
    }

    private static bool IsLocalOrigin(string? origin)
    {
        if (string.IsNullOrEmpty(origin)) return true; // non-browser client (curl, scripts)
        return Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.IsLoopback;
    }

    /// <summary>
    /// True when a Host header names this machine by a loopback name (localhost, 127.0.0.1, [::1])
    /// on the port we listen on. <paramref name="port"/> 0 skips the port check.
    /// </summary>
    internal static bool IsLocalHost(string? host, int port)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        if (!Uri.TryCreate("http://" + host.Trim() + "/", UriKind.Absolute, out var uri)) return false;
        if (uri.UserInfo.Length > 0 || uri.PathAndQuery != "/") return false;
        if (uri.Host is not ("localhost" or "127.0.0.1" or "[::1]")) return false;
        return port == 0 || uri.Port == port;
    }

    internal static bool HasSessionToken(string? token) => IsSessionToken(token, SessionToken);

    internal static bool IsSessionToken(string? token, string expected)
    {
        if (string.IsNullOrEmpty(token)) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(expected));
    }

    private static void WriteJson(HttpListenerResponse resp, int status, object data)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(data));
        WriteBytes(resp, status, "application/json; charset=utf-8", bytes);
    }

    private static void WriteBytes(HttpListenerResponse resp, int status, string contentType, byte[] bytes)
    {
        resp.StatusCode = status;
        resp.ContentType = contentType;
        resp.ContentLength64 = bytes.Length;
        resp.OutputStream.Write(bytes, 0, bytes.Length);
        resp.OutputStream.Close();
    }
}
