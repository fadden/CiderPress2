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
using DiskArc;
using DiskArc.Arc;
using static DiskArc.Defs;

namespace DiskArcTests {
    /// <summary>
    /// Test basic archive recognition.
    /// </summary>
    public class TestStuffIt5_Prefab : ITest {
        private const string FILE1 = "stuffit/simple_5.sit";
        private static List<Helper.FileAttr> sFile1List = new List<Helper.FileAttr>() {
            new Helper.FileAttr("huff-sample", 41, -1, 29, 0, 0),
            new Helper.FileAttr("lzw-sample", 731, -1, 41, 0, 0),
            new Helper.FileAttr("rle-sample", 1213, -1, 177, 0, 0),
        };
        private const string FILE2 = "stuffit/fancy_6.sit";
        private const string ARS_FILE = "stuffit/arsenic_6.sit";

        // Test file recognition and basic parsing.
        public static void TestSimple(AppHook appHook) {
            using (Stream dataFile = Helper.OpenTestFile(FILE1, true, appHook)) {
                FileAnalyzer.Analyze(dataFile, ".sit", appHook, out FileKind kind,
                    out SectorOrder orderHint);
                if (kind != FileKind.StuffIt5) {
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
            byte[] buf = new byte[int.Max(GSHK_DFORK_LEN, GSHK_RFORK_LEN) + 1]; // one extra

            using (Stream dataFile = Helper.OpenTestFile(FILE2, true, appHook)) {
                using (IArchive archive = StuffIt5.OpenArchive(dataFile, appHook)) {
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

        // Exercise Arsenic compression.  This is currently necessary because we don't have
        // compression implemented.
        public static void TestArsenic(AppHook appHook) {
            MemoryStream tmpStream = new MemoryStream();

            using Stream dataFile = Helper.OpenTestFile(ARS_FILE, true, appHook);
            using IArchive archive = StuffIt5.OpenArchive(dataFile, appHook);
            Helper.CheckNotes(archive, 0, 0);

            // Try to read every fork of every file.  We rely on CRC failure exceptions
            // to detect problems.  The CRC in question is part of the Arsenic-compressed
            // data stream.
            foreach (IFileEntry entry in archive) {
                using (ArcReadStream stream = archive.OpenPart(entry, FilePart.DataFork)) {
                    tmpStream.Position = 0;
                    stream.CopyTo(tmpStream);
                }
                if (entry.HasRsrcFork) {
                    using (ArcReadStream stream = archive.OpenPart(entry, FilePart.RsrcFork)) {
                        tmpStream.Position = 0;
                        stream.CopyTo(tmpStream);
                    }
                }
            }
        }
    }
}
