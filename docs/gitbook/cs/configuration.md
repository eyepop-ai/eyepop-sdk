---
description: The API key
icon: gear
---

# Configuration

Set `EYEPOP_API_KEY` in your server environment. API keys are secrets: keep them out of client apps and public repositories.

`EyePopOptions` overrides the environment:

```csharp
var eyepop = new EyePopClient(new EyePopOptions { ApiKey = apiKey });
```
