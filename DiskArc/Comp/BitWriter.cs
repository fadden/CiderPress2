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

namespace DiskArc.Comp {
    /// <summary>
    /// Writes bits to a data stream.
    /// </summary>
    public sealed class BitWriter {
        private const int MIN_BITS = 56;    // number of bits we allow in a single write op
        private Stream mStream;
        private int mBitCount;
        private ulong mBits;

        /// <summary>
        /// Constructor.
        /// </summary>
        /// <param name="input">Data stream.  Need not be seekable.</param>
        public BitWriter(Stream output) {
            Debug.Assert(output.CanWrite);
            mStream = output;
            mBitCount = 0;
        }

        /// <summary>
        /// Writes multiple bits, starting with the most significant bit in each byte.
        /// </summary>
        /// <param name="bits">Data bits.</param>
        /// <param name="count">Number of bits to write (max 56).</param>
        public void WriteBitsBE(ulong bits, int count) {
            Debug.Assert(count >= 0 && count <= MIN_BITS);
            Debug.Assert(mBitCount >= 0);   // don't write after Finish()
            mBits |= bits << (MIN_BITS + 8 - mBitCount - count);
            mBitCount += count;
            while (mBitCount >= 8) {        // write full bytes to stream, from the big end
                mStream.WriteByte((byte)(mBits >> MIN_BITS));
                mBits <<= 8;
                mBitCount -= 8;
            }
        }

        /// <summary>
        /// Writes one 8-bit byte to the output.
        /// </summary>
        public void WriteByteBE(byte by) {
            WriteBitsBE(by, 8);
        }


        /// <summary>
        /// Writes multiple bits, starting with the least significant bit in each byte.
        /// </summary>
        /// <param name="bits">Data bits.</param>
        /// <param name="count">Number of bits to write (max 56).</param>
        public void WriteBitsLE(ulong bits, int count) {
            Debug.Assert(count >= 0 && count <= MIN_BITS);
            Debug.Assert(mBitCount >= 0);   // don't write after Finish()
            mBits |= bits << mBitCount;     // merge all bits into buffer
            mBitCount += count;
            while (mBitCount >= 8) {        // write full bytes to stream
                mStream.WriteByte((byte)mBits);
                mBits >>= 8;
                mBitCount -= 8;
            }
        }

        /// <summary>
        /// Writes one 8-bit byte to the output.
        /// </summary>
        public void WriteByteLE(byte by) {
            WriteBitsLE(by, 8);
        }

        /// <summary>
        /// Writes any pending bits to the stream.  The remainder of the byte will be zeroed.
        /// After this is called, no more data may be written to the stream.
        /// </summary>
        public void Finish() {
            if (mBitCount != 0) {
                mStream.WriteByte((byte)mBits);
            }
            mBitCount = -1024;
        }
    }
}
