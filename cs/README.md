# EyePop.Sdk

.NET client for the EyePop pipeline API.

> **Pre-release.** 4.x is in development and its API will change.

Start a console app:

```sh
dotnet new console -o PeopleCounter
cd PeopleCounter
dotnet add package EyePop.Sdk --prerelease
```

Replace `Program.cs` with:

```csharp
using EyePop;
using EyePop.Protocol;

var path = args.Length > 0 ? args[0] : "photo.jpg";
var environment = Environment.GetEnvironmentVariables()
    .Cast<System.Collections.DictionaryEntry>()
    .ToDictionary(e => (string)e.Key, e => (string)e.Value!);
var config = Config.FromEnvironment(environment); // reads EYEPOP_API_KEY
var pop = new Pop([new InferenceComponent(Ability: "eyepop.person:latest")]);

await using var pipeline = await Pipeline.ConnectAsync(config, pop);
var source = new Source(new Media.Upload("image/jpeg", UploadContent.FromStream(() => File.OpenRead(path))));
await foreach (var prediction in pipeline.Run(source))
{
    Console.WriteLine($"{prediction.Objects?.Count ?? 0} objects");
}
```

Run it on any JPEG:

```sh
export EYEPOP_API_KEY=<your key>
dotnet run -- path/to/photo.jpg
```

See the [C# guide](https://github.com/eyepop-ai/eyepop-sdk/blob/main/docs/cs/README.md) to get started.

Source and issues: https://github.com/eyepop-ai/eyepop-sdk
