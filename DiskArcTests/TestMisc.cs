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
using DiskArc.Comp;
using DiskArc.Disk;

namespace DiskArcTests {
    /// <summary>
    /// Execute miscellaneous unit tests in DiskArc classes.
    /// </summary>
    public class TestMisc : ITest {
        public static void TestUnits(AppHook appHook) {
            if (!BitReader.DebugTest()) {
                throw new Exception("BitReader test failed");
            }
            if (!TrackInit.DebugCheckInterleave()) {
                throw new Exception("TrackInit interleave test failed");
            }
            if (!Wozoof_Meta.DebugTest()) {
                throw new Exception("Wozoof_Meta test failed");
            }
        }
    }
}
