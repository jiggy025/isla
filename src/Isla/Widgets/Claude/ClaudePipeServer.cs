using System.IO.Pipes;
using System.Text;
using Isla.Interop;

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
    // After a reply, give the hook this long to read it and hang up before we drop the pipe.
    private static readonly TimeSpan ReplyGrace = TimeSpan.FromSeconds(2);
    private const int ReplyBufferBytes = 1024;
    private const int MaxRequestIdChars = 128;
    private static readonly TimeSpan DisposeWaitTimeout = TimeSpan.FromSeconds(2);

    private readonly string pipeName;
    private readonly ErrorLog log;
    private readonly SynchronizationContext? uiContext;
    private readonly Func<NamedPipeServerStream, bool> isTrustedClient;
    private readonly object lifecycleLock = new();
    private readonly object readersLock = new();
    private readonly HashSet<Task> activeReaders = [];

    private CancellationTokenSource? cts;
    private Task? acceptTask;
    private int disposed;

    public ClaudePipeServer(string pipeName, ErrorLog log, SynchronizationContext? uiContext = null,
        Func<NamedPipeServerStream, bool>? isTrustedClient = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        ArgumentNullException.ThrowIfNull(log);

        this.pipeName = pipeName;
        this.log = log;
        this.uiContext = uiContext ?? SynchronizationContext.Current;
        this.isTrustedClient = isTrustedClient ?? IsInstalledHook;
    }

    public event EventHandler<ClaudeHookEvent>? EventReceived;

    public event EventHandler<PendingPermission>? PermissionRequested;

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
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
            inBufferSize: 0,
            // A real outbound buffer lets the one-line reply complete without waiting for the hook to read it.
            outBufferSize: ReplyBufferBytes);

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
                            ProcessLineBuffer(lineBuffer, pipe);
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

                        PendingPermission? pending = ProcessLineBuffer(lineBuffer, pipe);
                        lineBuffer.SetLength(0);
                        if (pending is not null)
                        {
                            await HoldOpenAsync(pipe, pending, serverToken).ConfigureAwait(false);
                            return;
                        }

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

    /// <summary>
    /// Keeps a permission-request connection open (no read timeout) until the reply is written,
    /// the hook disconnects, or the server shuts down, then raises <c>Closed</c> exactly once.
    /// </summary>
    private async Task HoldOpenAsync(NamedPipeServerStream pipe, PendingPermission pending, CancellationToken serverToken)
    {
        using var holdCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
        try
        {
            byte[] chunk = new byte[256];
            Task<int> read = pipe.ReadAsync(chunk, holdCts.Token).AsTask();

            // Whichever comes first: the hook hangs up (read returns 0 / throws) or we reply.
            if (await Task.WhenAny(read, pending.Replied).ConfigureAwait(false) != read)
            {
                holdCts.CancelAfter(ReplyGrace);
            }

            await read.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // Shutdown, grace period over, or hook already gone.
        }
        catch (Exception ex)
        {
            log.Append(ex);
        }
        finally
        {
            pending.RaiseClosed();
        }
    }

    /// <summary>Parses one line and dispatches it; returns the pending request if the connection must stay open.</summary>
    private PendingPermission? ProcessLineBuffer(MemoryStream lineBuffer, NamedPipeServerStream pipe)
    {
        int length = (int)lineBuffer.Length;
        if (length == 0)
        {
            return null;
        }

        byte[] raw = lineBuffer.GetBuffer();
        if (raw[length - 1] == (byte)'\r')
        {
            length--;
        }

        if (length == 0 || length > ClaudeEventParser.MaxLineBytes)
        {
            return null;
        }

        string line = Encoding.UTF8.GetString(raw, 0, length);
        if (!ClaudeEventParser.TryParse(line, out ClaudeHookEvent? evt))
        {
            return null;
        }

        // The plain event always fires so session state ("needs you") keeps working.
        DispatchEvent(evt);

        if (evt.RequestId is null
            || evt.RequestId.Length > MaxRequestIdChars
            || evt.Agent != "claude"
            || Volatile.Read(ref disposed) != 0
            || !IsTrusted(pipe))
        {
            return null;
        }

        var pending = new PendingPermission(evt, pipe, uiContext);
        DispatchPermission(pending);
        return pending;
    }

    private bool IsTrusted(NamedPipeServerStream pipe)
    {
        try
        {
            return isTrustedClient(pipe);
        }
        catch (Exception ex)
        {
            log.Append(ex);
            return false;
        }
    }

    /// <summary>
    /// True only when the client process is <c>Isla.Hook.exe</c> from Isla's own folder. Uses
    /// <c>QueryFullProcessImageName</c> with a limited-rights handle because
    /// <c>Process.MainModule</c> fails across elevation boundaries.
    /// </summary>
    private static bool IsInstalledHook(NamedPipeServerStream pipe)
    {
        if (!NativeMethods.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid))
        {
            return false;
        }

        IntPtr process = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            var buffer = new StringBuilder(1024);
            uint size = (uint)buffer.Capacity;
            if (!NativeMethods.QueryFullProcessImageName(process, 0, buffer, ref size))
            {
                return false;
            }

            string expected = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Isla.Hook.exe"));
            return string.Equals(Path.GetFullPath(buffer.ToString()), expected, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            NativeMethods.CloseHandle(process);
        }
    }

    private void DispatchPermission(PendingPermission pending)
    {
        if (uiContext is null)
        {
            RaisePermission(pending);
            return;
        }

        uiContext.Post(_ => RaisePermission(pending), null);
    }

    private void RaisePermission(PendingPermission pending)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            pending.RaiseClosed();
            return;
        }

        try
        {
            PermissionRequested?.Invoke(this, pending);
        }
        catch (Exception ex)
        {
            log.Append(ex);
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
