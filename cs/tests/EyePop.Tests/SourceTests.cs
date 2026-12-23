using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Refusal;

namespace EyePop.Tests;

public class SourceTests
{
    private static readonly Dictionary<string, Action> Refused = new()
    {
        ["a negative length"] = () => UploadContent.FromStream(() => new MemoryStream(), -1),
        ["an upload without a content type"] = () => _ = new Media.Upload("", UploadContent.FromBytes(new byte[1])),
        ["an upload without content"] = () => _ = new Media.Upload("image/png", null!),
        ["a group without members"] = () => _ = new Media.Group(Array.Empty<Media.Member>()),
        ["a group without a member list"] = () => _ = new Media.Group(null!),
        ["a group with a null member"] = () => _ = new Media.Group(new Media.Member[] { new Media.Url("https://a"), null! }),
        ["a url with an empty address"] = () => _ = new Media.Url(""),
        ["a url with a blank address"] = () => _ = new Media.Url("  "),
        ["an asset with an empty uuid"] = () => _ = new Media.Asset(""),
        ["an asset with a blank uuid"] = () => _ = new Media.Asset("  "),
        ["a source without media"] = () => _ = new Source(null!),
    };

    public static TheoryData<string> RefusedNames() => new(Refused.Keys);

    [Theory]
    [MemberData(nameof(RefusedNames))]
    public void What_cannot_be_sent_is_refused_where_it_is_made(string what) => Assert.Equal(ErrorKind.InvalidConfig, KindOf(Refused[what]));
}
