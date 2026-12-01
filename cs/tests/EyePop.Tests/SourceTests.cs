using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

public class SourceTests
{
    private static ErrorKind KindOf(Action refused) => Assert.Throws<EyePopException>(refused).Kind;

    [Fact]
    public void A_negative_length_is_refused() =>
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => UploadContent.FromStream(() => new MemoryStream(), -1)));

    [Fact]
    public void An_upload_without_a_content_type_is_refused() =>
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => new Media.Upload("", UploadContent.FromBytes(new byte[1]))));

    [Fact]
    public void A_group_without_members_is_refused() =>
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => new Media.Group(Array.Empty<Media.Member>())));

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void A_url_without_an_address_is_refused(string address) =>
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => new Media.Url(address)));

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void An_asset_without_a_uuid_is_refused(string uuid) =>
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => new Media.Asset(uuid)));

    [Fact]
    public void An_upload_without_content_is_refused() =>
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => new Media.Upload("image/png", null!)));

    [Fact]
    public void A_group_without_a_member_list_is_refused() =>
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => new Media.Group(null!)));

    [Fact]
    public void A_group_with_a_null_member_is_refused() =>
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => new Media.Group(new Media.Member[] { new Media.Url("https://a"), null! })));

    [Fact]
    public void A_source_without_media_is_refused() =>
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => new Source(null!)));

    [Fact]
    public void A_group_keeps_its_members_in_order()
    {
        var members = new Media.Member[] { new Media.Url("https://a"), new Media.Upload("image/png", UploadContent.FromBytes(new byte[1])) };

        Assert.Equal(members, new Media.Group(members).Members);
    }

}
