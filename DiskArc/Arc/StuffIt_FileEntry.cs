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
using System.Collections;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;

using CommonUtil;
using DiskArc.Comp;
using static DiskArc.Defs;

namespace DiskArc.Arc {
    /// <summary>
    /// One record in a StuffIt archive.
    /// </summary>
    public class StuffIt_FileEntry : IFileEntry {
        internal const char SEP_CHAR = ':';
        internal const int MAX_FILENAME_LEN = 63;
        internal const int START_FOLDER = 32;
        internal const int END_FOLDER = 33;

        //
        // IFileEntry interfaces.
        //

        public bool IsValid { get { return Archive != null; } }
        public bool IsDubious { get; private set; }
        public bool IsDamaged { get; private set; }

        public bool IsDirectory => mRecHdr.CompDMethod == START_FOLDER;

        public bool HasDataFork {
            get {
                if (ChangeObject != null) {
                    return ChangeObject.DataPart.HasPart;   // report in-progress status
                } else {
                    return DataPart.HasPart;
                }
            }
        }
        public bool HasRsrcFork {
            get {
                if (ChangeObject != null) {
                    return ChangeObject.RsrcPart.HasPart;   // report in-progress status
                } else {
                    return RsrcPart.HasPart;
                }
            }
        }
        public bool IsDiskImage => false;

        public IFileEntry ContainingDir => IFileEntry.NO_ENTRY;
        public int Count => 0;

        public string FileName {
            get {
                if (!IsValid) {
                    throw new InvalidOperationException("Invalid object");
                }
                if (SitParent != null) {
                    return SitParent.FileName + SEP_CHAR + mFileName;
                } else {
                    return mFileName;
                }
            }
            set {
                CheckChangeAllowed();
                ChangeObject!.SetPathName(value);
                ChangeObject.IsDirty = true;
            }
        }
        private string mFileName = string.Empty;

        public char DirectorySeparatorChar {
            get => SEP_CHAR;
            set { }
        }

        public byte[] RawFileName {
            get {
                byte[] result = new byte[mRecHdr.RawFileName[0]];
                Array.Copy(mRecHdr.RawFileName, result, result.Length);
                return result;
            }
            set {
                CheckChangeAllowed();
                ChangeObject!.SetFileName(value);
                ChangeObject.IsDirty = true;
            }
        }

        public string FullPathName { get { return FileName; } }

        public bool HasProDOSTypes => false;

        public byte FileType { get => 0; set { } }
        public ushort AuxType { get => 0; set { } }

        public bool HasHFSTypes => true;

        public uint HFSFileType {
            get => mRecHdr.FileType;
            set {
                CheckChangeAllowed();
                ChangeObject!.mRecHdr.FileType = value;
                ChangeObject.IsDirty = true;
            }
        }
        public uint HFSCreator {
            get => mRecHdr.Creator;
            set {
                CheckChangeAllowed();
                ChangeObject!.mRecHdr.Creator = value;
                ChangeObject.IsDirty = true;
            }
        }

        public byte Access {
            get => FileAttribs.FILE_ACCESS_UNLOCKED;    // TODO: handle "invisible" fdFlag?
            set { }
        }
        public DateTime CreateWhen {
            get { return TimeStamp.ConvertDateTime_HFS(mRecHdr.CreationDate); }
            set {
                CheckChangeAllowed();
                ChangeObject!.mRecHdr.CreationDate = TimeStamp.ConvertDateTime_HFS(value);
                ChangeObject.IsDirty = true;
            }
        }
        public DateTime ModWhen {
            get { return TimeStamp.ConvertDateTime_HFS(mRecHdr.ModDate); }
            set {
                CheckChangeAllowed();
                ChangeObject!.mRecHdr.ModDate = TimeStamp.ConvertDateTime_HFS(value);
                ChangeObject.IsDirty = true;
            }
        }

        public long StorageSize {
            get {
                if (IsDirectory) {
                    return 0;
                } else {
                    return mRecHdr.CompRLength + mRecHdr.CompDLength;
                }
            }
        }

        // The data length field for a directory entry is the sum of the children's data+rsrc
        // lengths.  That's not what applications are expecting.
        public long DataLength => IsDirectory ? 0 : mRecHdr.DataLength;

        public long RsrcLength => IsDirectory ? 0 : mRecHdr.RsrcLength;

        public string Comment { get => string.Empty; set { } }

        // Entries do not have children.  (See SitParent / SitChildren.)
        private static readonly List<IFileEntry> sEmptyList = new List<IFileEntry>();
        public IEnumerator<IFileEntry> GetEnumerator() {
            return sEmptyList.GetEnumerator();
        }
        IEnumerator IEnumerable.GetEnumerator() {
            return sEmptyList.GetEnumerator();
        }

        //
        // StuffIt-specific fields.
        //

        /// <summary>
        /// Reference to archive object.
        /// </summary>
        internal StuffIt Archive { get; private set; }

        /// <summary>
        /// Object that receives changes made to the file entry.  Set non-null when a
        /// transaction is opened.  Newly-created records point to themselves.
        /// </summary>
        /// <remarks>
        /// <para>This field is never exposed to the application.  The application does all
        /// operations on the original object.  The only time the application has a direct
        /// reference to a change object is when the entry is newly created.</para>
        /// <para>To avoid requiring the application to invalidate its lists, we copy the
        /// change object data back into the original object when the transaction commits.</para>
        /// </remarks>
        internal StuffIt_FileEntry? ChangeObject { get; set; }

        /// <summary>
        /// Link back to original object, from change object.
        /// </summary>
        internal StuffIt_FileEntry? OrigObject { get; set; }

        /// <summary>
        /// True if a change has been made that requires writing the record.
        /// </summary>
        /// <remarks>
        /// If not set, we can just copy the old record to the new archive stream.
        /// </remarks>
        internal bool IsDirty { get; private set; }

        /// <summary>
        /// True if this is an end-folder marker.
        /// </summary>
        internal bool IsEndFolder => mRecHdr.CompDMethod == END_FOLDER;

        /// <summary>
        /// Total length of the record within the archive file.  This is the fixed-length header
        /// plus the compressed lengths of the data and resource forks.
        /// </summary>
        internal long TotalRecordLen {
            get { return RecordHeader.LENGTH + StorageSize; }
        }

        /// <summary>
        /// Absolute file offset of record header.
        /// </summary>
        internal long HeaderOffset { get; private set; }

        /// <summary>
        /// "Raw" total uncompressed length.  Useful for getting the data+rsrc length field out of
        /// a directory record.
        /// </summary>
        internal uint RawTotalLength => mRecHdr.DataLength + mRecHdr.RsrcLength;

        /// <summary>
        /// "Raw" uncompressed data length.  Useful for getting the data length field out of
        /// a directory record.
        /// </summary>
        internal uint RawDataLength => mRecHdr.DataLength;

        /// <summary>
        /// "Raw" compressed data length.  Useful for getting the data length field out of
        /// a directory record.
        /// </summary>
        internal uint RawCompDLength => mRecHdr.CompDLength;

        internal void SetRawDataLengths(uint uncompLen, uint compLen) {
            mRecHdr.DataLength = uncompLen;
            mRecHdr.CompDLength = compLen;
        }

        /// <summary>
        /// Just the stored filename, without the prepended partial path.
        /// </summary>
        internal string FileNameOnly => mFileName;

        /// <summary>
        /// Reference to parent node in StuffIt HMF hierarchy.  Always refers to original or
        /// new object, never to a change object.  Will be null for top-level records.
        /// </summary>
        internal StuffIt_FileEntry? SitParent { get; set; } = null;

        /// <summary>
        /// List of children.  Will be empty unless this is a non-empty folder start entry.
        /// Always refer to original or new objects, never to change objects.
        /// </summary>
        internal List<StuffIt_FileEntry> SitChildren { get; set; } = new List<StuffIt_FileEntry>();

        /// <summary>
        /// Part management.  Primarily meaningful in change objects, but the HasPart property
        /// is used more widely.
        /// </summary>
        internal class PartTracker {
            public bool HasPart { get; set; } = false;
            public IPartSource Source { get; set; } = IPartSource.NO_SOURCE;
            public CompressionFormat Format { get; set; } = CompressionFormat.Default;
            public void Reset(bool hasPart) {
                HasPart = hasPart;
                Source = IPartSource.NO_SOURCE;
                Format = CompressionFormat.Default;
            }
        }
        internal PartTracker DataPart { get; private set; } = new PartTracker();
        internal PartTracker RsrcPart { get; private set; } = new PartTracker();


        /// <summary>
        /// Fields from the file header.  Names generally come from the StuffIt.h excerpt in the
        /// v1.5 User's Guide, which called this "struct fileHdr".
        /// </summary>
        internal class RecordHeader {
            internal const int LENGTH = 112;

            public byte CompRMethod { get; set; }
            public byte CompDMethod { get; set; }
            public byte[] RawFileName { get; set; } = new byte[MAX_FILENAME_LEN + 1];
            public uint FileType { get; set; }
            public uint Creator { get; set; }
            public ushort FndrFlags { get; set; }   // TODO: preserve when interacting with HFS/MFS
            public uint CreationDate { get; set; }
            public uint ModDate { get; set; }
            public uint RsrcLength { get; set; }
            public uint DataLength { get; set; }
            public uint CompRLength { get; set; }
            public uint CompDLength { get; set; }
            public ushort RsrcCRC { get; set; }
            public ushort DataCRC { get; set; }
            public byte RPad { get; set; }
            public byte DPad { get; set; }
            public uint Reserved { get; set; }
            public ushort HdrCRC { get; set; }

            public RecordHeader() { }

            /// <summary>
            /// Copy constructor.
            /// </summary>
            public RecordHeader(RecordHeader src) {
                CompRMethod = src.CompRMethod;
                CompDMethod = src.CompDMethod;
                Array.Copy(src.RawFileName, RawFileName, src.RawFileName.Length);
                FileType = src.FileType;
                Creator = src.Creator;
                FndrFlags = src.FndrFlags;
                CreationDate = src.CreationDate;
                ModDate = src.ModDate;
                RsrcLength = src.RsrcLength;
                DataLength = src.DataLength;
                CompRLength = src.CompRLength;
                CompDLength = src.CompDLength;
                RsrcCRC = src.RsrcCRC;
                DataCRC = src.DataCRC;
                RPad = src.RPad;
                DPad = src.DPad;
                Reserved = src.Reserved;
                HdrCRC = src.HdrCRC;
            }

            /// <summary>
            /// Deserializes the record header.
            /// </summary>
            public void Load(byte[] buf, int offset) {
                int startOffset = offset;
                CompRMethod = RawData.ReadU8(buf, ref offset);
                CompDMethod = RawData.ReadU8(buf, ref offset);
                Array.Copy(buf, offset, RawFileName, 0, RawFileName.Length);
                offset += RawFileName.Length;
                FileType = RawData.ReadU32BE(buf, ref offset);
                Creator = RawData.ReadU32BE(buf, ref offset);
                FndrFlags = RawData.ReadU16BE(buf, ref offset);
                CreationDate = RawData.ReadU32BE(buf, ref offset);
                ModDate = RawData.ReadU32BE(buf, ref offset);
                RsrcLength = RawData.ReadU32BE(buf, ref offset);
                DataLength = RawData.ReadU32BE(buf, ref offset);
                CompRLength = RawData.ReadU32BE(buf, ref offset);
                CompDLength = RawData.ReadU32BE(buf, ref offset);
                RsrcCRC = RawData.ReadU16BE(buf, ref offset);
                DataCRC = RawData.ReadU16BE(buf, ref offset);
                RPad = RawData.ReadU8(buf, ref offset);
                DPad = RawData.ReadU8(buf, ref offset);
                Reserved = RawData.ReadU32BE(buf, ref offset);
                HdrCRC = RawData.ReadU16BE(buf, ref offset);
                Debug.Assert(offset - startOffset == LENGTH);
            }

            /// <summary>
            /// Serializes the record header.  Updates the header CRC.
            /// </summary>
            public void Store(byte[] buf, int offset) {
                int startOffset = offset;
                RawData.WriteU8(buf, ref offset, CompRMethod);
                RawData.WriteU8(buf, ref offset, CompDMethod);
                Array.Copy(RawFileName, 0, buf, offset, RawFileName.Length);
                offset += RawFileName.Length;
                RawData.WriteU32BE(buf, ref offset, FileType);
                RawData.WriteU32BE(buf, ref offset, Creator);
                RawData.WriteU16BE(buf, ref offset, FndrFlags);
                RawData.WriteU32BE(buf, ref offset, CreationDate);
                RawData.WriteU32BE(buf, ref offset, ModDate);
                RawData.WriteU32BE(buf, ref offset, RsrcLength);
                RawData.WriteU32BE(buf, ref offset, DataLength);
                RawData.WriteU32BE(buf, ref offset, CompRLength);
                RawData.WriteU32BE(buf, ref offset, CompDLength);
                RawData.WriteU16BE(buf, ref offset, RsrcCRC);
                RawData.WriteU16BE(buf, ref offset, DataCRC);
                RawData.WriteU8(buf, ref offset, RPad);
                RawData.WriteU8(buf, ref offset, DPad);
                RawData.WriteU32BE(buf, ref offset, Reserved);
                HdrCRC = CRC16.ARC_OnBuffer(0, buf, startOffset, LENGTH - 2);
                RawData.WriteU16BE(buf, ref offset, HdrCRC);
                Debug.Assert(offset - startOffset == LENGTH);
            }
        }
        private RecordHeader mRecHdr = new RecordHeader();


        /// <summary>
        /// Converts a StuffIt compression method value to a CompressionFormat enum value.
        /// </summary>
        /// <remarks>
        /// This is shared with StuffIt5.
        /// </remarks>
        internal static CompressionFormat GetCompressionFormat(byte methodByte) {
            switch (methodByte) {
                case 0: return CompressionFormat.Uncompressed;
                case 1: return CompressionFormat.StuffRLE;
                case 2: return CompressionFormat.StuffLZC;
                case 3: return CompressionFormat.StuffHuff;
                case 5: return CompressionFormat.StuffLZAH;
                case 6: return CompressionFormat.StuffFixedHuff;
                case 8: return CompressionFormat.StuffMW;
                case 13: return CompressionFormat.StuffLZHuff;
                case 15: return CompressionFormat.StuffArsenic;
                case START_FOLDER: return CompressionFormat.Uncompressed;
                case END_FOLDER: return CompressionFormat.Uncompressed;
                default: return CompressionFormat.Unknown;
            }
        }

        /// <summary>
        /// Converts a CompressionFormat enum value to a StuffIt compression method value.
        /// </summary>
        internal static byte GetMethod(CompressionFormat format) {
            switch (format) {
                case CompressionFormat.Uncompressed: return 0;
                case CompressionFormat.StuffRLE: return 1;
                case CompressionFormat.StuffLZC: return 2;
                case CompressionFormat.StuffHuff: return 3;
                case CompressionFormat.StuffLZAH: return 5;
                case CompressionFormat.StuffFixedHuff: return 6;
                case CompressionFormat.StuffMW: return 8;
                case CompressionFormat.StuffLZHuff: return 13;
                case CompressionFormat.StuffArsenic: return 15;
                default: return 0xff;
            }
        }

        /// <summary>
        /// Private constructor.
        /// </summary>
        private StuffIt_FileEntry(StuffIt archive) {
            Archive = archive;
        }

        /// <summary>
        /// Creates a new, empty record.
        /// </summary>
        internal static StuffIt_FileEntry CreateNew(StuffIt archive) {
            StuffIt_FileEntry newEntry = new StuffIt_FileEntry(archive);
            newEntry.ChangeObject = newEntry.OrigObject = newEntry;
            newEntry.DataPart.HasPart = false;
            newEntry.RsrcPart.HasPart = false;
            newEntry.IsDirty = true;
            return newEntry;
        }

        /// <summary>
        /// Creates a new directory entry.
        /// </summary>
        internal static StuffIt_FileEntry CreateNewDirectory(StuffIt archive, string fileName) {
            StuffIt_FileEntry newEntry = CreateNew(archive);
            newEntry.mRecHdr.CompDMethod = newEntry.mRecHdr.CompRMethod = START_FOLDER;
            newEntry.CreateWhen = newEntry.ModWhen = DateTime.Now;
            newEntry.HFSCreator = FileAttribs.CREATOR_CPII;
            newEntry.SetFileName(fileName);
            newEntry.mRecHdr.DataLength = 0xccccccc1;
            newEntry.mRecHdr.CompDLength = 0xccccccc2;
            return newEntry;
        }

        /// <summary>
        /// Clones a file entry for use as a change object.
        /// </summary>
        internal static StuffIt_FileEntry CreateChangeObject(StuffIt_FileEntry src) {
            if (src.IsDamaged) {
                // Dubious is okay, damaged is not.
                throw new InvalidOperationException("Cannot clone a damaged entry");
            }
            Debug.Assert(src.ChangeObject == null);

            StuffIt_FileEntry newEntry = new StuffIt_FileEntry(src.Archive);
            CopyFields(newEntry, src);

            // Init part management.
            newEntry.DataPart.HasPart = src.DataPart.HasPart;
            newEntry.RsrcPart.HasPart = src.RsrcPart.HasPart;

            // This should be updated when the record is copied or written.
            newEntry.HeaderOffset = 0xcccccccc;

            if (newEntry.IsDirectory) {
                // The length fields are the sum of the lengths of the contained records, so
                // these need to be updated if the contents change.  Rather than trying to track
                // that, we just recalculate the values every time.
                newEntry.mRecHdr.DataLength = 0xcccccccd;
                newEntry.mRecHdr.CompDLength = 0xccccccce;
            }

            return newEntry;
        }

        /// <summary>
        /// Copies all fields from one object to another.  This copies data into the change object
        /// when the transaction is opened, and back out of the change object when the transaction
        /// is committed.
        /// </summary>
        internal static void CopyFields(StuffIt_FileEntry dst, StuffIt_FileEntry src) {
            dst.mRecHdr = new RecordHeader(src.mRecHdr);

            // Copy the processed filename.
            dst.mFileName = src.mFileName;

            dst.HeaderOffset = src.HeaderOffset;

            // Copy HMF hierarchy.  These point to the original objects or newly-created objects,
            // never to change objects.
            dst.SitParent = src.SitParent;
            dst.SitChildren = new List<StuffIt_FileEntry>(src.SitChildren);
        }

        /// <summary>
        /// Reads the next record from the StuffIt archive.
        /// </summary>
        internal static StuffIt_FileEntry? ReadNextRecord(StuffIt archive) {
            StuffIt_FileEntry entry = new StuffIt_FileEntry(archive);
            if (!entry.ReadRecord()) {
                return null;
            }
            return entry;
        }

        /// <summary>
        /// Reads a record from the current position in the archive data stream.
        /// On return, the stream will be positioned at the start of the following record, or EOF.
        /// </summary>
        /// <returns>True on success.</returns>
        private bool ReadRecord() {
            Stream stream = Archive.DataStream!;
            HeaderOffset = stream.Position;

            byte[] hdrBuf = new byte[RecordHeader.LENGTH];
            try {
                stream.ReadExactly(hdrBuf, 0, RecordHeader.LENGTH);
            } catch (EndOfStreamException) {
                Archive.Notes.AddE("Ran off end of archive while reading file header");
                return false;
            }

            mRecHdr.Load(hdrBuf, 0);

            // Convert filename to cooked form.
            byte nameLen = mRecHdr.RawFileName[0];
            if (nameLen < 1 || nameLen > MAX_FILENAME_LEN) {
                return false;
            }
            mFileName = MacChar.MacToUnicode(mRecHdr.RawFileName, 1, nameLen,
                MacChar.Encoding.RomanShowCtrl);

            // Validate values.
            ushort calcHdrCrc = CRC16.ARC_OnBuffer(0x0000, hdrBuf, 0, RecordHeader.LENGTH - 2);
            if (calcHdrCrc != mRecHdr.HdrCRC) {
                Archive.Notes.AddW("Bad record header CRC: expected $" +
                    mRecHdr.HdrCRC.ToString("X4") + ", actual=$" + calcHdrCrc.ToString("X4"));
                IsDubious = true;
                //return false;   // try anyway?
            }
            if (mRecHdr.CompRMethod == 0 && mRecHdr.RsrcLength != mRecHdr.CompRLength) {
                Archive.Notes.AddW("Length mismatch on uncompresed rsrc fork");
                IsDamaged = true;
            }
            if (mRecHdr.CompDMethod == 0 && mRecHdr.DataLength != mRecHdr.CompDLength) {
                Archive.Notes.AddW("Length mismatch on uncompresed data fork");
                IsDamaged = true;
            }
            if (mRecHdr.CompRLength > stream.Length || mRecHdr.CompDLength > stream.Length) {
                Archive.Notes.AddW("Entry has impossibly long fork (was archive truncated?)");
                IsDamaged = true;
            }
            if (mRecHdr.CompDMethod == START_FOLDER) {
                if (mRecHdr.CompRMethod != START_FOLDER) {
                    Archive.Notes.AddI("compDMethod != compRMethod on startFolder");
                }
                if (mRecHdr.RsrcLength != 0 || mRecHdr.CompRLength != 0) {
                    Archive.Notes.AddI("Found nonzero resource lengths on startFolder entry");
                }
                if (mRecHdr.CompDLength == 0) {
                    // Even for an empty folder, this should include the endFolder entry.
                    Archive.Notes.AddW("Found zero compDLength in directory entry");
                    IsDamaged = true;
                }
                if (mRecHdr.DataCRC != 0) {
                    //Archive.Notes.AddI("Found nonzero CRC in startFolder entry");
                    // Just ignore this.
                }
            } else if (mRecHdr.CompDMethod == END_FOLDER) {
                if (mRecHdr.CompRMethod != END_FOLDER) {
                    Archive.Notes.AddI("compDMethod != compRMethod on endFolder");
                }
            }

            // If this is not a directory entry, seek past the compressed data.
            if (mRecHdr.CompDMethod != START_FOLDER && mRecHdr.CompDMethod != END_FOLDER) {
                long skipLen = mRecHdr.CompRLength + mRecHdr.CompDLength;
                if (stream.Length - stream.Position < skipLen) {
                    Archive.Notes.AddE("Compressed data truncated");
                    return false;
                }
                stream.Seek(skipLen, SeekOrigin.Current);
            }

            DataPart.HasPart = true;
            RsrcPart.HasPart = RsrcLength > 0;

            return true;
        }

        /// <summary>
        /// Creates an object for reading the contents of the entry out of the archive.
        /// </summary>
        /// <exception cref="FileNotFoundException">Part does not exist.</exception>
        /// <exception cref="NotSupportedException">Compression format not supported.</exception>
        internal ArcReadStream CreateReadStream(FilePart part) {
            long fileOffset;
            uint uncompLen;
            uint compLen;
            ushort crc;
            CompressionFormat format;
            if (IsDirectory) {
                fileOffset = HeaderOffset;
                uncompLen = compLen = 0;
                crc = 0;
                format = CompressionFormat.Uncompressed;
            } else if (part == FilePart.RsrcFork) {
                fileOffset = HeaderOffset + RecordHeader.LENGTH;
                uncompLen = mRecHdr.RsrcLength;
                compLen = mRecHdr.CompRLength;
                crc = mRecHdr.RsrcCRC;
                format = GetCompressionFormat(mRecHdr.CompRMethod);
            } else if (part == FilePart.DataFork) {
                fileOffset = HeaderOffset + RecordHeader.LENGTH + mRecHdr.CompRLength;
                uncompLen = mRecHdr.DataLength;
                compLen = mRecHdr.CompDLength;
                crc = mRecHdr.DataCRC;
                format = GetCompressionFormat(mRecHdr.CompDMethod);
            } else {
                throw new FileNotFoundException("Record does not have part: " + part);
            }

            Checker? checker = null;
            if (!IsDirectory) {
                // Some startFolder records have nonzero data fork CRCs, despite having no data.
                checker = new CheckARC(0x0000, crc);
            }

            // Seek to start of compressed or uncompressed data.
            Debug.Assert(Archive.DataStream != null);
            Archive.DataStream.Position = fileOffset;

            if (format == CompressionFormat.Uncompressed) {
                return new ArcReadStream(Archive, compLen, checker);
            }

            Stream expander;
            switch (format) {
                case CompressionFormat.StuffRLE:
                    expander = new RLE90Stream(Archive.DataStream, CompressionMode.Decompress,
                        true, compLen);
                    break;
                case CompressionFormat.StuffLZC:
                    expander = new LZCStream(Archive.DataStream, CompressionMode.Decompress,
                        true, compLen, true, 14, true);
                    break;
                case CompressionFormat.StuffHuff:
                    expander = new StuffHuffStream(Archive.DataStream, CompressionMode.Decompress,
                        true, uncompLen);
                    break;
                case CompressionFormat.StuffLZHuff:
                    expander = new StuffLZHuffStream(Archive.DataStream, CompressionMode.Decompress,
                        true, compLen, -1);
                    break;
                case CompressionFormat.StuffArsenic:
                    expander = new ArsenicStream(Archive.DataStream, CompressionMode.Decompress,
                        true, compLen);
                    break;
                default:
                    throw new NotSupportedException("Compression format not supported");
            }
            return new ArcReadStream(Archive, uncompLen, checker, expander);
        }

        // IFileEntry
        public bool GetPartInfo(FilePart part, out long length, out long storageSize,
                out CompressionFormat format) {
            if (IsDirectory) {
                length = storageSize = 0;
                format = CompressionFormat.Uncompressed;
                return true;
            } else if (part == FilePart.DataFork) {
                length = mRecHdr.DataLength;
                storageSize = mRecHdr.CompDLength;
                format = GetCompressionFormat(mRecHdr.CompDMethod);
                return true;
            } else if (part == FilePart.RsrcFork) {
                length = mRecHdr.RsrcLength;
                storageSize = mRecHdr.CompRLength;
                format = GetCompressionFormat(mRecHdr.CompRMethod);
                return true;
            } else {
                length = -1;
                storageSize = 0;
                format = CompressionFormat.Uncompressed;
                return false;
            }
        }

        // IFileEntry
        public void SaveChanges() { /* not used for archives */ }

        /// <summary>
        /// Checks to see if making changes to this object is allowed.  This is called on the
        /// base object when a change is requested.
        /// </summary>
        /// <exception cref="InvalidOperationException">Nope.</exception>
        private void CheckChangeAllowed() {
            Debug.Assert(Archive != null);
            if (ChangeObject == null) {
                throw new InvalidOperationException("Cannot modify object without transaction");
            }
        }

        /// <summary>
        /// Saves the part source for a future commit.
        /// </summary>
        /// <param name="part">Part to update.</param>
        /// <param name="partSource">Part source object.</param>
        /// <param name="compressFmt">Type of compression to use.</param>
        internal void AddPart(FilePart part, IPartSource partSource,
                CompressionFormat compressFmt) {
            Debug.Assert(ChangeObject != null);

            switch (compressFmt) {
                case CompressionFormat.Default:
                case CompressionFormat.Uncompressed:
                case CompressionFormat.StuffRLE:
                case CompressionFormat.StuffLZC:
                case CompressionFormat.StuffHuff:
                case CompressionFormat.StuffLZHuff:
                    break;
                case CompressionFormat.StuffArsenic:
                    throw new ArgumentException("Better/Arsenic compression not implemented");
                default:
                    throw new ArgumentException("Compression format " + compressFmt +
                        " not supported for this archive");
            }
            PartTracker ptrk;
            switch (part) {
                case FilePart.DataFork:
                    if (ChangeObject.DataPart.HasPart) {
                        throw new ArgumentException("Record already has a data fork");
                    }
                    ptrk = ChangeObject.DataPart;
                    break;
                case FilePart.RsrcFork:
                    if (ChangeObject.RsrcPart.HasPart) {
                        throw new ArgumentException("Record already has a rsrc fork");
                    }
                    ptrk = ChangeObject.RsrcPart;
                    break;
                default:
                    throw new ArgumentException("Invalid part: " + part);
            }
            ptrk.HasPart = true;
            ptrk.Source = partSource;
            ptrk.Format = compressFmt;
            ChangeObject.IsDirty = true;
        }

        /// <summary>
        /// Deletes a part of the record.
        /// </summary>
        /// <param name="part">Part to delete.</param>
        internal void DeletePart(FilePart part) {
            Debug.Assert(ChangeObject != null);
            PartTracker ptrk;
            switch (part) {
                case FilePart.DataFork:
                    if (!ChangeObject.DataPart.HasPart) {
                        throw new FileNotFoundException("Record does not have a data fork");
                    }
                    ptrk = ChangeObject.DataPart;
                    break;
                case FilePart.RsrcFork:
                    if (!ChangeObject.RsrcPart.HasPart) {
                        throw new FileNotFoundException("Record does not have a rsrc fork");
                    }
                    ptrk = ChangeObject.RsrcPart;
                    break;
                default:
                    throw new ArgumentException("Invalid part: " + part);
            }
            ptrk.HasPart = false;
            ptrk.Source.Dispose();
            ptrk.Source = IPartSource.NO_SOURCE;
            ChangeObject.IsDirty = true;
        }

        /// <summary>
        /// Copies a full record without modifications.  Call this on the change object.
        /// Don't use this for directories.
        /// </summary>
        internal void CopyRecord(Stream outputStream) {
            Debug.Assert(OrigObject != null);
            Debug.Assert(!IsDirectory);

            // Update file offset.
            HeaderOffset = outputStream.Position;

            Stream srcStream = Archive.DataStream!;
            srcStream.Position = OrigObject.HeaderOffset;
            FileUtil.CopyStream(srcStream, outputStream, TotalRecordLen, Archive.TmpBuf!);
        }

        /// <summary>
        /// Writes the record header and data to the output stream.  Call this on the change
        /// object.  For directories, we can write most of the fields but will need to set
        /// the length values later, after the contained files have been added.
        /// </summary>
        internal void WriteRecord(Stream outputStream) {
            Debug.Assert(OrigObject != null);       // this is a change object

            // Update file offset.
            HeaderOffset = outputStream.Position;

            if (!IsDirectory) {
                // Leave room for record header.
                outputStream.Position += RecordHeader.LENGTH;

                // Copy or compress the parts.
                uint length, compLength;
                ushort crc;
                byte method;
                WritePart(outputStream, true, out length, out method, out compLength, out crc);
                mRecHdr.RsrcLength = length;
                mRecHdr.CompRMethod = method;
                mRecHdr.CompRLength = compLength;
                mRecHdr.RsrcCRC = crc;

                WritePart(outputStream, false, out length, out method, out compLength, out crc);
                mRecHdr.DataLength = length;
                mRecHdr.CompDMethod = method;
                mRecHdr.CompDLength = compLength;
                mRecHdr.DataCRC = crc;
            }

            // Go back and write the header.
            long endPosn = outputStream.Position;
            outputStream.Position = HeaderOffset;
            WriteRecordHeader(outputStream);
            outputStream.Position = endPosn;
        }

        internal void WriteRecordHeader(Stream outputStream) {
            mRecHdr.Store(Archive.TmpBuf!, 0);
            outputStream.Write(Archive.TmpBuf!, 0, RecordHeader.LENGTH);
        }

        /// <summary>
        /// Writes the data or resource fork to the output file.  If the part is absent, this
        /// does nothing and returns zero values.  If the part was unmodified, this copies the
        /// original data.  If the part is new, this tries to write it with the desired
        /// compression method.
        /// </summary>
        /// <param name="outputStream">Stream to write data to.  Will be rewound and
        ///   truncated if compression fails.</param>
        /// <param name="doRsrc">If true, write rsrc fork, else write data fork..</param>
        /// <param name="length">Result: uncompressed length of data.</param>
        /// <param name="method">Result: method used to compress data.</param>
        /// <param name="compLength">Result: compressed length of data.</param>
        /// <param name="crc">Result: CRC-16/ARC of uncompressed data.</param>
        private void WritePart(Stream outputStream, bool doRsrc, out uint length,
                out byte method, out uint compLength, out ushort crc) {
            Debug.Assert(OrigObject != null);
            PartTracker part = doRsrc ? RsrcPart : DataPart;
            if (!part.HasPart) {
                length = compLength = 0;
                crc = 0;
                method = 0;
                return;
            }

            if (part.Source == IPartSource.NO_SOURCE) {
                // Copy original unmodified data.
                Debug.Assert(OrigObject.ChangeObject != OrigObject);
                if (doRsrc) {
                    Debug.Assert(mRecHdr.CompRLength == OrigObject.mRecHdr.CompRLength);
                } else {
                    Debug.Assert(mRecHdr.CompDLength == OrigObject.mRecHdr.CompDLength);
                }
                Stream srcStream = Archive.DataStream!;
                srcStream.Position = doRsrc ?
                    OrigObject.HeaderOffset + RecordHeader.LENGTH :
                    OrigObject.HeaderOffset + RecordHeader.LENGTH + OrigObject.mRecHdr.CompRLength;
                FileUtil.CopyStream(Archive.DataStream!, outputStream,
                    doRsrc ? mRecHdr.CompRLength : mRecHdr.CompDLength,
                    Archive.TmpBuf!);
                // Return current values.
                length = doRsrc ? mRecHdr.RsrcLength : mRecHdr.DataLength;
                compLength = doRsrc ? mRecHdr.CompRLength : mRecHdr.CompDLength;
                crc = doRsrc ? mRecHdr.RsrcCRC : mRecHdr.DataCRC;
                method = doRsrc ? mRecHdr.CompRMethod : mRecHdr.CompDMethod;
                return;
            }

            // Try to compress the part.
            Stream? compStream;
            CompressionFormat format = (part.Format == CompressionFormat.Default) ?
                CompressionFormat.StuffLZHuff : part.Format;
            switch (format) {
                case CompressionFormat.Uncompressed:
                    compStream = null;
                    break;
                case CompressionFormat.StuffRLE:
                    compStream = new RLE90Stream(outputStream, CompressionMode.Compress, true, -1);
                    break;
                case CompressionFormat.StuffHuff:
                    compStream = new StuffHuffStream(outputStream, CompressionMode.Compress,
                        true, -1);
                    break;
                case CompressionFormat.StuffLZC:
                    compStream = new LZCStream(outputStream, CompressionMode.Compress, true,
                        -1, true, 14, true);
                    break;
                case CompressionFormat.StuffLZHuff:
                    compStream = new StuffLZHuffStream(outputStream, CompressionMode.Compress,
                        true, -1, -1);
                    break;
                case CompressionFormat.StuffArsenic:
                default:
                    throw new ArgumentException("Invalid compression format " + part.Format +
                        ": " + FileName);
            }

            Checker checker = new CheckARC(0, 0);
            if (ArcUtil.CopyPartSource(part.Source, outputStream, compStream, checker, true,
                    Archive.TmpBuf!, out int inputLength, out int outputLength)) {
                method = GetMethod(format);
            } else {
                method = GetMethod(CompressionFormat.Uncompressed);
            }
            length = (uint)inputLength;
            compLength = (uint)outputLength;
            crc = (ushort)checker.Value;
        }

        /// <summary>
        /// Writes the record header for an "endFolder" record.  Most of the values will be
        /// ignored.  Call this method on the directory object associated with "startFolder".
        /// </summary>
        internal void WriteEndFolderRecord(Stream outputStream) {
            // Clone the startFolder values, and just update the compression methods.
            RecordHeader endHdr = new RecordHeader(mRecHdr);
            endHdr.CompDMethod = endHdr.CompRMethod = END_FOLDER;

            byte[] buf = Archive.TmpBuf!;
            endHdr.Store(buf, 0);
            outputStream.Write(buf, 0, RecordHeader.LENGTH);
        }

        /// <summary>
        /// Commits and resets change state.
        /// </summary>
        /// <remarks>
        /// <para>This is called on the new entry objects after a transaction has completed
        /// successfully.  It will clear the reference to the change object.</para>
        /// </remarks>
        internal void CommitChange() {
            Debug.Assert(ChangeObject != null);
            if (ChangeObject != this) {
                // Not a newly-created record, copy fields back.
                CopyFields(this, ChangeObject);
            } else {
                Debug.Assert(OrigObject != null);
                OrigObject = null;
            }

            DataPart.Reset(true);
            RsrcPart.Reset(RsrcLength > 0);

            ChangeObject = null;
        }

        internal void DisposeSources() {
            Debug.Assert(ChangeObject != null);
            if (ChangeObject.DataPart.Source != IPartSource.NO_SOURCE) {
                ChangeObject.DataPart.Source.Dispose();
                ChangeObject.DataPart.Source = IPartSource.NO_SOURCE;
            }
            if (ChangeObject.RsrcPart.Source != IPartSource.NO_SOURCE) {
                ChangeObject.RsrcPart.Source.Dispose();
                ChangeObject.RsrcPart.Source = IPartSource.NO_SOURCE;
            }
        }

        /// <summary>
        /// Invalidates the file entry object.  Called on deleted entries after a
        /// successful commit.
        /// </summary>
        internal void Invalidate() {
            Debug.Assert(Archive != null); // harmless, but we shouldn't be invalidating twice
#pragma warning disable CS8625
            Archive = null;
#pragma warning restore CS8625
            ChangeObject = null;
        }

        #region Filenames

        // IFileEntry
        public int CompareFileName(string fileName) {
            return string.Compare(FileName, fileName, StringComparison.OrdinalIgnoreCase);
        }

        // IFileEntry
        public int CompareFileName(string fileName, char fileNameSeparator) {
            return PathName.ComparePathNames(FileName, SEP_CHAR, fileName,
                fileNameSeparator, PathName.CompareAlgorithm.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Sets the "raw" and "cooked" filenames, from a string.  If the path doesn't match
        /// the current parent directory, the file will be moved, potentially to a newly-created
        /// directory hierarchy.  Call on the change object.
        /// </summary>
        /// <remarks>
        /// <para>All characters are treated as Mac OS Roman.  Characters outside the character 
        /// set will be rejected.</para>
        /// </remarks>
        /// <param name="pathName">New filename, which may be a partial path.</param>
        /// <exception cref="ArgumentException">Invalid filename.</exception>
        private void SetPathName(string pathName) {
            Debug.Assert(OrigObject != null);
            if (!IsFileNameValid(pathName)) {
                throw new ArgumentException("Invalid filename: '" + pathName + "'");
            }

            Archive.MoveFile(this, pathName, out string newFileName);

            SetFileName(newFileName);
        }

        /// <summary>
        /// Determines whether the string is a valid StuffIt filename.
        /// </summary>
        /// <param name="fileName">Filename to check.  May be a partial path.</param>
        /// <returns>True if all is well.</returns>
        public static bool IsFileNameValid(string fileName) {
            if (string.IsNullOrEmpty(fileName)) {
                return false;       // must be at least one char
            }
            if (!MacChar.IsStringValid(fileName, MacChar.Encoding.RomanShowCtrl)) {
                return false;       // invalid chars found
            }
            // Check for things like ":foo" and "foo::bar", and excessively long names.
            string[] names = fileName.Split(SEP_CHAR);
            foreach (string name in names) {
                if (name.Length == 0 || name.Length > MAX_FILENAME_LEN) {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Sets the "raw" and "cooked" filenames, from a string.
        /// </summary>
        /// <param name="fileName">New filename only (not a partial path).  Must be
        ///   validated before calling.</param>
        private void SetFileName(string fileName) {
            Debug.Assert(fileName.Length < MAX_FILENAME_LEN);
            mFileName = fileName;
            mRecHdr.RawFileName[0] = (byte)fileName.Length;
            MacChar.UnicodeToMac(fileName, mRecHdr.RawFileName, 1,
                MacChar.Encoding.RomanShowCtrl);
        }

        /// <summary>
        /// Sets the "raw" and "cooked" filenames, from a byte array.
        /// </summary>
        /// <param name="rawFileName">New filename only (not a partial path).</param>
        /// <exception cref="ArgumentException">Invalid filename.</exception>
        private void SetFileName(byte[] rawFileName) {
            if (rawFileName.Length == 0) {
                throw new ArgumentException("Filename must be at least one character");
            }
            if (rawFileName.Length > MAX_FILENAME_LEN) {
                throw new ArgumentException("Filename is excessively long (" +
                    rawFileName.Length + ")");
            }

            mRecHdr.RawFileName[0] = (byte)rawFileName.Length;
            Array.Copy(rawFileName, 0, mRecHdr.RawFileName, 1, rawFileName.Length);
            mFileName = MacChar.MacToUnicode(rawFileName, 0, rawFileName.Length,
                MacChar.Encoding.RomanShowCtrl);
        }

        #endregion Filenames

        public override string ToString() {
            StringBuilder sb = new StringBuilder();
            sb.Append("[StuffIt-entry '");
            sb.Append(FileName);
            sb.Append("'");
            if (IsDirectory) {
                sb.Append(" STF");
            }
            if (IsEndFolder) {
                sb.Append(" ENF");
            }
            if (ChangeObject != null) {
                sb.Append(" HasChg");
            }
            if (OrigObject != null) {
                sb.Append(" HasOrig");
            }
            sb.Append("]");
            return sb.ToString();
        }
    }
}
