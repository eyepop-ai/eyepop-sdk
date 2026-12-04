using System.Text.Json.Nodes;
using EyePop.Protocol;

namespace EyePop.Examples;

// One scenario is one block: its pop, then the same few lines every time. Copy a block, change the pop.
// A pop is plain JSON: the typed Pop and InferenceComponent hold only id, ability (or abilityUuid) and params, and every other
// field (categoryName, forward, thresholds) passes through unchanged in the raw JSON.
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
        var pop = Pop.FromJson(JsonNode.Parse("""
            {
              "components": [
                {
                  "type": "inference",
                  "ability": "eyepop.person:latest",
                  "categoryName": "person"
                }
              ]
            }
            """));

        await using var pipeline = await Pipeline.ConnectAsync(example.Config, pop, example.Ct);
        await using var run = pipeline.Run(example.Source);
        await foreach (var message in run.Messages().WithCancellation(example.Ct))
        {
            example.Report(message);
        }
    }

    // Body joints: find each person, then crop to the person and find the joints.
    public static async Task Keypoints(Example example)
    {
        var pop = Pop.FromJson(JsonNode.Parse("""
            {
              "components": [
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
              ]
            }
            """));

        await using var pipeline = await Pipeline.ConnectAsync(example.Config, pop, example.Ct);
        await using var run = pipeline.Run(example.Source);
        await foreach (var message in run.Messages().WithCancellation(example.Ct))
        {
            example.Report(message);
        }
    }

    // A sentence describing the image, from a vision language model.
    public static async Task Caption(Example example)
    {
        var pop = Pop.FromJson(JsonNode.Parse("""
            {
              "components": [
                {
                  "type": "inference",
                  "ability": "eyepop.vlm.image:latest",
                  "categoryName": "description",
                  "params": {
                    "prompt": "Describe the scene in one sentence."
                  }
                }
              ]
            }
            """));

        await using var pipeline = await Pipeline.ConnectAsync(example.Config, pop, example.Ct);
        await using var run = pipeline.Run(example.Source);
        await foreach (var message in run.Messages().WithCancellation(example.Ct))
        {
            example.Report(message);
        }
    }

    // Any pop you have: --pop pop.json. The file holds the same JSON as the blocks above.
    public static async Task Custom(Example example, string path)
    {
        var pop = Pop.FromJson(JsonNode.Parse(File.ReadAllText(path)));

        await using var pipeline = await Pipeline.ConnectAsync(example.Config, pop, example.Ct);
        await using var run = pipeline.Run(example.Source);
        await foreach (var message in run.Messages().WithCancellation(example.Ct))
        {
            example.Report(message);
        }
    }
}
