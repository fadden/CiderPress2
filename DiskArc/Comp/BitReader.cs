/*
 * Copyright 2026 faddenSoft
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */
using System;
using System.Diagnostics;

using CommonUtil;

namespace DiskArc.Comp {
    /// <summary>
    /// Reads bits from a data stream.  We can pull from the least- or most-significant bit
    /// of each byte.
    /// </summary>
    /// <remarks>
    /// We don't seek or test the length of the input stream, in case it's not file-backed.
    /// </remarks>
    public sealed class BitReader {
        private Stream mStream;
        private int mStreamLength;
        private int mBitCount;
        private const int MIN_BITS = 56;    // number of bits we ensure are present (max - 8)
        private ulong mBits;

        /// <summary>
        /// Returns the amount of data left to read, in bits.
        /// </summary>
        public int RemainingBits => mStreamLength * 8 + mBitCount;

        /// <summary>
        /// Constructor.
        /// </summary>
        /// <param name="input">Data stream.  Need not be seekable.</param>
        /// <param name="length">Length of data stream, in bytes.  May be shorter than the actual
        ///   length of the stream.</param>
        public BitReader(Stream input, int length) {
            Debug.Assert(input.CanRead);
            mStream = input;
            mStreamLength = length;
            mBitCount = 0;
        }


        /// <summary>
        /// Reads and returns a single bit (as integer 0 or 1).
        /// </summary>
        public int ReadBitBE() {
            return (int)ReadBitsBE(1);
        }

        /// <summary>
        /// Reads and returns multiple bits, starting from the most significant bit in each byte.
        /// </summary>
        /// <remarks>
        /// You can get the same result by pulling the msb repeatedly and shifting the result, e.g.
        /// <code>result = (result &lt;&lt; 1) | newBit</code>
        /// </remarks>
        /// <param name="count">Number of bits to read (max 56).</param>
        public ulong ReadBitsBE(int count) {
            Debug.Assert(count <= MIN_BITS);    // count may be zero, though that would be weird
            if (mBitCount < MIN_BITS) {
                LoadBitsBE();
            }
            if (count > mBitCount) {
                throw new IOException("ran out of bits");
            }
            // Grab from the big end.
            ulong result = mBits >> (64 - count);
            mBits <<= count;
            mBitCount -= count;
            return result;
        }

        /// <summary>
        /// Reads the next 8-bit byte from the input stream.
        /// </summary>
        public byte ReadByteBE() {
            return (byte)ReadBitsBE(8);
        }

        /// <summary>
        /// Loads the bit buffer for big-endian access.
        /// </summary>
        private void LoadBitsBE() {
            while (mBitCount < MIN_BITS) {
                if (mStreamLength == 0) {
                    // Can't refill buffer, but it's not an error until the buffer is empty.
                    return;
                }
                int newBits = mStream.ReadByte();
                if (newBits < 0) {
                    // Actual stream length was shorter than expected.
                    throw new IOException("passed end of stream unexpectedly");
                }
                mStreamLength--;
                // Add new bits to the little end of the buffer.
                mBits |= (ulong)newBits << (MIN_BITS - mBitCount);
                mBitCount += 8;
            }
        }


        /// <summary>
        /// Reads and returns a single bit (as integer 0 or 1).
        /// </summary>
        public int ReadBitLE() {
            return (int)ReadBitsLE(1);
        }

        /// <summary>
        /// Reads and returns multiple bits, starting from the least significant bit in each byte.
        /// </summary>
        /// <remarks>
        /// You can get the same result by pulling the lsb repeatedly, and placing it in the
        /// appropriate position, e.g.
        /// <code>result |= newBit &lt;&lt; bitsSoFar++</code>
        /// </remarks>
        /// <param name="count">Number of bits to read (max 56).</param>
        public ulong ReadBitsLE(int count) {
            Debug.Assert(count <= MIN_BITS);    // count may be zero, though that would be weird
            if (mBitCount < MIN_BITS) {
                LoadBitsLE();
            }
            if (count > mBitCount) {
                throw new IOException("ran out of bits");
            }
            // Grab from the little end.
            ulong result = mBits & ((1U << count) - 1);
            mBits >>= count;
            mBitCount -= count;
            return result;
        }

        /// <summary>
        /// Reads the next 8-bit byte from the input stream.
        /// </summary>
        public byte ReadByteLE() {
            return (byte)ReadBitsLE(8);
        }

        /// <summary>
        /// Loads the bit buffer for little-endian access.
        /// </summary>
        private void LoadBitsLE() {
            while (mBitCount < MIN_BITS) {
                if (mStreamLength == 0) {
                    // Can't refill buffer, but it's not an error until the buffer is empty.
                    return;
                }
                int newBits = mStream.ReadByte();
                if (newBits < 0) {
                    // Actual stream length was shorter than expected.
                    throw new IOException("passed end of stream unexpectedly");
                }
                mStreamLength--;
                // Add new bits to the big end of the buffer.
                mBits |= (ulong)newBits << mBitCount;
                mBitCount += 8;
            }
        }


        /// <summary>
        /// Simple unit test for BitReader and BitWriter.
        /// </summary>
        /// <returns>True on success.</returns>
        public static bool DebugTest() {
            byte[] values = new byte[] { 0xff, 0xf0, 0x81, 0xa5, 0xaa, 0x22, 0x37, 0x99, 0x01 };

            byte[] bufLE = new byte[values.Length];
            byte[] bufBE = new byte[values.Length];
            BitReader rdLE, rdBE;
            BitWriter wrLE, wrBE;

            // Copy with matching polarity.
            rdLE = new BitReader(new MemoryStream(values), values.Length);
            rdBE = new BitReader(new MemoryStream(values), values.Length);
            wrLE = new BitWriter(new MemoryStream(bufLE));
            wrBE = new BitWriter(new MemoryStream(bufBE));
            for (int i = 0; i < values.Length * 8; i++) {
                wrLE.WriteBitsLE(rdLE.ReadBitsLE(1), 1);
                wrBE.WriteBitsBE(rdBE.ReadBitsBE(1), 1);
            }
            // Verify.
            if (!RawData.CompareBytes(bufLE, values, values.Length)) {
                Debug.Assert(false);
                return false;
            }
            if (!RawData.CompareBytes(bufBE, values, values.Length)) {
                Debug.Assert(false);
                return false;
            }

            // Read one way and write the other.  This should reverse the order of bits in
            // each byte, but leave the bytes in the original order.
            byte[] reverse = new byte[values.Length];
            for (int i = 0; i < values.Length; i++) {
                reverse[i] = (byte)(CommonUtil.BitTwiddle.ReverseBits(values[i]) >> 24);
            }

            rdLE = new BitReader(new MemoryStream(values), values.Length);
            rdBE = new BitReader(new MemoryStream(values), values.Length);
            wrLE = new BitWriter(new MemoryStream(bufLE));
            wrBE = new BitWriter(new MemoryStream(bufBE));
            for (int i = 0; i < values.Length * 8; i++) {
                wrLE.WriteBitsLE(rdBE.ReadBitsBE(1), 1);
                wrBE.WriteBitsBE(rdLE.ReadBitsLE(1), 1);
            }
            // Verify.
            if (!RawData.CompareBytes(bufLE, reverse, values.Length)) {
                Debug.Assert(false);
                return false;
            }
            if (!RawData.CompareBytes(bufBE, reverse, values.Length)) {
                Debug.Assert(false);
                return false;
            }

            // Read larger chunks.  Use a prime number larger than a byte.
            int remaining = values.Length * 8;
            int ioLen = 11;
            rdLE = new BitReader(new MemoryStream(values), values.Length);
            rdBE = new BitReader(new MemoryStream(values), values.Length);
            wrLE = new BitWriter(new MemoryStream(bufLE));
            wrBE = new BitWriter(new MemoryStream(bufBE));
            for (int i = 0; i < values.Length * 8; i++) {
                if (ioLen > remaining) {
                    ioLen = remaining;
                }
                if (ioLen == 0) {
                    break;
                }
                wrLE.WriteBitsLE(rdLE.ReadBitsLE(ioLen), ioLen);
                wrBE.WriteBitsBE(rdBE.ReadBitsBE(ioLen), ioLen);
                remaining -= ioLen;
            }
            // Verify.
            if (!RawData.CompareBytes(bufLE, values, values.Length)) {
                Debug.Assert(false);
                return false;
            }
            if (!RawData.CompareBytes(bufBE, values, values.Length)) {
                Debug.Assert(false);
                return false;
            }

            return true;
        }
    }
}
