namespace Pingra.DemoTarget;

/// <summary>
/// Endpoints with controllable behaviour for demos and tests. This application only answers
/// requests; it never makes outbound calls to any other host.
/// </summary>
public static class DemoEndpoints
{
    public const int MaxSlowMs = 30_000;

    public static IEndpointRouteBuilder MapDemoEndpoints(this IEndpointRouteBuilder app)
    {
        // While the failure switch is on, every target endpoint answers 503.
        var target = app.MapGroup(string.Empty).AddEndpointFilter(async (context, next) =>
        {
            var state = context.HttpContext.RequestServices.GetRequiredService<DemoState>();
            return state.IsFailing
                ? Results.Problem(
                    title: "Demo target is switched to failing",
                    statusCode: StatusCodes.Status503ServiceUnavailable)
                : await next(context);
        });

        target.MapGet("/ok", () => Results.Ok(new { status = "ok" }));

        target.MapGet("/health", () => Results.Ok(new { status = "Healthy" }));

        target.MapGet("/slow", async (int? ms, CancellationToken cancellationToken) =>
        {
            var delay = ms ?? 1000;
            if (delay is < 0 or > MaxSlowMs)
            {
                return Results.Problem($"ms must be between 0 and {MaxSlowMs}.", statusCode: StatusCodes.Status400BadRequest);
            }

            await Task.Delay(delay, cancellationToken);
            return Results.Ok(new { status = "ok", delayedMs = delay });
        });

        target.MapGet("/flaky", (double? rate) =>
        {
            var failureRate = rate ?? 0.5;
            if (failureRate is < 0 or > 1 || double.IsNaN(failureRate))
            {
                return Results.Problem("rate must be between 0 and 1.", statusCode: StatusCodes.Status400BadRequest);
            }

            return Random.Shared.NextDouble() < failureRate
                ? Results.Problem("Flaky failure", statusCode: StatusCodes.Status500InternalServerError)
                : Results.Ok(new { status = "ok", failureRate });
        });

        target.MapGet("/status/{code:int}", (int code) =>
            code is < 200 or > 599
                ? Results.Problem("code must be between 200 and 599.", statusCode: StatusCodes.Status400BadRequest)
                : Results.StatusCode(code));

        var control = app.MapGroup("/control");
        control.MapGet("/state", (DemoState state) => Results.Ok(new { failing = state.IsFailing }));
        control.MapPost("/fail", (DemoState state) =>
        {
            state.Fail();
            return Results.Ok(new { failing = true });
        });
        control.MapPost("/recover", (DemoState state) =>
        {
            state.Recover();
            return Results.Ok(new { failing = false });
        });

        return app;
    }
}
