using Sakshi.Core.Ports;

namespace Sakshi.TestSupport;

public sealed class FakeNotifier : INotifier
{
    public List<(Urgency Urgency, string Headline, string Body)> Sent { get; } = [];

    /// <summary>The button of each notification in <see cref="Sent"/>, in the same order; null for one without.</summary>
    public List<NotifyButton?> Buttons { get; } = [];

    public void Notify(string headline, string body, Urgency urgency) => Add(headline, body, urgency, null);

    public void Notify(string headline, string body, Urgency urgency, NotifyButton button) => Add(headline, body, urgency, button);

    private void Add(string headline, string body, Urgency urgency, NotifyButton? button)
    {
        lock (Sent)
        {
            Sent.Add((urgency, headline, body));
            Buttons.Add(button);
        }
    }
}
