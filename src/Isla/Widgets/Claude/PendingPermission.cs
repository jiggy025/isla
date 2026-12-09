using System.Text;
using System.Text.Json;

namespace Isla.Widgets.Claude;

/// <summary>
/// One Claude permission request whose hook process is still waiting on the pipe for an
/// answer. The pipe server keeps the connection open; <see cref="TrySend"/> writes the single
/// reply line and <see cref="Closed"/> tells the UI the request is over (answered in the
/// terminal, hook gone, or Isla shutting down).
/// </summary>
public sealed class PendingPermission
{
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(2);

    private readonly Stream pipe;
    private readonly SynchronizationContext? uiContext;
    private readonly object sendLock = new();
    private readonly TaskCompletionSource replied = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool sent;
    private int closed;

    internal PendingPermission(ClaudeHookEvent evt, Stream pipe, SynchronizationContext? uiContext)
    {
        RequestId = evt.RequestId ?? "";
        SessionId = evt.SessionId;
        ToolName = evt.ToolName ?? "";
        Summary = evt.Summary ?? "";
        SummaryComplete = evt.SummaryComplete;
        Cwd = evt.Cwd;
        this.pipe = pipe;
        this.uiContext = uiContext;
    }

    public string RequestId { get; }
    public string SessionId { get; }
    public string ToolName { get; }
    public string Summary { get; }

    /// <summary>False when the hook had to truncate the summary, so the user should not trust it as the whole command.</summary>
    public bool SummaryComplete { get; }
    public string Cwd { get; }

    /// <summary>Raised once, on the UI context, when this request is no longer waiting for an answer.</summary>
    public event EventHandler? Closed;

    /// <summary>Completes when a reply was written, so the pipe reader can wind the connection down.</summary>
    internal Task Replied => replied.Task;

    /// <summary>
    /// Writes <c>{"request_id":...,"decision":...}</c> once. Returns false if a reply was already
    /// sent or the pipe is dead; never throws.
    /// </summary>
    public bool TrySend(string decision)
    {
        lock (sendLock)
        {
            if (sent || Volatile.Read(ref closed) != 0)
            {
                return false;
            }

            sent = true;
            try
            {
                string json = JsonSerializer.Serialize(
                    new Dictionary<string, string> { ["request_id"] = RequestId, ["decision"] = decision });
                byte[] bytes = Encoding.UTF8.GetBytes(json + "\n");
                // Async write + bounded wait: a stalled hook can never freeze the UI thread.
                if (!pipe.WriteAsync(bytes).AsTask().Wait(WriteTimeout))
                {
                    return false;
                }
            }
            catch (Exception)
            {
                // Hook already gone (broken pipe) or stream disposed; the reader raises Closed.
                return false;
            }
        }

        replied.TrySetResult();
        RaiseClosed();
        return true;
    }

    /// <summary>Raises <see cref="Closed"/> exactly once, on the UI context when there is one.</summary>
    internal void RaiseClosed()
    {
        if (Interlocked.Exchange(ref closed, 1) != 0)
        {
            return;
        }

        replied.TrySetResult();
        if (uiContext is null)
        {
            Closed?.Invoke(this, EventArgs.Empty);
            return;
        }

        uiContext.Post(_ => Closed?.Invoke(this, EventArgs.Empty), null);
    }
}
