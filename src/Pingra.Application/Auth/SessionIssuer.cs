using Pingra.Application.Common;
using Pingra.Domain.Auth;

namespace Pingra.Application.Auth;

/// <summary>Creates the tokens of a session: the first pair at sign-in, every later pair at a refresh.</summary>
public sealed class SessionIssuer(
    IRefreshTokenStore store, ITokenGenerator tokens, IAccessTokenIssuer accessTokens, SessionLimits limits)
{
    public SessionTokens Start(UserAccount user, ClientInfo client, DateTimeOffset now)
    {
        var raw = tokens.Create();
        var first = RefreshToken.StartFamily(user.Id, tokens.Hash(raw), now, limits.AbsoluteLifetime, client.Ip, client.UserAgent);
        return Issue(user, first, raw);
    }

    public SessionTokens Continue(UserAccount user, RefreshToken current, ClientInfo client, DateTimeOffset now)
    {
        var raw = tokens.Create();
        var next = current.IssueNext(tokens.Hash(raw), now, limits.AbsoluteLifetime, client.Ip, client.UserAgent);
        return Issue(user, next, raw);
    }

    private SessionTokens Issue(UserAccount user, RefreshToken token, string raw)
    {
        store.Add(token);
        return new SessionTokens(accessTokens.Issue(user), raw, token.ExpiresAt);
    }
}
