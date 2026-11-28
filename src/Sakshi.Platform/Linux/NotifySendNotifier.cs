using Sakshi.Core.Ports;

namespace Sakshi.Platform.Linux;

/// <summary>
/// Desktop notifications through omarchy-notification-send, else notify-send. Never throws and never
/// blocks the caller: sends run one after another on a <see cref="QueuedNotifier"/>.
/// A button is an <c>--action</c> of omarchy-notification-send, whose shell runs the command on a click. notify-send
/// waits for the click instead and prints the action's name, so Sakshi waits for it off the queue and then runs
/// the command itself.
/// </summary>
public sealed class NotifySendNotifier : INotifier
{
    private const string OmarchyGlyph = "\U000F044A"; // bytes f3 b0 91 8a, as bin/sakshi's notify()
    internal const string ActionName = "button";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    // How long notify-send may wait for a click on a button; after that the button does nothing.
    internal static readonly TimeSpan ClickWait = TimeSpan.FromHours(4);
    private readonly IProcessRunner _runner;
    private readonly ILog _log;
    private readonly QueuedNotifier _queue;
    private readonly object _gate = new();
    private Task _clicks = Task.CompletedTask;

    public NotifySendNotifier(IProcessRunner runner, ILog log)
    {
        _runner = runner;
        _log = log;
        _queue = new QueuedNotifier(SendAsync, log);
    }

    public void Notify(string headline, string body, Urgency urgency) => _queue.Notify(headline, body, urgency);

    public void Notify(string headline, string body, Urgency urgency, NotifyButton button) =>
        _queue.Notify(headline, body, urgency, button);

    /// <summary>Completes when every notification queued so far has been sent.</summary>
    public Task Drain() => _queue.Drain();

    /// <summary>Completes when every notify-send that waits for a button click so far has ended (tests).</summary>
    internal Task DrainClicks()
    {
        lock (_gate) return _clicks;
    }

    private async Task SendAsync(string headline, string body, Urgency urgency, NotifyButton? button)
    {
        var u = urgency switch { Urgency.Low => "low", Urgency.Critical => "critical", _ => "normal" };
        if (_runner.Which("omarchy-notification-send") is not null)
        {
            List<string> args = ["--app-name", "Sakshi", "-g", OmarchyGlyph, "-u", u, headline, body];
            if (button is not null) args.AddRange(["--action", button.Label, .. button.Command]);
            await RunAsync("omarchy-notification-send", args).ConfigureAwait(false);
        }
        else if (_runner.Which("notify-send") is not null)
        {
            List<string> args = ["-a", "Sakshi", "-u", u];
            if (button is null)
            {
                await RunAsync("notify-send", [.. args, headline, body]).ConfigureAwait(false);
                return;
            }
            // With an action notify-send stays until the notification closes: wait for it off the queue.
            args.AddRange([$"--action={ActionName}={button.Label}", headline, body]);
            lock (_gate) _clicks = Task.WhenAll(_clicks, WaitForClickAsync(args, button));
        }
    }

    private async Task RunAsync(string file, IReadOnlyList<string> args)
    {
        var r = await _runner.RunAsync(file, args, Timeout, CancellationToken.None).ConfigureAwait(false);
        if (r.ExitCode != 0) _log.Info($"notification failed ({file} exit {r.ExitCode}): {r.StdErr.Trim()}");
    }

    private async Task WaitForClickAsync(IReadOnlyList<string> args, NotifyButton button)
    {
        try
        {
            var r = await _runner.RunAsync("notify-send", args, ClickWait, CancellationToken.None).ConfigureAwait(false);
            if (r.ExitCode != 0)
            {
                _log.Info($"notification failed (notify-send exit {r.ExitCode}): {r.StdErr.Trim()}");
                return;
            }
            if (r.StdOut.Trim() != ActionName) return;   // closed without the button
            _runner.StartDetached(button.Command[0], [.. button.Command.Skip(1)]);
        }
        catch (TimeoutException) { }
        catch (Exception e)
        {
            try { _log.Info($"notification button failed ({button.Label}): {e.Message}"); } catch (Exception) { }
        }
    }
}
