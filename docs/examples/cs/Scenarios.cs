using System.Text.Json.Nodes;
using EyePop.Protocol;

namespace EyePop.Examples;

// One scenario is one block: its pop, then the same few lines every time. Copy a block, change the pop.
// An Ability holds a name (or a UUID), params and an id. A component that needs more, such as a categoryName or a forward tree, is a
// RawComponent: plain JSON that the SDK sends unchanged.
public static class Scenarios
{
    public static readonly (string Name, Func<Example, Task> Execute)[] All =
    [
        ("objects", Objects),
        ("keypoints", Keypoints),
        ("caption", Caption),
    ];

    // People and where they are: a box and a label for each.
    public static async Task Objects(Example example)
    {
        var pop = new Pop(new Ability("eyepop.person:latest"));

        await using var pipeline = await Pipeline.ConnectAsync(pop, cancellationToken: example.Ct);
        await using var run = pipeline.Run(example.Source);
        await foreach (var message in run.Messages().WithCancellation(example.Ct))
        {
            example.Report(message);
        }
    }

    // Body joints: find each person, then crop to the person and find the joints.
    public static async Task Keypoints(Example example)
    {
        var pop = new Pop(new RawComponent(JsonNode.Parse("""
            {
              "type": "inference",
              "ability": "eyepop.person:latest",
              "categoryName": "person",
              "confidenceThreshold": 0.5,
              "forward": {
                "operator": {
                  "type": "crop",
                  "crop": {
                    "maxItems": 128
                  }
                },
                "targets": [
                  {
                    "type": "inference",
                    "ability": "eyepop.person.2d-body-points:latest",
                    "categoryName": "2d-body-points",
                    "confidenceThreshold": 0.25
                  }
                ]
              }
            }
            """)!.AsObject()));

        await using var pipeline = await Pipeline.ConnectAsync(pop, cancellationToken: example.Ct);
        await using var run = pipeline.Run(example.Source);
        await foreach (var message in run.Messages().WithCancellation(example.Ct))
        {
            example.Report(message);
        }
    }

    // A sentence describing the image, from a vision language model.
    public static async Task Caption(Example example)
    {
        var pop = new Pop(new RawComponent(JsonNode.Parse("""
            {
              "type": "inference",
              "ability": "eyepop.vlm.image:latest",
              "categoryName": "description",
              "params": {
                "prompt": "Describe the scene in one sentence."
              }
            }
            """)!.AsObject()));

        await using var pipeline = await Pipeline.ConnectAsync(pop, cancellationToken: example.Ct);
        await using var run = pipeline.Run(example.Source);
        await foreach (var message in run.Messages().WithCancellation(example.Ct))
        {
            example.Report(message);
        }
    }

    // Any pop you have: --pop pop.json. PopFile says what the file holds.
    public static async Task Custom(Example example, string path)
    {
        var pop = PopFile.Parse(File.ReadAllText(path));

        await using var pipeline = await Pipeline.ConnectAsync(pop, cancellationToken: example.Ct);
        await using var run = pipeline.Run(example.Source);
        await foreach (var message in run.Messages().WithCancellation(example.Ct))
        {
            example.Report(message);
        }
    }
}
