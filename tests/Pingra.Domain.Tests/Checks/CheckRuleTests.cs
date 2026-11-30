using Pingra.Domain.Checks;
using Pingra.Domain.Monitors;

namespace Pingra.Domain.Tests.Checks;

public sealed class CheckRuleTests
{
    private static CheckExpectations Expect(
        string status = "200-299", int? maxMs = null, string? contains = null, MonitorMethod method = MonitorMethod.GET) =>
        new(method, ExpectedStatus.FromStorage(status), maxMs, contains);

    private static CheckObservation Saw(int status = 200, int ms = 50, string? body = null) => new(status, ms, body);

    [Theory]
    [InlineData("200-299", 200, true)]
    [InlineData("200-299", 299, true)]
    [InlineData("200-299", 300, false)]
    [InlineData("200-299", 199, false)]
    [InlineData("301", 301, true)]
    [InlineData("200,404", 404, true)]
    public void Status(string expected, int actual, bool success)
    {
        var failure = new ExpectedStatusRule().Check(Expect(expected), Saw(actual));
        Assert.Equal(success, failure is null);
        Assert.True(success || (failure!.Type == CheckErrorType.UnexpectedStatus && failure.Message.Contains($"{actual}", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(null, 60_000, true)]
    [InlineData(100, 99, true)]
    [InlineData(100, 100, true)]
    [InlineData(100, 101, false)]
    public void Response_time(int? max, int actual, bool success) =>
        Assert.Equal(success ? null : CheckErrorType.TooSlow, new MaxResponseTimeRule().Check(Expect(maxMs: max), Saw(ms: actual))?.Type);

    [Theory]
    [InlineData(null, null, true)]
    [InlineData(null, "anything", true)]
    [InlineData("ok", "all ok here", true)]
    [InlineData("ok", "ok", true)]
    [InlineData("ok", "OK", false)]
    [InlineData("ok", "", false)]
    [InlineData("ok", null, false)]
    public void Body_contains(string? expected, string? body, bool success) =>
        Assert.Equal(success ? null : CheckErrorType.BodyMismatch, new BodyContainsRule().Check(Expect(contains: expected), Saw(body: body))?.Type);

    [Fact]
    public void Body_contains_is_ignored_for_head() =>
        Assert.Null(new BodyContainsRule().Check(Expect(contains: "ok", method: MonitorMethod.HEAD), Saw(body: null)));

    [Fact]
    public void Messages_never_contain_the_expected_text_or_the_body()
    {
        var failure = new BodyContainsRule().Check(Expect(contains: "expected-secret"), Saw(body: "body-secret"))!;
        Assert.DoesNotContain("secret", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("body-secret", Saw(body: "body-secret").ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Messages_are_short_and_have_no_control_characters()
    {
        Assert.Equal(200, new CheckFailure(CheckErrorType.Connect, new string('x', 500)).Message.Length);
        Assert.Equal("a  b c", new CheckFailure(CheckErrorType.Connect, "a\r\nb\0c").Message);
        var longest = string.Join(',', Enumerable.Range(0, 10).Select(i => $"{100 + i}-{500 + i}"));
        Assert.True(new ExpectedStatusRule().Check(Expect(longest), Saw(599))!.Message.Length <= 200);
    }

    [Fact]
    public void The_evaluator_reports_the_first_rule_that_fails_and_keeps_the_measurement()
    {
        var evaluator = new CheckEvaluator([new ExpectedStatusRule(), new MaxResponseTimeRule(), new BodyContainsRule()]);
        var expectations = Expect(maxMs: 100, contains: "ok");

        var status = evaluator.Evaluate(expectations, Saw(500, 500, "no"));
        Assert.Equal((false, 500, 500, CheckErrorType.UnexpectedStatus), (status.Success, status.StatusCode, status.ResponseMs, status.Failure?.Type));
        Assert.Equal(CheckErrorType.TooSlow, evaluator.Evaluate(expectations, Saw(200, 500, "no")).Failure?.Type);
        Assert.Equal(CheckErrorType.BodyMismatch, evaluator.Evaluate(expectations, Saw(200, 50, "no")).Failure?.Type);

        var success = evaluator.Evaluate(expectations, Saw(200, 50, "ok"));
        Assert.Equal((true, 200, 50, (CheckFailure?)null), (success.Success, success.StatusCode, success.ResponseMs, success.Failure));
    }

    [Fact]
    public void A_new_rule_is_a_new_class()
    {
        var outcome = new CheckEvaluator([new ExpectedStatusRule(), new Teapot()]).Evaluate(Expect("100-599"), Saw(418));
        Assert.Equal("teapot", outcome.Failure?.Message);
    }

    [Fact]
    public void A_failure_without_an_answer_has_no_measurement()
    {
        var outcome = CheckOutcome.Failed(new CheckFailure(CheckErrorType.Dns, "x"));
        Assert.Equal((false, (int?)null, (int?)null), (outcome.Success, outcome.StatusCode, outcome.ResponseMs));
    }

    private sealed class Teapot : ICheckRule
    {
        public CheckFailure? Check(CheckExpectations expectations, CheckObservation observation) =>
            observation.StatusCode == 418 ? new CheckFailure(CheckErrorType.UnexpectedStatus, "teapot") : null;
    }
}
