using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace ClovePet.Core.Ipc;

/// <summary>
/// Lightweight client for sending Wake and Skill Trigger commands to the resident ClovePet
/// Named Pipe listener.
/// </summary>
public sealed class NamedPipeIpcClient
{
    public static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromMilliseconds(500);

    private readonly string _pipeName;

    public NamedPipeIpcClient(string pipeName = IpcProtocolConstants.DefaultPipeName)
    {
        if (string.IsNullOrWhiteSpace(pipeName))
        {
            throw new ArgumentException("Pipe name must not be empty.", nameof(pipeName));
        }

        _pipeName = pipeName;
    }

    public string PipeName => _pipeName;

    public Task<bool> SendWakeAsync(
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default) =>
        SendAsync(IpcMessage.CreateWake(), timeout, cancellationToken);

    public Task<bool> SendSkillTriggerAsync(
        SkillTriggerPayload payload,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default) =>
        SendAsync(IpcMessage.CreateSkillTrigger(payload), timeout, cancellationToken);

    public async Task<bool> SendAsync(
        IpcMessage message,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        var connectTimeout = timeout ?? DefaultConnectTimeout;
        var timeoutMs = Math.Clamp((int)connectTimeout.TotalMilliseconds, 1, int.MaxValue);

        try
        {
            await using var clientStream = new NamedPipeClientStream(
                serverName: ".",
                pipeName: _pipeName,
                direction: PipeDirection.Out,
                options: PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

            await clientStream.ConnectAsync(timeoutMs, cancellationToken).ConfigureAwait(false);

            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            var json = JsonSerializer.Serialize(message, IpcProtocolConstants.SerializerOptions);
            await using var writer = new StreamWriter(clientStream, utf8NoBom, leaveOpen: true);
            await writer.WriteAsync(json.AsMemory(), cancellationToken).ConfigureAwait(false);
            await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
