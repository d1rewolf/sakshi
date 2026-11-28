using Sakshi.Core.Ports;
using Sakshi.Platform;
using Sakshi.Platform.Linux;
using Sakshi.Platform.MacOS;
using Sakshi.TestSupport;

namespace Sakshi.Platform.Tests;

public sealed class NotifierTests
{
    private sealed class ListLog : ILog
    {
        public List<string> Lines { get; } = [];
        public void Info(string message) { lock (Lines) Lines.Add(message); }
    }

    private readonly ListLog _log = new();

    [Fact]
    public void Osascript_passes_text_as_arguments()
    {
        var (file, args) = OsascriptNotifier.Command("Say \"hi\" \\ there", "a \"body\"\\");
        Assert.Equal("osascript", file);
        Assert.Equal(["-e", "on run argv",
            "-e", "display notification (item 2 of argv) with title \"Sakshi\" subtitle (item 1 of argv)",
            "-e", "end run",
            "Say \"hi\" \\ there", "a \"body\"\\"], args);
    }

    [Fact]
    public async Task Osascript_notifier_runs_the_command_and_ignores_urgency()
    {
        var runner = new FakeProcessRunner();
        var n = new OsascriptNotifier(runner, _log);
        n.Notify("H", "B", Urgency.Critical);
        await n.Drain();
        var c = Assert.Single(runner.Calls);
        Assert.Equal("osascript", c.File);
        Assert.Equal(OsascriptNotifier.Command("H", "B").Args, c.Args);
    }

    [Fact]
    public async Task Osascript_failure_is_logged_not_thrown()
    {
        var runner = new FakeProcessRunner { OnRun = (_, _) => new ProcessResult(1, "", "no permission") };
        var n = new OsascriptNotifier(runner, _log);
        n.Notify("H", "B", Urgency.Normal);
        await n.Drain();
        Assert.Contains(_log.Lines, l => l.Contains("osascript exit 1") && l.Contains("no permission"));
    }

    [Fact]
    public async Task QueuedNotifier_sends_in_order_and_survives_a_throwing_send()
    {
        var sent = new List<string>();
        var n = new QueuedNotifier(async (h, b, u) =>
        {
            await Task.Yield();
            if (h == "bad") throw new InvalidOperationException("boom");
            lock (sent) sent.Add($"{h}/{b}/{u}");
        }, _log);
        n.Notify("a", "1", Urgency.Low);
        n.Notify("bad", "2", Urgency.Normal);
        n.Notify("c", "3", Urgency.Critical);
        await n.Drain();
        Assert.Equal(["a/1/Low", "c/3/Critical"], sent);
        Assert.Contains(_log.Lines, l => l.Contains("boom"));
    }

    [Fact]
    public async Task QueuedNotifier_survives_a_send_that_throws_before_returning_a_task()
    {
        var n = new QueuedNotifier((_, _, _) => throw new InvalidOperationException("sync boom"), _log);
        n.Notify("a", "1", Urgency.Low);
        await n.Drain();
        Assert.Contains(_log.Lines, l => l.Contains("sync boom"));
    }

    [Fact]
    public async Task QueuedNotifier_does_not_block_the_caller()
    {
        var gate = new TaskCompletionSource();
        var n = new QueuedNotifier((_, _, _) => gate.Task, _log);
        n.Notify("a", "1", Urgency.Low);   // returns while the send waits
        Assert.False(n.Drain().IsCompleted);
        gate.SetResult();
        await n.Drain();
    }

    private static readonly NotifyButton Repick = new("Re-pick window", ["/opt/sakshi/sakshi", "repick"]);

    [Fact]
    public async Task Omarchy_notification_gets_the_button_as_an_action()
    {
        var runner = new FakeProcessRunner();
        runner.OnPath["omarchy-notification-send"] = "/usr/bin/omarchy-notification-send";
        var n = new NotifySendNotifier(runner, _log);
        n.Notify("Frozen", "Body", Urgency.Critical, Repick);
        await n.Drain();
        var c = Assert.Single(runner.Calls);
        Assert.Equal("omarchy-notification-send", c.File);
        Assert.Equal(["-u", "critical", "Frozen", "Body", "--action", "Re-pick window", "/opt/sakshi/sakshi", "repick"], c.Args.Skip(4));
    }

    [Fact]
    public async Task Omarchy_notification_without_a_button_has_no_action()
    {
        var runner = new FakeProcessRunner();
        runner.OnPath["omarchy-notification-send"] = "/usr/bin/omarchy-notification-send";
        var n = new NotifySendNotifier(runner, _log);
        n.Notify("H", "B", Urgency.Low);
        await n.Drain();
        Assert.DoesNotContain("--action", Assert.Single(runner.Calls).Args);
    }

    [Fact]
    public async Task Notify_send_runs_the_button_command_when_it_is_clicked()
    {
        var runner = new FakeProcessRunner
        {
            OnRun = (_, _) => new ProcessResult(0, NotifySendNotifier.ActionName + "\n", ""),
        };
        runner.OnPath["notify-send"] = "/usr/bin/notify-send";
        var n = new NotifySendNotifier(runner, _log);
        n.Notify("Frozen", "Body", Urgency.Critical, Repick);
        await n.Drain();
        await n.DrainClicks();
        var c = Assert.Single(runner.Calls);
        Assert.Equal(["-a", "Sakshi", "-u", "critical", $"--action={NotifySendNotifier.ActionName}=Re-pick window", "Frozen", "Body"], c.Args);
        var d = Assert.Single(runner.Detached);
        Assert.Equal("/opt/sakshi/sakshi", d.Item1);
        Assert.Equal(["repick"], d.Item2);
    }

    [Fact]
    public async Task Notify_send_closed_without_a_click_runs_nothing()
    {
        var runner = new FakeProcessRunner();   // no output: dismissed
        runner.OnPath["notify-send"] = "/usr/bin/notify-send";
        var n = new NotifySendNotifier(runner, _log);
        n.Notify("Frozen", "Body", Urgency.Critical, Repick);
        await n.Drain();
        await n.DrainClicks();
        Assert.Empty(runner.Detached);
    }

    [Fact]
    public async Task Notify_send_waiting_for_a_click_does_not_hold_up_later_notifications()
    {
        var click = new TaskCompletionSource<ProcessResult>();
        var runner = new WaitingRunner(click.Task);
        var n = new NotifySendNotifier(runner, _log);
        n.Notify("Frozen", "Body", Urgency.Critical, Repick);
        n.Notify("Next", "Body", Urgency.Low);
        await n.Drain();
        Assert.Equal(2, runner.Started);
        click.SetResult(new ProcessResult(0, "", ""));
        await n.DrainClicks();
    }

    /// <summary>notify-send on PATH; a call with an action waits for <paramref name="click"/>, any other returns at once.</summary>
    private sealed class WaitingRunner(Task<ProcessResult> click) : IProcessRunner
    {
        private int _started;
        public int Started => Volatile.Read(ref _started);

        public Task<ProcessResult> RunAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
        {
            Interlocked.Increment(ref _started);
            return args.Any(a => a.StartsWith("--action=", StringComparison.Ordinal))
                ? click : Task.FromResult(new ProcessResult(0, "", ""));
        }

        public Task<int> RunAttachedAsync(string file, IReadOnlyList<string> args, IReadOnlyDictionary<string, string?> env,
            CancellationToken ct) => Task.FromResult(0);
        public int StartDetached(string file, IReadOnlyList<string> args, string? workingDirectory = null) => 1;
        public bool IsRunning(string processName) => false;
        public string? Which(string command) => command == "notify-send" ? "/usr/bin/notify-send" : null;
    }
}
