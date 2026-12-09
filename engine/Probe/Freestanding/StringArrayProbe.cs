using System;
using System.Runtime.InteropServices;
using OsbKT;
using Osb.Engine.Core.Heap;
using Osb.Engine.Core.Values;
using Osb.Engine.Core.Providers;
using Osb.Engine.Core.Collections;
using CoreLang = Osb.Engine.Core.Lang;
using Osb.Engine.Core.Eval;

namespace Osb.Engine.Probe.Freestanding;

internal static unsafe class StringArrayProbe
{
    [DllImport("osbnative")]
    private static extern void osb_tls_set_alloc(ulong v);
    [DllImport("osbnative")]
    private static extern void osb_tls_set_limit(ulong v);

    private const ulong HeapBase = 0x2108000;
    private const ulong HeapLimit = 0x2200000;
    private const int HeapSize = (int)(HeapLimit - HeapBase);

    private static int _passed;
    private static int _failed;

    public static void Main()
    {
        osb_tls_set_alloc(HeapBase);
        osb_tls_set_limit(HeapLimit);

        Out("=== String/Array Freestanding Probe ===\r\n");
        TestCopies();
        TestNodeList();
        TestCollectionIteration();
        TestStrings();
        TestHeapArray();
        RunArrayScript();
        TestGcArray();
        Out("\r\n=== RESULTS ===\r\n");
        PrintNumber(_passed);
        Out(" passed, ");
        PrintNumber(_failed);
        Out(" failed\r\n");
        Syscall.Exit(_failed == 0 ? 0 : 1);
    }

    private static void TestCopies()
    {
        Out("--- Array.Copy / IntList.ToArray ---\r\n");
        int[] src = { 11, 22, 33 };
        int[] dst = new int[3];
        System.Array.Copy(src, dst, 3);
        Out("Array.Copy 3arg int: [" + dst[0] + " " + dst[1] + " " + dst[2] + "]\r\n");
        Check("Array.Copy 3arg int", dst[0] == 11 && dst[1] == 22 && dst[2] == 33, "11 22 33");

        byte[] srcb = { 0x61, 0x62, 0x63 };
        byte[] dstb = new byte[3];
        System.Array.Copy(srcb, 0, dstb, 0, 3);
        Out("Array.Copy 5arg byte:");
        Hex(dstb);
        Out("\r\n");
        Check("Array.Copy 5arg byte", dstb[0] == 0x61 && dstb[1] == 0x62 && dstb[2] == 0x63, "61 62 63");

        var il = new IntList();
        il.Add(0); il.Add(1); il.Add(2);
        int[] ia = il.ToArray();
        Out("IntList.ToArray: [" + ia[0] + " " + ia[1] + " " + ia[2] + "]\r\n");
        Check("IntList.ToArray", ia[0] == 0 && ia[1] == 1 && ia[2] == 2, "0 1 2");
    }

    private static void TestNodeList()
    {
        Out("--- NodeList<T> Add/Get ---\r\n");
        var nl = new NodeList<object>();
        nl.Add(new object());
        nl.Add("x");
        Out("NodeList<object> count=" + nl.Count + " firstnull=" + (nl[0] == null) + " second=[" + nl[1] + "]\r\n");
        Check("NodeList<object> Get", nl.Count == 2 && nl[0] != null && nl[1] is string && (string)nl[1] == "x", "2, non-null, x");

        var ni = new NodeList<int>();
        ni.Add(7); ni.Add(8);
        Out("NodeList<int> count=" + ni.Count + " first=" + ni[0] + " second=" + ni[1] + "\r\n");
        Check("NodeList<int> Get", ni.Count == 2 && ni[0] == 7 && ni[1] == 8, "7 8");
    }

    private static void TestCollectionIteration()
    {
        Out("--- CollectionIteration<T> on NodeList<T> ---\r\n");
        var nl = new NodeList<object>();
        nl.Add(new object());
        nl.Add("x");
        Out("Count=" + CollectionIteration.Count(nl) + " firstnull=" + (CollectionIteration.Get(nl, 0) == null) + " second=[" + CollectionIteration.Get(nl, 1) + "]\r\n");
        Check("CollectionIteration<object>", CollectionIteration.Count(nl) == 2 && CollectionIteration.Get(nl, 0) != null && (string)CollectionIteration.Get(nl, 1) == "x", "2, non-null, x");

        var ni = new NodeList<int>();
        ni.Add(7); ni.Add(8);
        Out("Count=" + CollectionIteration.Count(ni) + " first=" + CollectionIteration.Get(ni, 0) + " second=" + CollectionIteration.Get(ni, 1) + "\r\n");
        Check("CollectionIteration<int>", CollectionIteration.Count(ni) == 2 && CollectionIteration.Get(ni, 0) == 7 && CollectionIteration.Get(ni, 1) == 8, "7 8");
    }

    private static void TestStrings()
    {
        Out("--- HeapString.SubstringByCodePoints ---\r\n");
        var provider = new OsbMemoryProvider((IntPtr)HeapBase, HeapSize);
        var heap = new EngineHeap(provider);

        var s = heap.AllocString("abc");
        Out("orig cp=" + s.CodePointCount + " bytes=" + s.ByteLength + " text=[" + s.ToString() + "]\r\n");
        Hex(s.Utf8Bytes);
        Out(" offsets=");
        HexInts(s.CodePointOffsets);
        Out("\r\n");

        Check("Substring(0,1)", s.SubstringByCodePoints(0, 1), "a");
        Check("Substring(0,2)", s.SubstringByCodePoints(0, 2), "ab");
        Check("Substring(0,3)", s.SubstringByCodePoints(0, 3), "abc");
        Check("Substring(1,1)", s.SubstringByCodePoints(1, 1), "b");
        Check("Substring(1,2)", s.SubstringByCodePoints(1, 2), "bc");
        Check("Substring(2,1)", s.SubstringByCodePoints(2, 1), "c");

        var nul = heap.AllocString("a\0b");
        Out("nul cp=" + nul.CodePointCount + " bytes=" + nul.ByteLength + " text=[" + nul.ToString() + "]\r\n");
        Hex(nul.Utf8Bytes);
        Out(" offsets=");
        HexInts(nul.CodePointOffsets);
        Out("\r\n");
        Check("NUL Substring(0,2)", nul.SubstringByCodePoints(0, 2), "a\0b");
        Check("NUL Substring(1,1)", nul.SubstringByCodePoints(1, 1), "\0");

        heap.Dispose();
        provider.Dispose();
    }

    private static void TestGcArray()
        {
            Out("--- HeapArray + GC/collection ---\r\n");
            var provider = new OsbMemoryProvider((IntPtr)HeapBase, HeapSize);
            var heap = new EngineHeap(provider);
            var arr = heap.AllocArray(4);
            arr.Items[0] = Value.String(heap.AllocString("a"));
            arr.Items[1] = Value.Number(9);
            arr.Items[2] = Value.String(heap.AllocString("c"));
            Out("before gc0=[" + arr.Items[0].AsString + "] 1num=" + arr.Items[1].AsNumber + " 2=[" + arr.Items[2].AsString + "]\r\n");
            heap.Collect();
            Out("after gc0=[" + arr.Items[0].AsString + "] 1num=" + arr.Items[1].AsNumber + " 2=[" + arr.Items[2].AsString + "]\r\n");
            for (int i = 0; i < 2000; i++) heap.AllocString("garbage" + i);
            heap.Collect();
            Out("after pressure0=[" + arr.Items[0].AsString + "] 1num=" + arr.Items[1].AsNumber + " 2=[" + arr.Items[2].AsString + "]\r\n");
            arr.Items[0] = Value.String(heap.AllocString("x"));
            heap.Collect();
            Out("after assign0=[" + arr.Items[0].AsString + "] 2=[" + arr.Items[2].AsString + "]\r\n");
            Check("HeapArray + GC", arr.Items[0].AsString.ToString() == "x" && arr.Items[1].AsNumber == 9 && arr.Items[2].AsString.ToString() == "c", "x, 9, c");
            heap.Dispose();
            provider.Dispose();
        }

        private static void TestHeapArray()
    {
        Out("--- HeapArray Value[] element copy ---\r\n");
        var provider = new OsbMemoryProvider((IntPtr)HeapBase, HeapSize);
        var heap = new EngineHeap(provider);

        var arr = heap.AllocArray(4);
        arr.Items[0] = Value.String(heap.AllocString("a"));
        arr.Items[1] = Value.Number(9);
        arr.Items[2] = Value.NullValue;
        arr.Items[3] = Value.String(heap.AllocString("d"));

        Out("before 0 kind=" + arr.Items[0].Kind + " text=[" + arr.Items[0].AsString + "]\r\n");
        Out("before 1 kind=" + arr.Items[1].Kind + " num=" + arr.Items[1].AsNumber + "\r\n");
        Out("before 2 kind=" + arr.Items[2].Kind + "\r\n");
        Out("before 3 kind=" + arr.Items[3].Kind + " text=[" + arr.Items[3].AsString + "]\r\n");

        arr.Items[0] = Value.String(heap.AllocString("x"));
        var v0 = arr.Items[0];
        Out("after0 kind=" + v0.Kind + " text=[" + v0.AsString + "]\r\n");
        Check("HeapArray assign/read string", v0.Kind == ValueKind.String && v0.AsString.ToString() == "x", "x");

        arr.Items[1] = Value.Number(42);
        var v1 = arr.Items[1];
        Out("after1 kind=" + v1.Kind + " num=" + v1.AsNumber + "\r\n");
        Check("HeapArray assign/read number", v1.Kind == ValueKind.Number && v1.AsNumber == 42, "42");

        Value[] copy = arr.Items;
        var c0 = copy[0];
        Out("copy0 kind=" + c0.Kind + " text=[" + c0.AsString + "]\r\n");
        Check("HeapArray Items[] copy string", c0.Kind == ValueKind.String && c0.AsString.ToString() == "x", "x");

        var valueArray = new Osb.Engine.Core.Collections.ValueArray(2);
        valueArray.Add(Value.String(heap.AllocString("p")));
        valueArray[0] = Value.String(heap.AllocString("q"));
        var va0 = valueArray[0];
        Out("ValueArray after kind=" + va0.Kind + " text=[" + va0.AsString + "]\r\n");
        Check("ValueArray assign/read string", va0.Kind == ValueKind.String && va0.AsString.ToString() == "q", "q");

        heap.Dispose();
        provider.Dispose();
    }

    private static void RunArrayScript()
    {
        Out("=== Array literal/assignment via Parser+Interpreter ===\r\n");
        var provider = new OsbMemoryProvider((IntPtr)HeapBase, HeapSize);
        var heap = new EngineHeap(provider);
        var host = new ProbeHost();
        var interp = new Interpreter(heap, host, new NullMathProvider(), new NullTimeProvider(), new NullRandomProvider(), new FreestandingUtf8Provider());

        var source = "FUNCTION MAIN()\r\n{\r\n  A = [1, 2];\r\n  PRINT A[0];\r\n  PRINT A[1];\r\n  A[0] = 9;\r\n  PRINT A[0];\r\n  PRINT A[1];\r\n  Lines = [\"a\", \"b\"];\r\n  PRINT Lines[0];\r\n  PRINT Lines[1];\r\n  Lines[0] = \"x\";\r\n  PRINT Lines[0];\r\n  PRINT Lines[1];\r\n}\r\n";
        var lexer = new CoreLang.Lexer(source);
        var tokens = lexer.Tokenize();
        var parser = new CoreLang.Parser(tokens);
        var program = parser.Parse();
        interp.Execute(program);

        var a = interp._globals["A"];
        if (a.Kind == ValueKind.Array)
        {
            var arr = a.AsArray;
            Out("A len=" + arr.Length + " 0=" + arr.Items[0].Kind + "/" + arr.Items[0].ToString() +
                " 1=" + arr.Items[1].Kind + "/" + arr.Items[1].ToString() + "\r\n");
        }
        else
        {
            Out("A kind=" + a.Kind + " text=[" + a.ToString() + "]\r\n");
        }
        var lines = interp._globals["Lines"];
        if (lines.Kind == ValueKind.Array)
        {
            var arr = lines.AsArray;
            Out("Lines len=" + arr.Length + " 0=" + arr.Items[0].Kind + "/" + arr.Items[0].ToString() +
                " 1=" + arr.Items[1].Kind + "/" + arr.Items[1].ToString() + "\r\n");
        }
        else
        {
            Out("Lines kind=" + lines.Kind + " text=[" + lines.ToString() + "]\r\n");
        }

        heap.Dispose();
        provider.Dispose();
    }

    private sealed class ProbeHost : Osb.Engine.Core.Host.IHostApi
    {
        public void Write(string text) { if (text != null) Syscall.PrintString(text); }
        public string? ReadLine() => null;
        public void Clear() { }
        public void Exit(int code = 0) => Syscall.Exit(code);
        public string? GetCwd() => null;

        public void ConsoleEnter() { }
        public void ConsoleAlternate(bool on) { }
        public void ConsoleHideCursor() { }
        public void ConsoleShowCursor() { }
        public void ConsoleExit() { }
        public void ConsoleGetKey(out int keyCode, out char character, out bool ctrl)
        {
            keyCode = 0; character = '\0'; ctrl = false;
        }
        public void ConsoleSize(out int width, out int height) { width = 80; height = 25; }
        public void ConsoleBeginFrame() { }
        public void ConsoleEndFrame() { }
        public void ConsoleWrite(int row, int col, string text) { }
        public void ConsoleSetCursor(int row, int col) { }
        public void ConsoleShow(string text) { }
        public string ConsoleInput() => null;

        public bool FileExists(string path) => false;
        public string[] FileReadLines(string path) => [];
        public void FileWriteLines(string path, string[] lines) { }
    }

    private sealed class NullMathProvider : Osb.Engine.Core.Providers.IMathProvider
    {
        public double PI => 0.0;
        public double E => 0.0;

        public double Abs(double value) => Math.Abs(value);
        public double Min(double a, double b) => a < b ? a : b;
        public double Max(double a, double b) => a > b ? a : b;
        public double Pow(double a, double b) => Math.Pow(a, b);
        public double Sqrt(double value) => Math.Sqrt(value);
        public double Floor(double value) => Math.Floor(value);
        public double Ceil(double value) => Math.Ceiling(value);
        public double Round(double value) => Math.Round(value);
        public double Trunc(double value) => Math.Truncate(value);
        public double Sin(double value) => Math.Sin(value);
        public double Cos(double value) => Math.Cos(value);
        public double Tan(double value) => Math.Tan(value);
        public double Asin(double value) => Math.Asin(value);
        public double Acos(double value) => Math.Acos(value);
        public double Atan(double value) => Math.Atan(value);
        public double Log(double value) => Math.Log(value);
        public double Log10(double value) => Math.Log10(value);
        public double Exp(double value) => Math.Exp(value);
        public double Sign(double value) => Math.Sign(value);
        public double Clamp(double x, double min, double max) => Math.Clamp(x, min, max);
        public int Random(int min, int max) => min;
        public double RandomDouble() => 0.0;
    }

    private sealed class NullTimeProvider : Osb.Engine.Core.Providers.ITimeProvider
    {
        public System.DateTime UtcNow => default;
        public ulong Ticks => 0;
        public System.DateTime? CreateDate(int year, int month, int day) => null;
        public System.DateTime? CreateTime(int hour, int minute, int second, int millisecond = 0) => null;
        public (int Year, int Month, int Day, int DayOfWeek)? DaysToDate(long daysSinceEpoch) => null;
        public (int Hour, int Minute, int Second)? MillisToTime(long millisSinceMidnight) => null;
        public long UnixTimeMilliseconds() => 0;
        public long UnixTimeSeconds() => 0;
        public string DateTimeString() => "0000-00-00 00:00:00";
    }

    private sealed class NullRandomProvider : Osb.Engine.Core.Providers.IRandomProvider
    {
        public int Next(int maxValue) => 0;
        public int Next(int minValue, int maxValue) => minValue;
        public double NextDouble() => 0.0;
    }

    private static void Check(string name, HeapString actual, string expected)
    {
        bool ok = actual.CodePointCount == expected.Length && actual.ToString() == expected;
        if (ok) _passed++; else _failed++;
        Out((ok ? "  PASS: " : "  FAIL: ") + name + " cp=" + actual.CodePointCount + " bytes=" + actual.ByteLength + " text=[" + actual.ToString() + "]\r\n");
    }

    private static void Check(string name, bool ok, string expected)
    {
        if (ok) _passed++; else _failed++;
        Out((ok ? "  PASS: " : "  FAIL: ") + name + " expected=[" + expected + "]\r\n");
    }

    private static void Hex(byte[] bytes)
    {
        Out("[");
        for (int i = 0; i < bytes.Length; i++)
        {
            if (i > 0) Out(" ");
            Out(HexByte(bytes[i]));
        }
        Out("]");
    }

    private static string HexByte(byte b)
    {
        const string digits = "0123456789abcdef";
        return "" + digits[(b >> 4) & 0xF] + digits[b & 0xF];
    }

    private static void HexInts(int[] values)
    {
        Out("[");
        for (int i = 0; i < values.Length; i++)
        {
            if (i > 0) Out(" ");
            PrintNumber(values[i]);
        }
        Out("]");
    }

    private static void Out(string s) => Syscall.PrintString(s);

    private static void PrintNumber(int n)
    {
        if (n == 0) { Syscall.PutChar('0'); return; }
        var buf = stackalloc char[16];
        int i = 0;
        while (n > 0) { buf[i++] = (char)('0' + n % 10); n /= 10; }
        for (int j = i - 1; j >= 0; j--) Syscall.PutChar(buf[j]);
    }
}