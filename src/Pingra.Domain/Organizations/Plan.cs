namespace Pingra.Domain.Organizations;

/// <summary>Limits of a subscription plan. Plans are global reference data, not tenant data.</summary>
public sealed class Plan
{
    public static readonly Guid FreeId = new("019ad0a8-0000-7000-8000-000000000101");
    public static readonly Guid ProId = new("019ad0a8-0000-7000-8000-000000000102");

    public static IReadOnlyList<Plan> Seed =>
    [
        new()
        {
            Id = FreeId, Name = "Free", MaxMonitors = 5, MinIntervalSeconds = 300, RawRetentionDays = 7,
            MaxChannels = 1, MaxApiKeys = 1, MaxStatusPages = 1,
        },
        new()
        {
            Id = ProId, Name = "Pro", MaxMonitors = 50, MinIntervalSeconds = 30, RawRetentionDays = 30,
            MaxChannels = 10, MaxApiKeys = 10, MaxStatusPages = 5,
        },
    ];

    public Guid Id { get; init; }

    public required string Name { get; init; }

    public int MaxMonitors { get; init; }

    public int MinIntervalSeconds { get; init; }

    public int RawRetentionDays { get; init; }

    public int MaxChannels { get; init; }

    public int MaxApiKeys { get; init; }

    public int MaxStatusPages { get; init; }
}
