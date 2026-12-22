using EyePop.Protocol;
using Xunit;

namespace EyePop.Examples.Tests;

public class FailureTests
{
    [Theory]
    [InlineData(ErrorKind.ExchangeFailed, "API key")]
    [InlineData(ErrorKind.ConnectionFailed, "network")]
    [InlineData(ErrorKind.UpgradeRefused, "refused")]
    [InlineData(ErrorKind.Closed, "closed")]
    [InlineData(ErrorKind.CommandRejected, "detail")]
    [InlineData(ErrorKind.InvalidConfig, "detail")]
    public void Every_error_kind_has_a_one_line_message(ErrorKind kind, string mention)
    {
        var message = Failure.Describe(new EyePopException(kind, "detail"), 60, true);

        Assert.Contains(mention, message);
        Assert.DoesNotContain('\n', message);
    }

    [Fact]
    public void A_timeout_after_predictions_only_suggests_a_longer_timeout() =>
        Assert.Equal("timed out after 7 seconds; raise it with --timeout", Failure.Describe(new OperationCanceledException(), 7, true));

    [Fact]
    public void A_timeout_with_no_prediction_suggests_the_network() =>
        Assert.Equal(
            "timed out after 7 seconds; check your network, or raise it with --timeout",
            Failure.Describe(new OperationCanceledException(), 7, false));

    [Fact]
    public void Bad_pop_json_says_so() =>
        Assert.Equal("the pop is not valid JSON", Failure.Describe(new System.Text.Json.JsonException(), 60, true));

    [Fact]
    public void A_wrong_configuration_says_where_to_create_an_api_key() =>
        Assert.Contains("https://dashboard.eyepop.ai", Failure.Describe(new EyePopException(ErrorKind.InvalidConfig, "x")));

    [Theory]
    [InlineData("connection_failed", null, "network")]
    [InlineData("closed", null, "closed")]
    [InlineData("upgrade_refused", 503L, "HTTP 503")]
    public void The_cause_of_a_reconnect_has_a_one_line_message(string kind, long? status, string mention)
    {
        var message = Failure.Describe(new Cause(kind, status));

        Assert.Contains(mention, message);
        Assert.DoesNotContain('\n', message);
    }

    [Fact]
    public void An_example_failure_keeps_its_own_message() =>
        Assert.Equal("file not found: a.jpg", Failure.Describe(new ExampleFailure("file not found: a.jpg"), 60, true));
}
