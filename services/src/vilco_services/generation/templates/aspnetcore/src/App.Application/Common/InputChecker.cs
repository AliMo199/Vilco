using System.Net.Mail;

namespace App.Application.Common;

/// <summary>Cleans and checks values, and collects every problem before failing.</summary>
public sealed class InputChecker
{
    private readonly Dictionary<string, string[]> _errors = [];

    public string? Text(string? value, string field, bool required, int maxLength)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            Check(!required, field, "This field is required.");
            return null;
        }

        Check(text.Length <= maxLength, field, $"Use at most {maxLength} characters.");
        return text;
    }

    public string? Email(string? value, string field, bool required)
    {
        var text = Text(value, field, required, 254);
        Check(text is null || (MailAddress.TryCreate(text, out var address) && address.Address == text), field, "Enter an email address.");
        return text;
    }

    public string? Url(string? value, string field, bool required)
    {
        var text = Text(value, field, required, 2000);
        var isWebAddress = Uri.TryCreate(text, UriKind.Absolute, out var address)
            && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp);
        Check(text is null || isWebAddress, field, "Enter a web address that starts with https://.");
        return text;
    }

    public T? Value<T>(T? value, string field, bool required)
        where T : struct
    {
        Check(value is not null || !required, field, "This field is required.");
        return value;
    }

    /// <summary>The database stores two decimal places and sixteen digits before them.</summary>
    public decimal? Decimal(decimal? value, string field, bool required)
    {
        Check(value is null || Math.Abs(value.Value) < 10_000_000_000_000_000m, field, "This number is too large.");
        return Value(value, field, required) is { } number ? Math.Round(number, 2, MidpointRounding.AwayFromZero) : null;
    }

    public void ThrowIfInvalid()
    {
        if (_errors.Count > 0)
        {
            throw new InvalidInputException(_errors);
        }
    }

    private void Check(bool isValid, string field, string message)
    {
        if (!isValid)
        {
            _errors.TryAdd(field, [message]);
        }
    }
}
