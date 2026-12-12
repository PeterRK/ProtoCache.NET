// Copyright (c) 2025, Ruan Kunliang.
// Use of this source code is governed by a BSD-style
// license that can be found in the LICENSE file.

using Google.Protobuf;
using Google.Protobuf.Collections;
using Google.Protobuf.Reflection;
using System.Collections;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;

namespace ProtoCache {
    public sealed class ProtoCache {
        private static byte[] Int32Bytes(int value) {
            var data = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(data, value);
            return data;
        }

        private static byte[] UInt32Bytes(uint value) {
            var data = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(data, value);
            return data;
        }

        private static byte[] Int64Bytes(long value) {
            var data = new byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(data, value);
            return data;
        }

        private static byte[] UInt64Bytes(ulong value) {
            var data = new byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(data, value);
            return data;
        }

        private static byte[] Float32Bytes(float value) {
            var data = new byte[4];
            BinaryPrimitives.WriteSingleLittleEndian(data, value);
            return data;
        }

        private static byte[] Float64Bytes(double value) {
            var data = new byte[8];
            BinaryPrimitives.WriteDoubleLittleEndian(data, value);
            return data;
        }

        private sealed record WritePlan(FieldDescriptor[] Fields, bool IsAlias);
        private static readonly ConditionalWeakTable<MessageDescriptor, WritePlan> plans = new();

        private static WritePlan CreatePlan(MessageDescriptor descriptor) {
            var originFields = descriptor.Fields.InFieldNumberOrder();
            if (originFields.Count == 0) {
                throw new ArgumentException(string.Format("no fields in {0}", descriptor.FullName));
            }
            int maxId = originFields[^1].FieldNumber;
            if (maxId > (12 + 25 * 255)) {
                throw new ArgumentException(string.Format("too many fields in {0}", descriptor.FullName));
            }
            if ((maxId - originFields.Count) > 6 && maxId > originFields.Count * 2) {
                throw new ArgumentException(string.Format("message {0} is too sparse", descriptor.FullName));
            }
            bool isAlias = originFields.Count == 1
                && (originFields[0].Name.Equals("_") || originFields[0].Name.Equals("_x_"));
            if (isAlias && (!originFields[0].IsRepeated || originFields[0].FieldNumber != 1)) {
                throw new ArgumentException(string.Format(
                    "container alias must be repeated and numbered 1: {0}", descriptor.FullName));
            }
            // Keep only local metadata. Resolving child plans here would recurse on cyclic schemas.
            var fields = originFields.Where(field => field.GetOptions()?.Deprecated != true).ToArray();
            return new WritePlan(fields, isAlias && fields.Length != 0);
        }

        public static byte[] Serialize(IMessage message) {
            var plan = plans.GetValue(message.Descriptor, CreatePlan);
            var fields = plan.Fields;
            if (fields.Length == 0) {
                return new byte[4];
            }
            if (plan.IsAlias) {
                var field = fields[0];
                var unit = SerializeField(message, field);
                if (unit != null) {
                    return unit;
                }
                // Empty aliases still need a header of the correct container type.
                return UInt32Bytes(field.IsMap ? 5U << 28 : field.FieldType == FieldType.Bool ? 0U : 1U);
            }

            Span<byte[]?> parts = new byte[]?[fields[^1].FieldNumber];
            foreach (var field in fields) {
                parts[field.FieldNumber - 1] = SerializeField(message, field);
            }
            while (!parts.IsEmpty && parts[^1] == null) {
                parts = parts[..^1];
            }
            if (parts.IsEmpty) {
                return new byte[4];
            }

            int section = (parts.Length + 12) / 25;
            int size = 1 + section * 2;
            int cnt = 0;
            uint head = (uint)section;
            for (int i = 0; i < Math.Min(12, parts.Length); i++) {
                var one = parts[i];
                if (one == null) {
                    continue;
                }
                if (one.Length / 4 < 4) {
                    head |= (uint)(one.Length / 4) << (8 + i * 2);
                    size += one.Length / 4;
                    cnt += one.Length / 4;
                } else {
                    head |= 1U << (8 + i * 2);
                    size += 1 + one.Length / 4;
                    cnt += 1;
                }
            }
            for (int i = 12; i < parts.Length; i++) {
                var one = parts[i];
                if (one == null) {
                    continue;
                }
                if (one.Length / 4 < 4) {
                    size += one.Length / 4;
                } else {
                    size += 1 + one.Length / 4;
                }
                if (size >= (1 << 30)) {
                    throw new ArgumentException("message size overflow");
                }
            }
            var data = new byte[size * 4];
            BinaryPrimitives.WriteUInt32LittleEndian(data, head);

            int off = 4;
            for (int i = 12; i < parts.Length;) {
                int next = Math.Min(i + 25, parts.Length);
                if (cnt >= (1 << 14)) {
                    throw new ArgumentException("message parts overflow");
                }
                ulong mark = ((ulong)cnt) << 50;
                for (int j = 0; i < next; j += 2) {
                    var one = parts[i++];
                    if (one == null) {
                        continue;
                    }
                    if (one.Length / 4 < 4) {
                        mark |= ((ulong)one.Length / 4) << j;
                        cnt += one.Length / 4;
                    } else {
                        mark |= 1UL << j;
                        cnt += 1;
                    }
                }
                BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan()[off..], mark);
                off += 8;
            }

            foreach (var one in parts) {
                if (one == null) {
                    continue;
                }
                if (one.Length / 4 < 4) {
                    Array.Copy(one, 0, data, off, one.Length);
                    off += one.Length;
                } else {
                    off += 4;
                }
            }
            int tail = off;
            off = 4 + section * 8;
            foreach (var one in parts) {
                if (one == null) {
                    continue;
                }
                if (one.Length / 4 < 4) {
                    off += one.Length;
                } else {
                    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan()[off..], (uint)(tail - off) | 3);
                    Array.Copy(one, 0, data, tail, one.Length);
                    tail += one.Length;
                    off += 4;
                }
            }
            if (tail != data.Length) {
                throw new Exception("size mismatch");
            }
            return data;
        }

        private static byte[] Serialize(string value) {
            int byteCount = Encoding.UTF8.GetByteCount(value);
            if (byteCount == 0) {
                return Serialize(ReadOnlySpan<byte>.Empty);
            }
            byte[] data = CreateBytesUnit(byteCount, out int prefixSize);
            Encoding.UTF8.GetBytes(value.AsSpan(), data.AsSpan(prefixSize, byteCount));
            return data;
        }

        private static byte[] Serialize(ByteString value) => Serialize(value.Span);


        private static byte[] Serialize(ReadOnlySpan<byte> value) {
            if (value.Length >= (1 << 28)) {
                throw new ArgumentException("too long string");
            }
            byte[] data = CreateBytesUnit(value.Length, out int prefixSize);
            value.CopyTo(data.AsSpan(prefixSize, value.Length));
            return data;
        }

        private static byte[] CreateBytesUnit(int length, out int prefixSize) {
            if ((uint)length >= (1U << 30)) {
                throw new ArgumentException("too long string");
            }
            Span<byte> tmp = stackalloc byte[5];
            var mark = (uint)length << 2;
            int w = 0;
            while ((mark & ~0x7f) != 0) {
                tmp[w++] = (byte)(0x80 | (mark & 0x7f));
                mark >>= 7;
            }
            tmp[w++] = (byte)mark;

            var data = new byte[((w + length) + 3) & 0xfffffffc];
            tmp[..w].CopyTo(data);
            prefixSize = w;
            return data;
        }

        private static byte[]? SerializeField(IMessage message, FieldDescriptor field) {
            var value = field.Accessor.GetValue(message);
            if (field.IsMap) {
                return SerializeMap(field, value);
            }
            if (field.IsRepeated) {
                return SerializeList(field, value);
            }
            switch (field.FieldType) {
                case FieldType.Message: {
                        if (value == null) {
                            return null;
                        }
                        var data = Serialize((IMessage)value);
                        // A short alias can fit in one word without being empty.
                        if (data.Length == 4 && BinaryPrimitives.ReadUInt32LittleEndian(data) == 0) {
                            return null;
                        }
                        return data;
                    }
                case FieldType.Bytes: {
                        var v = (ByteString)value;
                        if (v.IsEmpty) {
                            return null;
                        }
                        return Serialize(v);
                    }
                case FieldType.String: {
                        var v = (string)value;
                        if (v.Length == 0) {
                            return null;
                        }
                        return Serialize(v);
                    }
                case FieldType.Double: {
                        var v = (double)value;
                        if (v == 0) {
                            return null;
                        }
                        return Float64Bytes(v);
                    }
                case FieldType.Float: {
                        var v = (float)value;
                        if (v == 0) {
                            return null;
                        }
                        return Float32Bytes(v);
                    }
                case FieldType.Fixed64:
                case FieldType.UInt64: {
                        var v = (ulong)value;
                        if (v == 0) {
                            return null;
                        }
                        return UInt64Bytes(v);
                    }
                case FieldType.Fixed32:
                case FieldType.UInt32: {
                        var v = (uint)value;
                        if (v == 0) {
                            return null;
                        }
                        return UInt32Bytes(v);
                    }
                case FieldType.SFixed64:
                case FieldType.SInt64:
                case FieldType.Int64: {
                        var v = (long)value;
                        if (v == 0) {
                            return null;
                        }
                        return Int64Bytes(v);
                    }
                case FieldType.SFixed32:
                case FieldType.SInt32:
                case FieldType.Int32:
                case FieldType.Enum: {
                        var v = (int)value;
                        if (v == 0) {
                            return null;
                        }
                        return Int32Bytes(v);
                    }
                case FieldType.Bool: {
                        var v = (bool)value;
                        if (!v) {
                            return null;
                        }
                        var data = new byte[4];
                        data[0] = 1;
                        return data;
                    }
            }
            throw new ArgumentException(string.Format("unsupported field: {0}", field.FullName));
        }

        private static byte[]? SerializeList(FieldDescriptor field, object value) {
            switch (field.FieldType) {
                case FieldType.Message:
                    return SerializeObjectList((IEnumerable)value, (object item) => {
                        return Serialize((IMessage)item);
                    });
                case FieldType.Bytes:
                    return SerializeObjectList((IEnumerable)value, (object item) => {
                        return Serialize((ByteString)item);
                    });
                case FieldType.String:
                    return SerializeObjectList((IEnumerable)value, (object item) => {
                        return Serialize((string)item);
                    });
                case FieldType.Double:
                    return SerializeScalarList((IList<double>)value, 2, (Span<byte> buffer, double value) => {
                        BinaryPrimitives.WriteDoubleLittleEndian(buffer, value);
                    });
                case FieldType.Float:
                    return SerializeScalarList((IList<float>)value, 1, (Span<byte> buffer, float value) => {
                        BinaryPrimitives.WriteSingleLittleEndian(buffer, value);
                    });
                case FieldType.Fixed64:
                case FieldType.UInt64:
                    return SerializeScalarList((IList<ulong>)value, 2, (Span<byte> buffer, ulong value) => {
                        BinaryPrimitives.WriteUInt64LittleEndian(buffer, value);
                    });
                case FieldType.Fixed32:
                case FieldType.UInt32:
                    return SerializeScalarList((IList<uint>)value, 1, (Span<byte> buffer, uint value) => {
                        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
                    });
                case FieldType.SFixed64:
                case FieldType.SInt64:
                case FieldType.Int64:
                    return SerializeScalarList((IList<long>)value, 2, (Span<byte> buffer, long value) => {
                        BinaryPrimitives.WriteInt64LittleEndian(buffer, value);
                    });
                case FieldType.SFixed32:
                case FieldType.SInt32:
                case FieldType.Int32:
                    return SerializeScalarList((IList<int>)value, 1, (Span<byte> buffer, int value) => {
                        BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
                    });
                case FieldType.Bool: {
                        var v = (IList<bool>)value;
                        if (v.Count == 0) {
                            return null;
                        }
                        var vec = new byte[v.Count];
                        for (int i = 0; i < v.Count; i++) {
                            vec[i] = v[i] ? (byte)1 : (byte)0;
                        }
                        return Serialize(vec.AsSpan());
                    }
                case FieldType.Enum:
                    return SerializeEnumList((IEnumerable)value);
            }
            throw new ArgumentException(string.Format("unsupported field: {0}", field.FullName));
        }

        private static byte[]? SerializeEnumList(IEnumerable value) {
            if (value is ICollection collection && collection.Count == 0) {
                return null;
            }
            if (value is IList<int> ints) {
                return SerializeScalarList(ints, 1, (Span<byte> buffer, int item) => {
                    BinaryPrimitives.WriteInt32LittleEndian(buffer, item);
                });
            }
            var list = new List<int>();
            foreach (var item in value) {
                list.Add((int)item);
            }
            return SerializeScalarList(list, 1, (Span<byte> buffer, int item) => {
                BinaryPrimitives.WriteInt32LittleEndian(buffer, item);
            });
        }

        private static byte[]? SerializeObjectList(IEnumerable list, Func<object, byte[]> serialize) {
            if (list is ICollection collection && collection.Count == 0) {
                return null;
            }
            byte[][] parts;
            if (list is ICollection sized) {
                parts = new byte[sized.Count][];
                int i = 0;
                foreach (var item in list) {
                    parts[i++] = serialize(item!);
                }
            } else {
                var tmp = new List<byte[]>();
                foreach (var item in list) {
                    tmp.Add(serialize(item!));
                }
                if (tmp.Count == 0) {
                    return null;
                }
                parts = [.. tmp];
            }
            return SerializeObjectList(parts);
        }

        private struct BestArray(long size, int width) {
            public long size = size;
            public int width = width;
        }

        private static BestArray DetectBestArray(byte[][] parts) {
            Span<long> sizes = stackalloc long[] { 0, 0, 0 };
            foreach (var one in parts) {
                sizes[0] += 1;
                sizes[1] += 2;
                sizes[2] += 3;
                if (one.Length / 4 <= 1) {
                    continue;
                }
                sizes[0] += one.Length / 4;
                if (one.Length / 4 <= 2) {
                    continue;
                }
                sizes[1] += one.Length / 4;
                if (one.Length / 4 <= 3) {
                    continue;
                }
                sizes[2] += one.Length / 4;
            }
            int mode = 0;
            for (int i = 1; i < 3; i++) {
                if (sizes[i] < sizes[mode]) {
                    mode = i;
                }
            }
            return new BestArray(sizes[mode], mode + 1);
        }

        private delegate void BufferFiller<T>(Span<byte> buffer, T value);

        private static byte[]? SerializeScalarList<T>(IList<T> list, int width, BufferFiller<T> fill) {
            if (list.Count == 0) {
                return null;
            }
            if (list.Count >= (1 << 28)) {
                throw new ArgumentException("array size overflow");
            }
            var data = new byte[4 + list.Count * width * 4];
            BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)((list.Count << 2) | width));
            var view = new Span<byte>(data);
            int off = 4;
            foreach (var one in list) {
                fill(view[off..], one);
                off += width * 4;
            }
            return data;
        }

        private static byte[] SerializeObjectList(byte[][] parts) {
            BestArray ret = DetectBestArray(parts);
            ret.size += 1;
            if (ret.size >= (1 << 30)) {
                throw new ArgumentException("array size overflow");
            }
            var data = new byte[(int)ret.size * 4];
            BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)((parts.Length << 2) | ret.width));
            ret.width *= 4;

            int off = 4;
            int tail = off + parts.Length * ret.width;
            foreach (var one in parts) {
                WriteElement(data, off, ret.width, one, ref tail);
                off += ret.width;
            }
            if (tail != data.Length) {
                throw new Exception("size mismatch");
            }
            return data;
        }

        private static void WriteElement(byte[] data, int off, int width, byte[] value, ref int tail) {
            if (value.Length <= width) {
                value.CopyTo(data, off);
            } else {
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(off), (uint)(tail - off) | 3);
                value.CopyTo(data, tail);
                tail += value.Length;
            }
        }

        private static byte[] CreateMap(PerfectHash index, int keyWords, int valueWords,
                                        long bodyWords, out int bodyOffset) {
            int indexWords = (index.ByteSize + 3) / 4;
            long size = indexWords + bodyWords;
            if (size > Array.MaxLength / 4) {
                throw new ArgumentException("map size overflow");
            }
            var data = new byte[(int)size * 4];
            index.Data.CopyTo(data);
            uint mark = (uint)index.Size | ((uint)keyWords << 30) | ((uint)valueWords << 28);
            BinaryPrimitives.WriteUInt32LittleEndian(data, mark);
            bodyOffset = indexWords * 4;
            return data;
        }

        private static byte[]? SerializeMap(FieldDescriptor field, object obj) {
            var dict = (IDictionary)obj;
            if (dict.Count == 0) {
                return null;
            }
            switch (obj) {
                case MapField<int, int> pairs: return SerializeIntegerMap(pairs);
                case MapField<uint, uint> pairs: return SerializeIntegerMap(pairs);
                case MapField<long, long> pairs: return SerializeIntegerMap(pairs);
                case MapField<ulong, ulong> pairs: return SerializeIntegerMap(pairs);
            }

            var fields = field.MessageType.Fields.InFieldNumberOrder();
            var keyField = fields[0];
            var valueField = fields[1];
            if (keyField.FieldType is not (FieldType.String
                or FieldType.Int32 or FieldType.SInt32 or FieldType.SFixed32 or FieldType.UInt32 or FieldType.Fixed32
                or FieldType.Int64 or FieldType.SInt64 or FieldType.SFixed64 or FieldType.UInt64 or FieldType.Fixed64)) {
                throw new ArgumentException($"unsupported map key type: {keyField.FieldType}");
            }

            var keys = new byte[dict.Count][];
            var values = new byte[dict.Count][];
            int i = 0;
            foreach (DictionaryEntry entry in dict) {
                keys[i] = SerializeMapValue(keyField, entry.Key);
                values[i] = SerializeMapValue(valueField, entry.Value!);
                i++;
            }

            PerfectHash.IKeySource reader = keyField.FieldType == FieldType.String
                ? new StrReader(keys) : new SimpleReader(keys);
            var index = PerfectHash.BuildWithOrder(reader, out var order);
            var k = DetectBestArray(keys);
            var v = DetectBestArray(values);
            var data = CreateMap(index, k.width, v.width, k.size + v.size, out int off);
            int keyWidth = k.width * 4;
            int valueWidth = v.width * 4;
            int tail = off + order.Length * (keyWidth + valueWidth);
            foreach (int input in order) {
                WriteElement(data, off, keyWidth, keys[input], ref tail);
                off += keyWidth;
                WriteElement(data, off, valueWidth, values[input], ref tail);
                off += valueWidth;
            }
            if (tail != data.Length) {
                throw new Exception("size mismatch");
            }
            return data;
        }

        // Keep fixed-width pairs together to avoid boxing and two byte arrays per entry.
        private static byte[] SerializeIntegerMap<T>(MapField<T, T> pairs) where T : struct, IBinaryInteger<T> {
            int width = T.Zero.GetByteCount();
            int stride = 2 * width;
            var entries = new byte[checked(pairs.Count * stride)];
            int pos = 0;
            foreach (var pair in pairs) {
                // The default IBinaryInteger.WriteLittleEndian implementation boxes the receiver.
                if (!pair.Key.TryWriteLittleEndian(entries.AsSpan(pos, width), out _) ||
                    !pair.Value.TryWriteLittleEndian(entries.AsSpan(pos + width, width), out _)) {
                    throw new InvalidOperationException("integer map width mismatch");
                }
                pos += stride;
            }
            var index = PerfectHash.BuildWithOrder(new IntegerKeys(entries, width), out var order);
            var data = CreateMap(index, width / 4, width / 4, entries.Length / 4, out int off);
            foreach (int input in order) {
                entries.AsSpan(input * stride, stride).CopyTo(data.AsSpan(off));
                off += stride;
            }
            return data;
        }

        private sealed class IntegerKeys(byte[] entries, int width) : PerfectHash.IKeySource {
            private int idx;
            public void Reset() => idx = 0;
            public int Total() => entries.Length / (2 * width);
            public ReadOnlySpan<byte> Next() => entries.AsSpan(idx++ * 2 * width, width);
        }

        private static byte[] SerializeMapValue(FieldDescriptor field, object value) {
            switch (field.FieldType) {
                case FieldType.Message:
                    return Serialize((IMessage)value);
                case FieldType.Bytes:
                    return Serialize((ByteString)value);
                case FieldType.String:
                    return Serialize((string)value);
                case FieldType.Double:
                    return Float64Bytes((double)value);
                case FieldType.Float:
                    return Float32Bytes((float)value);
                case FieldType.Fixed64:
                case FieldType.UInt64:
                    return UInt64Bytes((ulong)value);
                case FieldType.Fixed32:
                case FieldType.UInt32:
                    return UInt32Bytes((uint)value);
                case FieldType.SFixed64:
                case FieldType.SInt64:
                case FieldType.Int64:
                    return Int64Bytes((long)value);
                case FieldType.SFixed32:
                case FieldType.SInt32:
                case FieldType.Int32:
                case FieldType.Enum:
                    return Int32Bytes((int)value);
                case FieldType.Bool: {
                        var data = new byte[4];
                        data[0] = (bool)value ? (byte)1 : (byte)0;
                        return data;
                    }
            }
            throw new ArgumentException(string.Format("unsupported map value type: {0}", field.FieldType));
        }

        private class SimpleReader(byte[][] data) : PerfectHash.IKeySource {
            protected byte[][] data = data;
            protected int idx = 0;

            public void Reset() => idx = 0;
            public int Total() => data.Length;
            public virtual ReadOnlySpan<byte> Next() => data[idx++];
        }

        private class StrReader(byte[][] data) : SimpleReader(data) {
            public override ReadOnlySpan<byte> Next() => Bytes.ExtractRaw(data[idx++].AsSpan());
        }
    }
}
