# Pipeline socket protocol

JSON Schema (draft 2020-12) for the messages on the pipeline socket: `GET /api/v1/pipeline`, subprotocol `eyepop.v1`.

- `schema/` holds the schemas. Every Language SDK generates its wire types from them ([ADR 0003](../docs/adr/0003-one-in-repo-generator-writes-the-protocol-types.md)). `public.json` names the types a caller may see.
- `examples/` holds the cases every Language SDK's tests replay: messages the schemas must accept or reject, decoding cases, and the behaviour fixtures of the pure core ([ADR 0007](../docs/adr/0007-behaviour-of-the-pure-core-is-authored-fixtures-every-sdk-replays.md)). `examples/behavior.schema.json` defines the fixture formats.
- `scripts/codegen/` is the generator. `model.py` defines the wire rules that every generated decoder applies.

Run `devbox run -- task` to see the tasks.
