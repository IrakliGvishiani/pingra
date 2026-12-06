using System.Security.Cryptography;
using Pingra.Application.Common;
using Pingra.Application.Monitors;
using Pingra.Application.Organizations;
using Pingra.Domain.ApiKeys;
using Pingra.Domain.Organizations;

namespace Pingra.Application.ApiKeys;

public sealed class CreateApiKey(
    OrganizationMutation mutation,
    IApiKeys keys,
    IPlans plans,
    IRandomBytes random,
    AuditTrail audit,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    public Task<CreatedApiKeyDto> ExecuteAsync(CreateApiKeyInput input, CancellationToken ct) => mutation.RunAsync(
        OrganizationAction.ManageApiKeys,
        async (organization, actor) =>
        {
            var id = new byte[ApiKeyToken.IdBytes];
            var secret = new byte[ApiKeyToken.SecretBytes];
            random.Fill(id);
            random.Fill(secret);
            var token = ApiKeyToken.FromRandom(id, secret);
            CryptographicOperations.ZeroMemory(secret);

            var key = ApiKey.Issue(input.Name, input.Scopes, input.ExpiresAt, actor.UserId, token, timeProvider.GetUtcNow());
            // The row lock of the mutation makes "count, then insert" safe against parallel creations.
            (await plans.GetAsync(organization.PlanId, ct)).EnsureRoomForApiKey(await keys.CountActiveAsync(ct));
            keys.Add(key);
            audit.Record("api_key.created", "api_key", key.Id);
            await unitOfWork.SaveAsync(ct);
            return new CreatedApiKeyDto(ApiKeyDto.From(key), token.Reveal());
        },
        ct);
}

public sealed class ListApiKeys(IApiKeys keys)
{
    public async Task<IReadOnlyList<ApiKeyDto>> ExecuteAsync(CancellationToken ct) =>
        [.. (await keys.ListAsync(ct)).Select(ApiKeyDto.From)];
}

/// <summary>Effective with the next request: every request reads the key again.</summary>
public sealed class RevokeApiKey(OrganizationMutation mutation, IApiKeys keys, AuditTrail audit, TimeProvider timeProvider)
{
    public Task ExecuteAsync(Guid id, CancellationToken ct) => mutation.RunAsync(
        OrganizationAction.ManageApiKeys,
        async (_, _) =>
        {
            var key = await keys.FindAsync(id, ct) ?? throw ApiKeyErrors.NotFound();
            if (key.RevokedAt is null)
            {
                key.Revoke(timeProvider.GetUtcNow());
                audit.Record("api_key.revoked", "api_key", key.Id);
            }

            return true;
        },
        ct);
}
