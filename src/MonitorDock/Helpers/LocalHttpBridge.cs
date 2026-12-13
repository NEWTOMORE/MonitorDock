using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using MonitorDock.Core.Models;
using MonitorDock.Core.Services;

namespace MonitorDock.Helpers;

/// <summary>
/// Opt-in localhost-only HTTP bridge (http://127.0.0.1:47821/) for integrations like Stream Deck, AutoHotkey, or Home Assistant.
/// </summary>
public sealed class LocalHttpBridge : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly CommandDispatcher _dispatcher;
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public bool IsRunning => _listener?.IsListening == true;
    public int Port { get; private set; } = 47821;

    public LocalHttpBridge(CommandDispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public (bool Success, string Message) Start(int port)
    {
        Stop();
        Port = port > 0 ? port : 47821;

        try
        {
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
            listener.Start();

            _listener = listener;
            _cts = new CancellationTokenSource();
            _loopTask = Task.Run(() => ListenLoopAsync(listener, _cts.Token));
            return (true, $"Local HTTP API listening on http://127.0.0.1:{Port}/");
        }
        catch (Exception ex)
        {
            Stop();
            return (false, $"Could not start local HTTP API on port {Port}: {ex.Message}");
        }
    }

    public void Stop()
    {
        try
        {
            _cts?.Cancel();
            _listener?.Stop();
            _listener?.Close();
        }
        catch
        {
            // Ignore shutdown errors.
        }
        finally
        {
            _listener = null;
            _cts?.Dispose();
            _cts = null;
            _loopTask = null;
        }
    }

    private async Task ListenLoopAsync(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch
            {
                break;
            }

            _ = Task.Run(() => HandleContextAsync(ctx, ct), ct);
        }
    }

    private async Task HandleContextAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        try
        {
            string path = (ctx.Request.Url?.AbsolutePath ?? "/").TrimEnd('/').ToLowerInvariant();
            if (string.IsNullOrEmpty(path)) path = "/";

            ctx.Response.Headers["Access-Control-Allow-Origin"] = "http://127.0.0.1";
            ctx.Response.Headers["Access-Control-Allow-Headers"] = "Content-Type";

            if (ctx.Request.HttpMethod.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.StatusCode = 204;
                ctx.Response.Close();
                return;
            }

            if (path == "/" && ctx.Request.HttpMethod.Equals("GET", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(ctx.Response, 200, new
                {
                    name = "MonitorDock Local Integration Bridge",
                    endpoints = new[]
                    {
                        "GET /api/status",
                        "GET /api/rgb-check",
                        "POST /api/command  {\"action\":\"brightness\",\"value\":75}"
                    }
                }).ConfigureAwait(false);
                return;
            }

            if (path == "/api/status" && ctx.Request.HttpMethod.Equals("GET", StringComparison.OrdinalIgnoreCase))
            {
                var res = await _dispatcher.ExecuteAsync(new IpcCommandRequest { Action = "status" }, ct).ConfigureAwait(false);
                await WriteJsonAsync(ctx.Response, 200, res).ConfigureAwait(false);
                return;
            }

            if (path == "/api/rgb-check" && ctx.Request.HttpMethod.Equals("GET", StringComparison.OrdinalIgnoreCase))
            {
                var res = await _dispatcher.ExecuteAsync(new IpcCommandRequest { Action = "rgb-check" }, ct).ConfigureAwait(false);
                await WriteJsonAsync(ctx.Response, 200, res).ConfigureAwait(false);
                return;
            }

            if (path == "/api/command" && ctx.Request.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                string body = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                var req = JsonSerializer.Deserialize<IpcCommandRequest>(body, JsonOptions);
                if (req is null)
                {
                    await WriteJsonAsync(ctx.Response, 400, new { success = false, message = "Invalid JSON command payload." }).ConfigureAwait(false);
                    return;
                }

                var res = await _dispatcher.ExecuteAsync(req, ct).ConfigureAwait(false);
                await WriteJsonAsync(ctx.Response, res.Success ? 200 : 400, res).ConfigureAwait(false);
                return;
            }

            await WriteJsonAsync(ctx.Response, 404, new { success = false, message = $"Endpoint '{path}' not found." }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try
            {
                await WriteJsonAsync(ctx.Response, 500, new { success = false, message = ex.Message }).ConfigureAwait(false);
            }
            catch
            {
                // Ignore broken client connection.
            }
        }
    }

    private static async Task WriteJsonAsync(HttpListenerResponse response, int statusCode, object payload)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOptions));
        response.StatusCode = statusCode;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        response.Close();
    }

    public void Dispose() => Stop();
}
