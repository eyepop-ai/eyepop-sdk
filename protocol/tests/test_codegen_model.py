import pytest

from codegen import generate
from codegen.model import Always, Key, Tag, Variant, parse
from conftest import holder, loose, schema, schema_error


def thing(**properties) -> dict:
    return schema("thing", {"type": "object", "properties": {"id": {"type": "string"}, **properties}, "required": ["id"]})


def rejects(schemas: dict, kind: str, location: str, message: str | None = None) -> None:
    with schema_error(kind, location, message):
        parse(schemas, ())


def variant(properties: dict, required: list[str], closed: bool = True) -> dict:
    body = {"type": "object", "properties": {key: {"type": "string"} if prop is None else prop for key, prop in properties.items()}, "required": required}
    return body | {"additionalProperties": False} if closed else body


def either(**variants) -> dict:
    return {"either": schema("either", {"oneOf": [{"$ref": f"{n}.json"} for n in variants]}), **variants}


def raw(excluded: str = "a") -> dict:
    return variant({"type": {"type": "string", "not": {"const": excluded}}}, ["type"])


def prop(value) -> dict:
    """A thing with one more property, `other`."""
    return {"thing": thing(other=value)}


def body(**keywords) -> dict:
    """A thing with these keywords set on the object itself."""
    return {"thing": thing() | keywords}


def union(name: str, *variants: str) -> dict:
    return schema(name, {"oneOf": [{"$ref": f"{n}.json"} for n in variants]})


def number(name: str, key: str = "x", **keywords) -> dict:
    return schema(name, {"type": "object", "properties": {key: {"type": "number"}}, **keywords})


def keyed(others: dict) -> dict:
    return either(k1=variant({"k1": None, "z": None}, ["k1", "z"]), **others)


def tolerant(ref: str, value=True, **others) -> dict:
    return {"holder": holder({"$ref": ref, "x-tolerant": value}), **others}


NAME = schema("name", {"type": "string"})


REJECTED = [
    pytest.param({"thing": thing(count={"type": "integer", "maximum": 10})}, "unsupported_keyword", "thing.json#/properties/count", None, id="unknown keyword maximum on a value"),
    pytest.param({"thing": thing(count={"type": "integer", "pattern": "^a"})}, "unsupported_keyword", "thing.json#/properties/count", None, id="unknown keyword pattern on a value"),
    pytest.param({"thing": thing(count={"type": "integer", "maxLength": 3})}, "unsupported_keyword", "thing.json#/properties/count", None, id="unknown keyword maxLength on a value"),
    pytest.param({"thing": thing(count={"type": "integer", "format": "uuid"})}, "unsupported_keyword", "thing.json#/properties/count", None, id="unknown keyword format on a value"),
    pytest.param({"thing": thing(count={"type": "integer", "multipleOf": 2})}, "unsupported_keyword", "thing.json#/properties/count", None, id="unknown keyword multipleOf on a value"),
    pytest.param({"thing": thing(count={"type": "integer", "minItems": 1})}, "unsupported_keyword", "thing.json#/properties/count", None, id="unknown keyword minItems on a value"),
    pytest.param({"either": schema("either", {"oneOf": [{"$ref": "thing.json"}], "discriminator": {}}), "thing": thing()}, "unsupported_keyword", "either.json#", None, id="unknown keyword on a union"),
    pytest.param({"thing": thing(count={"type": "integer", "minLength": 1})}, "unsupported_keyword", "thing.json#/properties/count", None, id="a limit that does not fit the type"),
    pytest.param(prop({"const": "a", "minItems": 1}), "unsupported_keyword", "thing.json#/properties/other", None, id="stray keyword beside a const"),
    pytest.param(prop({"enum": ["a"], "minItems": 1}), "unsupported_keyword", "thing.json#/properties/other", None, id="stray keyword beside an enum"),
    pytest.param(prop({"type": "array", "items": {"type": "string"}, "minItems": 1}), "unsupported_keyword", "thing.json#/properties/other", None, id="stray keyword beside an array"),
    pytest.param(prop({"type": "object", "properties": {"x": {"type": "number"}}, "minItems": 1}), "unsupported_keyword", "thing.json#/properties/other", None, id="stray keyword beside an inline object"),
    pytest.param(prop({"$ref": "thing.json", "minimum": 1}), "unsupported_keyword", "thing.json#/properties/other", None, id="a keyword beside a ref"),
    pytest.param({"thing": thing(count={"type": ["integer", "null"]})}, "bad_type", "thing.json#/properties/count", None, id="a type array"),
    pytest.param({"thing": thing(count={"oneOf": [{"type": "integer"}, {"type": "string"}]})}, "unsupported_keyword", "thing.json#/properties/count", None, id="an inline one_of on a property"),
    pytest.param({"thing": thing(count={})}, "bad_type", "thing.json#/properties/count", None, id="a value without a type"),
    pytest.param({"thing": thing(detail={"properties": {"x": {"type": "number"}}})}, "missing_object_type", "thing.json#/properties/detail", None, id="an inline object without a type"),
    pytest.param(prop(True), "not_a_schema", "thing.json#/properties/other", None, id="a boolean property"),
    pytest.param(prop({"type": "array", "items": True}), "not_a_schema", "thing.json#/properties/other/items", None, id="boolean items"),
    pytest.param(prop({"type": "array", "items": [{"type": "string"}]}), "not_a_schema", "thing.json#/properties/other/items", None, id="tuple items"),
    pytest.param(body(allOf=[{}]), "bad_ref", "thing.json#/allOf/0", None, id="all_of without a ref"),
    pytest.param(body(allOf=[{"$ref": "base.json"}]) | {"base": number("base", allOf=[{"$ref": "thing.json"}])}, "all_of_cycle", "thing.json#/allOf", None, id="an all_of cycle"),
    pytest.param({"thing": thing(tags={"type": "array"})}, "missing_items", "thing.json#/properties/tags", None, id="an array without items"),
    pytest.param(prop({"$ref": "thing"}), "bad_ref", "thing.json#/properties/other", None, id="a ref that does not end in json"),
    pytest.param(body(type="string"), "bad_object_type", "thing.json#", None, id="a type other than object beside properties"),
    pytest.param(body(oneOf=[{"required": ["id"]}, {"required": ["url"]}]), "unknown_required", "thing.json#", None, id="a one_of selector key that is not a property"),
    pytest.param(prop({"$ref": "missing.json"}), "bad_ref", "thing.json#/properties/other", None, id="a ref to a missing schema"),
    pytest.param({"thing": thing(version={"const": 1})}, "bad_const", "thing.json#/properties/version", None, id="a const that is not a string"),
    pytest.param({"thing": thing(level={"enum": [1, 2]})}, "bad_enum", "thing.json#/properties/level", None, id="an enum that is not strings"),
    pytest.param(body(oneOf=[{"required": ["id"]}, {"properties": {"id": {"const": "x"}}}]), "bad_one_of", "thing.json#/oneOf/1", None, id="a one_of beside properties that is not a key selector"),
    pytest.param(body(required=["id", "idd"]), "unknown_required", "thing.json#", None, id="a required key that is not a property"),
    pytest.param(body(allOf=[{"$ref": "name.json"}]) | {"name": NAME}, "bad_all_of", "thing.json#/allOf/0", None, id="all_of a schema that is not an object"),
    pytest.param({"either": union("either", "name"), "name": NAME}, "variant_not_object", "either.json#/oneOf/0", None, id="a union variant that is not an object"),
    pytest.param({"either": schema("either", {"oneOf": [{"type": "object", "properties": {"x": {"type": "number"}}}]})}, "unnamed_variant", "either.json#/oneOf/0", None, id="an inline union variant without a name"),
    pytest.param(either(a=variant({"type": {"const": "x"}}, ["type"]), b=variant({"type": {"const": "x"}, "q": None}, ["type", "q"])), "duplicate_tag", "either.json#/oneOf/1", None, id="two variants with one tag"),
    pytest.param(either(a=variant({"type": {"const": "a"}, "x": None}, ["x"]), b=variant({"type": {"const": "b"}}, ["type"])), "tag_not_required", "either.json#/oneOf/0", None, id="a tag that is not required"),
    pytest.param(either(a=raw("x"), b=raw("y")), "duplicate_open_type", "either.json#/oneOf/1", None, id="two variants with an open type"),
    pytest.param(either(a=variant({"type": {"const": "a"}, "x": None}, ["type", "x"]), b=variant({"type": {"const": "b"}}, ["type"]), raw=variant({"type": {"type": "string"}}, ["type"])), "open_type_accepts_tag", "either.json#/oneOf/2", None, id="an open type without a not"),
    pytest.param(either(a=variant({"type": {"const": "a"}, "x": None}, ["type", "x"]), b=variant({"type": {"const": "b"}}, ["type"]), raw=variant({"type": {"type": "string", "not": {"const": "a"}}}, ["type"])), "open_type_accepts_tag", "either.json#/oneOf/2", None, id="an open type that excludes one of two tags"),
    pytest.param(either(a=variant({"type": {"const": "a"}, "x": None}, ["type", "x"]), b=variant({"type": {"const": "b"}}, ["type"]), raw=variant({"type": {"enum": ["a", "c"]}}, ["type"])), "open_type_accepts_tag", "either.json#/oneOf/2", None, id="an open type with a tag in its enum"),
    pytest.param(either(o=variant({"type": {"type": "string"}}, ["type"]), a=variant({"type": {"const": "a"}}, ["type"])), "open_type_accepts_tag", "either.json#/oneOf/0", None, id="an open type before a tag it accepts"),
    pytest.param({"either": union("either", "k", "k"), "k": variant({"k": None}, ["k"])}, "duplicate_variant", "either.json#/oneOf/1", None, id="a variant listed twice"),
    pytest.param(either(a=variant({"x": None}, ["x"]), b=variant({"x": None, "y": None}, ["y"])), "no_own_key", "either.json#/oneOf/0", None, id="a key that is only a property of another variant"),
    pytest.param(either(a=variant({"x": None}, []), b=variant({"y": None}, ["y"])), "no_required_key", "either.json#/oneOf/0", None, id="a variant with no required key"),
    pytest.param(keyed({"k2": variant({"k2": None}, ["k2"], closed=False)}), "unclosed_variant", "either.json#/oneOf/0", "and K2 does not", id="a key selector beside an unclosed key variant"),
    pytest.param(keyed({"t": variant({"type": {"const": "t"}}, ["type"], closed=False)}), "unclosed_variant", "either.json#/oneOf/0", "and T does not", id="a key selector beside an unclosed tagged variant"),
    pytest.param(keyed({"raw": variant({"type": None}, ["type"], closed=False)}), "unclosed_variant", "either.json#/oneOf/0", "and Raw does not", id="a key selector beside an unclosed open type variant"),
    pytest.param(either(t=variant({"type": {"const": "t"}}, ["type"]), k=variant({"k": None}, ["k"], closed=False)), "unclosed_variant", "either.json#/oneOf/1", None, id="a key selector whose own variant is unclosed"),
    pytest.param({"thing": thing(detail={"type": "object", "properties": {"x": {"type": "number"}}}), "thingDetail": number("thingDetail", "y")}, "duplicate_type", "thingDetail.json#", None, id="two object types with one name"),
    pytest.param({"thing": thing(level={"enum": ["a"]}, levels={"type": "array", "items": {"enum": ["b"]}})}, "duplicate_type", "thing.json#", None, id="two enums with one name"),
    pytest.param({"thing": thing(either={"type": "object", "properties": {"x": {"type": "number"}}}), "thingEither": union("thingEither", "other"), "other": schema("other", {"type": "object", "properties": {"type": {"const": "other"}}})}, "duplicate_type", "thing.json#", None, id="an object named like a union"),
    pytest.param(prop({"type": "object", "additionalProperties": {"type": "integer"}}), "restricted_keyword", "thing.json#/properties/other", None, id="an ignored keyword in another form, typed map"),
    pytest.param(prop({"type": "integer", "not": {"const": "x"}}), "restricted_keyword", "thing.json#/properties/other", None, id="an ignored keyword in another form, not on an integer"),
    pytest.param(prop({"type": "string", "not": {"enum": ["x"]}}), "restricted_keyword", "thing.json#/properties/other", None, id="an ignored keyword in another form, not of an enum"),
    pytest.param(prop({"type": "string", "not": {"const": 1}}), "restricted_keyword", "thing.json#/properties/other", None, id="an ignored keyword in another form, not of a number const"),
    pytest.param({"thing": thing(level={"enum": ["low", "high"], "x-valueDescriptions": {"low": "not much"}})}, "bad_value_descriptions", "thing.json#/properties/level", None, id="an enum value without a description"),
    pytest.param(tolerant("loose.json", False, loose=loose()), "bad_tolerant", "holder.json#/properties/part", None, id="x-tolerant that is not true"),
    pytest.param(tolerant("name.json", name=NAME), "bad_tolerant", "holder.json#/properties/part", None, id="x-tolerant beside a ref to a scalar"),
    pytest.param(tolerant("thing.json", thing=thing()), "tolerant_required", "holder.json#/properties/part", None, id="x-tolerant on an object with a required member"),
    pytest.param(tolerant("child.json", child=schema("child", {"allOf": [{"$ref": "thing.json"}], "type": "object", "properties": {"note": {"type": "string"}}}), thing=thing()), "tolerant_required", "holder.json#/properties/part", None, id="x-tolerant on an object whose base requires a member"),
    pytest.param(either(a=variant({"id": None}, ["id"]), b=variant({"id": None}, ["id"])), "no_own_key", "either.json#/oneOf/0", None, id="a key required by another variant"),
    pytest.param({"thing": schema("thing", {"type": "object", "properties": []})}, "bad_properties", "thing.json#/properties", None, id="properties that are not an object"),
    pytest.param({"thing": thing(tree={"$ref": "tree.json"}), "tree": schema("tree", {"type": "array", "items": {"$ref": "tree.json"}})}, "ref_cycle", "thing.json#/properties/tree", None, id="a ref cycle used from a property"),
    pytest.param({"thing": thing(level={"enum": []})}, "bad_enum", "thing.json#/properties/level", None, id="an empty enum"),
]


@pytest.mark.parametrize("schemas, kind, location, message", REJECTED)
def test_a_schema_the_model_cannot_express_is_rejected(schemas, kind, location, message):
    rejects(schemas, kind, location, message)


def dispatch(schemas: dict) -> tuple[Variant, ...]:
    return parse(schemas, ()).unions[0].variants


def test_a_union_tries_tags_and_keys_in_schema_order_and_the_open_type_last():
    a = variant({"type": {"const": "a"}}, ["type"])
    k = variant({"k": None}, ["k"])

    assert dispatch(either(raw=raw(), a=a, k=k)) == (Variant("A", Tag("a")), Variant("K", Key("k")), Variant("Raw", Always()))


def test_an_enum_type_without_a_sibling_tag_is_the_open_type():
    a = variant({"type": {"const": "a"}}, ["type"])

    assert dispatch(either(a=a, raw=variant({"type": {"enum": ["b", "c"]}}, ["type"]))) == (Variant("A", Tag("a")), Variant("Raw", Always()))


def test_the_selector_is_the_first_required_key_by_name_that_no_other_variant_has():
    a = variant({"c": None, "f": None, "d": None}, ["f", "d", "c"])
    b = variant({"c": None, "y": None}, ["y"])

    assert dispatch(either(a=a, b=b)) == (Variant("A", Key("d")), Variant("B", Key("y")))


@pytest.mark.parametrize("keyword", ["const", "enum"])
def test_a_string_type_beside_const_or_enum_is_accepted_and_changes_nothing(keyword):
    plain = {"const": "a"} if keyword == "const" else {"enum": ["a"]}

    assert parse({"thing": thing(level={"type": "string", **plain})}, ()) == parse({"thing": thing(level=plain)}, ())


def test_a_description_changes_only_the_csharp_and_node_output():
    described = generate({"thing": thing(name={"type": "string", "description": "what it is called"})}, (), None)
    plain = generate({"thing": thing(name={"type": "string"})}, (), None)

    assert {lang for lang in plain if described[lang] != plain[lang]} == {"csharp", "node"}


def test_csharp_documents_a_type_its_property_and_its_enum_values_from_the_descriptions():
    schema_ = {"thing": thing(name={"type": "string", "description": "what <it> is called"}, level={"enum": ["low", "high"], "x-valueDescriptions": {"low": "not much", "high": "a lot"}}) | {"description": "A thing."}}

    source = generate(schema_, (), None)["csharp"]

    assert "/// <summary>A thing.</summary>" in source
    assert '/// <param name="Name">what &lt;it&gt; is called</param>' in source
    assert "/// <summary>not much</summary>\n    Low," in source


def test_csharp_prefixes_every_line_of_a_multiline_description():
    source = generate({"thing": thing(name={"type": "string", "description": "first\nsecond"})}, (), None)["csharp"]

    assert '/// <param name="Name">first\n/// second</param>' in source


@pytest.mark.parametrize(
    "keyword, value, at",
    [
        ("additionalProperties", True, "object"),
        ("title", "a thing", "value"),
        ("$comment", "a note", "object"),
        ("examples", ["a"], "value"),
        ("deprecated", True, "value"),
        ("default", "a", "value"),
        ("readOnly", True, "value"),
        ("writeOnly", True, "value"),
    ],
)
def test_ignored_keywords_and_annotations_are_accepted_and_change_nothing(keyword, value, at):
    plain = thing(name={"type": "string"})
    marked = thing(name={"type": "string"})
    (marked if at == "object" else marked["properties"]["name"])[keyword] = value

    assert parse({"thing": marked}, ()) == parse({"thing": plain}, ())


def test_the_model_lists_every_enum_sorted_by_name_including_array_items():
    other = schema("other", {"type": "object", "properties": {"mode": {"enum": ["on", "off"]}}})
    things = thing(level={"enum": ["low"]}, tags={"type": "array", "items": {"enum": ["a"]}}, name={"type": "string"})

    assert [e.name for e in parse({"thing": things, "other": other}, ()).enums] == ["OtherMode", "ThingLevel", "ThingTag"]


def test_an_enum_value_is_named_by_its_alphanumeric_parts_each_capitalised():
    (enum,) = parse({"thing": thing(level={"enum": ["low-power", "high_speed", "x2", "--odd", "Max"]})}, ()).enums

    assert enum.value_names == ("LowPower", "HighSpeed", "X2", "Odd", "Max")
