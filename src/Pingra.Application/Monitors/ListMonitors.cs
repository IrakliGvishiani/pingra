using Pingra.Application.Common;
using Pingra.Domain.Common;
using Pingra.Domain.Monitors;

namespace Pingra.Application.Monitors;

public sealed class ListMonitors(IMonitorQueries queries)
{
    public const int MaxSearchLength = 200;

    public async Task<MonitorListDto> ExecuteAsync(string? state, bool? isPaused, string? search, PageRequest page, CancellationToken ct)
    {
        var filter = new MonitorFilter(ReadState(state), isPaused, ReadSearch(search));
        var result = await queries.ListAsync(filter, page, ct);
        var summary = await queries.SummarizeAsync(ct);
        return new MonitorListDto(result.Items, result.Page, result.PageSize, result.TotalCount, summary);
    }

    private static MonitorState? ReadState(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        return Enum.TryParse<MonitorState>(value, out var state) && state.ToString() == value
            ? state
            : throw DomainException.Invalid(new FieldError("state", ErrorCodes.InvalidValue, "Must be one of Unknown, Up, Down."));
    }

    private static string? ReadSearch(string? value)
    {
        var text = value?.Trim();
        if (text?.Length > MaxSearchLength)
        {
            throw DomainException.Invalid(
                new FieldError("search", ErrorCodes.TooLong, $"At most {MaxSearchLength} characters are allowed."));
        }

        if (text?.Contains('\0') == true)
        {
            throw DomainException.Invalid(new FieldError("search", ErrorCodes.InvalidFormat, "NUL characters are not allowed."));
        }

        return string.IsNullOrEmpty(text) ? null : text;
    }
}
