using Xunit;

namespace EyePop.Tests;

internal static class Refusal
{
    public static ErrorKind KindOf(Action refused) => Assert.Throws<EyePopException>(refused).Kind;
}
