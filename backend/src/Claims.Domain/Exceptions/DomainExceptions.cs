namespace Claims.Domain.Exceptions;

/// <summary>Base for all business-rule violations. The API maps each subtype to an HTTP status.</summary>
public abstract class DomainException(string message) : Exception(message);

/// <summary>Input breaks a rule (e.g. amount ≤ 0). → 400</summary>
public sealed class DomainValidationException(string message) : DomainException(message);

/// <summary>The caller may not perform this action on this resource (e.g. not the assigned officer). → 403</summary>
public sealed class DomainForbiddenException(string message) : DomainException(message);

/// <summary>The resource doesn't exist (or the caller may not know it exists). → 404</summary>
public sealed class NotFoundException(string message) : DomainException(message);

/// <summary>The action isn't allowed in the current state (e.g. approving a rejected claim). → 409</summary>
public sealed class InvalidStateTransitionException(string message) : DomainException(message);

/// <summary>Someone else changed the row since it was read (xmin mismatch). → 409</summary>
public sealed class ConcurrencyConflictException(string message) : DomainException(message);
