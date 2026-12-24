# Pipeline socket protocol

JSON Schemas for the messages on the EyePop pipeline WebSocket and for the types every SDK shares, and the commands that turn them into code.

1. Edit `schema/`.
2. Run `task protocol:generate`.
3. Commit the schemas and the generated types. CI fails if they do not match.

TypeScript uses `json-schema-to-typescript` and Python uses `datamodel-code-generator`. Go, Rust and C# have no types yet.
