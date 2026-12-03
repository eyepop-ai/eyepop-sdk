using EyePop;
using Xunit;

namespace EyePop.Tests;

public class SdkTests
{
    [Fact]
    public void Version_is_a_plain_version_without_build_metadata()
    {
        var version = Sdk.Version();

        Assert.Matches(@"^\d+\.\d+\.\d+", version);
        Assert.DoesNotContain("+", version);
    }
}
