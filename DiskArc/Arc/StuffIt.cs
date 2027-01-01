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
using System.Diagnostics.CodeAnalysis;

using CommonUtil;
using static DiskArc.Defs;

namespace DiskArc.Arc {
    /// <summary>
    /// StuffIt archive handling, for archives in the pre-v5 format.
    /// </summary>
    /// <remarks>
    /// <para>MacBinary wrappers are handled internally, not through the MacBinary class.</para>
    /// <para>The Hierarchy Maintained Folder (HMF) approach uses a hierarchical structure, which
    /// is unusual for file archives.  The DiskArc API allows applications to treat file archive
    /// contents as a linear list of entries with partial pathnames, so we need to generate that
    /// from the tree when reading, and then reconstruct the tree when comitting changes.  This
    /// can require reshuffling entries when a file's partial path is renamed.</para>
    /// <para>Even though we can generate startFolder entries as needed, we want to try to
    /// preserve the original entries to retain directory file dates.</para>
    /// <para>If a non-empty directory is removed, the children are reparented to the top.</para>
    /// </remarks>
    public class StuffIt : IArchiveExt {
        private const string FILENAME_RULES = "Mac OS characters, partial paths separated by ':'.";
        private static readonly ArcCharacteristics sCharacteristics = new ArcCharacteristics(
            name: "StuffIt",
            canWrite: true,
            hasSingleEntry: false,
            hasResourceForks: true,
            hasDiskImages: false,
            hasArchiveComment: false,
            hasRecordComments: false,
            defaultDirSep: StuffIt_FileEntry.SEP_CHAR,
            fnSyntax: FILENAME_RULES,
            tsStart: TimeStamp.HFS_MIN_TIMESTAMP,
            tsEnd: TimeStamp.HFS_MAX_TIMESTAMP
        );

        //
        // IArchive interfaces.
        //

        public ArcCharacteristics Characteristics => sCharacteristics;
        public static ArcCharacteristics SCharacteristics => sCharacteristics;

        public Stream? DataStream { get; internal set; }

        public bool IsValid { get; private set; } = true;
        public bool IsReadOnly => IsDubious || (DataStream != null && !DataStream.CanWrite);
        public bool IsDubious { get; internal set; }

        public Notes Notes { get; private set; } = new Notes();

        public bool IsReconstructionNeeded => true;

        // Archive comments are stored in the resource fork.  We could potentially extract this
        // value from the MacBinary wrapper.
        public string Comment { get => string.Empty; set { } }

        public IEnumerator<IFileEntry> GetEnumerator() {
            return new EntryIterator(mTopRecordList, false);
        }
        IEnumerator IEnumerable.GetEnumerator() {
            return new EntryIterator(mTopRecordList, false);
        }
        public int Count {
            get {
                IEnumerator<IFileEntry> iter = GetEnumerator();
                int count = 0;
                while (iter.MoveNext()) { count++; }
                return count;
            }
        }

        //
        // Internal interfaces.
        //

        /// <summary>
        /// Archive header record.
        /// </summary>
        private class ArchiveHeader {
            public const int LENGTH = 22;
            public static readonly uint SIGNATURE1 = MacChar.IntifyMacConstantString("SIT!");
            public static readonly uint SIGNATURE2 = MacChar.IntifyMacConstantString("rLau");
            public const int DEFAULT_VERSION = 2;       // use 2 to indicate StuffIt v1.6+
            public const int MAX_TOP_COUNT = 65535;

            public uint Signature1 { get; set; }
            public ushort TopEntryCount { get; set; }
            public uint FileLength { get; set; }
            public uint Signature2 { get; set; }
            public byte Version { get; set; }
            public byte[] Reserved { get; set; } = new byte[7];

            public ArchiveHeader() { }

            /// <summary>
            /// Copy constructor.
            /// </summary>
            public ArchiveHeader(ArchiveHeader src) {
                byte[] buf = new byte[LENGTH];
                src.Store(buf, 0);
                Load(buf, 0);
            }

            /// <summary>
            /// Unpacks the archive header from the buffer.
            /// </summary>
            public void Load(byte[] buf, int offset) {
                int startOffset = offset;
                Signature1 = RawData.ReadU32BE(buf, ref offset);
                TopEntryCount = RawData.ReadU16BE(buf, ref offset);
                FileLength = RawData.ReadU32BE(buf, ref offset);
                Signature2 = RawData.ReadU32BE(buf, ref offset);
                Version = RawData.ReadU8(buf, ref offset);
                Array.Copy(buf, offset, Reserved, 0, Reserved.Length);
                offset += Reserved.Length;
                Debug.Assert(offset - startOffset == LENGTH);
            }

            /// <summary>
            /// Validates the archive header.
            /// </summary>
            public bool Validate(Notes? notes) {
                if (Signature1 != SIGNATURE1) {
                    return false;
                }
                if (Signature2 != SIGNATURE2) {
                    notes?.AddW("Malformed archive header signature");
                    // keep going
                }
                if (FileLength < LENGTH) {
                    return false;
                }
                if (Version < 1 || Version > 2) {
                    notes?.AddI("Unexpected archive header version: " + Version);
                }
                return true;
            }

            /// <summary>
            /// Serializes the archive header into the buffer.
            /// </summary>
            public void Store(byte[] buf, int offset) {
                int startOffset = offset;
                RawData.WriteU32BE(buf, ref offset, Signature1);
                RawData.WriteU16BE(buf, ref offset, TopEntryCount);
                RawData.WriteU32BE(buf, ref offset, FileLength);
                RawData.WriteU32BE(buf, ref offset, Signature2);
                RawData.WriteU8(buf, ref offset, Version);
                Array.Copy(Reserved, 0, buf, offset, Reserved.Length);
                offset += Reserved.Length;
                Debug.Assert(offset - startOffset == LENGTH);
            }
        }
        private ArchiveHeader mArchiveHeader;

        /// <summary>
        /// Iterator that converts the hierarchical structure into a linear list.
        /// </summary>
        private class EntryIterator : IEnumerator<StuffIt_FileEntry> {
            private List<StuffIt_FileEntry> mTopEntries;
            private bool mUseChangeObj;

            private Stack<StuffIt_FileEntry> mStack = new Stack<StuffIt_FileEntry>();

            private StuffIt_FileEntry? mCurrent;

            /// <summary>
            /// Constructor.
            /// </summary>
            /// <param name="archive">Archive to iterate over.</param>
            /// <param name="useChangeObjChildren">If true, use the change object's SitChildren
            ///   tree instead of the original object's tree.</param>
            public EntryIterator(List<StuffIt_FileEntry> topRecordList, bool useChangeObjChildren) {
                mTopEntries = topRecordList;
                mUseChangeObj = useChangeObjChildren;
                Reset();
            }

            // IEnumerator: current element (always returns an original object)
            public object Current {
                get {
                    if (mCurrent == null) {
                        // not started
                        throw new InvalidOperationException();
                    }
                    return mCurrent;
                }
            }
            // IEnumerator<>: current element
            StuffIt_FileEntry IEnumerator<StuffIt_FileEntry>.Current => (StuffIt_FileEntry)Current;

            // IEnumerator
            public bool MoveNext() {
                if (mCurrent == null) {
                    // Just starting.  Push the root elements, back to front.
                    for (int i = mTopEntries.Count - 1; i >= 0; i--) {
                        mStack.Push(mTopEntries[i]);
                    }
                }
                if (mStack.Count == 0) {
                    // End reached.
                    mCurrent = null;
                    return false;
                }

                // Pop top element.  If it's a directory, push its children on.
                mCurrent = mStack.Pop();
                if (mCurrent.IsDirectory) {
                    List<StuffIt_FileEntry> children;
                    if (mUseChangeObj) {
                        children = mCurrent.ChangeObject!.SitChildren;
                    } else {
                        children = mCurrent.SitChildren;
                    }
                    for (int i = children.Count - 1; i >= 0; i--) {
                        mStack.Push(children[i]);
                    }
                }
                return true;
            }

            // IEnumerator
            public void Reset() {
                mStack.Clear();
                mCurrent = null;
            }

            public void Dispose() {
                mStack.Clear();
            }
        }


        /// <summary>
        /// Application hook reference.
        /// </summary>
        internal AppHook AppHook { get; private set; }

        /// <summary>
        /// List of top-level records.
        /// </summary>
        private List<StuffIt_FileEntry> mTopRecordList = new List<StuffIt_FileEntry>();

        /// <summary>
        /// True if a transaction is open.
        /// </summary>
        private bool mIsTransactionOpen;

        /// <summary>
        /// Temporary buffer, used for stream copying and compression, here and in the file entry
        /// code.  Allocated on first use.
        /// </summary>
        internal byte[]? TmpBuf { get; private set; }

        /// <summary>
        /// Modified entry list.  This will become the new list of entries when the transaction is
        /// committed.  These are references to the original objects, not the change objects.
        /// </summary>
        private List<StuffIt_FileEntry> mTopEditList = new List<StuffIt_FileEntry>();

        /// <summary>
        /// True if a MacBinary wrapper is present.
        /// </summary>
        private bool mHasMacBinary;

        /// <summary>
        /// Open stream tracker.
        /// </summary>
        private OpenStreamTracker mStreamTracker = new OpenStreamTracker();


        /// <summary>
        /// Tests a stream to see if it contains a StuffIt archive.
        /// </summary>
        /// <param name="stream">Stream to test.</param>
        /// <param name="appHook">Application hook reference.</param>
        /// <returns>True if this looks like StuffIt.</returns>
        public static bool TestKind(Stream stream, AppHook appHook) {
            return AnalyzeFile(stream, appHook, out bool unused1, out ArchiveHeader? unused2, null);
        }

        /// <summary>
        /// Private constructor.
        /// </summary>
        /// <param name="stream">Data stream if existing file, null if new archive.</param>
        /// <param name="appHook">Application hook reference.</param>
        private StuffIt(Stream? stream, AppHook appHook, ArchiveHeader header) {
            DataStream = stream;
            AppHook = appHook;
            mArchiveHeader = header;
        }

        /// <summary>
        /// Creates an empty archive object.
        /// </summary>
        /// <param name="appHook">Application hook reference.</param>
        /// <returns>Archive object.</returns>
        public static StuffIt CreateArchive(AppHook appHook) {
            return new StuffIt(null, appHook, new ArchiveHeader());
        }

        /// <summary>
        /// Opens an existing archive.
        /// </summary>
        /// <param name="stream">Archive data stream.</param>
        /// <param name="appHook">Application hook reference.</param>
        /// <returns>Archive instance.</returns>
        /// <exception cref="NotSupportedException">Stream is not a StuffIt archive.</exception>
        public static StuffIt OpenArchive(Stream stream, AppHook appHook) {
            Notes notes = new Notes();
            if (!AnalyzeFile(stream, appHook, out bool hasMacBinary, out ArchiveHeader? header,
                    notes)) {
                throw new NotSupportedException("Incompatible data stream");
            }
            StuffIt archive = new StuffIt(stream, appHook, header);
            archive.Notes = notes;
            archive.mHasMacBinary = hasMacBinary;
            long headerPosn = stream.Position;      // should be positioned just past archive header
            long streamLen;
            if (hasMacBinary) {
                // We know that MacBinary headers are 128 bytes, and the data fork starts
                // immediately, so there's no need to formally treat it as archive-in-archive.
                // We do need to pull the length of the data fork out, because it might be
                // shorter than the full file (e.g. it's followed by a resource fork).
                stream.Position = MacBinary.DATA_FORK_LEN_OFFSET;
                streamLen = RawData.ReadU32BE(stream, out bool ok);
                if (!ok) {
                    // Not expected.
                    throw new NotSupportedException("Failed reading data fork len");
                }
                stream.Position = headerPosn;
            } else {
                streamLen = stream.Length;
            }
            archive.Scan(streamLen - ArchiveHeader.LENGTH);
            return archive;
        }

        // IArchive
        public Stream? ReopenStream(Stream newStream) {
            Debug.Assert(DataStream != null);
            Stream? oldStream = DataStream;
            DataStream = newStream;
            return oldStream;
        }

        // IDisposable generic Dispose() implementation.
        public void Dispose() {
            Dispose(true);
            GC.SuppressFinalize(this);
        }
        protected virtual void Dispose(bool disposing) {
            if (disposing) {
                // We're being disposed explicitly (not by the GC).  Dispose of all open entries,
                // so that attempts to continue to use them will start failing immediately.
                if (mStreamTracker.Count != 0) {
                    AppHook.LogW("StuffIt disposed while " + mStreamTracker.Count +
                        " streams are open");
                    mStreamTracker.CloseAll();
                }
            }
            if (mIsTransactionOpen) {
                AppHook.LogW("Disposing of StuffIt while transaction open");
                CancelTransaction();
            }
            IsValid = false;
        }

        /// <summary>
        /// Analyzes a data stream to see if it contains a StuffIt archive.
        /// </summary>
        /// <param name="stream">Archive data stream.</param>
        /// <param name="appHook">Application hook reference.</param>
        /// <param name="hasMacBinary">Result: true if file has MacBinary wrapper.</param>
        /// <param name="header">Result: archive header record.</param>
        /// <returns>True if this appears to be a StuffIt archive.</returns>
        private static bool AnalyzeFile(Stream stream, AppHook appHook, out bool hasMacBinary,
                [NotNullWhen(true)] out ArchiveHeader? header, Notes? notes) {
            hasMacBinary = false;
            stream.Position = 0;
            if (TestHeader(stream, out header, notes)) {
                return true;
            }

            stream.Position = MacBinary.HEADER_LEN;
            if (TestHeader(stream, out header, notes)) {
                hasMacBinary = true;
                return true;
            }
            return false;
        }

        private static bool TestHeader(Stream stream,
                [NotNullWhen(true)] out ArchiveHeader? header, Notes? notes) {
            // Read the header and test the two signature words.
            if (stream.Length - stream.Position < ArchiveHeader.LENGTH) {
                header = null;
                return false;
            }

            byte[] buf = new byte[ArchiveHeader.LENGTH];
            stream.ReadExactly(buf);

            header = new ArchiveHeader();
            header.Load(buf, 0);
            return header.Validate(notes);
        }

        /// <summary>
        /// Scans the records out of the archive.  The file should be positioned just past the
        /// archive header record.
        /// </summary>
        /// <remarks>
        /// <para>This should not throw an exception on bad data.  Damaged records should be
        /// flagged instead.</para>
        /// </remarks>
        /// <param name="remainingLen">Bytes remaining in stream (equal to length of archive minus
        ///   the length of the archive header chunk).</param>
        private void Scan(long remainingLen) {
            Debug.Assert(DataStream != null);
            Debug.Assert(remainingLen >= 0);
            long startPosn = DataStream.Position;
            long endPosn = startPosn + remainingLen;

            // Because of HMF, we don't know how many files are actually stored here.  We need
            // to process data until we run out of archive.  We want to use the value stored in
            // the archive header so we can notify the user of truncation or accretion.  (This
            // also avoids running into the MacBinary resource fork.)
            StuffIt_FileEntry? parent = null;
            while (DataStream.Position < endPosn) {
                StuffIt_FileEntry? newEntry = StuffIt_FileEntry.ReadNextRecord(this);
                if (newEntry == null || DataStream.Position > endPosn) {
                    // Failed to read, or ran past end of archive data without hitting actual EOF.
                    IsDubious = true;
                    break;
                }
                newEntry.SitParent = parent;
                if (newEntry.IsEndFolder) {
                    if (parent == null) {
                        Notes.AddW("Found spurious endFolder at top level");
                    } else {
                        // Double-check compressed length value (mostly as a self-check).  The
                        // length includes everything past the record header, including the
                        // EndFolder record entry.
                        long actualLen = DataStream.Position - parent.HeaderOffset -
                            StuffIt_FileEntry.RecordHeader.LENGTH;
                        if (actualLen != parent.RawCompDLength) {
                            Notes.AddW("startFolder '" + parent.FileName +
                                "' CompDLength mismatch: expected=" + parent.RawCompDLength +
                                ", actual=" + actualLen);
                            // not essential, keep going
                        }
                        // Double-check uncompressed length value.  Just a sum of children.
                        actualLen = 0;
                        foreach (StuffIt_FileEntry ent in parent.SitChildren) {
                            actualLen += ent.RawTotalLength;
                        }
                        if (actualLen != parent.RawDataLength) {
                            Notes.AddW("startFolder '" + parent.FileName +
                                "' DataLength mismatch: expected=" + parent.RawDataLength +
                                ", actual=" + actualLen);
                            // not essential, keep going
                        }

                        // Move up a level in the hierarchy.
                        parent = parent.SitParent;
                    }
                    // EndFolder entries don't contain anything useful, so don't retain them.
                } else {
                    // Add to hierarchy.
                    if (parent == null) {
                        mTopRecordList.Add(newEntry);
                    } else {
                        parent.SitChildren.Add(newEntry);
                    }
                }
                if (newEntry.IsDirectory) {
                    // This is a StartFolder entry, so this will be the parent of everything
                    // that follows until we see an EndFolder.
                    parent = newEntry;
                }
            }
            if (parent != null) {
                Notes.AddW("Final endFolder entry is missing");
                // not essential, keep going
            }

            // Quick check for over/underrun.
            if (DataStream.Position != endPosn) {
                Notes.AddW("Found " + (DataStream.Position - startPosn + ArchiveHeader.LENGTH) +
                    " bytes, but length declared in header is " + mArchiveHeader.FileLength);
                // keep going
            }
            if (mArchiveHeader.TopEntryCount != mTopRecordList.Count) {
                Notes.AddW("Top entry count mismatch: header=" + mArchiveHeader.TopEntryCount +
                    ", actual=" + mTopRecordList.Count);
                // keep going
            }
        }

        // IArchive
        public ArcReadStream OpenPart(IFileEntry ientry, FilePart part) {
            if (!IsValid) {
                throw new InvalidOperationException("Archive object is invalid");
            }
            if (mIsTransactionOpen) {
                throw new InvalidOperationException("Cannot open parts while transaction is open");
            }
            if (ientry.IsDamaged) {
                throw new IOException("Entry is too damaged to open");
            }
            StuffIt_FileEntry entry = (StuffIt_FileEntry)ientry;
            if (entry.Archive != this) {
                throw new ArgumentException("Entry is not part of this archive");
            }
            ArcReadStream newStream = entry.CreateReadStream(part);
            mStreamTracker.Add(entry, newStream);
            return newStream;
        }

        // IArchiveExt
        public void StreamClosing(ArcReadStream stream) {
            if (!mStreamTracker.RemoveDescriptor(stream)) {
                Debug.Assert(false, "Got StreamClosing for unknown stream");
                // continue on
            }
        }

        // IArchive
        public void StartTransaction() {
            if (!IsValid) {
                throw new InvalidOperationException("Archive object is invalid");
            }
            if (IsDubious) {
                throw new InvalidOperationException("Cannot modify a dubious archive");
            }
            if (mStreamTracker.Count != 0) {
                throw new InvalidOperationException("One or more entries are open");
            }
            if (mIsTransactionOpen) {
                throw new InvalidOperationException("Transaction is already open");
            }
            // Initialize the "edit" list to match the record list.
            Debug.Assert(mTopEditList.Count == 0);
            foreach (StuffIt_FileEntry entry in mTopRecordList) {
                mTopEditList.Add(entry);
            }
            // Recursively create objects that will receive changes.
            CreateChangeObjects(mTopRecordList);
            mIsTransactionOpen = true;
        }
        private void CreateChangeObjects(List<StuffIt_FileEntry> list) {
            foreach (StuffIt_FileEntry entry in list) {
                Debug.Assert(entry.ChangeObject == null);
                StuffIt_FileEntry newEntry = StuffIt_FileEntry.CreateChangeObject(entry);
                entry.ChangeObject = newEntry;
                newEntry.OrigObject = entry;
                if (entry.IsDirectory) {
                    CreateChangeObjects(entry.SitChildren);
                }
            }
        }

        // IArchive
        public void CommitTransaction(Stream? outputStream) {
            if (!mIsTransactionOpen) {
                throw new InvalidOperationException("Must start transaction first");
            }

            if (outputStream != null) {
                if (!outputStream.CanWrite || !outputStream.CanSeek) {
                    throw new ArgumentException("Invalid output stream");
                }
                if (outputStream == DataStream) {
                    throw new InvalidOperationException("Cannot commit to source stream");
                }
            } else {
                throw new ArgumentException("Output stream cannot be null");
            }
            Debug.Assert(DataStream == null || DataStream.CanRead);

            Notes.Clear();

            if (TmpBuf == null) {
                TmpBuf = new byte[32768];
            }

            // Do some quick validity checks on entries in the "edit" list before we start
            // crunching through files.
            IEnumerator<StuffIt_FileEntry> iter = new EntryIterator(mTopEditList, true);
            while (iter.MoveNext()) {
                StuffIt_FileEntry entry = iter.Current.ChangeObject!;
                if (entry.FileName.Length == 0) {
                    throw new InvalidOperationException("Record has an empty filename");
                }
                if (!entry.IsDirectory && !entry.DataPart.HasPart && !entry.RsrcPart.HasPart) {
                    throw new InvalidOperationException("Record is empty: " + entry.FileName);
                }
                if (entry.SitParent != null && entry.SitParent.ChangeObject == null) {
                    // The parent object of this entry was deleted, but this object was not.
                    throw new InvalidOperationException("Deleted parent of: " + entry.FileName);
                }
            }

            if (mTopEditList.Count > ArchiveHeader.MAX_TOP_COUNT) {
                throw new InvalidOperationException("Too many top-level records");
            }

            outputStream.Position = 0;
            outputStream.SetLength(0);
            try {
                if (mHasMacBinary) {
                    outputStream.Position += MacBinary.CHUNK_LEN;
                }

                long archiveStartOffset = outputStream.Position;

                // Leave room for the archive header.
                outputStream.Position += ArchiveHeader.LENGTH;

                //
                // Process the entries recursively.
                //
                // For directory records, we need to compute the compressed and uncompressed
                // lengths as the sum of the lengths of the entries they contain.  We generate
                // those values at this time.
                //
                long computedLength = ArchiveHeader.LENGTH;
                foreach (StuffIt_FileEntry oentry in mTopEditList) {
                    StuffIt_FileEntry centry = oentry.ChangeObject!;
                    Debug.Assert(centry.SitParent == null);

                    if (oentry.IsDirectory) {
                        CommitDir(oentry, outputStream, out long unused1, out long storageSize);
                        // Total size is length of directory header plus recursive contents.
                        computedLength += storageSize;
                    } else {
                        if (centry.IsDirty) {
                            centry.WriteRecord(outputStream);
                        } else {
                            centry.CopyRecord(outputStream);
                        }
                        computedLength += centry.TotalRecordLen;
                    }
                }

                // Use output stream Position, not Length, as the latter will still be zero
                // for an empty archive.
                uint archiveLength = (uint)(outputStream.Position - archiveStartOffset);
                Debug.Assert(archiveLength == computedLength);

                // Seek back and write the archive header.
                ArchiveHeader newHeader = new ArchiveHeader();
                newHeader.Signature1 = ArchiveHeader.SIGNATURE1;
                newHeader.TopEntryCount = (ushort)mTopEditList.Count;
                newHeader.FileLength = archiveLength;
                newHeader.Signature2 = ArchiveHeader.SIGNATURE2;
                newHeader.Version = ArchiveHeader.DEFAULT_VERSION;
                newHeader.Store(TmpBuf, 0);

                outputStream.Position = archiveStartOffset;
                outputStream.Write(TmpBuf, 0, ArchiveHeader.LENGTH);

                if (mHasMacBinary) {
                    WrapOutput(outputStream);
                }
            } catch {
                // Failed; truncate output stream so we don't have a partial archive sitting around.
                outputStream.Position = 0;
                outputStream.SetLength(0);
                throw;
            }

            // Success!  Switch to the new archive stream and swap record sets.  We don't own
            // the archive stream, so we don't dispose of it.

            DataStream = outputStream;
            DataStream.Flush();
            // Invalidate deleted records.
            iter = new EntryIterator(mTopRecordList, false);
            while (iter.MoveNext()) {
                StuffIt_FileEntry oldEntry = iter.Current;
                if (oldEntry.ChangeObject == null) {
                    oldEntry.Invalidate();
                }
            }
            mTopRecordList.Clear();

            DisposeSources();

            // Copy updates back into original objects, so application can keep using them.
            iter = new EntryIterator(mTopEditList, true);
            while (iter.MoveNext()) {
                iter.Current.CommitChange();
            }

            // Swap lists.  Note record list was cleared earlier, so we're really just swapping
            // them to avoid allocating a new list for next time.
            List<StuffIt_FileEntry> tmp = mTopRecordList;
            mTopRecordList = mTopEditList;
            mTopEditList = tmp;

            mIsTransactionOpen = false;
        }

        /// <summary>
        /// Recursively commits a directory and all of its contents.
        /// </summary>
        /// <param name="dirEntry">Directory entry to commit.</param>
        /// <param name="outputStream">Archive data stream.</param>
        /// <param name="totalUncompLen">Sum of uncompressed data/rsrc fork lengths, for all
        ///   contained files, recursively.</param>
        /// <param name="totalStorageSize">Total length of data required to hold the directory
        ///   and all of its children, recursively.  This includes the record header for this
        ///   directory.</param>
        private void CommitDir(StuffIt_FileEntry dirEntry, Stream outputStream,
                out long totalUncompLen, out long totalStorageSize) {
            Debug.Assert(dirEntry.IsDirectory);
            Debug.Assert(dirEntry.ChangeObject != null);

            // Leave space for the record header.  We can't write it until we've handled all
            // of the children.
            long headerPosn = outputStream.Position;
            outputStream.Position += StuffIt_FileEntry.RecordHeader.LENGTH;

            long uncompLen = 0;
            long storageSize = 0;
            foreach (StuffIt_FileEntry oentry in dirEntry.ChangeObject.SitChildren) {
                StuffIt_FileEntry centry = oentry.ChangeObject!;
                Debug.Assert(centry.SitParent == dirEntry);
                if (centry.IsDirectory) {
                    CommitDir(oentry, outputStream, out long subUncompLen, out long subStorageSize);
                    uncompLen += subUncompLen;
                    storageSize += subStorageSize;
                } else {
                    if (centry.IsDirty) {
                        centry.WriteRecord(outputStream);
                    } else {
                        centry.CopyRecord(outputStream);
                    }
                    uncompLen += centry.DataLength + centry.RsrcLength;
                    storageSize += centry.TotalRecordLen;
                }
            }
            // The endFolder entry is included in the storage size.
            storageSize += StuffIt_FileEntry.RecordHeader.LENGTH;

            dirEntry.SetRawDataLengths((uint)uncompLen, (uint)storageSize);

            // Write the endFolder.
            dirEntry.WriteEndFolderRecord(outputStream);

            Debug.Assert(storageSize == outputStream.Position -
                (headerPosn + StuffIt_FileEntry.RecordHeader.LENGTH));

            // Go back and write the startFolder.
            long endPosn = outputStream.Position;
            outputStream.Position = headerPosn;
            dirEntry.WriteRecordHeader(outputStream);
            outputStream.Position = endPosn;

            // Return value includes the startFolder header.
            totalUncompLen = uncompLen;
            totalStorageSize = storageSize + StuffIt_FileEntry.RecordHeader.LENGTH;
        }

        /// <summary>
        /// Copies the MacBinary header and any trailing resource fork data, updating fields.
        /// </summary>
        /// <remarks>
        /// This can't be used to add a wrapper to an archive that didn't have one before.
        /// </remarks>
        /// <param name="outputStream">Output stream, which must have 128 bytes reserved at
        ///   the start for the header.</param>
        private void WrapOutput(Stream outputStream) {
            Debug.Assert(DataStream != null);       // must have started with an archive
            Debug.Assert(TmpBuf != null);

            //
            // Read the header, update fields.
            //
            DataStream.Position = 0;
            DataStream.ReadExactly(TmpBuf, 0, MacBinary.CHUNK_LEN);

            uint origDataLen = RawData.GetU32BE(TmpBuf, MacBinary.DATA_FORK_LEN_OFFSET);
            uint origRsrcLen = RawData.GetU32BE(TmpBuf, MacBinary.RSRC_FORK_LEN_OFFSET);

            // New data fork length is the current output stream length, minus the space we
            // set aside for the header.
            long dataForkLen = outputStream.Length - MacBinary.CHUNK_LEN;
            RawData.SetU32BE(TmpBuf, MacBinary.DATA_FORK_LEN_OFFSET, (uint)dataForkLen);
            // MacBinary II and III have a CRC on the header contents.
            ushort crc = CRC16.XMODEM_OnBuffer(0x0000, TmpBuf, 0, MacBinary.HEADER_LEN - 4);
            RawData.SetU16BE(TmpBuf, MacBinary.CRC_OFFSET, crc);

            outputStream.Position = 0;
            outputStream.Write(TmpBuf, 0, MacBinary.CHUNK_LEN);

            //
            // Copy the resource fork, if present.  The start position of the resource fork is
            // padded to the nearest 128-byte boundary, so we need to find that offset in the
            // source file and copy the rest after padding the output stream.
            //
            // If the file doesn't have a resource fork, it might not be padded at the end.
            //
            long srcRsrcStart =
                (MacBinary.CHUNK_LEN + origDataLen + 127) & ~(MacBinary.CHUNK_LEN - 1);
            if (srcRsrcStart < DataStream.Length) {
                // Looks like there's post-data-fork data.
                long dstRsrcStart = (outputStream.Length + 127) & ~(MacBinary.CHUNK_LEN - 1);

                DataStream.Position = srcRsrcStart;
                outputStream.Position = dstRsrcStart;
                FileUtil.CopyStream(DataStream, outputStream, origRsrcLen, TmpBuf);

                //
                // Copy the "info" section, if present.  This started to show up in later versions.
                //
                long srcInfoStart =
                    (srcRsrcStart + origRsrcLen + 127) & ~(MacBinary.CHUNK_LEN - 1);
                if (srcInfoStart < DataStream.Length) {
                    // Looks like there's post-rsrc-fork data.
                    long origInfoLen = DataStream.Length - srcInfoStart;     // grab the rest
                    long dstInfoStart = (outputStream.Length + 127) & ~(MacBinary.CHUNK_LEN - 1);

                    DataStream.Position = srcRsrcStart;
                    outputStream.Position = dstRsrcStart;
                    FileUtil.CopyStream(DataStream, outputStream, origInfoLen, TmpBuf);
                }
            }

            // Pad the file to a multiple of 128 bytes.
            long targetLength = (outputStream.Length + 127) & ~(MacBinary.CHUNK_LEN - 1);
            outputStream.SetLength(targetLength);
        }

        // IArchive
        public void CancelTransaction() {
            if (!mIsTransactionOpen) {
                return;
            }
            DisposeSources();
            mTopEditList.Clear();

            IEnumerator<StuffIt_FileEntry> iter = new EntryIterator(mTopRecordList, false);
            while (iter.MoveNext()) {
                iter.Current.ChangeObject = null;
            }
            mIsTransactionOpen = false;
        }

        /// <summary>
        /// Disposes of sources that were opened in the edit list.
        /// </summary>
        private void DisposeSources() {
            IEnumerator<StuffIt_FileEntry> iter = new EntryIterator(mTopEditList, true);
            while (iter.MoveNext()) {
                iter.Current.DisposeSources();
            }
        }

        // IArchive
        public IFileEntry CreateRecord() {
            if (!mIsTransactionOpen) {
                throw new InvalidOperationException("Must start transaction first");
            }
            StuffIt_FileEntry newEntry = StuffIt_FileEntry.CreateNew(this);
            // Object is initially added at the top level of the hierarchy.  It will be moved as
            // needed when the pathname is set.
            mTopEditList.Add(newEntry);
            return newEntry;
        }

        // IArchive
        public void DeleteRecord(IFileEntry ientry) {
            CheckModAccess(ientry);
            StuffIt_FileEntry oentry = (StuffIt_FileEntry)ientry;
            StuffIt_FileEntry centry = oentry.ChangeObject!;

            // If this was a directory, move the children to the root.  Removing the children
            // is also an option, but may be confusing for applications that (deliberately or
            // inadvertently) keep using the file entry object.
            //
            // Refusing to delete a non-empty directory makes sense for filesystems but not here,
            // because the application is treating the list as linear, and won't be expecting to
            // need to do a bottom-up recursive delete.  If the user selects a group of files,
            // they expect only the selection to be removed.
            //
            // Moving files to the root is simpler than moving them to the direct parent, because
            // the parent node might have been deleted in an earlier operation.
            if (centry.IsDirectory) {
                foreach (StuffIt_FileEntry ochild in centry.SitChildren) {
                    Debug.Assert(ochild.ChangeObject!.SitParent == oentry);
                    ochild.ChangeObject!.SitParent = null;
                    mTopEditList.Add(ochild);
                }
                centry.SitChildren.Clear();
            }

            // We need to remove the node from the change object hierarchy.
            if (centry.SitParent == null) {
                if (!mTopEditList.Remove(oentry)) {
                    throw new FileNotFoundException("Entry not found (top)");
                }
            } else {
                if (!centry.SitParent.ChangeObject!.SitChildren.Remove(oentry)) {
                    throw new FileNotFoundException("Entry not found (child)");
                }
            }
            oentry.DisposeSources();
            oentry.ChangeObject = null;      // mark as deleted
        }

        // IArchive
        public void AddPart(IFileEntry ientry, FilePart part, IPartSource partSource,
                CompressionFormat compressFmt) {
            CheckModAccess(ientry);
            if (partSource == IPartSource.NO_SOURCE) {
                throw new ArgumentException("Invalid part source");
            }
            ((StuffIt_FileEntry)ientry).AddPart(part, partSource, compressFmt);
        }

        // IArchive
        public void DeletePart(IFileEntry ientry, FilePart part) {
            CheckModAccess(ientry);
            ((StuffIt_FileEntry)ientry).DeletePart(part);
        }

        internal void MoveFile(StuffIt_FileEntry centry, string pathName, out string fileName) {
            Debug.Assert(centry.OrigObject != null);
            StuffIt_FileEntry? parent = null;
            List<StuffIt_FileEntry> list = mTopEditList;

            // Find the appropriate parent node in the edit-list tree, creating missing nodes
            // as needed.
            string[] names = pathName.Split(StuffIt_FileEntry.SEP_CHAR);
            Debug.Assert(names.Length > 0);     // should be guaranteed by "is valid" test
            for (int i = 0; i < names.Length - 1; i++) {
                Debug.Assert(parent == null || parent.OrigObject != null);  // change obj or new
                StuffIt_FileEntry? nextParent = null;

                foreach (StuffIt_FileEntry ochild in list) {
                    Debug.Assert(ochild.ChangeObject != null);
                    StuffIt_FileEntry cchild = ochild.ChangeObject;
                    if (string.Equals(names[i], cchild.FileNameOnly,
                            StringComparison.OrdinalIgnoreCase)) {
                        // Found a match; is it a directory?
                        if (!cchild.IsDirectory) {
                            throw new IOException("Path component '" + names[i] +
                                "' exists but is not a directory");
                        }
                        nextParent = cchild;
                        break;
                    }
                }

                if (nextParent == null) {
                    // No match for this directory component, so we need to create it.
                    nextParent = StuffIt_FileEntry.CreateNewDirectory(this, names[i]);
                    nextParent.SitParent = parent;
                    if (parent == null) {
                        mTopEditList.Add(nextParent);
                    } else {
                        parent.SitChildren.Add(nextParent);
                    }
                }

                parent = nextParent;
                list = parent.SitChildren;
            }

            // Check to see if the node has moved to a new parent.
            if (centry.SitParent != parent) {
                Debug.WriteLine("Entry " + centry + " moved from " +
                    (centry.SitParent == null ? "(root)" : centry.SitParent) + " to " +
                    (parent == null ? "(root)" : parent));

                // Remove it from the previous parent's list of children.
                if (centry.SitParent == null) {
                    if (!mTopEditList.Remove(centry.OrigObject)) {
                        throw new Exception("Internal error: object not in root");
                    }
                } else {
                    if (!centry.SitParent.ChangeObject!.SitChildren.Remove(centry.OrigObject)) {
                        throw new Exception("Internal error: object not in parent");
                    }
                }

                // Add it to the new parent's list of children.
                if (parent == null) {
                    mTopEditList.Add(centry.OrigObject);
                    centry.SitParent = null;
                } else {
                    parent.SitChildren.Add(centry.OrigObject);
                    centry.SitParent = parent.OrigObject;
                }
            }

            // Return the last component so the caller can do the rename.
            fileName = names[names.Length - 1];
        }

        // IArchive
        public string? DebugDump() { return null; }

        /// <summary>
        /// Confirms that we are allowed to modify this entry.
        /// </summary>
        /// <param name="ientry">Entry that will be modified.</param>
        private void CheckModAccess(IFileEntry ientry) {
            if (!mIsTransactionOpen) {
                throw new InvalidOperationException("Must start transaction first");
            }
            if (ientry == IFileEntry.NO_ENTRY) {
                throw new ArgumentException("Cannot operate on NO_ENTRY");
            }
            if (ientry.IsDamaged) {
                throw new ArgumentException("Record '" + ientry.FileName +
                    "' is too damaged to access");
            }
            StuffIt_FileEntry? entry = ientry as StuffIt_FileEntry;
            if (entry == null || entry.Archive != this) {
                if (entry != null && entry.Archive == null) {
                    throw new ArgumentException("Entry is invalid");
                } else {
                    throw new FileNotFoundException("Entry is not part of this archive");
                }
            } else {
                if (entry.ChangeObject == null) {
                    throw new ArgumentException("Can't modify deleted record");
                }
            }
        }

        /// <summary>
        /// Adjusts a filename to be compatible with the archive format.
        /// </summary>
        /// <param name="fileName">Filename (not a pathname).</param>
        /// <returns>Adjusted filename.</returns>
        public static string AdjustFileName(string fileName) {
            // We're limited to Mac OS Roman, so replace anything that can't be represented.
            char[] chars = fileName.ToCharArray();
            for (int i = 0; i < chars.Length; i++) {
                if (chars[i] == StuffIt_FileEntry.SEP_CHAR ||
                        !MacChar.IsCharValid(chars[i], MacChar.Encoding.RomanShowCtrl)) {
                    chars[i] = '?';
                }
            }
            return new string(chars);
        }
    }
}
