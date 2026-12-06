using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pingra.Application.Common;
using Pingra.Application.Organizations;

namespace Pingra.Infrastructure.Persistence.RowSecurity;

/// <summary>
/// Tells PostgreSQL who this scope acts for, so that the policies of row level security apply (ADR 0020). Before a command runs,
/// the session settings of its connection are brought in line with the tenant, the user, the presented invitation and the system
/// access of the scope; only when they changed, so a request usually pays one extra statement per connection it opens.
/// Settings are unknown again after a connection was opened (it may come from the pool with anything on it) and after a
/// rollback (which takes back settings made inside the transaction).
/// </summary>
public sealed class RowSecuritySession(
    ICurrentTenant tenant, ICurrentUser user, IPresentedInvitation invitation, SystemAccess system)
    : DbCommandInterceptor, IDbConnectionInterceptor, IDbTransactionInterceptor
{
    private const string Statement =
        """
        SELECT set_config('pingra.tenant_id', @tenant, false), set_config('pingra.user_id', @user, false),
               set_config('pingra.user_email', @email, false), set_config('pingra.invitation', @invitation, false),
               set_config('pingra.system', @system, false)
        """;

    private Settings? _applied;

    /// <summary>How often settings were sent; for tests of the cost.</summary>
    public int Applied { get; private set; }

    private Settings Current => new(
        tenant.OrganizationId?.ToString() ?? string.Empty,
        user.Id?.ToString() ?? string.Empty,
        user.NormalizedEmail ?? string.Empty,
        invitation.TokenHash ?? string.Empty,
        system.IsOpen ? "on" : string.Empty);

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Apply(command);
        return result;
    }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        await ApplyAsync(command, cancellationToken);
        return result;
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Apply(command);
        return result;
    }

    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        await ApplyAsync(command, cancellationToken);
        return result;
    }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        Apply(command);
        return result;
    }

    public override async ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        await ApplyAsync(command, cancellationToken);
        return result;
    }

    public void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) => _applied = null;

    public Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        _applied = null;
        return Task.CompletedTask;
    }

    public void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) => _applied = null;

    public Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        _applied = null;
        return Task.CompletedTask;
    }

    public void RolledBackToSavepoint(DbTransaction transaction, TransactionEventData eventData) => _applied = null;

    public Task RolledBackToSavepointAsync(DbTransaction transaction, TransactionEventData eventData, CancellationToken cancellationToken = default)
    {
        _applied = null;
        return Task.CompletedTask;
    }

    public void TransactionFailed(DbTransaction transaction, TransactionErrorEventData eventData) => _applied = null;

    public Task TransactionFailedAsync(DbTransaction transaction, TransactionErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        _applied = null;
        return Task.CompletedTask;
    }

    private void Apply(DbCommand command)
    {
        if (Prepare(command) is { } settings)
        {
            using (settings.Command)
            {
                settings.Command.ExecuteNonQuery();
            }

            Done(settings.Values);
        }
    }

    private async Task ApplyAsync(DbCommand command, CancellationToken cancellationToken)
    {
        if (Prepare(command) is { } settings)
        {
            await using (settings.Command)
            {
                await settings.Command.ExecuteNonQueryAsync(cancellationToken);
            }

            Done(settings.Values);
        }
    }

    private (DbCommand Command, Settings Values)? Prepare(DbCommand command)
    {
        var current = Current;
        if (current == _applied || command.Connection is not { } connection)
        {
            return null;
        }

        var set = connection.CreateCommand();
        set.Transaction = command.Transaction;
        set.CommandText = Statement;
        Add(set, "tenant", current.Tenant);
        Add(set, "user", current.User);
        Add(set, "email", current.Email);
        Add(set, "invitation", current.Invitation);
        Add(set, "system", current.System);
        return (set, current);
    }

    private void Done(Settings values)
    {
        _applied = values;
        Applied++;
    }

    private static void Add(DbCommand command, string name, string value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private sealed record Settings(string Tenant, string User, string Email, string Invitation, string System);
}
