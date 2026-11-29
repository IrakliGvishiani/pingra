using Pingra.Domain.Common;

namespace Pingra.Application.Monitors;

internal static class MonitorErrors
{
    public static DomainException NotFound() =>
        DomainException.NotFound(ErrorCodes.MonitorNotFound, "The monitor does not exist.");
}
