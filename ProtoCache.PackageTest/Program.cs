using Pb = ProtoCache.Tests.pb;
using Pc = ProtoCache.Tests.pc;
using static ProtoCache.ProtoCache;

// C++ c1d594f, short_alias.proto with '_' in place of '_x_' and the values below.
var cpp = Convert.FromHexString(
    "001D540008010000090000000000000004010000130000002F00000043000000" +
    "2A00000002000050F49A1850F3FFFCFFFFFFFFFF0800000004010000F9FFFFFF" +
    "0400000009000000020000000700000006000000CBE32320FDFFFFFF09000000" +
    "0000005007000000010000A007000000000000000900000000000000");
Check(new Pc.AliasHolder(cpp));

var source = new Pb.AliasHolder {
    Revision = 42,
    Flags = new Pb.BoolAlias { X = { true, false } },
    Rows = { new Pb.BoolAlias(), new Pb.BoolAlias { X = { true } } },
    Entries = {
        { -7, new Pb.BoolAlias { X = { false } } },
        { 8, new Pb.BoolAlias { X = { true } } }
    },
    LongRows = { new Pb.LongAlias(), new Pb.LongAlias { X = { -12345678901L } } },
    MapRows = { new Pb.LongMapAlias(), new Pb.LongMapAlias { X = { { 7, 9 } } } }
};
byte[] output = Serialize(source);
Check(new Pc.AliasHolder(output));

// Optionally export the current writer's output for manual verification in C++.
if (args.Length == 1) File.WriteAllBytes(args[0], output);
Console.WriteLine("Package read the C++ fixture and round-tripped the same values.");

static void Check(Pc.AliasHolder root) {
    if (root.Revision != 42 || root.Flags.Size != 2 || !root.Flags.Get(0) || root.Flags.Get(1)
        || root.Rows.Size != 2 || root.Rows.Get(0).Size != 0
        || root.Rows.Get(1).Size != 1 || !root.Rows.Get(1).Get(0)
        || root.LongRows.Size != 2 || root.LongRows.Get(0).Size != 0
        || root.LongRows.Get(1).Size != 1 || root.LongRows.Get(1).Get(0) != -12345678901L)
        throw new InvalidDataException("Unexpected optional or array value.");

    // Map slots and seeds can differ between runs.
    int left = root.Entries.Find(-7), right = root.Entries.Find(8);
    if (root.Entries.Size != 2 || left < 0 || right < 0
        || root.Entries.Value(left).Size != 1 || root.Entries.Value(left).Get(0)
        || root.Entries.Value(right).Size != 1 || !root.Entries.Value(right).Get(0))
        throw new InvalidDataException("Unexpected boolean alias in map.");

    if (root.MapRows.Size != 2 || root.MapRows.Get(0).Size != 0)
        throw new InvalidDataException("Expected an empty map followed by a populated map.");
    var map = root.MapRows.Get(1);
    if (map.Size != 1 || map.Key(0) != 7 || map.Value(0) != 9)
        throw new InvalidDataException("Unexpected map entry.");
}
