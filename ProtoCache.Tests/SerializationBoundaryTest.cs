// Copyright (c) 2026, Ruan Kunliang.
// Use of this source code is governed by a BSD-style
// license that can be found in the LICENSE file.
using Google.Protobuf;
using Google.Protobuf.Reflection;
using System.Reflection;

namespace ProtoCache.Tests;

public class SerializationBoundaryTest {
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
        var message = AliasMessage(name, number, repeated);
        Assert.That(() => ProtoCache.Serialize(message),
            Throws.TypeOf<ArgumentException>().With.Message.Contains("container alias"));
    }

    [TestCase("_")]
    [TestCase("_x_")]
    public void DeprecatedAliasIsAnEmptyMessage(string name) {
        var message = AliasMessage(name, 1, repeated: true, deprecated: true);
        // C++ v1.2.6 writes a zero message header for a deprecated alias.
        Assert.That(ProtoCache.Serialize(message), Is.EqualTo(new byte[4]));
    }

    private static IMessage AliasMessage(string name, int number, bool repeated, bool deprecated = false) {
        var schema = new FileDescriptorProto {
            Name = "alias.proto",
            Syntax = "proto3",
            MessageType = { new DescriptorProto {
                Name = "Alias",
                Field = { new FieldDescriptorProto {
                    Name = name,
                    Number = number,
                    Options = new FieldOptions { Deprecated = deprecated },
                    Type = FieldDescriptorProto.Types.Type.Int32,
                    Label = repeated ? FieldDescriptorProto.Types.Label.Repeated
                        : FieldDescriptorProto.Types.Label.Optional
                } }
            } }
        };
        var descriptor = FileDescriptor.BuildFromByteStrings([schema.ToByteString()])
            .Single().MessageTypes.Single();
        return new SchemaOnlyMessage(descriptor);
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
