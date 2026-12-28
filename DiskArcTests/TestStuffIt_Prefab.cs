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

using AppCommon;
using CommonUtil;
using DiskArc;
using DiskArc.Arc;
using static DiskArc.Defs;

namespace DiskArcTests {
    /// <summary>
    /// Test basic archive recognition.
    /// </summary>
    public class TestStuffIt_Prefab : ITest {
        private const string FILE1 = "stuffit/simple_15.sit";
        private static List<Helper.FileAttr> sFile1List = new List<Helper.FileAttr>() {
            new Helper.FileAttr("huff-sample", 41, -1, 18, 0, 0),
            new Helper.FileAttr("lzw-sample", 731, -1, 252, 0, 0),
            new Helper.FileAttr("rle-sample", 1213, -1, 293, 0, 0),
        };
        private const string FILE2 = "stuffit/fancy_45.sit";

        // Test file recognition and basic parsing.
        public static void TestSimple(AppHook appHook) {
            using (Stream dataFile = Helper.OpenTestFile(FILE1, true, appHook)) {
                FileAnalyzer.Analyze(dataFile, ".sit", appHook, out FileKind kind,
                    out SectorOrder orderHint);
                if (kind != FileKind.StuffIt) {
                    throw new Exception("Failed to identify archive");
                }
                using (IArchive archive = FileAnalyzer.PrepareArchive(dataFile, kind, appHook)!) {
                    Helper.ValidateContents(archive, sFile1List);
                    Helper.CheckNotes(archive, 0, 0);
                }
            }
        }

        // Simple extraction test.  Relies on file CRC to spot problems.
        public static void TestExtract(AppHook appHook) {
            const int GSHK_DFORK_LEN = 112443;
            const int GSHK_RFORK_LEN = 18063;
            byte[] buf = new byte[int.Max(GSHK_DFORK_LEN, GSHK_RFORK_LEN) + 1];

            using (Stream dataFile = Helper.OpenTestFile(FILE2, true, appHook)) {
                using (IArchive archive = StuffIt.OpenArchive(dataFile, appHook)) {
                    IFileEntry file1 = archive.FindFileEntry("Dir1:GSHK");
                    Helper.CheckNotes(archive, 0, 0);
                    using (ArcReadStream stream = archive.OpenPart(file1, FilePart.DataFork)) {
                        int actual = stream.Read(buf, 0, buf.Length);
                        Helper.ExpectInt(GSHK_DFORK_LEN, actual, "GSHK data fork length");
                        if (stream.ChkResult != ArcReadStream.CheckResult.Success) {
                            throw new Exception("Checksum not verified");
                        }
                    }
                    using (ArcReadStream stream = archive.OpenPart(file1, FilePart.RsrcFork)) {
                        int actual = stream.Read(buf, 0, buf.Length);
                        Helper.ExpectInt(GSHK_RFORK_LEN, actual, "GSHK rsrc fork length");
                        if (stream.ChkResult != ArcReadStream.CheckResult.Success) {
                            throw new Exception("Checksum not verified");
                        }
                    }

                }
            }
        }

        public static void TestWrapperUpdate(AppHook appHook) {
            // Test update of a .sit.bin file.
            MemoryStream newStream = new MemoryStream();
            using (Stream dataFile = Helper.OpenTestFile("stuffit/simple_45.sit.bin",
                    false, appHook)) {

                using (IArchive archive = StuffIt.OpenArchive(dataFile, appHook)) {
                    archive.StartTransaction();
                    IFileEntry newEntry = archive.CreateRecord();
                    newEntry.FileName = "Ulysses";
                    SimplePartSource usource =
                        new SimplePartSource(new MemoryStream(Patterns.sUlyssesBytes));
                    archive.AddPart(newEntry, FilePart.RsrcFork, usource,
                        CompressionFormat.Uncompressed);
                    archive.CommitTransaction(newStream);
                    Helper.CheckNotes(archive, 0, 0);
                }

                Debug.Assert(newStream.Length > dataFile.Length);
            }

            // Reopen the .sit.bin and make sure it still works.
            using (IArchive archive = StuffIt.OpenArchive(newStream, appHook)) {
                Helper.ExpectInt(2, archive.Count, "number of entries in updated archive");
                Helper.CheckNotes(archive, 0, 0);
            }

            // Reopen as a MacBinary archive and check the contents.
            using (IArchive archive = MacBinary.OpenArchive(newStream, appHook)) {
                List<IFileEntry> entries = archive.ToList();
                Helper.CheckNotes(archive, 0, 0);

                // Confirm that the lengths of the forks match expectations.  The values were
                // obtained through observation.  The new data was uncompressed, so it shouldn't
                // be affected by implementation changes.
                IFileEntry sitEntry = entries[0];
                Helper.ExpectLong(3274, sitEntry.DataLength, "length of SIT data in MacBinary");
                Helper.ExpectLong(436, sitEntry.RsrcLength, "length of SIT rsrc in MacBinary");

                // Check resource fork contents.
                using (Stream rsrcFork = archive.OpenPart(sitEntry, FilePart.RsrcFork)) {
                    byte[] buf = new byte[16];
                    rsrcFork.ReadExactly(buf, 0, 16);
                    uint dataOff = RawData.GetU32BE(buf, 0);
                    uint mapOff = RawData.GetU32BE(buf, 4);
                    uint dataLen = RawData.GetU32BE(buf, 8);
                    uint mapLen = RawData.GetU32BE(buf, 12);
                    if (dataOff != 0x0100 || mapOff != 0x015a ||
                            dataLen != 0x005a || mapLen != 0x005a) {
                        throw new Exception("rsrc fork looks wrong");
                    }
                }
            }
        }

        // Remove files and directories.
        public static void TestDirDelete(AppHook appHook) {
            // Remove these files, some before their directory is removed, some after.
            string[] removeList = new string[] {
                "Dir1:GSHK",
                "Dir1:Dir1SubE",
                "Dir1",
                "Dir1:Dir1Sub1",
                "Dir1:Dir1Sub1:rle-sample",
                "Dir1:simple_45.sit.bin",
                "Dir2"
            };
            // Confirm that orphaned files end up at the top level.
            List<Helper.FileAttr> after = new List<Helper.FileAttr>() {
                new Helper.FileAttr("simple_15.sit", 921, 921+245),
                new Helper.FileAttr("EscherWater.mac", 39424, 30989),
                new Helper.FileAttr("stars.txt", 100001, 29),
                new Helper.FileAttr("Dir1", 0, 0),
                new Helper.FileAttr("Dir1:Abyss", 152, 152),
            };

            MemoryStream arcStream;
            using (Stream dataFile = Helper.OpenTestFile(FILE2, false, appHook)) {
                using (IArchive archive = FileAnalyzer.PrepareArchive(dataFile,
                        FileKind.StuffIt, appHook)!) {
                    IFileEntry dir1 = archive.FindFileEntry("Dir1");

                    archive.StartTransaction();
                    foreach (string str in removeList) {
                        archive.DeleteRecord(archive.FindFileEntry(str));
                    }

                    // Add a new entry with a name that would put it in a now-deleted directory.
                    // This should work.
                    IFileEntry newEntry = archive.CreateRecord();
                    newEntry.FileName = "Dir1:Abyss";
                    archive.AddPart(newEntry, FilePart.DataFork,
                        new SimplePartSource(new MemoryStream(Patterns.sAbyssBytes)),
                        CompressionFormat.Uncompressed);

                    archive.CommitTransaction(arcStream = new MemoryStream());

                    Helper.ValidateContents(archive, after);
                }
            }

            // Reopen and confirm.
            using (IArchive archive = StuffIt.OpenArchive(arcStream, appHook)) {
                Helper.CheckNotes(archive, 0, 0);
                Helper.ValidateContents(archive, after);
            }
        }
    }
}
