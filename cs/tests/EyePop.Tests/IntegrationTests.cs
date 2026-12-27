using Xunit;

namespace EyePop.Tests;

public class IntegrationTests
{
    private const string Ability = "eyepop.person:latest";

    private static async Task<byte[]> PeoplePhotoAsync()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("EYEPOP_API_KEY")), "EYEPOP_API_KEY is not set");
        var path = Path.Combine(AppContext.BaseDirectory, "people.jpg");
        return await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
    }

    [Fact(Timeout = 60_000)]
    public async Task Finds_the_nine_people_in_a_photo_by_a_new_inference()
    {
        var photo = await PeoplePhotoAsync();
        var client = new EyePopClient();

        var result = await client.RunAsync(Ability, photo, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(9, result.Predictions[0].Objects!.Count);
        Assert.True(result.ComputeUnits > 0);
    }

    [Fact(Timeout = 60_000)]
    public async Task A_wrong_API_key_throws_unauthorized()
    {
        var photo = await PeoplePhotoAsync();
        var client = new EyePopClient(new EyePopOptions { ApiKey = "wrong" });

        var failure = await Assert.ThrowsAsync<EyePopException>(
            () => client.RunAsync(Ability, photo, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(ErrorCode.Unauthorized, failure.Code);
    }
}
