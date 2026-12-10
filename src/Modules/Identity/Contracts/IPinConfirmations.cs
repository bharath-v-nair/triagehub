namespace TriageHub.Modules.Identity.Contracts;

/// <summary>
/// The step-up for a decision that cannot be undone (ADR 0027 §2): the signed-in person re-enters their PIN with
/// <c>POST /session/confirm-pin</c>; the command that needs it then takes that confirmation, once, within <see cref="Window"/>.
/// </summary>
public interface IPinConfirmations
{
    static readonly TimeSpan Window = TimeSpan.FromMinutes(2);

    /// <summary>True, and the confirmation is used up, when this session confirmed its PIN within the window; else false.</summary>
    Task<bool> TakeAsync(Guid sessionId, CancellationToken cancellationToken);
}
