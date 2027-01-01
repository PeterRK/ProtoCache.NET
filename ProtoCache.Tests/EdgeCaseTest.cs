// Copyright (c) 2025, Ruan Kunliang.
// Use of this source code is governed by a BSD-style
// license that can be found in the LICENSE file.

namespace ProtoCache.Tests {
    public class EdgeCaseTest {
        private static int allocationSink;

        [Test]
        public void DefaultViewRepresentsMissingData() {
            DataView view = default;
            Assert.That(view.IsValid, Is.False);
            Assert.That(view.Size, Is.Zero);
            Assert.That(view.Span.IsEmpty && view.Memory.IsEmpty, Is.True);
            Assert.That(DataView.Empty.IsValid, Is.True);

            var root = new pc.Main(ProtoCache.Serialize(new pb.Main { I32 = 7, Flags = { true } }));
            Assert.That(root.Flags.Size, Is.EqualTo(1));
            root.Init(view);
            Assert.That(root.I32, Is.Zero);
            Assert.That(root.Flags.Size, Is.Zero);
            Assert.That(root.Index.Size, Is.Zero);
        }

        [Test]
        public void ViewCanEndExactlyAtBufferBoundary() {
            var end = new DataView(new byte[4]).Forward(4);
            Assert.That(end.IsValid, Is.True);
            Assert.That(end.Size, Is.Zero);
            Assert.That(end.Span.IsEmpty && end.Memory.IsEmpty, Is.True);
            Assert.That(end.Forward(1).IsValid, Is.False);
        }

        [TestCase(-1)]
        [TestCase(5)]
        [TestCase(int.MaxValue)]
        public void InvalidViewIsNotAMissingField(int offset) {
            var view = new DataView(new byte[4], offset);
            Assert.That(view.IsValid, Is.False);
            Assert.That(view.Size, Is.Zero);
            Assert.That(() => new pc.Main().Init(view), Throws.InstanceOf<ArgumentException>());
            Assert.That(() => new Int32Array().Init(view), Throws.InstanceOf<ArgumentException>());
            Assert.That(() => new BoolArray().Init(view), Throws.InstanceOf<ArgumentException>());
            Assert.That(() => new StringDict.Int32Value().Init(view), Throws.InstanceOf<ArgumentException>());
        }

        [TestCase(3u)]          // zero distance
        [TestCase(7u)]          // points just beyond the slot
        [TestCase(0xffffffffu)] // would wrap back to the preceding word
        public void ObjectOffsetsMustPointForwardInsideTheBuffer(uint mark) {
            var raw = new byte[8];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(4), mark);
            Assert.That(() => IUnit.Jump(new DataView(raw, 4)), Throws.InstanceOf<ArgumentException>());
        }

        [Test]
        public void TruncatedScalarSlotDoesNotReadAsDefault() {
            var root = new pc.Main(Convert.FromHexString("01010000"));
            Assert.That(() => root.I32, Throws.InstanceOf<ArgumentException>());
        }

        [Test]
        public void EmptyMessageTest() {
            var raw = ProtoCache.Serialize(new pb.Main());
            Assert.That(raw, Has.Length.EqualTo(4));

            var root = new pc.Main(raw);
            Assert.Multiple(() => {
                Assert.That(root.I32, Is.Zero);
                Assert.That(root.Str, Is.Empty);
                Assert.That(root.I32V.Size, Is.Zero);
                Assert.That(root.Index.Size, Is.Zero);
                Assert.That(root.HasField(pc.Main._i32), Is.False);
            });
        }

        [Test]
        public void CyclicSchemaTest() {
            var message = new pb.CyclicA {
                Value = 1,
                Cyclic = new pb.CyclicB { Value = 2 }
            };

            var root = new pc.CyclicA(ProtoCache.Serialize(message));
            Assert.Multiple(() => {
                Assert.That(root.Value, Is.EqualTo(1));
                Assert.That(root.Cyclic.Value, Is.EqualTo(2));
                Assert.That(root.Cyclic.Cyclic.Value, Is.Zero);
            });
        }

        #pragma warning disable CS0612
        [Test]
        public void DeprecatedFieldsAreExcludedTest() {
            var raw = ProtoCache.Serialize(new pb.Small {
                I32 = 7,
                Junk = 123
            });
            var view = new Message();
            view.Init(new DataView(raw));
            var root = new pc.Small(raw);

            Assert.Multiple(() => {
                Assert.That(root.I32, Is.EqualTo(7));
                Assert.That(view.HasField(4), Is.False);
            });

            raw = ProtoCache.Serialize(new pb.Deprecated { Junk = 123 });
            view.Init(new DataView(raw));
            var deprecated = new pc.Deprecated(raw);
            Assert.Multiple(() => {
                Assert.That(raw, Has.Length.EqualTo(4));
                Assert.That(view.HasField(0), Is.False);
                Assert.That(deprecated.HasField(0), Is.False);
            });

            var message = new pb.Deprecated {
                Junk = 123, Child = new pb.Deprecated.Types.Valid { Val = 42 }
            };
            raw = ProtoCache.Serialize(message);
            // C++ c1d594f fixture. The retired field counts toward density, leaving six gaps.
            Assert.That(raw, Is.EqualTo(Convert.FromHexString("00008000000100002A000000")));
            Assert.That(new pc.Deprecated(raw).Child.Val, Is.EqualTo(42));
        }
        #pragma warning restore CS0612

        [Test]
        public void HistoricalSparseMessageRemainsReadable() {
            // Only field 8 is present. Its scalar value has the same low bits as an object offset.
            var view = new Message();
            view.Init(new DataView(Convert.FromHexString("0000400003000000")));
            Assert.That(view.GetInt32(0), Is.Zero);
            Assert.That(view.HasField(7), Is.True);
            Assert.That(view.GetInt32(7), Is.EqualTo(3));
        }

        [Test]
        public void CppBooleanMapValuesAreReadable() {
            // C++ c1d594f. Both the false value and its key must be present.
            var raw = Convert.FromHexString(
                "000100000700000002000050C9861B50FF33FFFFFFFFFFFF0462000001000000" +
                "0461000000000000");
            var flags = new pc.MapCases(raw).StringBool;
            Assert.That(flags.Size, Is.EqualTo(2));
            Assert.That(flags.Find("a"), Is.Not.Negative);
            Assert.That(flags.Find("b"), Is.Not.Negative);
            Assert.That(flags.Value(flags.Find("a")), Is.False);
            Assert.That(flags.Value(flags.Find("b")), Is.True);
        }

        [Test]
        public void OlderReaderSkipsUnknownExternalFields() {
            // Copied from C++ c1d594f with string note appended to Small (6) and Main (33).
            var raw = Convert.FromHexString(
                "010100100400000000010800030000000F0000002B0000004700000000010400" +
                "0B000000070000004C6F726967696E616C206368696C64206E6F746505000000" +
                "0700000058616E6F74686572206669656C6420656E746972656C790048756E6B" +
                "6E6F776E20726F6F74206669656C6400");
            var root = new pc.Main(raw);
            Assert.That(root.I32, Is.EqualTo(3));
            Assert.That(root.Object.I32, Is.EqualTo(11));
            Assert.That(root.Object.HasField(5), Is.True);
            Assert.That(root.HasField(32), Is.True);
            Assert.That(root.Strv.Get(0), Is.EqualTo("another field entirely"));
        }

        [Test]
        public void CompressionRoundTripPatternsTest() {
            byte[][] samples = [
                [],
                [0],
                [0xff],
                [1, 2, 3, 4, 5, 6, 7],
                [0, 0, 0, 0, 0xff, 0xff, 0xff, 0xff],
                Enumerable.Range(0, 1024).Select(i => (byte)i).ToArray(),
                Enumerable.Repeat((byte)0, 1024).ToArray(),
                Enumerable.Repeat((byte)0xff, 1024).ToArray()
            ];

            foreach (var sample in samples) {
                Assert.That(Utils.Decompress(Utils.Compress(sample)),
                    Is.EqualTo(sample));
            }
        }

        [TestCaseSource(nameof(BrokenCompressedData))]
        public void BrokenCompressedDataTest(byte[] data) {
            Assert.That(() => Utils.Decompress(data),
                Throws.TypeOf<ArgumentException>());
        }

        [Test]
        public void PerfectHashRejectsTruncatedDataTest() {
            Assert.Multiple(() => {
                Assert.That(() => new PerfectHash([]),
                    Throws.TypeOf<ArgumentException>());
                Assert.That(() => new PerfectHash(BitConverter.GetBytes(25)),
                    Throws.TypeOf<ArgumentException>());
            });
        }

        [Test]
        public void PopCountWidthSumMatchesPortableTest() {
            for (uint i = 0; i <= ushort.MaxValue; i++) {
                uint value32 = i | (i << 16);
                ulong value64 = value32 | ((ulong)~value32 << 32);
                if (Message.Count32(value32) != PortableWidthSum(value32, 16)
                    || Message.Count64(value64) != PortableWidthSum(value64, 32)) {
                    Assert.Fail("popcount width sum mismatch for {0}", i);
                }
            }
        }

        private static int PortableWidthSum(ulong value, int count) {
            int sum = 0;
            for (int i = 0; i < count; i++, value >>= 2) {
                sum += (int)value & 3;
            }
            return sum;
        }

        [Test]
        public void AllMapBranchesTest() {
            var message = new pb.MapCases();
            var longKey = new string('x', 300);
            message.StringBool.Add("bool", true);
            message.StringBool.Add("other", false);
            message.StringBool.Add("键", false);
            message.StringBool.Add(longKey, true);
            message.Int32Int32.Add(-1, -11);
            message.Int32Int32.Add(int.MinValue, 1);
            message.Uint32Uint32.Add(2, 22);
            message.Uint32Uint32.Add(uint.MaxValue, 1);
            message.Int64Int64.Add(-3, -33);
            message.Int64Int64.Add(long.MinValue, 1);
            message.Uint64Uint64.Add(4, 44);
            message.Uint64Uint64.Add(ulong.MaxValue, 1);
            message.StringFloat.Add("float", 1.25f);
            message.StringDouble.Add("double", 2.5);
            message.StringBytes.Add("bytes",
                Google.Protobuf.ByteString.CopyFromUtf8("data"));
            message.StringString.Add("string", "value");
            message.StringMessage.Add("message", new pb.Small { I32 = 55 });
            message.StringEnum.Add("enum", pb.Mode.C);

            var root = new pc.MapCases(ProtoCache.Serialize(message));

            var stringBool = root.StringBool;
            var int32Int32 = root.Int32Int32;
            var uint32Uint32 = root.Uint32Uint32;
            var int64Int64 = root.Int64Int64;
            var uint64Uint64 = root.Uint64Uint64;
            var stringFloat = root.StringFloat;
            var stringDouble = root.StringDouble;
            var stringBytes = root.StringBytes;
            var stringString = root.StringString;
            var stringMessage = root.StringMessage;
            var stringEnum = root.StringEnum;

            Assert.Multiple(() => {
                Assert.That(stringBool.Value(stringBool.Find("bool")), Is.True);
                Assert.That(stringBool.Value(stringBool.Find(longKey)), Is.True);
                Assert.That(stringBool.Value(stringBool.Find("键")), Is.False);
                Assert.That(int32Int32.Value(int32Int32.Find(-1)), Is.EqualTo(-11));
                Assert.That(int32Int32.Value(int32Int32.Find(int.MinValue)), Is.EqualTo(1));
                Assert.That(uint32Uint32.Value(uint32Uint32.Find(2)), Is.EqualTo(22));
                Assert.That(uint32Uint32.Value(uint32Uint32.Find(uint.MaxValue)), Is.EqualTo(1));
                Assert.That(int64Int64.Value(int64Int64.Find(-3)), Is.EqualTo(-33));
                Assert.That(int64Int64.Value(int64Int64.Find(long.MinValue)), Is.EqualTo(1));
                Assert.That(uint64Uint64.Value(uint64Uint64.Find(4)), Is.EqualTo(44));
                Assert.That(uint64Uint64.Value(uint64Uint64.Find(ulong.MaxValue)), Is.EqualTo(1));
                Assert.That(stringFloat.Value(stringFloat.Find("float")), Is.EqualTo(1.25f));
                Assert.That(stringDouble.Value(stringDouble.Find("double")), Is.EqualTo(2.5));
                Assert.That(stringBytes.Value(stringBytes.Find("bytes")).SequenceEqual("data"u8),
                    Is.True);
                Assert.That(stringString.Value(stringString.Find("string")),
                    Is.EqualTo("value"));
                Assert.That(stringMessage.Value(stringMessage.Find("message")).I32,
                    Is.EqualTo(55));
                Assert.That(stringEnum.Value(stringEnum.Find("enum")),
                    Is.EqualTo((int)pb.Mode.C));
            });
        }

        [Test]
        public void MapFindShortKeysDoNotAllocateTest() {
            var message = new pb.MapCases();
            message.StringBool.Add("one", true);
            message.StringBool.Add("two", false);
            message.StringBool.Add("three", true);
            message.Int32Int32.Add(1, 1);
            message.Int32Int32.Add(2, 2);
            message.Int32Int32.Add(3, 3);
            message.Uint32Uint32.Add(1, 1);
            message.Uint32Uint32.Add(2, 2);
            message.Uint32Uint32.Add(3, 3);
            message.Int64Int64.Add(1, 1);
            message.Int64Int64.Add(2, 2);
            message.Int64Int64.Add(3, 3);
            message.Uint64Uint64.Add(1, 1);
            message.Uint64Uint64.Add(2, 2);
            message.Uint64Uint64.Add(3, 3);

            var root = new pc.MapCases(ProtoCache.Serialize(message));
            var strings = root.StringBool;
            var int32s = root.Int32Int32;
            var uint32s = root.Uint32Uint32;
            var int64s = root.Int64Int64;
            var uint64s = root.Uint64Uint64;

            Assert.Multiple(() => {
                Assert.That(strings.Find("two"), Is.GreaterThanOrEqualTo(0));
                Assert.That(int32s.Find(2), Is.GreaterThanOrEqualTo(0));
                Assert.That(uint32s.Find(2), Is.GreaterThanOrEqualTo(0));
                Assert.That(int64s.Find(2), Is.GreaterThanOrEqualTo(0));
                Assert.That(uint64s.Find(2), Is.GreaterThanOrEqualTo(0));
            });

            int total = 0;
            for (int i = 0; i < 1000; i++) {
                total += strings.Find("two");
                total += int32s.Find(2);
                total += uint32s.Find(2);
                total += int64s.Find(2);
                total += uint64s.Find(2);
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            total = 0;
            for (int i = 0; i < 1000; i++) {
                total += strings.Find("two");
                total += int32s.Find(2);
                total += uint32s.Find(2);
                total += int64s.Find(2);
                total += uint64s.Find(2);
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            allocationSink = total;
            Assert.That(allocated, Is.Zero);
        }

        [Test]
        public void ZeroCopySpansDoNotAllocateTest() {
            var message = new pb.Main {
                Data = Google.Protobuf.ByteString.CopyFromUtf8("data")
            };
            message.Datav.Add(Google.Protobuf.ByteString.CopyFromUtf8("bytes"));
            message.Flags.Add(true);

            var root = new pc.Main(ProtoCache.Serialize(message));
            Assert.Multiple(() => {
                Assert.That(root.Data.SequenceEqual("data"u8), Is.True);
                Assert.That(root.Datav.Get(0).SequenceEqual("bytes"u8), Is.True);
                Assert.That(root.Flags.Get(0), Is.True);
            });

            int total = 0;
            for (int i = 0; i < 1000; i++) {
                total += root.Data.Length;
                total += root.Datav.Get(0).Length;
                total += root.Flags.Get(0) ? 1 : 0;
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            total = 0;
            for (int i = 0; i < 1000; i++) {
                total += root.Data.Length;
                total += root.Datav.Get(0).Length;
                total += root.Flags.Get(0) ? 1 : 0;
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            allocationSink = total;
            Assert.That(allocated, Is.Zero);
        }


        private static IEnumerable<byte[]> BrokenCompressedData() {
            yield return [0x80];
            yield return [0x80, 0x80, 0x80, 0x80, 0x80];
            yield return [0x00, 0x01];
            yield return [0x00, 0x01, 0x2a];
            yield return [0x0a];
            yield return [0xff, 0xff, 0xff, 0xff, 0x07];
            yield return [0x80, 0x80, 0x80, 0x80, 0x10];
        }
    }
}
