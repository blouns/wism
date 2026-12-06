using System;
using System.Collections.Generic;
using System.IO;

namespace Wism.ModKit.Warlords
{
    /// <summary>
    ///     Unpacks an LZEXE 0.90 or 0.91 compressed DOS executable in memory.
    ///     The output is a plain MZ image whose file offsets match a conventional unpacker.
    /// </summary>
    public static class Lzexe
    {
        public static bool IsPacked(byte[] data)
        {
            if (data == null || data.Length < 0x20)
            {
                return false;
            }

            var tag = System.Text.Encoding.ASCII.GetString(data, 0x1C, 4);
            return IsMz(data) && (tag == "LZ90" || tag == "LZ91");
        }

        public static byte[] Unpack(byte[] data)
        {
            if (data == null || data.Length < 0x20 || !IsMz(data))
            {
                throw new InvalidDataException("Not an MZ executable.");
            }

            var header = new int[16];
            for (var i = 0; i < 16; i++)
            {
                header[i] = U16(data, i * 2);
            }

            if (header[0x0C] != 0x1C || header[0x0D] != 0)
            {
                throw new InvalidDataException("Not an LZEXE-style header.");
            }

            var tag = System.Text.Encoding.ASCII.GetString(data, 0x1C, 4);
            int version;
            if (tag == "LZ90")
            {
                version = 90;
            }
            else if (tag == "LZ91")
            {
                version = 91;
            }
            else
            {
                throw new InvalidDataException("Unknown LZEXE tag '" + tag + "'.");
            }

            var outHeader = (int[])header.Clone();
            var stubOffset = (header[0x0B] + header[4]) << 4;
            var inf = new int[8];
            for (var i = 0; i < 8; i++)
            {
                inf[i] = U16(data, stubOffset + i * 2);
            }

            outHeader[0x0A] = inf[0];
            outHeader[0x0B] = inf[1];
            outHeader[0x08] = inf[2];
            outHeader[0x07] = inf[3];
            outHeader[0x0C] = 0x1C;

            var relocs = BuildRelocations(data, outHeader, version, stubOffset);
            var rawHeaderLength = 0x1C + relocs.Count;
            var headerPad = (0x200 - rawHeaderLength) & 0x1FF;
            var headerLength = rawHeaderLength + headerPad;
            outHeader[4] = headerLength >> 4;

            var load = Decompress(data, header, inf);

            if (header[6] != 0)
            {
                outHeader[5] = (outHeader[5] - (inf[5] + ((inf[6] + 15) >> 4) + 9)) & 0xFFFF;
                if (header[6] != 0xFFFF)
                {
                    outHeader[6] = (outHeader[6] - (header[5] - outHeader[5])) & 0xFFFF;
                }
            }

            outHeader[1] = (load.Count + (outHeader[4] << 4)) & 0x1FF;
            outHeader[2] = ((load.Count + (outHeader[4] << 4) + 0x1FF) >> 9) & 0xFFFF;

            var output = new byte[headerLength + load.Count];
            for (var i = 0; i < 14; i++)
            {
                output[i * 2] = (byte)(outHeader[i] & 0xFF);
                output[i * 2 + 1] = (byte)((outHeader[i] >> 8) & 0xFF);
            }

            relocs.CopyTo(output, 0x1C);
            load.CopyTo(output, headerLength);
            return output;
        }

        private static List<byte> BuildRelocations(byte[] data, int[] outHeader, int version, int stubOffset)
        {
            var relocs = new List<byte>();
            var count = 0;
            if (version == 90)
            {
                var pos = stubOffset + 0x19D;
                var seg = 0;
                while (seg != 0x10000)
                {
                    var n = U16(data, pos);
                    pos += 2;
                    for (var i = 0; i < n; i++)
                    {
                        var off = U16(data, pos);
                        pos += 2;
                        AddWord(relocs, off);
                        AddWord(relocs, seg & 0xFFFF);
                        count++;
                    }

                    seg += 0x1000;
                }
            }
            else
            {
                var pos = stubOffset + 0x158;
                var off = 0;
                var seg = 0;
                while (true)
                {
                    int span = data[pos++];
                    if (span == 0)
                    {
                        span = U16(data, pos);
                        pos += 2;
                        if (span == 0)
                        {
                            seg += 0x0FFF;
                            continue;
                        }

                        if (span == 1)
                        {
                            break;
                        }
                    }

                    off += span;
                    seg += (off & ~0x0F) >> 4;
                    off &= 0x0F;
                    AddWord(relocs, off);
                    AddWord(relocs, seg & 0xFFFF);
                    count++;
                }
            }

            outHeader[3] = count & 0xFFFF;
            return relocs;
        }

        private static List<byte> Decompress(byte[] data, int[] header, int[] inf)
        {
            var offset = (header[0x0B] - inf[4] + header[4]) << 4;
            var bits = new BitReader(data, offset);
            var output = new List<byte>(data.Length * 3);
            while (true)
            {
                if (bits.Bit() == 1)
                {
                    output.Add(bits.Byte());
                    continue;
                }

                int length;
                int span;
                if (bits.Bit() == 0)
                {
                    length = (bits.Bit() << 1) | bits.Bit();
                    length += 2;
                    span = bits.Byte() | 0xFF00;
                }
                else
                {
                    span = bits.Byte();
                    length = bits.Byte();
                    span |= ((length & ~0x07) << 5) | 0xE000;
                    length = (length & 0x07) + 2;
                    if (length == 2)
                    {
                        length = bits.Byte();
                        if (length == 0)
                        {
                            break;
                        }

                        if (length == 1)
                        {
                            continue;
                        }

                        length += 1;
                    }
                }

                var signedSpan = span < 0x8000 ? span : span - 0x10000;
                for (var i = 0; i < length; i++)
                {
                    var source = output.Count + signedSpan;
                    if (source < 0)
                    {
                        throw new InvalidDataException("LZEXE back-reference points before the start of output.");
                    }

                    output.Add(output[source]);
                }
            }

            return output;
        }

        private static bool IsMz(byte[] data)
        {
            var magic = U16(data, 0);
            return magic == 0x5A4D || magic == 0x4D5A;
        }

        private static int U16(byte[] data, int offset)
        {
            if (offset < 0 || offset + 1 >= data.Length)
            {
                throw new InvalidDataException("Read past end of executable at 0x" + offset.ToString("X") + ".");
            }

            return data[offset] | (data[offset + 1] << 8);
        }

        private static void AddWord(List<byte> list, int value)
        {
            list.Add((byte)(value & 0xFF));
            list.Add((byte)((value >> 8) & 0xFF));
        }

        private sealed class BitReader
        {
            private readonly byte[] data;
            private int position;
            private int count;
            private int buffer;

            public BitReader(byte[] data, int offset)
            {
                this.data = data;
                this.position = offset;
                this.count = 0x10;
                this.buffer = this.Word();
            }

            public byte Byte()
            {
                if (this.position >= this.data.Length)
                {
                    throw new InvalidDataException("LZEXE stream ended early.");
                }

                return this.data[this.position++];
            }

            public int Bit()
            {
                var bit = this.buffer & 1;
                this.count--;
                if (this.count == 0)
                {
                    this.buffer = this.Word();
                    this.count = 0x10;
                }
                else
                {
                    this.buffer >>= 1;
                }

                return bit;
            }

            private int Word()
            {
                var value = U16(this.data, this.position);
                this.position += 2;
                return value;
            }
        }
    }
}
