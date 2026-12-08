# Pipeline socket protocol

JSON Schema (draft 2020-12) for the messages on the pipeline socket: `GET /api/v1/pipeline`, subprotocol `eyepop.v1`.

- `schema/` holds the schemas that each SDK generates its types from. `public.json` names the types exposed publicly.
- `examples/` holds validation and conformance cases for the schemas and SDKs.
- `scripts/codegen/` generates the typed bindings for each language.
