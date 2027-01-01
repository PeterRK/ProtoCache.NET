# ProtoCache .NET

ProtoCache is a flat binary cache format generated from
[Proto3 schemas](https://protobuf.dev/programming-guides/proto3/). It supports
direct field access without first materializing a complete object graph and
includes compact map support.

|  | Protobuf | ProtoCache | FlatBuffers |
|:-------|----:|----:|----:|
| Data Size | 574B | 780B | 1296B |
| Decode + Traverse | 2805ns | 1139ns | 2353ns |

The benchmark is available in
[`ProtoCache.Benchmark`](https://github.com/peterrk/ProtoCache.NET/tree/main/ProtoCache.Benchmark).
Numeric and bytes access is zero-copy. Reading strings and creating wrappers
may allocate memory.

## Requirements

- .NET 10 or later.
- `protoc` and `protoc-gen-pc.net` for code generation.

## Installation

```sh
dotnet add package ProtoCache --version 0.1.1
```

## Code generation

ProtoCache 0.1.x was paired with `protoc-gen-pc.net` from
[ProtoCache C++ v1.2.1](https://github.com/peterrk/protocache/releases/tag/v1.2.1).
For this source tree or schemas with proto3 `optional` fields, use
[the generator at c1d594f](https://github.com/peterrk/protocache/blob/c1d594ff3eb8a4e8de8890e594a018c128902a76/README.md#build-and-install)
or a compatible later version.

```sh
protoc --pc.net_out=generated schema.proto
```

The schema must specify `option csharp_namespace`. Protobuf classes and
ProtoCache accessors must use different C# namespaces because both generators
emit the schema message names. Generate the accessors from a temporary schema
copy that changes only `csharp_namespace`.

## Basic API

```csharp
using Pb = Example.Protobuf;
using Pc = Example.ProtoCache;

Pb.Main message = Pb.Main.Parser.ParseFrom(protobufBytes);
byte[] cache = global::ProtoCache.ProtoCache.Serialize(message);

var root = new Pc.Main(cache);
int count = root.Count;
ReadOnlySpan<byte> data = root.Data;
byte[] ownedData = root.Data.ToArray();
```

`ProtoCache.Serialize(Google.Protobuf.IMessage)` is the supported write path.
Reading requires generated accessors. The .NET runtime provides no dynamic
message reader. If you use a parameterless constructor, call `Init` before
reading. Keep the source buffer unchanged while using the accessor. Call
`.ToArray()` to keep an independent copy of a bytes field.

## Compatibility

Portable schema rules are defined by the C++ repository
[`schema.md`](https://github.com/peterrk/protocache/blob/c1d594ff3eb8a4e8de8890e594a018c128902a76/schema.md).
The binary layout is defined by
[`data-format.md`](https://github.com/peterrk/protocache/blob/c1d594ff3eb8a4e8de8890e594a018c128902a76/data-format.md).

The .NET binding does not guarantee Protobuf field presence, `oneof` active
cases, or deterministic map ordering. An optional scalar set to its default
may read back as absent.

### Writing with the current source tree

- Use proto3. Each ordinary message needs at least one active field. All
  values may be defaults. The writer skips deprecated fields and counts
  them toward field-number density.
- Active fields must reference available, non-deprecated types, even when
  a field is unset or a map is empty. Maps allow boolean values but reject
  boolean keys.
- A container alias must have exactly one non-deprecated repeated field,
  numbered 1, named `_` or the .NET spelling `_x_`. To retire an alias,
  deprecate the whole message.

### Reading across versions

Add fields above the highest previously published field number. Never reuse
gaps or retired numbers. Readers can access compatible fields in older sparse
messages and skip unknown fields. Writing with an older schema drops unknown
fields.

## License

[BSD 3-Clause](https://github.com/peterrk/ProtoCache.NET/blob/main/LICENSE)
