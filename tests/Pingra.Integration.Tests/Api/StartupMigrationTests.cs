using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pingra.Infrastructure.Persistence;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Api;

[Collection(ApiCollection.Name)]
public sealed class StartupMigrationTests(ApiFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Development", null)]
    [InlineData("Production", true)]
    public async Task Migrations_are_applied_when_enabled(string environment, bool? apply)
    {
        await using var factory = await fixture.CreateFactoryAsync(environment, applyMigrations: apply);
        _ = factory.Server; // starts the host

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PingraDbContext>();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(Ct));
        Assert.True(await db.SchemaInfo.AnyAsync(Ct));
    }

    [Theory]
    [InlineData("Production", null)]
    [InlineData("Development", false)]
    public async Task Migrations_are_not_applied_when_disabled(string environment, bool? apply)
    {
        await using var factory = await fixture.CreateFactoryAsync(environment, applyMigrations: apply);
        _ = factory.Server;

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PingraDbContext>();
        Assert.Empty(await db.Database.GetAppliedMigrationsAsync(Ct));
        Assert.NotEmpty(await db.Database.GetPendingMigrationsAsync(Ct));
    }
}
