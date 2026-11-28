using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pingra.Infrastructure.Persistence;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Api;

[Collection(ApiCollection.Name)]
public sealed class StartupMigrationTests(ApiFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Development_applies_migrations_at_startup()
    {
        await using var factory = await fixture.CreateFactoryAsync("Development");
        _ = factory.Server; // starts the host

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PingraDbContext>();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(Ct));
        Assert.True(await db.SchemaInfo.AnyAsync(Ct));
    }

    [Fact]
    public async Task Production_does_not_apply_migrations_at_startup()
    {
        await using var factory = await fixture.CreateFactoryAsync("Production");
        _ = factory.Server;

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PingraDbContext>();
        Assert.Empty(await db.Database.GetAppliedMigrationsAsync(Ct));
        Assert.NotEmpty(await db.Database.GetPendingMigrationsAsync(Ct));
    }
}
