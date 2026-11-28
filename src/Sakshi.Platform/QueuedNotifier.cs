using Sakshi.Core.Ports;

namespace Sakshi.Platform;

/// <summary>
/// Runs the send for each notification, one after another on a private task chain, so <see cref="Notify(string, string, Urgency)"/>
/// never blocks the caller and notifications arrive in order. A send that fails is logged and the chain carries
/// on: a notification is never worth a crash.
/// </summary>
public sealed class QueuedNotifier : INotifier
{
    private readonly Func<string, string, Urgency, NotifyButton?, Task> _send;
    private readonly ILog _log;
    private readonly object _gate = new();
    private Task _chain = Task.CompletedTask;

    /// <summary>A queue whose send can show a button (null: none was asked for).</summary>
    public QueuedNotifier(Func<string, string, Urgency, NotifyButton?, Task> send, ILog log)
    {
        _send = send;
        _log = log;
    }

    /// <summary>A queue whose send shows no buttons: a notification asked for with one goes out without it.</summary>
    public QueuedNotifier(Func<string, string, Urgency, Task> send, ILog log) : this((h, b, u, _) => send(h, b, u), log) { }

    public void Notify(string headline, string body, Urgency urgency) => Enqueue(headline, body, urgency, null);

    public void Notify(string headline, string body, Urgency urgency, NotifyButton button) => Enqueue(headline, body, urgency, button);

    /// <summary>Completes when every notification queued so far has been sent.</summary>
    public Task Drain()
    {
        lock (_gate) return _chain;
    }

    private void Enqueue(string headline, string body, Urgency urgency, NotifyButton? button)
    {
        lock (_gate)
            _chain = _chain.ContinueWith(_ => SendAsync(headline, body, urgency, button), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
    }

    private async Task SendAsync(string headline, string body, Urgency urgency, NotifyButton? button)
    {
        try { await _send(headline, body, urgency, button).ConfigureAwait(false); }
        catch (Exception e)
        {
            try { _log.Info($"notification failed: {e.Message}"); } catch (Exception) { }
        }
    }
}
