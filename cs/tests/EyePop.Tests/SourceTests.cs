using Xunit;
using static EyePop.Tests.Refusal;

namespace EyePop.Tests;

public class SourceTests
{
    private static readonly Dictionary<string, Action> Refused = new()
    {
        ["a negative length"] = () => _ = new Upload("image/png", () => new MemoryStream(), -1),
        ["an upload without a content type"] = () => _ = new Upload("", new byte[1]),
        ["a stream upload without a content type"] = () => _ = new Upload(" ", () => new MemoryStream()),
        ["an upload without content"] = () => _ = new Upload("image/png", (Func<Stream>)null!),
        ["a group without members"] = () => _ = new Group(),
        ["a group without a member list"] = () => _ = new Group(null!),
        ["a group with a null member"] = () => _ = new Group(new Url("https://a"), null!),
        ["a url with an empty address"] = () => _ = new Url(""),
        ["a url with a blank address"] = () => _ = new Url("  "),
        ["an asset with an empty uuid"] = () => _ = new Asset(""),
        ["an asset with a blank uuid"] = () => _ = new Asset("  "),
        ["a source without media"] = () => _ = new Source(null!),
        ["a copy of a url with a blank address"] = () => _ = new Url("https://a") with { Address = " " },
        ["a copy of an asset with a blank uuid"] = () => _ = new Asset("a") with { Uuid = " " },
        ["a copy of a group without members"] = () => _ = new Group(new Url("https://a")) with { Members = [] },
        ["a copy of an upload without a content type"] = () => _ = new Upload("image/png", new byte[1]) with { ContentType = " " },
        ["a copy of a source without media"] = () => _ = new Source(new Url("https://a")) with { Media = null! },
    };

    public static TheoryData<string> RefusedNames() => new(Refused.Keys);

    [Theory]
    [MemberData(nameof(RefusedNames))]
    public void What_cannot_be_sent_is_refused_where_it_is_made(string what) => Assert.Equal(ErrorKind.InvalidConfig, KindOf(Refused[what]));
}
