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
using System.IO.Compression;

using CommonUtil;

namespace DiskArc.Comp {
    /// <summary>
    /// Streaming implementation of StuffIt's Arsenic compression (algorithm 15).
    /// Only the decoder has been implemented.
    /// </summary>
    /// <remarks>
    /// <para>The primary source for this algorithm is the open-source version of
    /// The Unarchiver and its
    /// <see href="https://github.com/ashang/unar/blob/master/XADMaster/XADStuffItArsenicHandle.m">Arsenic</see>
    /// decompressor.  This is a direct port.</para>
    /// <para>The file sizes used in StuffIt v1.5/v5 archives are 32 bits, so we don't currently
    /// try to handle files larger than 2GB.</para>
    /// </remarks>
    public class ArsenicStream : Stream {
        public override bool CanRead {
            get { return mCompressionMode == CompressionMode.Decompress; }
        }
        public override bool CanWrite {
            get { return mCompressionMode == CompressionMode.Compress; }
        }
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        /// <summary>
        /// Compressed data is read from or written to this stream.
        /// </summary>
        private Stream mCompDataStream;

        /// <summary>
        /// Leave the compressed data stream open when we are disposed?
        /// </summary>
        private bool mLeaveOpen;

        /// <summary>
        /// To compress or not to compress?
        /// </summary>
        private CompressionMode mCompressionMode;

        /// <summary>
        /// Constructor.
        /// </summary>
        /// <param name="compDataStream">Stream that holds compressed data.  Must be positioned
        ///   at the start.  May be part of a larger stream (i.e. file archive).</param>
        /// <param name="mode">Flag that indicates whether we will be compressing or
        ///   expanding data.</param>
        /// <param name="leaveOpen">Flag that determines whether we close the compressed
        ///   data stream when we are disposed.</param>
        /// <param name="compDataStreamLen">Decompression: length of compressed data.</param>
        public ArsenicStream(Stream compDataStream, CompressionMode mode, bool leaveOpen,
                long compDataStreamLen) {
            //throw new NotSupportedException("Compression format not supported");

            mCompDataStream = compDataStream;
            mCompressionMode = mode;
            mLeaveOpen = leaveOpen;

            if (mode == CompressionMode.Compress) {
                Debug.Assert(compDataStream.CanWrite);
                InitCompress();
            } else if (mode == CompressionMode.Decompress) {
                Debug.Assert(compDataStream.CanRead);
                if (compDataStreamLen < 0) {
                    throw new ArgumentException("Invalid value for " + nameof(compDataStreamLen));
                }
                InitExpand(compDataStreamLen);
            } else {
                throw new ArgumentException("Invalid mode: " + mode);
            }
        }

        // IDisposable, from Stream
        protected override void Dispose(bool disposing) {
            if (disposing && mCompDataStream != null) {
                if (mCompressionMode == CompressionMode.Compress) {
                    FinishCompression();
                }

                if (!mLeaveOpen) {
                    mCompDataStream.Close();
                }

#pragma warning disable CS8625
                mCompDataStream = null;
#pragma warning restore CS8625
            }
            base.Dispose(disposing);
        }

        // Single-byte buffer for ReadByte/WriteByte.
        private byte[] mSingleBuf = new byte[1];

        // Stream
        public override int ReadByte() {
            if (Read(mSingleBuf, 0, 1) == 0) {
                return -1;      // EOF reached
            }
            return mSingleBuf[0];
        }

        // Stream
        public override void WriteByte(byte value) {
            mSingleBuf[0] = value;
            Write(mSingleBuf, 0, 1);
        }

        // Stream
        public override void Flush() {
            throw new NotSupportedException();
        }

        // Stream
        public override long Seek(long offset, SeekOrigin origin) {
            throw new NotSupportedException();
        }

        // Stream
        public override void SetLength(long value) {
            throw new NotSupportedException();
        }


        #region Compress

        /// <summary>
        /// Prepares object for compression.
        /// </summary>
        private void InitCompress() {
            throw new NotImplementedException();
        }

        /// <summary>
        /// Receives uncompressed data to be compressed.  (Stream call.)
        /// </summary>
        public override void Write(byte[] buffer, int offset, int count) {
            throw new NotImplementedException();
        }

        /// <summary>
        /// Finishes compression operation.  This method is called when this object is closed,
        /// indicating that all data has been provided.
        /// </summary>
        private void FinishCompression() {
            throw new NotImplementedException();
        }

        #endregion Compress


        #region Expand

        private const int NUM_MTF_MODELS = 7;

        private bool mExpHeaderRead;
        private BitReader? mExpBitReader;
        private int mExpBlockBits;
        private byte[] mExpBlock = Array.Empty<byte>();
        private int[] mExpTransform = Array.Empty<int>();
        private int mExpBytesInBlock;
        private uint mExpCalcCRC, mExpFileCRC;
        private bool mExpInputEOF;
        private int mExpOutCount;

        // Arithmetic decoder.
        private ArithmeticDecoder? mExpDecoder;
        private ArithmeticModel? mExpInitialModel;
        private ArithmeticModel? mExpSelectorModel;
        private ArithmeticModel[]? mExpMTFModels;
        // BWT and MTF decoder.
        private MTFDecoder? mExpMTFDecoder;
        private int mExpTransformIndex;
        // RLE-4.
        private int mExpRepeatLen;
        private int mExpMatchCount;
        private byte mExpPrevByte;
        // Scrambler.
        private bool mExpRandomized;
        private int mExpRandIndex;
        private int mExpRandCount;


        /// <summary>
        /// Prepares object for decompression.
        /// </summary>
        private void InitExpand(long compDataStreamLen) {
            mExpHeaderRead = false;

            mExpBitReader = new BitReader(mCompDataStream, (int)compDataStreamLen);
            mExpBlockBits = -1;
            mExpBytesInBlock = 0;
            mExpCalcCRC = 0;
            mExpFileCRC = 0;
            mExpInputEOF = false;
            mExpOutCount = 0;

            mExpDecoder = new ArithmeticDecoder(mExpBitReader);
            mExpInitialModel = new ArithmeticModel(0, 1, 1, 256);
            mExpSelectorModel = new ArithmeticModel(0, 10, 8, 1024);
            mExpMTFModels = new ArithmeticModel[NUM_MTF_MODELS];
            mExpMTFModels[0] = new ArithmeticModel(2, 3, 8, 1024);
            mExpMTFModels[1] = new ArithmeticModel(4, 7, 4, 1024);
            mExpMTFModels[2] = new ArithmeticModel(8, 15, 4, 1024);
            mExpMTFModels[3] = new ArithmeticModel(16, 31, 4, 1024);
            mExpMTFModels[4] = new ArithmeticModel(32, 63, 2, 1024);
            mExpMTFModels[5] = new ArithmeticModel(64, 127, 2, 1024);
            mExpMTFModels[6] = new ArithmeticModel(128, 255, 1, 1024);
            mExpInitialModel.ResetModel();

            mExpMTFDecoder = new MTFDecoder();
        }

        /// <summary>
        /// Reads uncompressed data.  (Stream call.)
        /// </summary>
        public override int Read(byte[] buffer, int offset, int count) {
            if (!mExpHeaderRead) {
                ReadHeader();
                mExpHeaderRead = true;
                int blockSize = 1 << mExpBlockBits;
                mExpBlock = new byte[blockSize];
                mExpTransform = new int[blockSize];
            }

            int startOffset = offset;
            while (count-- != 0) {
                int val = GetNextByte();
                if (val < 0) {
                    break;
                }
                buffer[offset++] = (byte)val;
            }

            return offset - startOffset;
        }

        /// <summary>
        /// Reads the compression header.
        /// </summary>
        private void ReadHeader() {
            Debug.Assert(mExpDecoder != null);
            Debug.Assert(mExpInitialModel != null);

            // Start the decoder, and read the signature bytes.
            mExpDecoder.Start();
            byte AA = (byte)mExpDecoder.NextArithmeticBitString(mExpInitialModel, 8);
            byte ss = (byte)mExpDecoder.NextArithmeticBitString(mExpInitialModel, 8);
            if (AA != (byte)'A' || ss != (byte)'s') {
                throw new InvalidDataException("Invalid compressed data stream");
            }

            // Decode the BWT block size.  4 bits allows 2^9 (512B) to 2^24 (16MB).
            mExpBlockBits = mExpDecoder.NextArithmeticBitString(mExpInitialModel, 4) + 9;
            //Debug.WriteLine("blockSize=" + (1 << mExpBlockBits));
        }

        /// <summary>
        /// Gets the next byte of uncompresed data.
        /// </summary>
        /// <remarks>
        /// We can't easily decompress the block of unBWTed data to a buffer, because the
        /// maximum expansion from the RLE could be huge.
        /// </remarks>
        /// <returns>Next byte value, or -1 if EOF reached.</returns>
        private int GetNextByte() {
            byte outVal;
            do {
                // If we're in a run, output the value.
                if (mExpRepeatLen > 0) {
                    mExpRepeatLen--;
                    outVal = mExpPrevByte;
                    break;
                }

                // Do we need to load more data?
                if (mExpOutCount >= mExpBytesInBlock) {
                    if (mExpInputEOF) {
                        return -1;
                    }

                    // No data, read the next chunk of BWT data.  We're not expecting to find a
                    // completely empty BWT block, but it's possible.
                    ReadBWTBlock();
                    if (mExpInputEOF) {
                        if (mExpCalcCRC != mExpFileCRC) {
                            // StuffIt v5 doesn't calculate the record header CRC, so it's
                            // important to throw an exception here if it doesn't match.
                            throw new InvalidDataException("CRC mismatch");
                        }
                        return -1;
                    }
                    Debug.WriteLine("Read BWT block, len=" + mExpBytesInBlock);
                    if (mExpBytesInBlock == 0) {
                        Debug.WriteLine("WOW: found empty BWT block");
                        continue;       // unexpected; try again?
                    }
                    mExpOutCount = 0;

                    // Reset RLE and scrambler.
                    mExpMatchCount = 0;
                    mExpPrevByte = 0;   // allows 3-byte 0x00 match at start of block?
                    mExpRandIndex = 0;
                    mExpRandCount = sRandomizationTable[0];
                    Debug.Assert(mExpRepeatLen == 0);
                }

                // Copy values, watching for four in a row.  If we see that, the next byte is
                // a count of additional occurrences of that value.  Note the value will be
                // zero if there happen to be exactly four bytes in the run.
                mExpTransformIndex = mExpTransform[mExpTransformIndex];
                byte tval = mExpBlock[mExpTransformIndex];

                if (mExpRandomized && mExpRandCount == mExpOutCount) {
                    tval ^= 1;
                    mExpRandIndex = (mExpRandIndex + 1) & 0xff;     // 256 entries in table
                    mExpRandCount += sRandomizationTable[mExpRandIndex];
                }
                mExpOutCount++;

                if (mExpMatchCount == 4) {
                    mExpMatchCount = 0;
                    if (tval == 0) {
                        // Repeat count is zero, so we have nothing to output.  This is most
                        // likely the end of a block, so loop back and try again.
                        continue;
                    }
                    mExpRepeatLen = tval - 1;
                    outVal = mExpPrevByte;
                } else {
                    if (tval == mExpPrevByte) {
                        mExpMatchCount++;
                    } else {
                        mExpMatchCount = 1;
                        mExpPrevByte = tval;
                    }
                    outVal = tval;
                }

                break;
            } while (true);

            mExpCalcCRC = CRC32.OnByte(mExpCalcCRC, outVal);
            return outVal;
        }

        /// <summary>
        /// Decodes a block of data compressed with BWT, MTF, and arithmetic coding.
        /// This fills the "block" buffer, then performs the inverse BWT to populate the
        /// "transform" buffer.
        /// </summary>
        private void ReadBWTBlock() {
            Debug.Assert(mExpDecoder != null && mExpInitialModel != null &&
                mExpSelectorModel != null && mExpMTFModels != null && mExpMTFDecoder != null);
            Debug.Assert(!mExpInputEOF);

            // Read block header.  If we've run out of blocks, read the CRC.
            bool endOfBlocks = mExpDecoder.NextArithmeticSymbol(mExpInitialModel) != 0;
            if (endOfBlocks) {
                mExpInputEOF = true;
                mExpFileCRC = (uint)mExpDecoder.NextArithmeticBitString(mExpInitialModel, 32);
                Debug.WriteLine("Arsenic found endOfBlocks, remaining bits=" +
                    mExpBitReader!.RemainingBits);
                return;
            }
            mExpRandomized = mExpDecoder.NextArithmeticSymbol(mExpInitialModel) != 0;
            mExpTransformIndex =
                mExpDecoder.NextArithmeticBitString(mExpInitialModel, mExpBlockBits);

            // Reset arithmetic models and MTF decoder.
            mExpSelectorModel.ResetModel();
            for (int i = 0; i < mExpMTFModels.Length; i++) {
                mExpMTFModels[i].ResetModel();
            }
            mExpMTFDecoder.Reset();

            mExpBytesInBlock = 0;
            int blockSize = 1 << mExpBlockBits;

            //
            // Unpack the compressed BWT data.
            //
            while (true) {
                int sel = mExpDecoder.NextArithmeticSymbol(mExpSelectorModel);
                if (sel == 0 || sel == 1) {
                    // Zero counting.  Subsequent 0/1 values update the zero count.
                    int zeroState = 1;
                    int zeroCount = 0;
                    while (sel < 2) {
                        if (sel == 0) {
                            zeroCount += zeroState;
                        } else if (sel == 1) {
                            zeroCount += 2 * zeroState;
                        }
                        zeroState *= 2;
                        sel = mExpDecoder.NextArithmeticSymbol(mExpSelectorModel);
                    }
                    if (mExpBytesInBlock + zeroCount > blockSize) {
                        throw new InvalidDataException("Buffer overrun while zero counting");
                    }
                    byte value = mExpMTFDecoder.DecodeSymbol(0);
                    for (int i = 0; i < zeroCount; i++) {
                        mExpBlock[mExpBytesInBlock++] = value;
                    }
                }

                int symbol;
                if (sel == 10) {
                    // End of block reached.
                    break;
                } else if (sel == 2) {
                    symbol = 1;
                } else {
                    // sel is [3,9], decode next symbol with appropriate model.
                    symbol = mExpDecoder.NextArithmeticSymbol(mExpMTFModels[sel - 3]);
                }
                Debug.Assert(symbol == (byte)symbol);

                if (mExpBytesInBlock >= blockSize) {
                    throw new InvalidDataException("Buffer overrun while decoding MTF");
                }
                byte outByte = mExpMTFDecoder.DecodeSymbol((byte)symbol);
                mExpBlock[mExpBytesInBlock++] = outByte;
            }

            //
            // Compute the inverse BWT.
            //
            if (mExpTransformIndex >= mExpBytesInBlock) {
                throw new InvalidDataException("Invalid transformIndex " + mExpTransformIndex +
                    " for bytesInBlock=" + mExpBytesInBlock);
            }
            CalculateInverseBWT(mExpBlock, mExpBytesInBlock, mExpTransform);
        }

        /// <summary>
        /// Calculates the inverse BWT.
        /// </summary>
        /// <param name="block">Buffer of BWTed data.</param>
        /// <param name="numBytes">Number of bytes of data in buffer.</param>
        /// <param name="transform">Result: inverse mapping.</param>
        private static void CalculateInverseBWT(byte[] block, int numBytes, int[] transform) {
            int[] counts = new int[256];
            int[] cumulativeCounts = new int[256];

            for (int i = 0; i < numBytes; i++) {
                counts[block[i]]++;
            }

            int total = 0;
            for (int i = 0; i < 256; i++) {
                cumulativeCounts[i] = total;
                total += counts[i];
                counts[i] = 0;
            }

            for (int i = 0; i < numBytes; i++) {
                transform[cumulativeCounts[block[i]] + counts[block[i]]] = i;
                counts[block[i]]++;
            }
        }

        #endregion Expand


        #region Arithmetic Coding

        private struct ArithmeticSymbol {
            public int mSymbol;
            public int mFrequency;
        }

        private class ArithmeticModel {
            public const int MAX_SYMBOLS = 128;

            public int mTotalFrequency;
            public int mIncrement;
            public int mFrequencyLimit;
            public int mNumSymbols;
            public ArithmeticSymbol[] mSymbols = new ArithmeticSymbol[MAX_SYMBOLS];

            public ArithmeticModel(int firstSymbol, int lastSymbol, int increment,
                    int frequencyLimit) {
                mIncrement = increment;
                mFrequencyLimit = frequencyLimit;
                mNumSymbols = lastSymbol - firstSymbol + 1;
                for (int i = 0; i < mNumSymbols; i++) {
                    mSymbols[i].mSymbol = i + firstSymbol;
                }
                //ResetArithmeticModel();
            }

            public void ResetModel() {
                mTotalFrequency = mIncrement * mNumSymbols;
                for (int i = 0; i < mNumSymbols; i++) {
                    mSymbols[i].mFrequency = mIncrement;
                }
            }

            public void IncreaseArithmeticModelFrequency(int symIndex) {
                mSymbols[symIndex].mFrequency += mIncrement;
                mTotalFrequency += mIncrement;

                if (mTotalFrequency > mFrequencyLimit) {
                    mTotalFrequency = 0;
                    for (int i = 0; i < mNumSymbols; i++) {
                        mSymbols[i].mFrequency++;
                        mSymbols[i].mFrequency >>= 1;
                        mTotalFrequency += mSymbols[i].mFrequency;
                    }
                }
            }
        }

        private class ArithmeticDecoder {
            private const int NUM_BITS = 26;
            private const int ONE = (1 << (NUM_BITS - 1));
            private const int HALF = (1 << (NUM_BITS - 2));

            private int mRange, mCode;
            private BitReader mReader;

            public ArithmeticDecoder(BitReader reader) {
                mReader = reader;
                mRange = ONE;
                mCode = -1;
            }

            public void Start() {
                // Load the initial set of bits.  We don't do this at construction time because
                // we don't want to touch the stream until the first Read() call.
                mCode = (int)mReader.ReadBitsBE(NUM_BITS);
            }

            public int NextArithmeticBitString(ArithmeticModel model, int count) {
                int result = 0;
                for (int i = 0; i < count; i++) {
                    if (NextArithmeticSymbol(model) != 0) {
                        result |= 1 << i;
                    }
                }
                return result;
            }

            public int NextArithmeticSymbol(ArithmeticModel model) {
                int frequency = mCode / (mRange / model.mTotalFrequency);
                int cumulative = 0;
                int n;
                for (n = 0; n < model.mNumSymbols - 1; n++) {
                    if (cumulative + model.mSymbols[n].mFrequency > frequency) {
                        break;
                    }
                    cumulative += model.mSymbols[n].mFrequency;
                }
                ReadNextArithmeticCode(cumulative, model.mSymbols[n].mFrequency,
                    model.mTotalFrequency);
                model.IncreaseArithmeticModelFrequency(n);

                return model.mSymbols[n].mSymbol;
            }

            private void ReadNextArithmeticCode(int symLow, int symSize, int symTot) {
                int renormFactor = mRange / symTot;
                int lowIncr = renormFactor * symLow;

                mCode -= lowIncr;
                if (symLow + symSize == symTot) {
                    mRange -= lowIncr;
                } else {
                    mRange = symSize * renormFactor;
                }
                while (mRange <= HALF) {
                    mRange <<= 1;
                    mCode = (mCode << 1) | mReader.ReadBitBE();
                }
            }
        }

        #endregion Arithmetic Coding


        #region Move To Front

        /// <summary>
        /// Move-To-Front decoder implementation.
        /// </summary>
        private class MTFDecoder {
            private byte[] mTable = new byte[256];

            public MTFDecoder() { }

            public void Reset() {
                for (int i = 0; i < 256; i++) {
                    mTable[i] = (byte)i;
                }
            }

            public byte DecodeSymbol(int symbol) {
                byte result = mTable[symbol];
                for (int i = symbol; i > 0; i--) {
                    mTable[i] = mTable[i - 1];
                }
                mTable[0] = result;
                return result;
            }
        }

        #endregion Move To Front


        #region Tables

        /// <summary>
        /// Scrambler ("randomization") data.
        /// </summary>
        ///
        /// (The table comes from XADStuffItArsenicHandle.m in The Unarchiver.)
        static private readonly ushort[] sRandomizationTable = new ushort[256] {
            0xee,  0x56,  0xf8,  0xc3,  0x9d,  0x9f,  0xae,  0x2c,
            0xad,  0xcd,  0x24,  0x9d,  0xa6, 0x101,  0x18,  0xb9,
            0xa1,  0x82,  0x75,  0xe9,  0x9f,  0x55,  0x66,  0x6a,
            0x86,  0x71,  0xdc,  0x84,  0x56,  0x96,  0x56,  0xa1,
            0x84,  0x78,  0xb7,  0x32,  0x6a,   0x3,  0xe3,   0x2,
            0x11, 0x101,   0x8,  0x44,  0x83, 0x100,  0x43,  0xe3,
            0x1c,  0xf0,  0x86,  0x6a,  0x6b,   0xf,   0x3,  0x2d,
            0x86,  0x17,  0x7b,  0x10,  0xf6,  0x80,  0x78,  0x7a,
            0xa1,  0xe1,  0xef,  0x8c,  0xf6,  0x87,  0x4b,  0xa7,
            0xe2,  0x77,  0xfa,  0xb8,  0x81,  0xee,  0x77,  0xc0,
            0x9d,  0x29,  0x20,  0x27,  0x71,  0x12,  0xe0,  0x6b,
            0xd1,  0x7c,   0xa,  0x89,  0x7d,  0x87,  0xc4, 0x101,
            0xc1,  0x31,  0xaf,  0x38,   0x3,  0x68,  0x1b,  0x76,
            0x79,  0x3f,  0xdb,  0xc7,  0x1b,  0x36,  0x7b,  0xe2,
            0x63,  0x81,  0xee,   0xc,  0x63,  0x8b,  0x78,  0x38,
            0x97,  0x9b,  0xd7,  0x8f,  0xdd,  0xf2,  0xa3,  0x77,
            0x8c,  0xc3,  0x39,  0x20,  0xb3,  0x12,  0x11,   0xe,
            0x17,  0x42,  0x80,  0x2c,  0xc4,  0x92,  0x59,  0xc8,
            0xdb,  0x40,  0x76,  0x64,  0xb4,  0x55,  0x1a,  0x9e,
            0xfe,  0x5f,   0x6,  0x3c,  0x41,  0xef,  0xd4,  0xaa,
            0x98,  0x29,  0xcd,  0x1f,   0x2,  0xa8,  0x87,  0xd2,
            0xa0,  0x93,  0x98,  0xef,   0xc,  0x43,  0xed,  0x9d,
            0xc2,  0xeb,  0x81,  0xe9,  0x64,  0x23,  0x68,  0x1e,
            0x25,  0x57,  0xde,  0x9a,  0xcf,  0x7f,  0xe5,  0xba,
            0x41,  0xea,  0xea,  0x36,  0x1a,  0x28,  0x79,  0x20,
            0x5e,  0x18,  0x4e,  0x7c,  0x8e,  0x58,  0x7a,  0xef,
            0x91,   0x2,  0x93,  0xbb,  0x56,  0xa1,  0x49,  0x1b,
            0x79,  0x92,  0xf3,  0x58,  0x4f,  0x52,  0x9c,   0x2,
            0x77,  0xaf,  0x2a,  0x8f,  0x49,  0xd0,  0x99,  0x4d,
            0x98, 0x101,  0x60,  0x93, 0x100,  0x75,  0x31,  0xce,
            0x49,  0x20,  0x56,  0x57,  0xe2,  0xf5,  0x26,  0x2b,
            0x8a,  0xbf,  0xde,  0xd0,  0x83,  0x34,  0xf4,  0x17
        };

        #endregion Tables
    }
}
