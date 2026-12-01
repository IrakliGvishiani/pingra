using Pingra.Domain.Checks;

namespace Pingra.Domain.Tests.Checks;

public sealed class CheckStatisticsTests
{
    private static CheckSample Ok(int ms) => new(true, ms, null);

    private static CheckSample Fail(CheckErrorType type = CheckErrorType.Timeout, int? ms = null) => new(false, ms, type);

    [Fact]
    public void Without_results_there_is_nothing_to_calculate() =>
        Assert.Equal(new CheckStatistics(0, 0, null, null, null, null, null), CheckStatistics.Of([]));

    [Fact]
    public void Figures_of_a_few_results() => Assert.Equal(
        new CheckStatistics(4, 1, 75, 26.7, 10, 50, 50), CheckStatistics.Of([Ok(50), Ok(10), Fail(), Ok(20)]));

    [Fact]
    public void Failures_with_an_answer_have_a_time() => Assert.Equal(
        new CheckStatistics(2, 1, 50, 200, 100, 300, 300), CheckStatistics.Of([Ok(100), Fail(CheckErrorType.UnexpectedStatus, 300)]));

    [Fact]
    public void Without_any_answer_there_are_no_times() =>
        Assert.Equal(new CheckStatistics(2, 2, 0, null, null, null, null), CheckStatistics.Of([Fail(), Fail()]));

    [Theory]
    [InlineData(CheckErrorType.InternalError)]
    [InlineData(CheckErrorType.ConfigurationError)]
    public void Faults_of_pingra_are_not_counted(CheckErrorType type) => Assert.Equal(
        new CheckStatistics(1, 0, 100, 10, 10, 10, 10), CheckStatistics.Of([Ok(10), Fail(type), Fail(type)]));

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(19, 19)]
    [InlineData(20, 19)]
    [InlineData(21, 20)]
    [InlineData(100, 95)]
    [InlineData(101, 96)]
    [InlineData(1000, 950)]
    public void P95_is_the_nearest_rank(int count, int expected) =>
        Assert.Equal(expected, CheckStatistics.Of(Enumerable.Range(1, count).Reverse().Select(Ok)).P95Ms);

    [Theory]
    [InlineData(3, 1, 66.67)]
    [InlineData(1000, 0, 100)]
    [InlineData(100_000, 1, 99.99)]
    [InlineData(1000, 1000, 0)]
    public void Uptime_is_never_rounded_up_to_100(int total, int failures, double expected) => Assert.Equal(
        expected, CheckStatistics.Of(Enumerable.Range(0, total).Select(i => i < failures ? Fail() : Ok(1))).UptimePercent);
}
