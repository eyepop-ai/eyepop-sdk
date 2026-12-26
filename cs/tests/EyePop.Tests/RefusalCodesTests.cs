using Xunit;

namespace EyePop.Tests;

public class RefusalCodesTests
{
    [Theory]
    [InlineData(400, "account_required")]
    [InlineData(401, "unauthorized")]
    [InlineData(403, "forbidden")]
    [InlineData(429, "rate_limited")]
    [InlineData(502, "connection_failed")]
    [InlineData(503, "overloaded")]
    [InlineData(504, "connection_failed")]
    [InlineData(422, "invalid_request")]
    [InlineData(500, "internal_error")]
    public void A_refusal_without_a_code_takes_one_from_its_status(int status, string code) =>
        Assert.Equal(code, RefusalCodes.Of(status, null));

    [Theory]
    [InlineData("ability_unavailable", "ability_unavailable")]
    [InlineData("AUTH_001", "unauthorized")]
    [InlineData("Unauthorized request", "unauthorized")]
    public void A_refusal_keeps_the_error_of_its_body_only_when_it_is_a_code(string bodyError, string code) =>
        Assert.Equal(code, RefusalCodes.Of(401, bodyError));
}
