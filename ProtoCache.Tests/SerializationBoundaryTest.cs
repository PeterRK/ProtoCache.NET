// Copyright (c) 2026, Ruan Kunliang.
// Use of this source code is governed by a BSD-style
// license that can be found in the LICENSE file.
using Google.Protobuf;
using Google.Protobuf.Reflection;
using System.Reflection;

namespace ProtoCache.Tests;

public class SerializationBoundaryTest {
    [Test]
    public void MixedSlotWidthsPreserveExternalObjectOrderAcrossSections() {
        var message = new pb.Main {
            I32 = 3, I64 = 9, Str = "abcdefghijkl",
            Data = ByteString.CopyFromUtf8("12345678"), U64V = { 1, 2 }
        };
        // The string and array slots both point 20 bytes forward, past the inline slots.
        var expected = Convert.FromHexString(
            "0121D0000100000000001C00" +
            "0300000009000000000000001700000020313233343536373800000017000000" +
            "306162636465666768696A6B6C000000" +
            "0A00000001000000000000000200000000000000");
        Assert.That(ProtoCache.Serialize(message), Is.EqualTo(expected));
    }

    [Test]
    public void OversizedWordCountsAreRejectedBeforeByteConversion() {
        var allocate = typeof(ProtoCache).GetMethod("AllocateWords",
            BindingFlags.Static | BindingFlags.NonPublic)!;
        foreach (long words in new[] { Array.MaxLength / 4L + 1, 1L << 30, 1L << 32 }) {
            var error = Assert.Throws<TargetInvocationException>(() => allocate.Invoke(null, [words]));
            Assert.That(error!.InnerException, Is.TypeOf<ArgumentException>());
        }
    }

    [TestCase("")]
    [TestCase("80")]
    [TestCase("8080808010")]
    [TestCase("808080808000")]
    [TestCase("01")]
    [TestCase("0801")]
    public void InvalidByteHeadersAreRejected(string hex) {
        var data = new DataView(Convert.FromHexString(hex));
        Assert.That(() => Bytes.ExtractRaw(data).Length, Throws.TypeOf<ArgumentException>());
        Assert.That(() => Bytes.ExtractRawMemory(data), Throws.TypeOf<ArgumentException>());
    }

    [TestCase(1 << 30)]
    [TestCase(int.MaxValue)]
    public void UnrepresentableByteLengthsAreRejectedBeforeAllocation(int length) {
        // Check the wire limit without allocating a gigabyte-sized input string.
        var create = typeof(ProtoCache).GetMethod("CreateBytesUnit",
            BindingFlags.Static | BindingFlags.NonPublic)!;
        var exception = Assert.Throws<TargetInvocationException>(() => create.Invoke(null, [length, 0]));
        Assert.That(exception!.InnerException, Is.TypeOf<ArgumentException>());
    }

    [TestCase("_", 1, false)]
    [TestCase("_x_", 1, false)]
    [TestCase("_", 2, true)]
    [TestCase("_x_", 2, true)]
    public void InvalidAliasSchemasAreRejectedBeforeFieldAccess(string name, int number, bool repeated) {
        var field = IntField(name, number);
        if (repeated) field.Label = FieldDescriptorProto.Types.Label.Repeated;
        Reject(new DescriptorProto { Name = "Alias", Field = { field } }, "container alias");
    }

    [TestCase("_")]
    [TestCase("_x_")]
    public void AliasFieldCannotBeRetiredOrMixedWithOtherFields(string name) {
        var alias = IntField(name, 1, deprecated: true);
        alias.Label = FieldDescriptorProto.Types.Label.Repeated;
        Reject(new DescriptorProto { Name = "Alias", Field = { alias } }, "container alias");
        alias.Options.Deprecated = false;
        Reject(new DescriptorProto { Name = "Mixed", Field = { alias, IntField("other", 2) } }, "container alias");
        Reject(new DescriptorProto { Name = "MixedRetired", Field = { alias, IntField("old", 2, true) } }, "container alias");
    }

    [Test]
    public void WriterRejectsRetiredAndSparseSchemas() {
        Reject(new DescriptorProto { Name = "Empty" }, "no active fields");
        Reject(new DescriptorProto { Name = "Retired", Field = { IntField("old", 1, true) } }, "no active fields");
        Reject(new DescriptorProto {
            Name = "Deprecated", Options = new MessageOptions { Deprecated = true },
            Field = { IntField("value", 1) }
        }, "deprecated message");
        Reject(new DescriptorProto { Name = "Sparse", Field = { IntField("value", 8) } }, "too sparse");
        Reject(new DescriptorProto {
            Name = "SparseRetired", Field = { IntField("value", 1), IntField("old", 9, true) }
        }, "too sparse");
    }

    [TestCase("flags")]
    [TestCase("_x_")]
    public void BoolMapKeysAreRejectedBeforeReadingAnyEntries(string name) {
        var key = IntField("key", 1);
        key.Type = FieldDescriptorProto.Types.Type.Bool;
        var map = new DescriptorProto {
            Name = "FlagsEntry", Options = new MessageOptions { MapEntry = true },
            Field = { key, IntField("value", 2) }
        };
        Reject(new DescriptorProto {
            Name = "Container", NestedType = { map },
            Field = { new FieldDescriptorProto {
                Name = name, Number = 1, Label = FieldDescriptorProto.Types.Label.Repeated,
                Type = FieldDescriptorProto.Types.Type.Message, TypeName = ".Container.FlagsEntry"
            } }
        }, "unsupported map key");
    }

    [Test]
    public void Proto2DefaultsCannotEnterTheWriter() {
        var field = IntField("value", 1);
        field.DefaultValue = "11";
        Reject(new DescriptorProto { Name = "Legacy", Field = { field } }, "requires proto3", "proto2");
    }

    [Test]
    public void EmptyContainersStillRequireActiveValueTypes() {
        var old = new DescriptorProto {
            Name = "Old", Options = new MessageOptions { Deprecated = true }, Field = { IntField("x", 1) }
        };
        var entry = new DescriptorProto {
            Name = "ValuesEntry", Options = new MessageOptions { MapEntry = true },
            Field = { IntField("key", 1), MessageField("value", 2, ".Root.Old") }
        };
        var map = MessageField("values", 1, ".Root.ValuesEntry");
        map.Label = FieldDescriptorProto.Types.Label.Repeated;
        Reject(new DescriptorProto { Name = "Root", NestedType = { entry, old }, Field = { map } },
            "deprecated message Root.Old");

        var items = MessageField("items", 1, ".Root.Empty");
        items.Label = FieldDescriptorProto.Types.Label.Repeated;
        Reject(new DescriptorProto {
            Name = "Root", NestedType = { new DescriptorProto { Name = "Empty" } }, Field = { items }
        }, "no active fields");
    }

    [Test]
    public void RetiredEnumsAndTypesInsideRetiredMessagesAreUnavailable() {
        var value = IntField("value", 1);
        value.Type = FieldDescriptorProto.Types.Type.Enum;
        value.TypeName = ".Root.Mode";
        Reject(new DescriptorProto {
            Name = "Root", Field = { value },
            EnumType = { new EnumDescriptorProto {
                Name = "Mode", Options = new EnumOptions { Deprecated = true },
                Value = { new EnumValueDescriptorProto { Name = "ZERO", Number = 0 } }
            } }
        }, "deprecated enum Root.Mode");

        Reject(new DescriptorProto {
            Name = "Root", Field = { MessageField("child", 1, ".Root.Old.Child") },
            NestedType = { new DescriptorProto {
                Name = "Old", Options = new MessageOptions { Deprecated = true },
                NestedType = { new DescriptorProto { Name = "Child", Field = { IntField("x", 1) } } }
            } }
        }, "deprecated message Root.Old");
    }

    [Test]
    public void FailedValidationDoesNotCachePartOfACycle() {
        var root = new DescriptorProto {
            Name = "Root", Field = { MessageField("child", 1, ".Root.Child") },
            NestedType = {
                new DescriptorProto {
                    Name = "Child", Field = { MessageField("parent", 1, ".Root"), MessageField("bad", 2, ".Root.Bad") }
                },
                new DescriptorProto { Name = "Bad", Field = { IntField("x", 8) } }
            }
        };
        var descriptor = BuildDescriptor(root);
        foreach (var type in new[] { descriptor, descriptor.NestedTypes[0], descriptor }) {
            Assert.That(() => ProtoCache.Serialize(new SchemaOnlyMessage(type)),
                Throws.TypeOf<ArgumentException>().With.Message.Contains("Root.Bad is too sparse"));
        }
    }

    private static FieldDescriptorProto MessageField(string name, int number, string typeName) => new() {
        Name = name, Number = number, Type = FieldDescriptorProto.Types.Type.Message, TypeName = typeName,
        Label = FieldDescriptorProto.Types.Label.Optional
    };

    private static FieldDescriptorProto IntField(string name, int number, bool deprecated = false) => new() {
        Name = name, Number = number, Options = new FieldOptions { Deprecated = deprecated },
        Type = FieldDescriptorProto.Types.Type.Int32, Label = FieldDescriptorProto.Types.Label.Optional
    };

    private static MessageDescriptor BuildDescriptor(DescriptorProto type, string syntax = "proto3") {
        var schema = new FileDescriptorProto { Name = "invalid.proto", Syntax = syntax, MessageType = { type } };
        return FileDescriptor.BuildFromByteStrings([schema.ToByteString()])
            .Single().MessageTypes.Single();
    }

    private static void Reject(DescriptorProto type, string reason, string syntax = "proto3") {
        var descriptor = BuildDescriptor(type, syntax);
        Assert.That(() => ProtoCache.Serialize(new SchemaOnlyMessage(descriptor)),
            Throws.TypeOf<ArgumentException>().With.Message.Contains(reason), type.Name);
    }

    private sealed class SchemaOnlyMessage(MessageDescriptor descriptor) : IMessage {
        public MessageDescriptor Descriptor => descriptor;
        public int CalculateSize() => throw new NotSupportedException();
        public void MergeFrom(CodedInputStream input) => throw new NotSupportedException();
        public void WriteTo(CodedOutputStream output) => throw new NotSupportedException();
    }

    [Test]
    public void SharedDescriptorKeepsMessageValuesIndependent() {
        var buffers = new byte[64][];
        Parallel.For(0, buffers.Length, i => {
            var message = new pb.Main { I32 = i };
            if ((i & 1) != 0) {
                message.Modev.Add(pb.Mode.C);
            }
            buffers[i] = ProtoCache.Serialize(message);
        });
        for (int i = 0; i < buffers.Length; i++) {
            var root = new pc.Main(buffers[i]);
            Assert.That(root.I32, Is.EqualTo(i));
            Assert.That(root.Modev.Size, Is.EqualTo(i & 1));
            Assert.That(buffers[i][0], Is.EqualTo(i & 1));
        }
    }

    [TestCase(1)]
    [TestCase(256)]
    [TestCase(2049)]
    [TestCase(65536)]
    public void IntegerMapPreservesPairsAcrossIndexWidths(int count) {
        var message = new pb.MapCases();
        for (int i = 0; i < count; i++) {
            message.Int32Int32.Add(i - count, i * 17);
        }
        var map = new pc.MapCases(ProtoCache.Serialize(message)).Int32Int32;
        Assert.That(map.Size, Is.EqualTo(count));
        Assert.That(map.Find(0), Is.EqualTo(-1));
        for (int i = 0; i < count; i++) {
            int slot = map.Find(i - count);
            if (slot < 0 || map.Value(slot) != i * 17) {
                Assert.Fail($"Lost map entry {i} of {count}");
            }
        }
    }

    [Test]
    public void StringMapPreservesInlineAndExternalPairs() {
        var message = new pb.MapCases();
        for (int i = 0; i < 300; i++) {
            string key = (i % 2 == 0 ? "长键前缀/" : "") + i;
            message.StringString.Add(key, new string('x', i % 31));
        }
        var map = new pc.MapCases(ProtoCache.Serialize(message)).StringString;
        foreach (var pair in message.StringString) {
            int slot = map.Find(pair.Key);
            Assert.That(slot, Is.GreaterThanOrEqualTo(0));
            Assert.That(map.Value(slot), Is.EqualTo(pair.Value));
        }
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(3)]
    [TestCase(4)]
    [TestCase(7)]
    [TestCase(8)]
    [TestCase(11)]
    [TestCase(12)]
    [TestCase(31)]
    [TestCase(32)]
    [TestCase(4095)]
    [TestCase(4096)]
    [TestCase(524287)]
    [TestCase(524288)]
    public void StringAndBytesLengthBoundaryRoundTrip(int length) {
        var bytes = Enumerable.Range(0, length).Select(i => (byte)(i * 17)).ToArray();
        var message = new pb.Main { Str = new string('x', length), Data = ByteString.CopyFrom(bytes) };
        message.Strv.Add(message.Str);
        message.Strv.Add("汉字🙂");
        message.Datav.Add(message.Data);
        message.Datav.Add(ByteString.Empty);
        var root = new pc.Main(ProtoCache.Serialize(message));
        Assert.That(root.Str, Is.EqualTo(message.Str));
        Assert.That(root.Data.SequenceEqual(bytes), Is.True);
        Assert.That(root.Strv.Size, Is.EqualTo(2));
        Assert.That(root.Strv.Get(0), Is.EqualTo(message.Str));
        Assert.That(root.Strv.Get(1), Is.EqualTo("汉字🙂"));
        Assert.That(root.Datav.Size, Is.EqualTo(2));
        Assert.That(root.Datav.Get(0).SequenceEqual(bytes), Is.True);
        Assert.That(root.Datav.Get(1).IsEmpty, Is.True);
    }
}
