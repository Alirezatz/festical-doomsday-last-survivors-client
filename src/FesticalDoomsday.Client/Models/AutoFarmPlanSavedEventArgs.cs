namespace FesticalDoomsday.Client.Models;

/// <summary>
/// Raised by the Auto Farm form when the user saves the plan. Handlers fill in
/// <see cref="ResultMessage"/> and <see cref="ResultLevel"/> so the form can tell
/// the truth about what happened (saved on disk, deferred to next connect,
/// Alliance-only session, or storage failure).
/// </summary>
public sealed class AutoFarmPlanSavedEventArgs : EventArgs
{
    public string? ResultMessage { get; set; }

    /// <summary>"success", "warn" or "error".</summary>
    public string ResultLevel { get; set; } = "success";
}
