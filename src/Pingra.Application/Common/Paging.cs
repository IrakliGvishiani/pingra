using Pingra.Domain.Common;

namespace Pingra.Application.Common;

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);

public sealed record PageRequest(int Page, int PageSize)
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;

    /// <summary>Keeps (page - 1) * pageSize within the range of an int.</summary>
    public const int MaxPage = 1_000_000;

    public int Skip => (Page - 1) * PageSize;

    public static PageRequest Create(int? page, int? pageSize)
    {
        var errors = new List<FieldError>();
        if (page is < 1 or > MaxPage)
        {
            errors.Add(new FieldError("page", ErrorCodes.OutOfRange, $"Must be between 1 and {MaxPage}."));
        }

        if (pageSize is < 1 or > MaxPageSize)
        {
            errors.Add(new FieldError("pageSize", ErrorCodes.OutOfRange, $"Must be between 1 and {MaxPageSize}."));
        }

        FieldRules.ThrowIfAny(errors);
        return new PageRequest(page ?? 1, pageSize ?? DefaultPageSize);
    }
}
