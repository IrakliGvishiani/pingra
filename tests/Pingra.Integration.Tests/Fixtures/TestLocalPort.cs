using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace Pingra.Integration.Tests.Fixtures;

/// <summary>The test server has no ports: lets a test choose the local port that a request arrived on.</summary>
public sealed class TestLocalPort : IStartupFilter
{
    public const string Header = "X-Test-Local-Port";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, nextMiddleware) =>
        {
            if (context.Request.Headers.TryGetValue(Header, out var port))
            {
                context.Connection.LocalPort = int.Parse(port.ToString(), System.Globalization.CultureInfo.InvariantCulture);
            }

            return nextMiddleware(context);
        });
        next(app);
    };
}
