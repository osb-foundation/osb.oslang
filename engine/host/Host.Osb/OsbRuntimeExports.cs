// O8.14 — OSLANG freestanding runtime allocation/TLS helpers implemented as C#
// [RuntimeExport] methods. These replace the former osb_alloc.c and osb_tls.c.
//
// The [RuntimeExport] mechanism (System.Runtime.RuntimeExportAttribute, recognized
// by ILC's UnmanagedEntryPointsRootProvider) causes ILC to emit each method as a
// plain native symbol with the exact name below, resolving the R_X86_64_PLT32
// relocations the generated NativeAOT code (and MiniCoreLib DllImports) emit. This
// is the mechanism already proven by MiniCoreLib's RhpFallbackFailFast / RhpPInvoke
// exports in this build (O8.3.7).
//
// The FS-segment TLS primitives (osb_tls_raw_*) live in osb_tls_raw.S; C# has no
// syntax for segment-relative access, so the osb_tls_* RuntimeExports below are thin
// wrappers over those Assembly primitives. The TLS layout is the verified OSB layout
// (kernel Scheduler.InitTaskTls + Layout.cs): [FS:0]=TP, [FS:0-0xD0]=combined_limit,
// [FS:0-0xC8]=alloc_ptr. The legacy clang __thread layout in the old osb_tls.c was
// incompatible with the kernel and is intentionally NOT reproduced.
//
// ABI NOTE (important): the former osb_alloc.c used INCORRECT signatures (e.g.
// RhpNewFast(size), RhNewString(length)). The real NativeAOT ABI — verified against
// osb.runtime RuntimeImports.cs / RuntimeExports.cs / portable.cpp and the MiniCoreLib
// DllImports — is MethodTable*-based:
//   RhpNewFast(MethodTable* mt)                       size = mt->BaseSize
//   RhpNewArrayFast(MethodTable* mt, int length)      size = mt->BaseSize + length*mt->ComponentSize
//   RhpNewPtrArrayFast(MethodTable* mt, int length)   == RhpNewArrayFast(mt, length)
//   RhNewString(MethodTable* mt, nint length)         == RhpNewArrayFast(mt, length) (tail call)
// MethodTable layout (Runtime/inc/MethodTable.h): m_usComponentSize (uint16) @ +0,
// m_uBaseSize (uint32) @ +4. This matches the TAlloc test's MtBuf and MiniCoreLib.
//
// No GC, no relocation, no new heap: the bump-pointer arena semantics are preserved.

using System;
using System.Runtime.InteropServices;
using OsbKT;

namespace Osb.OSLang.Runtime
{
    internal static unsafe class OsbRuntimeExports
    {
        // ---- Assembly FS-segment primitives (osb_tls_raw.S) ----
        [DllImport("osbnative", EntryPoint = "osb_tls_raw_tp")]
        private static extern ulong osb_tls_raw_tp();

        [DllImport("osbnative", EntryPoint = "osb_tls_raw_get_alloc")]
        private static extern ulong osb_tls_raw_get_alloc();

        [DllImport("osbnative", EntryPoint = "osb_tls_raw_get_limit")]
        private static extern ulong osb_tls_raw_get_limit();

        [DllImport("osbnative", EntryPoint = "osb_tls_raw_set_alloc")]
        private static extern void osb_tls_raw_set_alloc(ulong v);

        [DllImport("osbnative", EntryPoint = "osb_tls_raw_set_limit")]
        private static extern void osb_tls_raw_set_limit(ulong v);

        // ---- Diagnostic syscall (AH=0x01 WRITE) ----
        [DllImport("osbnative", EntryPoint = "osb_syscall")]
        private static extern ulong osb_syscall(ulong rax, ulong arg1, ulong arg2, ulong arg3, ulong arg4);

        private static void DiagPrint(string s)
        {
#if DIAGNOSTICS
            if (s == null || s.Length == 0) return;
            fixed (char* p = s)
            {
                var tmp = stackalloc byte[1024];
                int off = 0;
                while (off < s.Length)
                {
                    int n = s.Length - off;
                    if (n > 1024) n = 1024;
                    for (int i = 0; i < n; i++) tmp[i] = (byte)p[off + i];
                    osb_syscall(0x0100, (ulong)tmp, (ulong)n, 0, 0);
                    off += n;
                }
            }
#endif
        }

        private static string ToHex(ulong val)
        {
            char[] chars = new char[16];
            int pos = 15;
            if (val == 0) return "0x0";
            while (val > 0 && pos >= 0)
            {
                int digit = (int)(val & 0xF);
                chars[pos] = (char)(digit < 10 ? '0' + digit : 'A' + digit - 10);
                val >>= 4;
                pos--;
            }
            return "0x" + new string(chars, pos + 1, 15 - pos);
        }

        private static string ToHex(uint val)
        {
            char[] chars = new char[8];
            int pos = 7;
            if (val == 0) return "0x0";
            while (val > 0 && pos >= 0)
            {
                int digit = (int)(val & 0xF);
                chars[pos] = (char)(digit < 10 ? '0' + digit : 'A' + digit - 10);
                val >>= 4;
                pos--;
            }
            return "0x" + new string(chars, pos + 1, 7 - pos);
        }

        private static void DiagPrintPtr(string prefix, void* ptr)
        {
#if DIAGNOSTICS
            if (ptr == null)
            {
                DiagPrint(prefix + " NULL\r\n");
            }
            else
            {
                DiagPrint(prefix + " " + ToHex((ulong)ptr) + "\r\n");
            }
#endif
        }

        private static void DiagPrintHex(string prefix, ulong val)
        {
#if DIAGNOSTICS
            DiagPrint(prefix + " " + ToHex(val) + "\r\n");
#endif
        }

        private static void DiagPrintHex(string prefix, uint val)
        {
#if DIAGNOSTICS
            DiagPrint(prefix + " " + ToHex(val) + "\r\n");
#endif
        }

        private static void DiagPrintInt(string prefix, int val)
        {
#if DIAGNOSTICS
            DiagPrint(prefix + " " + val.ToString() + "\r\n");
#endif
        }

        // ---- TLS ABI (expected by the runtime / OsbMain DllImports) ----
        [System.Runtime.RuntimeExport("osb_tls_tp")]
        public static ulong osb_tls_tp() => osb_tls_raw_tp();

        [System.Runtime.RuntimeExport("osb_tls_get_alloc")]
        public static ulong osb_tls_get_alloc() => osb_tls_raw_get_alloc();

        [System.Runtime.RuntimeExport("osb_tls_get_limit")]
        public static ulong osb_tls_get_limit() => osb_tls_raw_get_limit();

        [System.Runtime.RuntimeExport("osb_tls_set_alloc")]
        public static void osb_tls_set_alloc(ulong v) => osb_tls_raw_set_alloc(v);

        [System.Runtime.RuntimeExport("osb_tls_set_limit")]
        public static void osb_tls_set_limit(ulong v) => osb_tls_raw_set_limit(v);

        // OSB Card 24 Route C — deterministic fault injection for the first
        // vertical slice. Sets the bump limit relative to the current
        // allocation pointer. Test-only; not part of the production ABI.
        public static void OsbTestSetLimit(ulong extraBytes)
        {
            osb_tls_set_limit(osb_tls_get_alloc() + extraBytes);
        }

        // Heap boundaries mirrored from osb.kernel/Memory/Layout.cs:
        //   HeapBase = UserTlsEnd = UserTlsBase + 8 * UserTlsStride = 0x2180000
        //   HeapEnd  = UserTlsHeapEnd = UserLimit - 16 = 0x21FFF0
        // These are the initial alloc_ptr and combined_limit set by
        // Scheduler.InitTaskTls. Different repository, so duplicated here.
        private const ulong HeapBase = 0x2180000UL;
        private const ulong HeapEnd  = 0x21FFFF0UL;

        // ---- Allocation-free OOM diagnostic formatter ----
        // Writes hex digits (no "0x" prefix) into buf starting at offset, returns new offset.
        // Allocation-free: uses stackalloc only, no string allocation, no ToString/ToHex.
        private static int FormatU64Hex(ulong v, char* buf, int offset)
        {
            var tmp = stackalloc char[16];
            int tpos = 15;
            if (v == 0)
            {
                tmp[tpos] = '0';
                tpos--; // so that src = tpos + 1 = 15, copying the '0' we just wrote
            }
            else
            {
                while (v > 0 && tpos >= 0)
                {
                    int digit = (int)(v & 0xF);
                    tmp[tpos] = (char)(digit < 10 ? (char)('0' + digit) : (char)('A' + digit - 10));
                    v >>= 4;
                    tpos--;
                }
            }
            int src = tpos + 1;
            int len = 0;
            while (src <= 15)
            {
                buf[offset + len++] = tmp[src++];
            }
            return len;
        }

        // Allocation-free OOM diagnostic: prints allocation state then calls OomFailStop.
        // Uses only stackalloc buffers and direct syscall output — no managed allocation.
        private static void DiagOom(ulong size, ulong aligned, ulong alloc, ulong limit)
        {
            ulong remaining = limit - alloc;

            var buf = stackalloc char[256];
            int off = 0;

            string p1 = "[DBG] OOM: size=";
            for (int i = 0; i < p1.Length; i++) buf[off++] = p1[i];
            off += FormatU64Hex(size, buf, off);

            string p2 = " aligned=";
            for (int i = 0; i < p2.Length; i++) buf[off++] = p2[i];
            off += FormatU64Hex(aligned, buf, off);

            string p3 = " alloc=";
            for (int i = 0; i < p3.Length; i++) buf[off++] = p3[i];
            off += FormatU64Hex(alloc, buf, off);

            string p4 = " limit=";
            for (int i = 0; i < p4.Length; i++) buf[off++] = p4[i];
            off += FormatU64Hex(limit, buf, off);

            string p5 = " remaining=";
            for (int i = 0; i < p5.Length; i++) buf[off++] = p5[i];
            off += FormatU64Hex(remaining, buf, off);

            buf[off++] = '\r';
            buf[off++] = '\n';

            // Syscall.Print uses stackalloc byte[1024] internally and a direct syscall — no managed allocation.
            Syscall.Print(buf, off);

            OomFailStop();
        }

        // Non-returning OOM failure handler. Controlled Ring3 task termination,
        // not OOM recovery. Allocation-free: no PrintString, no formatting,
        // no logging, no exception handling, no emergency reserve.
        private static void OomFailStop()
        {
            Syscall.Exit(3);
            while (true) { }
        }

        // ---- Allocation helpers (real NativeAOT MethodTable*-based ABI) ----

        // Bump-pointer allocation from the thread-local arena. Aligns size up to 8
        // bytes; never returns NULL on exhaustion — enters OomFailStop instead.
        //
        // OOM BEHAVIOR CONTRACT (Route C — ILC fork):
        //   - NativeAOT-generated allocation helpers (RhpNewFast, RhpNewArrayFast, RhNewString)
        //     are expected to never return NULL. The generated code dereferences the result
        //     unconditionally (e.g., stamps MethodTable at +0, length at +8).
        //   - Therefore BumpAlloc() does NOT return NULL on heap exhaustion. Instead it calls
        //     DiagOom() to print allocation state via allocation-free syscall, then calls
        //     OomFailStop() which terminates the Ring 3 task with Syscall.Exit(3).
        //   - This is a deliberate policy: controlled task termination instead of NULL
        //     propagation into generated code. The host cannot catch or recover from this.
        //   - If a different OOM policy is needed (e.g., NULL return with caller checks),
        //     the ILC fork and all allocation helpers must be updated consistently.
        private static void* BumpAlloc(ulong size)
        {
            ulong alloc = osb_tls_get_alloc();
            ulong limit = osb_tls_get_limit();

            // Allocator-state validation (before any arithmetic that could wrap)
            if (alloc == 0 || limit == 0) OomFailStop();
            if (alloc < HeapBase || limit > HeapEnd) OomFailStop();
            if (alloc > limit) OomFailStop();
            if ((alloc & 7UL) != 0 || (limit & 7UL) != 0) OomFailStop();

            // Alignment overflow: size + 7
            if (size > ulong.MaxValue - 7) OomFailStop();
            ulong aligned = (size + 7UL) & ~7UL;

            // Addition overflow: alloc + aligned
            if (aligned > ulong.MaxValue - alloc) OomFailStop();

        #if DIAGNOSTICS || TEMP_TRACE
            DiagPrint("[DIAG] BumpAlloc: size=" + size.ToString() + " aligned=" + aligned.ToString() + " alloc=" + ToHex(alloc) + " limit=" + ToHex(limit) + " free=" + (limit - alloc).ToString() + "\r\n");
        #endif
        #if TEMP_TRACE
            Syscall.PrintString("[KISS] BumpAlloc entering size=");
            Syscall.PrintString(ToHex(size));
            Syscall.PrintString(" aligned=");
            Syscall.PrintString(ToHex(aligned));
            Syscall.PrintString(" alloc=");
            Syscall.PrintString(ToHex(alloc));
            Syscall.PrintString(" limit=");
            Syscall.PrintString(ToHex(limit));
            Syscall.PrintString("\r\n");
        #endif

            // Heap exhaustion (no overflow possible after checks above)
            if (alloc + aligned > limit)
            {
                DiagOom(size, aligned, alloc, limit);
            }

            void* obj = (void*)alloc;
            osb_tls_set_alloc(alloc + aligned);
        #if DIAGNOSTICS || TEMP_TRACE
            DiagPrint("[DIAG] BumpAlloc: SUCCESS obj=" + ToHex((ulong)obj) + " new_alloc=" + ToHex(alloc + aligned) + "\r\n");
        #endif
        #if TEMP_TRACE
            Syscall.PrintString("[KISS] BumpAlloc SUCCESS obj=");
            Syscall.PrintString(ToHex((ulong)obj));
            Syscall.PrintString(" new_alloc=");
            Syscall.PrintString(ToHex(alloc + aligned));
            Syscall.PrintString("\r\n");
        #endif
            return obj;
        }

        // RhpNewFast(MethodTable* mt): size = mt->BaseSize (uint32 @ +4).
        // The real helper (portable.cpp RhpNewFast) stamps the object's MethodTable
        // at +0 (set_EEType); the generated `new` code relies on the helper for this,
        // so the stub must write it too. Without it the object header MT is NULL.
        [System.Runtime.RuntimeExport("RhpNewFast")]
        public static void* RhpNewFast(void* mt)
        {
#if DIAGNOSTICS
            DiagPrint("[DIAG] RhpNewFast: mt=" + ToHex((ulong)mt) + "\r\n");
#endif
            byte* m = (byte*)mt;
            ulong baseSize = *(uint*)(m + 4);
#if DIAGNOSTICS
            DiagPrint("[DIAG] RhpNewFast: baseSize=" + baseSize.ToString() + "\r\n");
#endif
            void* obj = BumpAlloc(baseSize);
            if (obj != null)
            {
                *(void**)obj = mt;
#if DIAGNOSTICS
                DiagPrint("[DIAG] RhpNewFast: obj=" + ToHex((ulong)obj) + " MT set\r\n");
#endif
            }
#if DIAGNOSTICS
            else
            {
                DiagPrint("[DIAG] RhpNewFast: obj=NULL (allocation failed)\r\n");
            }
#endif
            return obj;
        }

        // RhpNewArrayFast(MethodTable* mt, int length):
        //   size = mt->BaseSize + length * mt->ComponentSize (uint16 @ +0).
        // The real helper (portable.cpp RhpNewArrayFast) also stamps the MethodTable
        // at +0 and the element count at +8 (Array::m_Length, uint32). The generated
        // `new T[N]` code relies on the helper for both, so the stub must set them;
        // otherwise every array reports Length == 0 and the engine breaks.
        [System.Runtime.RuntimeExport("RhpNewArrayFast")]
        public static void* RhpNewArrayFast(void* mt, int length)
        {
#if DIAGNOSTICS || TEMP_TRACE
            DiagPrint("[DIAG] RhpNewArrayFast: mt=" + ToHex((ulong)mt) + " length=" + length.ToString() + "\r\n");
#endif
#if TEMP_TRACE
            Syscall.PrintString("[KISS] RhpNewArrayFast entering mt=");
            Syscall.PrintString(ToHex((ulong)mt));
            Syscall.PrintString(" length=");
            Syscall.PrintString(ToHex((ulong)length));
            Syscall.PrintString(" alloc=");
            Syscall.PrintString(ToHex(osb_tls_get_alloc()));
            Syscall.PrintString("\r\n");
#endif
            if (length < 0) OomFailStop();
            byte* m = (byte*)mt;
            ulong baseSize = *(uint*)(m + 4);
            ulong compSize = *(ushort*)m;
            ulong size = baseSize + (ulong)length * compSize;
#if DIAGNOSTICS || TEMP_TRACE
            DiagPrint("[DIAG] RhpNewArrayFast: baseSize=" + baseSize.ToString() + " compSize=" + compSize.ToString() + " totalSize=" + size.ToString() + "\r\n");
#endif
            void* obj = BumpAlloc(size);
#if TEMP_TRACE
            Syscall.PrintString("[KISS] RhpNewArrayFast result=");
            Syscall.PrintString(obj == null ? "NULL\r\n" : "OK\r\n");
            Syscall.PrintString("[KISS] RhpNewArrayFast after alloc=");
            Syscall.PrintString(ToHex(osb_tls_get_alloc()));
            Syscall.PrintString("\r\n");
#endif
            if (obj != null)
            {
                *(void**)obj = mt;
                *(uint*)((byte*)obj + 8) = (uint)length;
#if DIAGNOSTICS
                DiagPrint("[DIAG] RhpNewArrayFast: obj=" + ToHex((ulong)obj) + " MT set, length set at +8\r\n");
#endif
            }
#if DIAGNOSTICS
            else
            {
                DiagPrint("[DIAG] RhpNewArrayFast: obj=NULL (allocation failed)\r\n");
            }
#endif
            return obj;
        }

        // RhpNewPtrArrayFast(MethodTable* mt, int length): == RhpNewArrayFast.
        [System.Runtime.RuntimeExport("RhpNewPtrArrayFast")]
        public static void* RhpNewPtrArrayFast(void* mt, int length)
        {
#if DIAGNOSTICS
            DiagPrint("[DIAG] RhpNewPtrArrayFast: mt=" + ToHex((ulong)mt) + " length=" + length.ToString() + "\r\n");
#endif
            return RhpNewArrayFast(mt, length);
        }

        // RhNewString(MethodTable* mt, nint length): tail-calls RhpNewArrayFast
        // (verified in portable.cpp). The string MethodTable carries BaseSize=header
        // and ComponentSize=2 (char), so the same array formula yields the correct
        // string size; the length field is at offset 8 (caller sets it, as MiniCoreLib
        // String.FastAllocateString does).
        [System.Runtime.RuntimeExport("RhNewString")]
        public static void* RhNewString(void* mt, nint length)
        {
#if DIAGNOSTICS
            DiagPrint("[DIAG] RhNewString: mt=" + ToHex((ulong)mt) + " length=" + length.ToString() + "\r\n");
#endif
            return RhpNewArrayFast(mt, (int)length);
        }

        // ---- Write barriers: no-op for the no-GC runtime (verified: no GC linked) ----
        [System.Runtime.RuntimeExport("RhpAssignRef")]
        public static void RhpAssignRef(void** dst, void* src) { *dst = src; }

        [System.Runtime.RuntimeExport("RhpCheckedAssignRef")]
        public static void RhpCheckedAssignRef(void** dst, void* src) { *dst = src; }

        [System.Runtime.RuntimeExport("RhpByRefAssignRef")]
        public static void RhpByRefAssignRef(void** dst, void* src) { *dst = src; }

        // Exception throwing: the original C halts (hlt; while(1){}). hlt is
        // privileged in Ring3, so preserve the halt intent as an infinite loop
        // (matching the C while(1){} and probe.S's no-return intent). No fake success.
        [System.Runtime.RuntimeExport("RhpThrowEx")]
        public static void RhpThrowEx(void* exception)
        {
            while (true) { }
        }

        // Initial dynamic interface dispatch: required by the 98 InterfaceDispatchCell
        // entries (R_X86_64_64 relocations). Preserve the verified NULL-return behavior.
        [System.Runtime.RuntimeExport("RhpInitialDynamicInterfaceDispatch")]
        public static void* RhpInitialDynamicInterfaceDispatch(void* obj, void* interfaceType) => null;

        // ---- FormatU64Hex regression tests ----
        // Called from build.sh test-format-hex target. Returns 0 on success, nonzero on failure.
        public static int TestFormatU64Hex()
        {
            int failures = 0;

            void TestCase(ulong input, string expected)
            {
                var buf = stackalloc char[32];
                int len = FormatU64Hex(input, buf, 0);
                // Build string from buffer for comparison
                char[] chars = new char[len];
                for (int i = 0; i < len; i++) chars[i] = buf[i];
                string actual = new string(chars);
                if (actual != expected)
                {
                    failures++;
                    // Use DiagPrint for allocation-free output
                    DiagPrint("[FAIL] FormatU64Hex(0x" + expected + ") = \"" + actual + "\", expected \"" + expected + "\"\r\n");
                }
                else
                {
                    DiagPrint("[PASS] FormatU64Hex(0x" + expected + ") = \"" + actual + "\"\r\n");
                }
            }

            // Test cases from review findings
            TestCase(0UL, "0");
            TestCase(1UL, "1");
            TestCase(9UL, "9");
            TestCase(10UL, "A");
            TestCase(15UL, "F");
            TestCase(16UL, "10");
            TestCase(0x100UL, "100");
            TestCase(0x1000UL, "1000");
            TestCase(ulong.MaxValue, "FFFFFFFFFFFFFFFF");

            if (failures == 0)
            {
                DiagPrint("All FormatU64Hex tests PASSED\r\n");
            }
            else
            {
                DiagPrint("FormatU64Hex tests: " + failures.ToString() + " FAILED\r\n");
            }
            return failures;
        }
    }
}