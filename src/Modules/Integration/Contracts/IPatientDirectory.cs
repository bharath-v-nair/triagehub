namespace TriageHub.Modules.Integration.Contracts;

/// <summary>One person in the state patient directory (eHealth Kerala). TriageHub reads identity from it and never issues a UHID (ADR 0017).</summary>
public sealed record DirectoryPatient(string Uhid, string Name, string Sex, int AgeYears, string? Phone);

/// <summary>The patient directory behind the ADR 0012 adapter: the in-process fake, or the HTTP client. Callers set a timeout and carry on without it.</summary>
public interface IPatientDirectory
{
    /// <summary>Matches by exact UHID, part of a name, or part of a phone number.</summary>
    /// <exception cref="OperationCanceledException">The directory did not answer: the caller's deadline passed, or (as
    /// <see cref="PatientDirectoryUnavailableException"/>) it is slow, down, unreachable or answered nonsense. Registration
    /// treats both as "directory unavailable" and carries on.</exception>
    Task<IReadOnlyList<DirectoryPatient>> SearchAsync(string query, CancellationToken cancellationToken);
}

/// <summary>
/// The directory could not be asked or did not answer properly. It is an <see cref="OperationCanceledException"/> on
/// purpose: callers already treat a timeout as "carry on without the directory", so every outage takes that same fail-safe
/// path and none can turn into an error that blocks registration.
/// </summary>
public sealed class PatientDirectoryUnavailableException(string reason, Exception? inner = null)
    : OperationCanceledException($"The patient directory is unavailable ({reason})", inner);
