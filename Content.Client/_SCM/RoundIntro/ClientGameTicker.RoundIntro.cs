using Content.Shared._SCM.RoundIntro;

namespace Content.Client.GameTicking.Managers;

public sealed partial class ClientGameTicker
{
    private bool SCMJoinGameAttempt()
    {
        var ev = new ClientJoinGameAttemptEvent();
        RaiseLocalEvent(ref ev);
        return ev.Handled;
    }
}
