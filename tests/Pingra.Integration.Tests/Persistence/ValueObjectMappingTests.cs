using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Infrastructure.Identity;
using Pingra.Infrastructure.Persistence;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Persistence;

[Collection(PostgresCollection.Name)]
public sealed class SchemaTests(PostgresFixture postgres)
{
    private static PingraDbContext CreateContext(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<PingraDbContext>();
        builder.UsePingraPostgres(connectionString);
        return new PingraDbContext(builder.Options, new CurrentTenant(), new AnonymousUser(), new PresentedInvitation());
    }

    [Fact]
    public void The_model_snapshot_equals_the_current_model()
    {
        using var db = CreateContext(postgres.ConnectionString);
        var snapshot = db.GetService<IModelRuntimeInitializer>().Initialize(
            ((IMutableModel)db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model).FinalizeModel(), designTime: true);
        var current = db.GetService<IDesignTimeModel>().Model;

        var differences = db.GetService<IMigrationsModelDiffer>().GetDifferences(snapshot.GetRelationalModel(), current.GetRelationalModel());

        Assert.Empty(differences.Select(d => d.GetType().Name));
    }

    /// <summary>Column names, types and nullability of a migrated database against the model, value objects included.</summary>
    [Fact]
    public async Task The_migrated_schema_matches_the_model()
    {
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await postgres.NewTestDatabaseAsync(ct);
        await using var db = CreateContext(connectionString);
        await db.Database.MigrateAsync(ct);

        var expected = db.GetService<IDesignTimeModel>().Model.GetRelationalModel().Tables
            .SelectMany(t => t.Columns.Select(c => $"{t.Name}.{c.Name} {c.StoreType} {(c.IsNullable ? "null" : "not null")}"))
            .Order(StringComparer.Ordinal);

        var actual = new List<string>();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand(
            """
            SELECT c.relname || '.' || a.attname || ' ' || format_type(a.atttypid, a.atttypmod)
                   || CASE WHEN a.attnotnull THEN ' not null' ELSE ' null' END
            FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND c.relkind = 'r' AND a.attnum > 0 AND NOT a.attisdropped
              AND c.relname <> '__ef_migrations_history'
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            actual.Add(reader.GetString(0));
        }

        Assert.Equal(expected, actual.Order(StringComparer.Ordinal));
    }
}

public sealed class EmailNormalizationTests
{
    /// <summary>Stored normalized addresses were written by Identity's own normalizer and must still be found.</summary>
    [Theory]
    [InlineData("bob@example.com")]
    [InlineData("Bob.SMITH+tag@Example.com")]
    [InlineData("o'brien@example.co.uk")]
    [InlineData("zoë@example.com")]
    [InlineData("zoë@example.com")]
    [InlineData("straße@example.com")]
    [InlineData("ıİ@example.com")]
    [InlineData("ﬁx@example.com")]
    public void The_domain_rule_gives_the_same_result_as_the_default_of_Identity(string email)
    {
        var before = new UpperInvariantLookupNormalizer();
        var now = new EmailLookupNormalizer();
        Assert.Equal(before.NormalizeEmail(email), now.NormalizeEmail(email));
        Assert.Equal(before.NormalizeName(email), now.NormalizeName(email));
        Assert.Null(now.NormalizeEmail(null));
    }
}
