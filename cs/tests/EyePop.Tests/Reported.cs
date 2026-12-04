using EyePop.Core;
using EyePop.Protocol;
using EyePop.Shell;
using Xunit;

namespace EyePop.Tests;

internal static class Reported
{
    public static T Ok<T>(Outcome<T> outcome) => Assert.IsType<Outcome<T>.Ok>(outcome).Value;

    public static TFailure Failed<T, TFailure>(Outcome<T> outcome) where TFailure : Failure =>
        Assert.IsType<TFailure>(Assert.IsType<Outcome<T>.Failed>(outcome).Failure);
}
