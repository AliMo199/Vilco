using Microsoft.EntityFrameworkCore;

namespace App.Application.Common;

/// <summary>Also used for records of other people, so that their existence is not disclosed.</summary>
public sealed class RecordNotFoundException() : Exception("The record was not found.");

public sealed class RecordChangedException() : Exception("Someone else changed this record. Reload and try again.");

public sealed class InvalidInputException(IReadOnlyDictionary<string, string[]> errors) : Exception("Some values are not valid.")
{
    public IReadOnlyDictionary<string, string[]> Errors { get; } = errors;
}

public interface ICurrentUser
{
    /// <summary>The signed-in person. Throws when nobody is signed in.</summary>
    Guid Id { get; }
}

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);

public static class Paging
{
    public const int MaxPageSize = 100;

    public static async Task<PagedResult<T>> ToPageAsync<T>(
        this IQueryable<T> query,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var number = Math.Clamp(page, 1, 1_000_000);
        var size = Math.Clamp(pageSize, 1, MaxPageSize);
        var total = await query.CountAsync(cancellationToken);
        var items = await query.Skip((number - 1) * size).Take(size).ToListAsync(cancellationToken);
        return new PagedResult<T>(items, number, size, total);
    }
}
