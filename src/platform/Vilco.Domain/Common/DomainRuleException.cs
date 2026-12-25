namespace Vilco.Domain.Common;

/// <summary>Raised when an operation would break a business invariant.</summary>
public sealed class DomainRuleException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
