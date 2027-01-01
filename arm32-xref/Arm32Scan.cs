using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Arm32Xref
{
    public static class Arm32Scan
    {
        // 32-bit ARM version of Il2CppInterop's XrefScannerLowLevel.JumpTargets:
        // yields the target of every unconditional B/BL up to the first return.
        public static IEnumerable<IntPtr> JumpTargets(IntPtr codeStart, bool ignoreRetn, int instructions)
        {
            if (codeStart == IntPtr.Zero) throw new NullReferenceException(nameof(codeStart));

            uint start = unchecked((uint)codeStart.ToInt64());
            if ((start & 1) != 0) yield break; // Thumb code is not decoded

            for (int i = 0; i < instructions; i++)
            {
                uint insn = unchecked((uint)Marshal.ReadInt32(codeStart, i * 4));

                if (!ignoreRetn && IsReturn(insn)) yield break;

                // B and BL with condition "always"
                if ((insn & 0xFE000000) == 0xEA000000)
                {
                    int offset = unchecked((int)(insn << 8)) >> 6; // sign-extended imm24 * 4
                    uint target = unchecked(start + (uint)(i * 4) + 8 + (uint)offset);
                    yield return new IntPtr(unchecked((int)target));
                }
            }
        }

        private static bool IsReturn(uint insn) =>
            insn == 0xE12FFF1E                      // bx lr
            || insn == 0xE1A0F00E                   // mov pc, lr
            || insn == 0xE49DF004                   // pop {pc}
            || (insn & 0xFFFF8000) == 0xE8BD8000;   // pop {..., pc}
    }
}
