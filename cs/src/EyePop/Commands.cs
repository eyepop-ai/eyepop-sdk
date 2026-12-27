using System.Text.Json.Serialization;

namespace EyePop;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(SetPop), "setPop")]
[JsonDerivedType(typeof(Ping), "ping")]
[JsonDerivedType(typeof(SetSource), "setSource")]
[JsonDerivedType(typeof(Uploaded), "uploaded")]
[JsonDerivedType(typeof(StopSource), "stopSource")]
[JsonDerivedType(typeof(Quit), "quit")]
internal interface ICommand
{
    string Id { get; }
}

internal sealed record SetPop : ICommand
{
    [JsonPropertyName("id")] public required string Id { get; init; }
    [JsonPropertyName("pop")] public required Pop Pop { get; init; }
}

internal sealed record Ping : ICommand
{
    [JsonPropertyName("id")] public required string Id { get; init; }
}

internal sealed record SetSource : SourceOptions, ICommand
{
    public SetSource()
    {
    }

    public SetSource(SourceOptions options) : base(options)
    {
    }

    [JsonPropertyName("id")] public required string Id { get; init; }
    [JsonPropertyName("url")] public string? Url { get; init; }
    [JsonPropertyName("assetUuid")] public string? AssetUuid { get; init; }
    [JsonPropertyName("upload")] public SetSourceUpload? Upload { get; init; }
    [JsonPropertyName("group")] public IReadOnlyList<GroupMember>? Group { get; init; }
}

internal sealed record SetSourceUpload
{
    [JsonPropertyName("contentType")] public required string ContentType { get; init; }
}

[JsonDerivedType(typeof(GroupMemberUrl))]
[JsonDerivedType(typeof(GroupMemberUpload))]
internal abstract record GroupMember;

internal sealed record GroupMemberUrl : GroupMember
{
    [JsonPropertyName("url")] public required string Url { get; init; }
}

internal sealed record GroupMemberUpload : GroupMember
{
    [JsonPropertyName("upload")] public required GroupMemberUploadUpload Upload { get; init; }
}

internal sealed record GroupMemberUploadUpload
{
    [JsonPropertyName("contentType")] public required string ContentType { get; init; }
    [JsonPropertyName("bytes")] public long? Bytes { get; init; }
}

internal sealed record Uploaded : ICommand
{
    [JsonPropertyName("id")] public required string Id { get; init; }
    [JsonPropertyName("member")] public long? Member { get; init; }
}

internal sealed record StopSource : ICommand
{
    [JsonPropertyName("id")] public required string Id { get; init; }
}

internal sealed record Quit : ICommand
{
    [JsonPropertyName("id")] public required string Id { get; init; }
}
