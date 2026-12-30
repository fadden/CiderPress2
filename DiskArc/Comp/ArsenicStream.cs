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
    /// decompressor.</para>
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

        private BitReader? mExpBitReader;

        /// <summary>
        /// Prepares object for decompression.
        /// </summary>
        private void InitExpand(long compDataStreamLen) {
            mExpBitReader = new BitReader(mCompDataStream, (int)compDataStreamLen);
        }

        /// <summary>
        /// Reads uncompressed data.  (Stream call.)
        /// </summary>
        public override int Read(byte[] buffer, int offset, int count) {
            throw new NotImplementedException();
        }

        #endregion Expand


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
