<p align="center"><img src="docs/octo.png" alt="EyePop octopus" width="160"></p>

# EyePop SDK (Public Beta)

Client SDKs for the EyePop pipeline API. Version 5 is being written from the start, TypeScript first.

| Language | Package | Docs |
|----------|---------|------|
| C# | `EyePop.Sdk` (NuGet) | [guide for 4.0.0-pre.1](https://github.com/eyepop-ai/eyepop-sdk/blob/v4.0.0-pre.1/cs/README.md) |
| TypeScript | `@eyepop.ai/pipeline` (npm) | [guide](node/packages/pipeline/README.md), not released yet |
| Python | `eyepop` (PyPI) | not released yet |
| Go | `github.com/eyepop-ai/eyepop-sdk/go/v5` | not released yet |
| Rust | `eyepop` (crates.io) | not released yet |

## Example

A web page that finds the people in front of your webcam or in a photo you pick, with the TypeScript SDK. It needs Node 24 or later and an EyePop API key. The page asks for the key, and fills it in when a `.env.local` file at the root of the repository sets `EYEPOP_API_KEY`:

```sh
cd node
npm install
npm run browser
```

The page can take an API key because it runs only on your own machine. A page you publish passes a JWT, never an API key.
