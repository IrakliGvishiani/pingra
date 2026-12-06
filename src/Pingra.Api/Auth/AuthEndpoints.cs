using Pingra.Api.RateLimiting;
using Pingra.Api.Diagnostics;
using Pingra.Application.Auth;
using Pingra.Application.Common;

namespace Pingra.Api.Auth;

// Request properties are nullable on purpose: missing values become field errors instead of a parse failure.
public sealed record RegisterRequest(string? Email, string? Password, string? DisplayName);

public sealed record EmailRequest(string? Email);

public sealed record TokenRequest(string? Token);

public sealed record LoginRequest(string? Email, string? Password);

public sealed record ResetPasswordRequest(string? Token, string? NewPassword);

public sealed record UpdateProfileRequest(string? DisplayName);

public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);

public sealed record AcceptedResponse(string Status);

public sealed record SessionResponse(string AccessToken, string TokenType, int ExpiresIn);

public sealed record MeResponse(Guid Id, string Email, string DisplayName, bool IsPlatformAdmin);

public static class AuthEndpoints
{
    private static readonly AcceptedResponse _accepted = new("accepted");

    public static void MapAuthEndpoints(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth").WithTags("Auth").AddEndpointFilter<NoStoreFilter>();

        auth.MapPost("/register", async (RegisterRequest request, RegisterAccount useCase, CancellationToken ct) =>
            {
                await useCase.ExecuteAsync(request.Email, request.Password, request.DisplayName, ct);
                return Results.Accepted(value: _accepted);
            })
            .RateLimited(RateLimitPolicies.Auth)
            .WithSummary("Create an account. The answer is the same whether or not the address is registered.")
            .Produces<AcceptedResponse>(StatusCodes.Status202Accepted)
            .WithProblems(400);

        auth.MapPost("/confirm-email", async (TokenRequest request, ConfirmEmail useCase, CancellationToken ct) =>
            {
                await useCase.ExecuteAsync(request.Token, ct);
                return Results.NoContent();
            })
            .RateLimited(RateLimitPolicies.Auth)
            .WithSummary("Confirm an email address with the token from the email.")
            .Produces(StatusCodes.Status204NoContent)
            .WithProblems(400);

        auth.MapPost("/resend-confirmation", (EmailRequest request, ResendConfirmation useCase) =>
            {
                useCase.Execute(request.Email);
                return Results.Accepted(value: _accepted);
            })
            .RateLimited(RateLimitPolicies.Auth)
            .WithSummary("Send a new confirmation link. Generic answer.")
            .Produces<AcceptedResponse>(StatusCodes.Status202Accepted)
            .WithProblems(400);

        auth.MapPost("/login", async (LoginRequest request, HttpContext context, SignIn useCase, CancellationToken ct) =>
                Session(context, await useCase.ExecuteAsync(request.Email, request.Password, Client(context), ct)))
            .RateLimited(RateLimitPolicies.Auth)
            .WithSummary("Sign in. Sets the refresh cookie and returns the access token.")
            .Produces<SessionResponse>()
            .WithProblems(400, 401, 403);

        auth.MapPost("/refresh", async (HttpContext context, RefreshSession useCase, CancellationToken ct) =>
                Session(context, await useCase.ExecuteAsync(RefreshCookie.Read(context), Client(context), ct)))
            .AddEndpointFilter<CsrfGuardFilter>()
            .RateLimited(RateLimitPolicies.Auth)
            .WithSummary("Rotate the refresh cookie. Needs X-Pingra-Client: web and a JSON content type.")
            .Produces<SessionResponse>()
            .WithProblems(400, 401, 415);

        auth.MapPost("/logout", async (HttpContext context, SignOut useCase, CancellationToken ct) =>
            {
                await useCase.ExecuteAsync(RefreshCookie.Read(context), ct);
                RefreshCookie.Delete(context);
                return Results.NoContent();
            })
            .AddEndpointFilter<CsrfGuardFilter>()
            .WithSummary("End this session. Needs X-Pingra-Client: web and a JSON content type.")
            .Produces(StatusCodes.Status204NoContent)
            .WithProblems(400, 415);

        auth.MapPost("/logout-all", async (HttpContext context, ICurrentUser user, SignOutEverywhere useCase, CancellationToken ct) =>
            {
                await useCase.ExecuteAsync(user.Id!.Value, ct);
                RefreshCookie.Delete(context);
                return Results.NoContent();
            })
            .RequireAuthorization()
            .WithSummary("End all sessions of the signed-in user.")
            .Produces(StatusCodes.Status204NoContent)
            .WithProblems(401);

        auth.MapPost("/forgot-password", (EmailRequest request, RequestPasswordReset useCase) =>
            {
                useCase.Execute(request.Email);
                return Results.Accepted(value: _accepted);
            })
            .RateLimited(RateLimitPolicies.Auth)
            .WithSummary("Send a password reset link. Generic answer.")
            .Produces<AcceptedResponse>(StatusCodes.Status202Accepted)
            .WithProblems(400);

        auth.MapPost("/reset-password", async (ResetPasswordRequest request, ResetPassword useCase, CancellationToken ct) =>
            {
                await useCase.ExecuteAsync(request.Token, request.NewPassword, ct);
                return Results.NoContent();
            })
            .RateLimited(RateLimitPolicies.Auth)
            .WithSummary("Set a new password with the token from the email. Ends all sessions.")
            .Produces(StatusCodes.Status204NoContent)
            .WithProblems(400);

        auth.MapGet("/me", async (ICurrentUser user, GetProfile useCase, CancellationToken ct) =>
                Results.Ok(Me(await useCase.ExecuteAsync(user.Id!.Value, ct))))
            .RequireAuthorization()
            .WithSummary("The signed-in user.")
            .Produces<MeResponse>()
            .WithProblems(401);

        auth.MapPatch("/me", async (UpdateProfileRequest request, ICurrentUser user, UpdateProfile useCase, CancellationToken ct) =>
                Results.Ok(Me(await useCase.ExecuteAsync(user.Id!.Value, request.DisplayName, ct))))
            .RequireAuthorization()
            .WithSummary("Change the display name.")
            .Produces<MeResponse>()
            .WithProblems(400, 401);

        auth.MapPost("/change-password", async (
                ChangePasswordRequest request, HttpContext context, ICurrentUser user, ChangePassword useCase, CancellationToken ct) =>
            {
                await useCase.ExecuteAsync(
                    user.Id!.Value, request.CurrentPassword, request.NewPassword, RefreshCookie.Read(context), ct);
                return Results.NoContent();
            })
            .RequireAuthorization()
            .WithSummary("Change the password. Ends all sessions except the one of the refresh cookie.")
            .Produces(StatusCodes.Status204NoContent)
            .WithProblems(400, 401);
    }

    private static MeResponse Me(UserAccount account) =>
        new(account.Id, account.Email, account.DisplayName, account.IsPlatformAdmin);

    private static IResult Session(HttpContext context, SessionTokens session)
    {
        RefreshCookie.Write(context, session);
        return Results.Ok(new SessionResponse(session.AccessToken.Value, "Bearer", session.AccessToken.ExpiresInSeconds));
    }

    private static ClientInfo Client(HttpContext context) =>
        new(context.Connection.RemoteIpAddress?.ToString(), context.Request.Headers.UserAgent.ToString());
}

/// <summary>Tokens and account data must not be cached.</summary>
internal sealed class NoStoreFilter : IEndpointFilter
{
    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return next(context);
    }
}
