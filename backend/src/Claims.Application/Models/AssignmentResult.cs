namespace Claims.Application.Models;

public enum AssignmentResult
{
    Assigned = 1,

    /// <summary>The claim already left Submitted (e.g. a redelivered event). Nothing changed.</summary>
    AlreadyAssigned = 2,

    /// <summary>No officers exist yet. Nothing changed; the caller should retry later.</summary>
    NoOfficerAvailable = 3,
}
