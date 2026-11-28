using System.IO.Pipes;
using System.Text;

namespace Isla.Widgets.Claude;

/// <summary>
/// Listens on a local per-user Windows named pipe for single-line JSON hook events
/// sent by <c>Isla.Hook</c>, parses them with bounded memory and read timeouts, and
/// marshals <see cref="EventReceived"/> onto the captured UI <see cref="SynchronizationContext"/>.
/// <para>
/// Idle cost is zero CPU: the accept loop awaits <see cref="NamedPipeServerStream.WaitForConnectionAsync(CancellationToken)"/>
/// with asynchronous overlapped I/O and no polling timers.
/// </para>
/// </summary>
public sealed class ClaudePipeServer : IClaudeEventSource, IDisposable
{
    public const string DefaultPipeName = "isla";

    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ErrorRetryDelay = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan DisposeWaitTimeout = TimeSpan.FromSeconds(2);

    private readonly string pipeName;
    private readonly ErrorLog log;
    private readonly SynchronizationContext? uiContext;
    private readonly object lifecycleLock = new();
    private readonly object readersLock = new();
    private readonly HashSet<Task> activeReaders = [];

    private CancellationTokenSource? cts;
    private Task? acceptTask;
    private int disposed;

    public ClaudePipeServer(string pipeName, ErrorLog log, SynchronizationContext? uiContext = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        ArgumentNullException.ThrowIfNull(log);

        this.pipeName = pipeName;
        this.log = log;
        this.uiContext = uiContext ?? SynchronizationContext.Current;
    }

    public event EventHandler<ClaudeHookEvent>? EventReceived;

    /// <summary>
    /// Begins listening for incoming hook connections. Safe to call more than once;
    /// subsequent calls or calls after <see cref="Dispose"/> are ignored.
    /// </summary>
    public void Start()
    {
        lock (lifecycleLock)
        {
            if (Volatile.Read(ref disposed) != 0 || cts is not null)
            {
                return;
            }

            cts = new CancellationTokenSource();
            CancellationToken token = cts.Token;

            NamedPipeServerStream? initialPipe = null;
            try
            {
                initialPipe = CreatePipeStream();
            }
            catch (Exception ex)
            {
                log.Append(ex);
            }

            acceptTask = Task.Run(() => AcceptLoopAsync(initialPipe, token), CancellationToken.None);
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? localCts;
        Task? localAcceptTask;

        lock (lifecycleLock)
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
            {
                return;
            }

            localCts = cts;
            cts = null;
            localAcceptTask = acceptTask;
            acceptTask = null;
        }

        if (localCts is not null)
        {
            try
            {
                localCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        bool completed = true;
        if (localAcceptTask is not null)
        {
            try
            {
                completed = localAcceptTask.Wait(DisposeWaitTimeout);
            }
            catch (AggregateException)
            {
                // Shutdown cancellation and per-connection errors are handled inside the loop.
            }
        }

        if (completed)
        {
            localCts?.Dispose();
        }
    }

    private NamedPipeServerStream CreatePipeStream() =>
        new(
            pipeName,
            PipeDirection.In,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private async Task AcceptLoopAsync(NamedPipeServerStream? pipe, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    pipe ??= CreatePipeStream();
                    await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);

                    NamedPipeServerStream connectedPipe = pipe;
                    pipe = null;

                    // Open the next listening instance before starting the reader so concurrent
                    // hook bursts always find a listening pipe handle ready in the kernel.
                    if (!ct.IsCancellationRequested)
                    {
                        try
                        {
                            pipe = CreatePipeStream();
                        }
                        catch
                        {
                            TrackReader(connectedPipe, ct);
                            throw;
                        }
                    }

                    TrackReader(connectedPipe, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (pipe is not null)
                    {
                        await DisposeStreamQuietlyAsync(pipe).ConfigureAwait(false);
                        pipe = null;
                    }

                    if (ct.IsCancellationRequested)
                    {
                        break;
                    }

                    log.Append(ex);

                    try
                    {
                        await Task.Delay(ErrorRetryDelay, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        break;
                    }
                }
            }
        }
        finally
        {
            if (pipe is not null)
            {
                await DisposeStreamQuietlyAsync(pipe).ConfigureAwait(false);
            }

            Task[] remaining;
            lock (readersLock)
            {
                remaining = [.. activeReaders];
            }

            if (remaining.Length > 0)
            {
                try
                {
                    await Task.WhenAll(remaining).ConfigureAwait(false);
                }
                catch
                {
                    // Readers catch and log their own unexpected exceptions.
                }
            }
        }
    }

    private void TrackReader(NamedPipeServerStream connectedPipe, CancellationToken ct)
    {
        Task? readerTask = null;
        lock (readersLock)
        {
            readerTask = ReadWithCleanupAsync();
            if (!readerTask.IsCompleted)
            {
                activeReaders.Add(readerTask);
            }
        }

        async Task ReadWithCleanupAsync()
        {
            try
            {
                await ReadConnectionSafeAsync(connectedPipe, ct).ConfigureAwait(false);
            }
            finally
            {
                lock (readersLock)
                {
                    if (readerTask is not null)
                    {
                        activeReaders.Remove(readerTask);
                    }
                }
            }
        }
    }

    private async Task ReadConnectionSafeAsync(NamedPipeServerStream pipe, CancellationToken serverToken)
    {
        await using (pipe.ConfigureAwait(false))
        {
            CancellationTokenSource? readCts = null;
            try
            {
                readCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
                readCts.CancelAfter(ReadTimeout);
                CancellationToken ct = readCts.Token;

                byte[] chunk = new byte[4096];
                using var lineBuffer = new MemoryStream(512);

                while (true)
                {
                    int bytesRead = await pipe.ReadAsync(chunk, ct).ConfigureAwait(false);
                    if (bytesRead == 0)
                    {
                        if (lineBuffer.Length > 0)
                        {
                            ProcessLineBuffer(lineBuffer);
                        }

                        break;
                    }

                    int offset = 0;
                    while (offset < bytesRead)
                    {
                        int newlineIndex = Array.IndexOf(chunk, (byte)'\n', offset, bytesRead - offset);
                        if (newlineIndex < 0)
                        {
                            int segmentLength = bytesRead - offset;
                            if (lineBuffer.Length + segmentLength > ClaudeEventParser.MaxLineBytes + 1)
                            {
                                return;
                            }

                            lineBuffer.Write(chunk, offset, segmentLength);
                            break;
                        }

                        int partLength = newlineIndex - offset;
                        if (lineBuffer.Length + partLength > ClaudeEventParser.MaxLineBytes + 1)
                        {
                            return;
                        }

                        if (partLength > 0)
                        {
                            lineBuffer.Write(chunk, offset, partLength);
                        }

                        ProcessLineBuffer(lineBuffer);
                        lineBuffer.SetLength(0);
                        readCts.CancelAfter(ReadTimeout);
                        offset = newlineIndex + 1;
                    }
                }
            }
            catch (ObjectDisposedException) when (serverToken.IsCancellationRequested)
            {
                // Server is shutting down.
            }
            catch (OperationCanceledException)
            {
                // Either server shutdown or 1 s read timeout on a stalled client.
            }
            catch (IOException)
            {
                // Client disconnected or closed the pipe early.
            }
            catch (Exception ex)
            {
                log.Append(ex);
            }
            finally
            {
                readCts?.Dispose();
            }
        }
    }

    private void ProcessLineBuffer(MemoryStream lineBuffer)
    {
        int length = (int)lineBuffer.Length;
        if (length == 0)
        {
            return;
        }

        byte[] raw = lineBuffer.GetBuffer();
        if (raw[length - 1] == (byte)'\r')
        {
            length--;
        }

        if (length == 0 || length > ClaudeEventParser.MaxLineBytes)
        {
            return;
        }

        string line = Encoding.UTF8.GetString(raw, 0, length);
        if (ClaudeEventParser.TryParse(line, out ClaudeHookEvent? evt))
        {
            DispatchEvent(evt);
        }
    }

    private void DispatchEvent(ClaudeHookEvent evt)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        if (uiContext is null)
        {
            RaiseEvent(evt);
            return;
        }

        uiContext.Post(_ => RaiseEvent(evt), null);
    }

    private void RaiseEvent(ClaudeHookEvent evt)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        try
        {
            EventReceived?.Invoke(this, evt);
        }
        catch (Exception ex)
        {
            log.Append(ex);
        }
    }

    private static async ValueTask DisposeStreamQuietlyAsync(NamedPipeServerStream pipe)
    {
        try
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // Ignore errors while tearing down a broken or aborted server pipe.
        }
    }
}
