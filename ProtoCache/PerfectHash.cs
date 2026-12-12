// Copyright (c) 2025, Ruan Kunliang.
// Use of this source code is governed by a BSD-style
// license that can be found in the LICENSE file.

using System.Collections;
using System.Buffers.Binary;


namespace ProtoCache {
    public sealed class PerfectHash {
        private readonly DataView data;
        private readonly int size;
        private readonly int byteSize;
        private readonly int section;

        public int Size => size;
        public ReadOnlySpan<byte> Data => data.Span[..byteSize];
        public int ByteSize => byteSize;

        public PerfectHash(byte[] data) : this(new DataView(data)) {}
        public PerfectHash(DataView data) {
            if (data.Size < 4) {
                throw new ArgumentException("too short data");
            }
            size = data.GetInt32() & 0xfffffff;
            if (size < 2) {
                byteSize = 4;
                section = 0;
                this.data = data;
                return;
            }
            section = CalcSectionSize(size);
            var n = CalcBitmapSize(section);
            if (size > 0xffff) {
                n += n / 2;
            } else if (size > 0xff) {
                n += n / 4;
            } else if (size > 24) {
                n += n / 8;
            }
            byteSize = n + 8;
            if (data.Size < byteSize) {
                throw new ArgumentException("too short data");
            }
            this.data = data;
        }

        private PerfectHash(byte[] data, int size, int section) {
            this.data = new DataView(data);
            this.byteSize = data.Length;
            this.size = size;
            this.section = section;
        }

        private static int CalcSectionSize(int size) {
            return Math.Max(10, (int)((size * 105L + 255) / 256));
        }

        private static int CalcBitmapSize(int section) {
            return (((section * 3 + 31) & ~31) / 4);
        }

        private static int CountValidSlot(ulong v) {
            v = (v & 0x5555555555555555UL) & (v >> 1);
            return 32 - System.Numerics.BitOperations.PopCount(v);
        }

        private static void CalcSlots(uint seed, int section, ReadOnlySpan<byte> key, out int slot0, out int slot1, out int slot2) {
            var h = Hash.Hash128(key, (ulong)seed & 0xffffffffL);
            slot0 = (int)((uint)h.low % (uint)section);
            slot1 = (int)((uint)(h.low >> 32) % (uint)section) + section;
            slot2 = (int)((uint)h.high % (uint)section) + section * 2;
        }

        private static int Bit2(DataView data, int pos) {
            var blk = pos >>> 2;
            var sft = (pos & 3) << 1;
            return (data.GetByte(blk) >> sft) & 3;
        }

        private static int Bit2(ReadOnlySpan<byte> data, int pos) {
            var blk = pos >>> 2;
            var sft = (pos & 3) << 1;
            return (data[blk] >> sft) & 3;
        }

        private static void SetBit2on11(Span<byte> data, int pos, int val) {
            var blk = pos >>> 2;
            var sft = (pos & 3) << 1;
            data[blk] ^= (byte)((~val & 3) << sft);
        }


        /// <summary>Builds an index from stable, unique key bytes.</summary>
        /// <remarks>The seed search is bounded. If no graph can be built, this method throws.</remarks>
        public static PerfectHash Build(IKeySource src) => Build(src, false, out _);

        internal static PerfectHash BuildWithOrder(IKeySource src, out int[] order) =>
            Build(src, true, out order);

        private static PerfectHash Build(IKeySource src, bool needOrder, out int[] order) {
            int size = src.Total();
            if (size < 0 || size > 0xfffffff) {
                throw new ArgumentException("illegal size");
            }
            order = [];
            if (size < 2) {
                if (needOrder && size == 1) {
                    order = [0];
                }
                var header = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(header, size);
                return new PerfectHash(header, size, 0);
            }

            int width = size > 0xffff ? 4 : size > 0xff ? 2 : 1;
            var section = CalcSectionSize(size);
            var bmsz = CalcBitmapSize(section);
            var bytes = 8 + bmsz;
            if (bmsz > 8) {
                bytes += (bmsz / 8) * width;
            }
            var data = new byte[bytes];
            var view = new Span<byte>(data);

            var graph = new Graph(size);
            var free = new int[size];
            var book = new BitArray(section*3);

            var bitmap = view[8..];
            var table = view[(8 + bmsz)..];
            BinaryPrimitives.WriteInt32LittleEndian(view, size);

            var rand = new Random();
            // Small graphs can need many seeds even when the index uses wider entries.
            // Stop at the first success; the budget must not shrink at 256 keys.
            for (int chance = 40; chance > 0; chance--) {
                var seed = (uint)rand.NextInt64(1L << 32);
                BinaryPrimitives.WriteUInt32LittleEndian(view[4..], seed);
                graph.Init(seed, src);
                if (!graph.Tear(free, book)) {
                    continue;
                }
                graph.Mapping(free, book, bitmap);
                if (bmsz > 8) {
                    int cnt = 0;
                    switch (width) {
                        case 4:
                            for (int i = 0; i < bmsz / 8; i++) {
                                BinaryPrimitives.WriteInt32LittleEndian(table[(i*4)..], cnt);
                                cnt += CountValidSlot(BinaryPrimitives.ReadUInt64LittleEndian(bitmap[(i*8)..]));
                            }
                            break;
                        case 2:
                            for (int i = 0; i < bmsz / 8; i++) {
                                BinaryPrimitives.WriteUInt16LittleEndian(table[(i*2)..], (ushort)cnt);
                                cnt += CountValidSlot(BinaryPrimitives.ReadUInt64LittleEndian(bitmap[(i * 8)..]));
                            }
                            break;
                        default:
                            for (int i = 0; i < bmsz / 8; i++) {
                                table[i] = (byte)cnt;
                                cnt += CountValidSlot(BinaryPrimitives.ReadUInt64LittleEndian(bitmap[(i * 8)..]));
                            }
                            break;
                    }
                    if (cnt != size) {
                        throw new Exception("item lost");
                    }
                }
                var index = new PerfectHash(data, size, section);
                if (needOrder) {
                    // Mapping consumed the peel queue. Reuse it for slot -> input index.
                    order = free;
                    graph.FillOrder(index, order);
                }
                return index;
            }

            throw new Exception("fail to build perfect-hash");
        }

        public int Locate(ReadOnlySpan<byte> key) {
            if (size < 2) {
                return 0;
            }
            CalcSlots(data.GetUInt32(4), section, key, out int slot0, out int slot1, out int slot2);

            return LocateSlots(slot0, slot1, slot2);
        }

        private int LocateSlots(int slot0, int slot1, int slot2) {
            var bitmap = data.Forward(8);
            var table = bitmap.Forward(CalcBitmapSize(section));

            var m = Bit2(bitmap, slot0) + Bit2(bitmap, slot1) + Bit2(bitmap, slot2);
            var slot = (m % 3) switch {
                0 => slot0,
                1 => slot1,
                _ => slot2,
            };

            var a = slot >>> 5;
            var b = slot & 31;

            int off = 0;
            if (size > 0xffff) {
                off = (int)table.GetUInt32(a * 4);
            } else if (size > 0xff) {
                off = (int)table.GetUInt16(a * 2);
            } else if (size > 24) {
                off = (int)table.GetByte(a);
            }

            var block = bitmap.GetUInt64(a * 8);
            block |= 0xffffffffffffffffL << (b << 1);
            return off + CountValidSlot(block);
        }

        public interface IKeySource {
            void Reset();
            int Total();
            ReadOnlySpan<byte> Next();
        }

        private struct Vertex {
            public int slot;
            public int prev;
            public int next;
        }

        private sealed class Graph {
            // Small/medium graphs use blocks below the LOH threshold. Large graphs
            // already need large temporary buffers and benefit from one contiguous block.
            private readonly int edgeShift;
            private readonly int edgeMask;
            public Vertex[][] edges;
            public int[] nodes;

            public Graph(int size) {
                edgeShift = size > 0xffff ? 30 : 11;
                edgeMask = (1 << edgeShift) - 1;
                edges = new Vertex[(size + edgeMask) >> edgeShift][];
                for (int i = 0; i < edges.Length; i++) {
                    edges[i] = new Vertex[Math.Min(1 << edgeShift, size - (i << edgeShift)) * 3];
                }
                var section = CalcSectionSize(size);
                nodes = new int[section * 3];
            }

            private Span<Vertex> Edge(int index) => edges[index >> edgeShift].AsSpan((index & edgeMask) * 3, 3);
            private ref Vertex At(int index, int offset) => ref edges[index >> edgeShift][(index & edgeMask) * 3 + offset];

            private static bool TestAndSet(BitArray book, int pos) {
                if (book.Get(pos)) {
                    return false;
                }
                book.Set(pos, true);
                return true;
            }

            public void Init(uint seed, IKeySource src) {
                Array.Fill(nodes, -1);
                var section = nodes.Length / 3;
                var total = src.Total();
                src.Reset();
                for (int i = 0; i < total; i++) {
                    var edge = Edge(i);
                    CalcSlots(seed, section, src.Next(), out edge[0].slot, out edge[1].slot, out edge[2].slot);
                    for (int j = 0; j < 3; j++) {
                        edge[j].prev = -1;
                        edge[j].next = nodes[edge[j].slot];
                        nodes[edge[j].slot] = i;
                        if (edge[j].next != -1) {
                            At(edge[j].next, j).prev = i;
                        }
                    }
                }
            }

            public bool Tear(int[] free, BitArray book) {
                book.SetAll(false);

                int tail = 0;
                for (int i = free.Length - 1; i >= 0; i--) {
                    var edge = Edge(i);
                    for (int j = 0; j < 3; j++) {
                        if (edge[j].prev == -1 && edge[j].next == -1 && TestAndSet(book, i)) {
                            free[tail++] = i;
                        }
                    }
                }

                for (int head = 0; head < tail; head++) {
                    var curr = free[head];
                    var edge = Edge(curr);
                    for (int j = 0; j < 3; j++) {
                        var i = -1;
                        if (edge[j].prev != -1) {
                            i = edge[j].prev;
                            At(i, j).next = edge[j].next;
                        }
                        if (edge[j].next != -1) {
                            i = edge[j].next;
                            At(i, j).prev = edge[j].prev;
                        }
                        if (i == -1) {
                            continue;
                        }
                        if (At(i, j).prev == -1 && At(i, j).next == -1 && TestAndSet(book, i)) {
                            free[tail++] = i;
                        }
                    }
                }

                return tail == free.Length;
            }

            public void FillOrder(PerfectHash index, int[] order) {
                // Peeling changes the links but preserves each key's three hash slots.
                for (int i = 0; i < order.Length; i++) {
                    var edge = Edge(i);
                    order[index.LocateSlots(edge[0].slot, edge[1].slot, edge[2].slot)] = i;
                }
            }

            public void Mapping(int[] free, BitArray book, Span<byte> data) {
                book.SetAll(false);
                data.Fill(byte.MaxValue);

                for (int i = free.Length - 1; i >= 0; i--) {
                    var edge = Edge(free[i]);
                    int a = edge[0].slot;
                    int b = edge[1].slot;
                    int c = edge[2].slot;
                    if (TestAndSet(book, a)) {
                        book.Set(b, true);
                        book.Set(c, true);
                        int sum = Bit2(data, b) + Bit2(data, c);
                        SetBit2on11(data, a, (6 - sum) % 3);
                    } else if (TestAndSet(book, b)) {
                        book.Set(c, true);
                        int sum = Bit2(data, a) + Bit2(data, c);
                        SetBit2on11(data, b, (7 - sum) % 3);
                    } else if (TestAndSet(book, c)) {
                        int sum = Bit2(data, a) + Bit2(data, b);
                        SetBit2on11(data, c, (8 - sum) % 3);
                    } else {
                        throw new Exception("broken graph");
                    }
                }
            }
        }

    }
}
