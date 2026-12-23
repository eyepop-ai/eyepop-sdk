# Pipeline socket protocol

JSON Schema (draft 2020-12) for the messages on the pipeline socket: `GET /api/v1/pipeline`, subprotocol `eyepop.v1`.

- `schema/` holds the schemas that each SDK generates its types from. `public.json` names the types exposed publicly.
- `examples/valid/` shows real messages. The other files in `examples/` are test cases for the SDKs.
- `task protocol:generate` writes the types into every SDK. TypeScript uses `json-schema-to-typescript`, starting from `protocol.json`; the other languages use `scripts/codegen/`.

After a schema change, regenerate and commit the result. CI fails if the committed types do not match the schemas.
