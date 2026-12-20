namespace Claims.Application.Interfaces;

public interface IUserRepository
{
    /// <summary>
    /// The officer with the fewest claims under review; ties go to the one assigned least recently
    /// (never-assigned first). Null when no officers exist.
    /// </summary>
    Task<Guid?> FindLeastLoadedOfficerIdAsync(CancellationToken ct = default);
}
