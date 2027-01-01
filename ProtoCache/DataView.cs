// Copyright (c) 2025, Ruan Kunliang.
// Use of this source code is governed by a BSD-style
// license that can be found in the LICENSE file.

using System.Buffers.Binary;

namespace ProtoCache {
    public readonly struct DataView(byte[] data, int offset = 0) {
        private readonly byte[] data = data;
        private readonly int start = offset;

        public static readonly DataView Null = default;
        public static readonly DataView Empty = new([], 0);

        // Only a missing view denotes an absent field. An invalid offset is a read error.
        internal bool IsMissing => data == null;
        public bool IsValid => data != null && (uint)start <= (uint)data.Length;
        public int Size => IsValid ? data.Length - start : 0;
        public ReadOnlySpan<byte> Span => data.AsSpan()[start..];
        public ReadOnlyMemory<byte> Memory => new ReadOnlyMemory<byte>(data)[start..];
        public DataView Forward(int delta) => new DataView(data, start + delta);

        public byte GetByte(int off = 0) => data[start + off];
        public bool GetBool(int off = 0) => data[start + off] != 0;
        public short GetInt16(int off = 0) => BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(start + off));
        public ushort GetUInt16(int off = 0) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(start + off));
        public int GetInt32(int off = 0) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(start + off));
        public uint GetUInt32(int off = 0) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(start + off));
        public long GetInt64(int off = 0) => BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(start + off));
        public ulong GetUInt64(int off = 0) => BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(start + off));
        public float GetFloat32(int off = 0) => BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(start + off));
        public double GetFloat64(int off = 0) => BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(start + off));
    }
}
