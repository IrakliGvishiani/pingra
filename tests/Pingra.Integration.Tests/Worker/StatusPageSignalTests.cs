using Pingra.Domain.Checks;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Worker;

/// <summary>
/// The Worker tells status pages when an incident opens or closes (ADR 0016), after the transaction, so that a page read after
/// the signal sees the change. Checks that change nothing public send nothing.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class StatusPageSignalTests(PostgresFixture postgres) : CheckEngineTest(postgres)
{
    [Fact]
    public async Task Status_pages_hear_of_an_incident_after_it_opened_and_after_it_closed_and_of_nothing_else()
    {
        var id = await NewMonitorAsync(failures: 1);
        var node = NewNode();
        var openAtSignal = new List<long>();
        node.StatusPages.Observe = async _ => openAtSignal.Add(await CountAsync("incidents WHERE status = 'Open'"));

        async Task CheckAsync(CheckOutcome outcome)
        {
            Assert.Single(await ClaimAsync(node));
            Assert.Equal(CompletionStatus.Recorded, (await CompleteAsync(node, id, outcome)).Status);
            Time.Offset += TimeSpan.FromHours(1);
        }

        await CheckAsync(Success);
        await CheckAsync(Failure); // opens
        await CheckAsync(Failure); // the same incident
        await CheckAsync(Success); // closes
        await CheckAsync(Success);

        Assert.Equal([1L, 0L], openAtSignal);
        Assert.All(node.StatusPages.Organizations, o => Assert.Equal(OrganizationId, o));
    }
}
