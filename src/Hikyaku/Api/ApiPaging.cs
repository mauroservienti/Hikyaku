namespace Hikyaku.Api;

/// <summary>
/// Paging shared by the logs: newest first, a page at a time, continuing with the <c>next</c> value of the previous
/// page passed as <c>before</c>. Ids only grow, so a page never repeats or skips an entry while new ones arrive.
/// </summary>
static class ApiPaging
{
    public const int DefaultLimit = 100;
    public const int MaximumLimit = 500;

    /// <summary>The page size, or a validation error for <c>limit</c>.</summary>
    public static bool TrySize(int? limit, out int size, out Dictionary<string, string[]> errors)
    {
        size = limit ?? DefaultLimit;
        errors = [];
        if (size is < 1 or > MaximumLimit)
        {
            errors["limit"] = [$"The limit must be between 1 and {MaximumLimit}."];
            return false;
        }

        return true;
    }

    /// <summary>
    /// Splits the rows of a query that asked for one more than <paramref name="size"/>, to know whether there's a
    /// next page.
    /// </summary>
    public static (T[] Page, long? Next) Split<T>(IReadOnlyList<T> rows, int size, Func<T, long> id)
    {
        T[] page = [.. rows.Take(size)];
        return (page, rows.Count > size ? id(page[^1]) : null);
    }
}
