using Pingra.Domain.Common;

namespace Pingra.Application.Alerts;

internal static class ChannelErrors
{
    public static DomainException NotFound() =>
        DomainException.NotFound(ErrorCodes.ChannelNotFound, "The alert channel does not exist.");
}
