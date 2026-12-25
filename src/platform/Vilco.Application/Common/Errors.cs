namespace Vilco.Application.Common;

public abstract class ApplicationFailureException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>Also used when the caller has no access, so existence is not disclosed.</summary>
public sealed class ResourceNotFoundException(string resource)
    : ApplicationFailureException("not_found", $"{resource} was not found.");

public sealed class AccessDeniedException()
    : ApplicationFailureException("forbidden", "Your role does not allow this action.");

public sealed class ConflictException(string code, string message)
    : ApplicationFailureException(code, message);

public sealed class RequestInvalidException(string field, string message, string code = "validation_failed")
    : ApplicationFailureException(code, message)
{
    public string Field { get; } = field;
}

public sealed class UploadRejectedException(string code, string message, bool tooLarge = false)
    : ApplicationFailureException(code, message)
{
    public bool TooLarge { get; } = tooLarge;
}
