# Pipeline socket protocol

JSON Schema (draft 2020-12) for the messages on the pipeline socket: `GET /api/v1/pipeline`, subprotocol `eyepop.v1`.

- `schema/` holds the schemas. Every Language SDK generates its wire types from them. `public.json` names the roots of the types a caller may see: every type a root reaches by `$ref` is public. `componentParams` is a root because no schema reaches it from the others.
- `examples/` holds the cases every Language SDK's tests replay: messages the schemas must accept or reject, decoding cases, and the behaviour fixtures of the pure core. `examples/behavior.schema.json` defines the fixture formats.
- `scripts/codegen/` is the generator. `model.py` defines the wire rules that every generated decoder applies. `scripts/codegen/runtime/` holds the support code each emitter writes ahead of the generated types, one real file per language.

Run `devbox run -- task` to see the tasks.
