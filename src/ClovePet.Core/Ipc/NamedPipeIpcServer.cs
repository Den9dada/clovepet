using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace ClovePet.Core.Ipc;

/// <summary>
/// Lightweight local Named Pipe listener hosted by the single resident ClovePet instance.
/// Accepts single-instance wake commands and Phase 2 Skill Trigger payloads.
/// </summary>
public sealed class NamedPipeIpcServer : IAsyncDisposable
{
    private readonly string _pipeName;
    private readonly CancellationTokenSource _shutdownCts = new();
    private Task? _listenLoopTask;
    private bool _started;
    private bool _disposed;

    public NamedPipeIpcServer(string pipeName = IpcProtocolConstants.DefaultPipeName)
    {
        if (string.IsNullOrWhiteSpace(pipeName))
        {
            throw new ArgumentException("Pipe name must not be empty.", nameof(pipeName));
        }

        _pipeName = pipeName;
    }

    public string PipeName => _pipeName;

    public event Action<IpcMessage>? MessageReceived;

    public event Action<Exception>? ListenerError;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
        {
            return;
        }

        _started = true;
        _listenLoopTask = Task.Run(() => ListenLoopAsync(_shutdownCts.Token));
    }

    public async Task StopAsync()
    {
        if (!_started)
        {
            return;
        }

        await _shutdownCts.CancelAsync().ConfigureAwait(false);

        if (_listenLoopTask is not null)
        {
            try
            {
                await _listenLoopTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected on shutdown.
            }
        }

        _started = false;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await StopAsync().ConfigureAwait(false);
        _shutdownCts.Dispose();
    }

    private async Task ListenLoopAsync(CancellationToken cancellationToken)
    {
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await using var serverStream = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.In,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await serverStream.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);

                using var reader = new StreamReader(serverStream, utf8NoBom, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                var payloadJson = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

                if (string.IsNullOrWhiteSpace(payloadJson))
                {
                    continue;
                }

                var message = JsonSerializer.Deserialize<IpcMessage>(payloadJson, IpcProtocolConstants.SerializerOptions);
                if (message is not null)
                {
                    MessageReceived?.Invoke(message);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                ListenerError?.Invoke(ex);
            }
        }
    }
}
