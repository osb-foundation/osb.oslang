using Osb.OSLang.Runtime;

// Host-side entry point for the FormatU64Hex regression test.
// Exercises the actual production FormatU64Hex implementation from
// OsbRuntimeExports.cs (compiled into this assembly as a source file, not a copy).
// FormatU64Hex is internal (assembly-scoped) and takes a char* buffer, so the
// test runs in an unsafe block using stackalloc for the format buffer. The
// string comparison below allocates on the heap solely to build the expected
// and actual strings for assertion output.
// Returns the test result as the process exit code: 0 = all pass, nonzero = failure count.

int failures = 0;

unsafe
{
    void TestCase(ulong input, string expected)
    {
        var buf = stackalloc char[32];
        int len = OsbRuntimeExports.FormatU64Hex(input, buf, 0);

        if (len != expected.Length)
        {
            failures++;
            Console.WriteLine($"[FAIL] FormatU64Hex(0x{input:X}) len={len}, expected len={expected.Length}");
            return;
        }

        var chars = new char[len];
        for (int i = 0; i < len; i++) chars[i] = buf[i];
        string actual = new string(chars);

        if (actual != expected)
        {
            failures++;
            Console.WriteLine($"[FAIL] FormatU64Hex(0x{input:X}) = \"{actual}\", expected \"{expected}\"");
        }
        else
        {
            Console.WriteLine($"[PASS] FormatU64Hex(0x{input:X}) = \"{actual}\"");
        }
    }

    void TestCaseOffset(ulong input, int offset, string expected)
    {
        var buf = stackalloc char[32];
        for (int i = 0; i < 32; i++) buf[i] = '?'; // sentinel to detect out-of-bounds writes
        int len = OsbRuntimeExports.FormatU64Hex(input, buf, offset);

        if (len != expected.Length)
        {
            failures++;
            Console.WriteLine($"[FAIL] FormatU64Hex(0x{input:X}) @offset={offset} len={len}, expected len={expected.Length}");
            return;
        }

        bool ok = true;
        for (int i = 0; i < offset; i++) { if (buf[i] != '?') { ok = false; break; } }
        for (int i = 0; i < len; i++) { if (buf[offset + i] != expected[i]) { ok = false; break; } }
        for (int i = offset + len; i < 32; i++) { if (buf[i] != '?') { ok = false; break; } }

        if (!ok)
        {
            failures++;
            string actual = new string(buf, offset, len);
            Console.WriteLine($"[FAIL] FormatU64Hex(0x{input:X}) @offset={offset} = \"{actual}\", expected \"{expected}\"");
        }
        else
        {
            string actual = new string(buf, offset, len);
            Console.WriteLine($"[PASS] FormatU64Hex(0x{input:X}) @offset={offset} = \"{actual}\"");
        }
    }

    // Original regression test cases (0x0, 0x1, 0x9, 0xA, 0xF, 0x10, 0x100, 0x1000, ulong.MaxValue)
    TestCase(0UL, "0");
    TestCase(1UL, "1");
    TestCase(9UL, "9");
    TestCase(10UL, "A");
    TestCase(15UL, "F");
    TestCase(16UL, "10");
    TestCase(0x100UL, "100");
    TestCase(0x1000UL, "1000");
    TestCase(ulong.MaxValue, "FFFFFFFFFFFFFFFF");

    // Additional boundary/value cases
    TestCase(0x0000000000000ABCUL, "ABC");   // leading zero nibbles
    TestCase(0xABCDUL, "ABCD");               // multi-digit value
    TestCase(0x12345678UL, "12345678");       // multi-digit value

    // Nonzero buffer offset cases: content must be written starting at buf[offset],
    // with no writes before offset or after offset+len.
    TestCaseOffset(0xABCUL, 4, "ABC");
    TestCaseOffset(0x12345678UL, 8, "12345678");
    TestCaseOffset(ulong.MaxValue, 0, "FFFFFFFFFFFFFFFF");
    TestCaseOffset(0UL, 16, "0");

    // ==== Cross-repo TLS/heap boundary checks ====
    // OsbRuntimeExports mirrors osb.kernel/Memory/Layout.cs:
    //   HeapBase = UserTlsReservationEnd = UserTlsBase + 512 KiB = 0x2180000
    //   HeapEnd  = UserTlsHeapEnd        = UserLimit - 16        = 0x21FFFF0
    void Check(string name, bool ok)
    {
        if (ok) Console.WriteLine($"[PASS] {name}");
        else { failures++; Console.WriteLine($"[FAIL] {name}"); }
    }

    Check("Cross: HeapBase == 0x2180000", OsbRuntimeExports.HeapBase == 0x2180000UL);
    Check("Cross: HeapEnd == 0x21FFFF0", OsbRuntimeExports.HeapEnd == 0x21FFFF0UL);
    Check("Cross: Heap size (HeapEnd - HeapBase) == 0x7FFF0",
        OsbRuntimeExports.HeapEnd - OsbRuntimeExports.HeapBase == 0x7FFF0UL);
    Check("Cross: active TLS slots end (0x2108000) < HeapBase (0x2180000)",
        0x2108000UL < OsbRuntimeExports.HeapBase);
    Check("Cross: reserved TLS region [0x2108000, 0x2180000) is 480 KiB",
        OsbRuntimeExports.HeapBase - 0x2108000UL == 480UL * 1024UL);
}

return failures;
