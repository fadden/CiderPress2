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

using CommonUtil;
using AppCommon;
using DiskArc;
using DiskArc.Arc;
using static DiskArc.Defs;

namespace DiskArcTests {
    public class TestStuffIt_Creation : ITest {
        private const int GRINDER_ITERATIONS = 20;

        // Confirm that empty archives work.
        public static void TestEmpty(AppHook appHook) {
            MemoryStream arcStream = new MemoryStream();
            using (IArchive archive = StuffIt.CreateArchive(appHook)) {
                archive.StartTransaction();
                archive.CommitTransaction(arcStream);
            }
            using (IArchive archive = StuffIt.OpenArchive(arcStream, appHook)) {
                Helper.CheckNotes(archive, 0, 0);
                try {
                    archive.CommitTransaction(new MemoryStream());
                    throw new Exception("Able to commit without opening");
                } catch (InvalidOperationException) { /*expected*/ }
            }
        }

        public static void TestGrind(AppHook appHook) {
            const int SEED = 12345;

            using (IArchive archive = StuffIt.CreateArchive(appHook)) {
                Grindarc grinder = new Grindarc(archive, SEED);
                grinder.Execute(GRINDER_ITERATIONS);
            }
        }

    }
}
