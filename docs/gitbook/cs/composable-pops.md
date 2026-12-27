---
description: Chain abilities in one run
icon: diagram-project
---

# Composable Pops

A [Pop](../../platform/pop.md) describes what to run. Pass one wherever an ability name goes:

```csharp
var pop = new Pop
{
    Components =
    [
        new InferenceComponent
        {
            Ability = "eyepop.person:latest",
            Forward = new PopForward
            {
                Operator = new PopForwardOperator { Type = OperatorType.Crop },
                Targets = [new InferenceComponent { Ability = "eyepop.person.2d-body-points:latest" }],
            },
        },
    ],
};

Result result = await eyepop.RunAsync(pop, photo);
```

This finds each person, crops them and finds the points of their body.
