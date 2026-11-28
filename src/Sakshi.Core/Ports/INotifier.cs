namespace Sakshi.Core.Ports;

public enum Urgency { Low, Normal, Critical }

/// <summary>
/// A button on a notification: clicking it runs <paramref name="Command"/> (a program and its arguments, no
/// shell). Notifiers that cannot show buttons leave it out, so the body must make sense without it.
/// </summary>
public sealed record NotifyButton(string Label, IReadOnlyList<string> Command);

public interface INotifier
{
    /// <summary>
    /// Shows a notification. Must not throw: callers report and carry on (a hand-off, a state
    /// change) and do not guard each call. Wrap an implementation that can fail in
    /// <see cref="SafeNotifier"/>.
    /// </summary>
    void Notify(string headline, string body, Urgency urgency);

    /// <summary>The same, with a button where the notifier can show one; by default the button is left out.</summary>
    void Notify(string headline, string body, Urgency urgency, NotifyButton button) => Notify(headline, body, urgency);
}
