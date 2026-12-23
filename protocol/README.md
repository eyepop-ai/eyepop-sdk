# Pipeline socket protocol

JSON Schemas for the messages on the EyePop pipeline WebSocket, and the commands that turn them into types for the SDKs.

1. Edit `schema/`.
2. Run `task protocol:generate`.
3. Commit the schemas and the generated types. CI fails if they do not match.

TypeScript uses `json-schema-to-typescript` and Python uses `datamodel-code-generator`. The Go, Rust and C# types are not generated from here yet.
