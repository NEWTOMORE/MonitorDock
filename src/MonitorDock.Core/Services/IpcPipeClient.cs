using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using MonitorDock.Core.Models;

namespace MonitorDock.Core.Services;

/// <summary>
/// Named Pipe IPC client used by single-instance activation and the mdock CLI tool.
/// </summary>
public static class IpcPipeClient
{
    public const string PipeName = "MonitorDock.IPC";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public static async Task<IpcCommandResponse?> TrySendAsync(
        IpcCommandRequest request,
        int connectTimeoutMs = 350,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(connectTimeoutMs, cancellationToken).ConfigureAwait(false);

            string payload = JsonSerializer.Serialize(request, JsonOptions);
            using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            await writer.WriteLineAsync(payload).ConfigureAwait(false);

            using var reader = new StreamReader(client, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            string? line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(line))
            {
                return null;
            }

            return JsonSerializer.Deserialize<IpcCommandResponse>(line, JsonOptions);
        }
        catch
        {
            return null;
        }
    }
}
