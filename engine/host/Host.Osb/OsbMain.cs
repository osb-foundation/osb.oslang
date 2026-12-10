using OsbKT;
using Osb.Engine.Core.Values;

/// <summary>
/// Freestanding OSB Ring3 host API (osbkt syscalls); no BCL, MiniCoreLib String.
/// </summary>
internal sealed unsafe partial class OsbHostApi : Osb.Engine.Core.Host.IHostApi
{
    private const int InputBufferSize = 256;

    public void Write(string text)
    {
        if (text == null) return;
        // MiniCoreLib String is UTF-16; narrow to bytes for syscall
        int len = text.Length;
        var buffer = stackalloc byte[512];
        int n = len > 511 ? 511 : len;
        for (int i = 0; i < n; i++)
        {
            buffer[i] = (byte)text[i];
        }
        Syscall.Write(buffer, n);
    }

    public string? ReadLine()
    {
        var buffer = stackalloc char[InputBufferSize];
        // Use GetChar (cooked input, AH=6Eh) for line reading
        int len = 0;
        while (len < InputBufferSize - 1)
        {
            char c = (char)Syscall.GetChar();
            if (c == '\r' || c == '\n')
            {
                Syscall.PutChar('\r');
                Syscall.PutChar('\n');
                break;
            }
            else if (c == '\b' || c == 0x7F) // Backspace/DEL
            {
                if (len > 0)
                {
                    len--;
                    Syscall.PutChar('\b');
                    Syscall.PutChar(' ');
                    Syscall.PutChar('\b');
                }
            }
            else if (c >= ' ' && c <= '~') // Printable ASCII
            {
                buffer[len++] = c;
                Syscall.PutChar(c);
            }
        }
        if (len == 0) return null;
        return new string(buffer, len);
    }

    public void Clear()
    {
        // ANSI escape sequence for clear screen: ESC[2J ESC[H
        var esc = stackalloc byte[7] { 0x1B, 0x5B, 0x32, 0x4A, 0x1B, 0x5B, 0x48 };
        Syscall.Write(esc, 7);
    }

    public void Exit(int code = 0)
    {
        Syscall.Exit(code);
    }
}

/// <summary>
/// Freestanding math provider with no BCL dependencies.
/// Uses MiniCoreLib Math for all operations.
/// </summary>
internal sealed unsafe class FreestandingMathProvider : Osb.Engine.Core.Providers.IMathProvider
{
    public double PI => Math.PI;
    public double E => Math.E;

    public double Sqrt(double x) => Math.Sqrt(x);
    public double Abs(double x) => Math.Abs(x);
    public double Pow(double x, double y) => Math.Pow(x, y);
    public double Floor(double x) => Math.Floor(x);
    public double Ceil(double x) => Math.Ceiling(x);
    public double Round(double x) => Math.Round(x);
    public double Trunc(double x) => Math.Truncate(x);
    public double Sin(double x) => Math.Sin(x);
    public double Cos(double x) => Math.Cos(x);
    public double Tan(double x) => Math.Tan(x);
    public double Asin(double x) => Math.Asin(x);
    public double Acos(double x) => Math.Acos(x);
    public double Atan(double x) => Math.Atan(x);
    public double Log(double x) => Math.Log(x);
    public double Log10(double x) => Math.Log10(x);
    public double Exp(double x) => Math.Exp(x);
    public double Sign(double x) => Math.Sign(x);
    public double Min(double x, double y) => Math.Min(x, y);
    public double Max(double x, double y) => Math.Max(x, y);
    public double Clamp(double x, double min, double max) => Math.Clamp(x, min, max);
}

/// <summary>
/// Freestanding time provider with no BCL dependencies.
/// Uses osbkt DATETIME syscall (AH=72h) when available.
/// </summary>
internal sealed unsafe class FreestandingTimeProvider : Osb.Engine.Core.Providers.ITimeProvider
{
    public DateTime UtcNow
    {
        get
        {
            Syscall.DateTime(out int y, out int mo, out int d, out int h, out int mi, out int s);
            return new DateTime(y, mo, d);
        }
    }

    public ulong Ticks => 0; // Not implemented in freestanding

    public void Sleep(ulong ticks)
    {
        Syscall.Sleep(ticks);
    }

    public DateTime? CreateDate(int year, int month, int day)
    {
        if (year < 1 || year > 9999 || month < 1 || month > 12 || day < 1 || day > 31) return null;
        return new DateTime(year, month, day);
    }

    public DateTime? CreateTime(int hour, int minute, int second, int millisecond = 0)
    {
        // MiniCoreLib DateTime only supports date components
        if (hour < 0 || hour > 23 || minute < 0 || minute > 59 || second < 0 || second > 59 || millisecond < 0 || millisecond > 999) return null;
        // Return date-only (today's date)
        Syscall.DateTime(out int y, out int mo, out int d, out _, out _, out _);
        return new DateTime(y, mo, d);
    }

    public (int Year, int Month, int Day, int DayOfWeek)? DaysToDate(long daysSinceEpoch)
    {
        // Simplified: not implemented in freestanding
        return null;
    }

    public (int Hour, int Minute, int Second)? MillisToTime(long millisSinceMidnight)
    {
        if (millisSinceMidnight < 0 || millisSinceMidnight >= 24 * 60 * 60 * 1000) return null;
        int hour = (int)(millisSinceMidnight / (60 * 60 * 1000));
        int minute = (int)((millisSinceMidnight % (60 * 60 * 1000)) / (60 * 1000));
        int second = (int)((millisSinceMidnight % (60 * 1000)) / 1000);
        return (hour, minute, second);
    }
}

/// <summary>
/// Freestanding random provider with no BCL dependencies.
/// Uses a simple LCG (Linear Congruential Generator).
/// </summary>
internal sealed unsafe class FreestandingRandomProvider : Osb.Engine.Core.Providers.IRandomProvider
{
    private ulong _seed = 1;

    public FreestandingRandomProvider()
    {
        // Try to seed from Ticks syscall
        _seed = Syscall.Ticks() & 0xFFFFFFFF;
        if (_seed == 0) _seed = 1;
    }

    public int Next() => (int)(NextUlong() >> 32);

    public int Next(int maxValue)
    {
        if (maxValue <= 0) return 0;
        return (int)(NextUlong() % (ulong)maxValue);
    }

    public int Next(int minValue, int maxValue)
    {
        if (minValue >= maxValue) return minValue;
        int range = maxValue - minValue;
        return minValue + Next(range);
    }

    public double NextDouble() => (double)(NextUlong() >> 11) * (1.0 / (1UL << 53));

    private ulong NextUlong()
    {
        // xorshift64*
        _seed ^= _seed >> 12;
        _seed ^= _seed << 25;
        _seed ^= _seed >> 27;
        return _seed * 0x2545F4914F6CDD1D;
    }
}

/// <summary>
/// Freestanding UTF-8 provider alias for the existing implementation.
/// </summary>
internal sealed unsafe class FreestandingUtf8ProviderAlias : Osb.Engine.Core.Providers.IUtf8Provider
{
    private readonly Osb.Engine.Core.Providers.FreestandingUtf8Provider _inner = new();

    public byte[] GetBytes(string s) => _inner.GetBytes(s);
    public string GetString(byte[] bytes) => _inner.GetString(bytes);
    public string GetString(ReadOnlySpan<byte> bytes) => _inner.GetString(bytes);
    public bool IsValidUtf8(ReadOnlySpan<byte> bytes) => _inner.IsValidUtf8(bytes);
}

/// <summary>
/// Freestanding OSLANG.EXE entry: read args, load source, execute via Engine.Core.
/// </summary>
internal static unsafe class OsbMain
{
    // Ring 3 heap = the kernel-designated process heap [UserTlsEnd, UserTlsHeapEnd)
    // (Scheduler.InitTaskTls); the former M2 region overlapped the TLS area (M3).
    private const ulong HeapBase = 0x2180000UL; // UserTlsEnd (matches Layout.cs and InitTaskTls)
    private const ulong HeapLimit = 0x21FFFF0;
    private const int HeapSize = (int)(HeapLimit - HeapBase);

        public static void Main()
        {
#if TEMP_TRACE
            Syscall.PrintString("[KISS] MAIN START\r\n");
#endif
            // Initialize TLS heap pointers for NativeAOT allocation helpers
            OsbNative.osb_tls_set_alloc(HeapBase);
            OsbNative.osb_tls_set_limit(HeapLimit);

        // Establish NativeAOT GC-static base pointers. ILC emits
        // __GCSTATICS_<Type> placeholders that the normal runtime patches
        // to point at zeroed GC-static storage; the freestanding path never
        // runs that runtime, so we establish them here before any reference
        // type static field (e.g. Keywords._map) is accessed.
        OsbNative.osb_gcstatics_init();
#if TEMP_TRACE
        Syscall.PrintString("[KISS] gcstatics done\r\n");
#endif

        // Get command-line arguments
        var argsBuffer = stackalloc byte[260];
        int argsLen = Syscall.GetArgs(argsBuffer, 260);
#if TEMP_TRACE
        Syscall.PrintString("[KISS] args done\r\n");
#endif
        string scriptPath;
        string argsStr = string.Empty;
        if (argsLen <= 0)
        {
            // No arguments: locate a unique main.osl in the current working
            // directory (case-insensitive). Preserve existing behavior when
            // none exists; report ambiguity when multiple candidates exist.
            var cwd = stackalloc byte[256];
            int cl = Syscall.GetCwd(cwd, 256);
#if TEMP_TRACE
            Syscall.PrintString("[KISS] GetCwd done\r\n");
#endif
            if (cl < 0) cl = 0;

            // Resolve CWD to get the directory inode.
            uint dirIno;
            ushort dm, du;
            ulong ds;
            if (!Syscall.ResolvePath(cwd, cl, out dirIno, out dm, out du, out ds))
            {
#if TEMP_TRACE
                Syscall.PrintString("[KISS] ResolvePath FAILED\r\n");
#endif
                PrintUsage();
                Syscall.Exit(1);
            }
#if TEMP_TRACE
            Syscall.PrintString("[KISS] ResolvePath OK\r\n");
#endif

            // Scan directory for entries matching "main.osl" (case-insensitive,
            // 8 bytes). Ext4.FindInDir compares case-insensitively but returns
            // only the first match; we scan to detect ambiguity.
            var mainName = stackalloc byte[8];
            mainName[0] = (byte)'m'; mainName[1] = (byte)'a'; mainName[2] = (byte)'i';
            mainName[3] = (byte)'n'; mainName[4] = (byte)'.'; mainName[5] = (byte)'o';
            mainName[6] = (byte)'s'; mainName[7] = (byte)'l';

            int matchCount = 0;
            var matchName = stackalloc byte[240];
            int matchNameLen = 0;

#if TEMP_TRACE
            Syscall.PrintString("[KISS] scan start\r\n");
#endif
            for (int idx = 0; ; idx++)
            {
                var entry = stackalloc byte[240];
#if TEMP_TRACE
                Syscall.PrintString("[KISS] dirnext call\r\n");
#endif
                if (!Syscall.DirNext(dirIno, idx, entry, 240)) break;
#if TEMP_TRACE
                Syscall.PrintString("[KISS] dirnext true\r\n");
#endif
                uint entryIno = *(uint*)entry;
#if TEMP_TRACE
                Syscall.PrintString("[KISS] entryIno read\r\n");
#endif
                if (entryIno == 0) continue;
                byte entryNameLen = entry[5];
                if (entryNameLen != 8) continue;
                bool same = true;
                for (int k = 0; k < 8; k++)
                {
                    byte ca = entry[6 + k];
                    byte cb = mainName[k];
                    if (ca >= 0x41 && ca <= 0x5A) ca += 0x20;
                    if (cb >= 0x41 && cb <= 0x5A) cb += 0x20;
                    if (ca != cb) { same = false; break; }
                }
                if (!same) continue;
                matchCount++;
                if (matchCount == 1)
                {
                    matchNameLen = entryNameLen;
                    for (int k = 0; k < entryNameLen; k++) matchName[k] = entry[6 + k];
                }
                if (matchCount > 1) break;
            }

            if (matchCount == 0)
            {
                PrintUsage();
                Syscall.Exit(1);
            }

            if (matchCount > 1)
            {
                Syscall.PrintString("Ambiguous: multiple main.osl candidates in CWD\r\n");
                Syscall.Exit(1);
            }

            // Build path with the actual matched filename (preserves case).
            var mainPath = stackalloc byte[260];
            int n = 0;
            for (int k = 0; k < cl && n < 250; k++) mainPath[n++] = cwd[k];
            if (n > 0 && mainPath[n - 1] != (byte)'\\' && mainPath[n - 1] != (byte)':')
                mainPath[n++] = (byte)'\\';
            for (int k = 0; k < matchNameLen && n < 250; k++) mainPath[n++] = matchName[k];

            scriptPath = BytesToString(mainPath, n);
        }
        else
        {
            // Parse arguments: first token is the script source path; anything after
            // the first space is passed to the script as application arguments.
            argsStr = BytesToString(argsBuffer, argsLen);
#if TEMP_TRACE
            Syscall.PrintString("[KISS] argsStr done\r\n");
#endif
            scriptPath = ParseScriptPath(argsStr);
#if TEMP_TRACE
            Syscall.PrintString("[KISS] scriptPath done\r\n");
#endif

            if (scriptPath == null || scriptPath.Length == 0)
            {
                PrintUsage();
                Syscall.Exit(1);
            }
        }

        // Read source file
#if DIAGNOSTICS
        Syscall.PrintString("[KISS] OsbMain: loading source '");
        Syscall.PrintString(scriptPath);
        Syscall.PrintString("'\r\n");
#endif
        string source = ReadSourceFile(scriptPath);
#if TEMP_TRACE
        Syscall.PrintString("[KISS] source read done\r\n");
#endif
        if (source == null)
        {
            Syscall.PrintString("Error: Cannot read source file '");
            Syscall.PrintString(scriptPath);
            Syscall.PrintString("'\r\n");
            Syscall.Exit(1);
        }
#if DIAGNOSTICS
        Syscall.PrintString("[KISS] OsbMain: source loaded, length=");
        Syscall.PrintString(source.Length.ToString());
        Syscall.PrintString("\r\n");
#endif

        // Set up Engine.Core
        var provider = new Osb.Engine.Core.Providers.OsbMemoryProvider((IntPtr)HeapBase, HeapSize);
        var heap = new Osb.Engine.Core.Heap.EngineHeap(provider);
        var host = new OsbHostApi();
        var math = new FreestandingMathProvider();
        var time = new FreestandingTimeProvider();
        var random = new FreestandingRandomProvider();
        var utf8 = new FreestandingUtf8ProviderAlias();

        try
        {
#if TEMP_TRACE
            ulong allocBeforeLexer = OsbNative.osb_tls_get_alloc();
            Syscall.PrintString("[KISS] before lexer alloc=");
            Syscall.PrintString(allocBeforeLexer.ToString());
            Syscall.PrintString("\r\n");
#endif
var lexer = new Osb.Engine.Core.Lang.Lexer(source, utf8);
#if TEMP_TRACE
            ulong allocAfterLexerConstruct = OsbNative.osb_tls_get_alloc();
            Syscall.PrintString("[KISS] after lexer construct alloc=");
            Syscall.PrintString(allocAfterLexerConstruct.ToString());
            Syscall.PrintString("\r\n");
#endif
            var tokens = lexer.Tokenize();
#if TEMP_TRACE
            ulong allocAfterLexer = OsbNative.osb_tls_get_alloc();
            Syscall.PrintString("[KISS] after lexer tokenize alloc=");
            Syscall.PrintString(allocAfterLexer.ToString());
            Syscall.PrintString("\r\n");
#endif
#if TEMP_TRACE
            ulong allocBeforeParser = OsbNative.osb_tls_get_alloc();
            Syscall.PrintString("[KISS] before parser alloc=");
            Syscall.PrintString(allocBeforeParser.ToString());
            Syscall.PrintString("\r\n");
#endif
            var parser = new Osb.Engine.Core.Lang.Parser(tokens);
#if TEMP_TRACE
            ulong allocAfterParserConstruct = OsbNative.osb_tls_get_alloc();
            Syscall.PrintString("[KISS] after parser construct alloc=");
            Syscall.PrintString(allocAfterParserConstruct.ToString());
            Syscall.PrintString("\r\n");
#endif
            var program = parser.Parse();
#if TEMP_TRACE
            Syscall.PrintString("[KISS] after parser\r\n");
#endif
            var interpreter = new Osb.Engine.Core.Eval.Interpreter(heap, host, math, time, random, utf8);
#if TEMP_TRACE
            Syscall.PrintString("[KISS] interpreter created\r\n");
#endif
#if DIAGNOSTICS
        Syscall.PrintString("[KISS] OsbMain: interpreter created\r\n");
#endif

        // Expose ARGS (everything after the script path on the command line) as a
        // global string array so OSLANG scripts can access command-line arguments.
        int argPos = scriptPath.Length;
        while (argPos < argsStr.Length && argsStr[argPos] == ' ') argPos++;
        int argCount = 0;
        for (int p = argPos; p < argsStr.Length; p++)
            if (argsStr[p] != ' ') { argCount++; while (p < argsStr.Length && argsStr[p] != ' ') p++; }
        var argsArr = heap.AllocArray(argCount);
#if TEMP_TRACE
        Syscall.PrintString("[KISS] args allocated\r\n");
#endif
        int ai = 0;
        for (int p = argPos; p < argsStr.Length && ai < argCount; p++)
        {
            if (argsStr[p] == ' ') continue;
            int start = p;
            while (p < argsStr.Length && argsStr[p] != ' ') p++;
            int len = p - start;
            var chars = stackalloc char[len];
            for (int k = 0; k < len; k++) chars[k] = argsStr[start + k];
            ValueArrayStore.Set(
                argsArr.Items,
                ai++,
                ValueKind.String,
                0,
                heap.AllocString(new string(chars, len)));
        }
        interpreter.SetGlobal("ARGS", Osb.Engine.Core.Values.Value.Array(argsArr));
#if TEMP_TRACE
        Syscall.PrintString("[KISS] ARGS set\r\n");
#endif
#if DIAGNOSTICS
        Syscall.PrintString("[KISS] OsbMain: ARGS set, count=");
        Syscall.PrintString(argCount.ToString());
        Syscall.PrintString("\r\n");
#endif

        interpreter.Execute(program);
#if TEMP_TRACE
        Syscall.PrintString("[KISS] EXECUTE DONE flow=");
        Syscall.PrintString(interpreter.CurrentFlow.ToString());
        Syscall.PrintString("\r\n");
#endif
#if DIAGNOSTICS
        Syscall.PrintString("[KISS] OsbMain: interpreter.Execute returned, flow=");
        Syscall.PrintString(interpreter.CurrentFlow.ToString());
        Syscall.PrintString("\r\n");
#endif
            if (interpreter.CurrentFlow == Osb.Engine.Core.Eval.ControlFlow.OOM)
            {
                Syscall.PrintString("OSLANG OOM: allocation failure; current operation aborted\r\n");
                Syscall.Exit(3);
            }
            if (interpreter.CurrentFlow == Osb.Engine.Core.Eval.ControlFlow.Exception)
            {
                Syscall.PrintString("Runtime error: ");
                Syscall.PrintString(interpreter.CurrentExceptionMessage ?? "unknown");
                Syscall.PrintString("\r\n");
                Syscall.Exit(1);
            }
        }
        catch (Exception ex)
        {
            Syscall.PrintString("Runtime error: ");
            Syscall.PrintString(ex.GetType().Name);
            Syscall.PrintString(": ");
            Syscall.PrintString(ex.Message ?? "unknown");
            Syscall.PrintString("\r\n");
            Syscall.Exit(1);
        }
        finally
        {
            heap.Dispose();
            provider.Dispose();
        }

        Syscall.Exit(0);
    }

    private static void PrintUsage()
    {
        Syscall.PrintString("OSLANG - OSB Scripting Language\r\n");
        Syscall.PrintString("Usage: OSLANG <script.osl>\r\n");
    }

    private static string ParseScriptPath(string args)
    {
        // The kernel passes "<sourcePath> <appArgs>" (see osb.shell External.Run):
        // the first token is the script source path, the remainder is the app's ARGS.
        int i = 0;
        while (i < args.Length && args[i] == ' ') i++;
        int start = i;
        while (i < args.Length && args[i] != ' ' && args[i] != '\r' && args[i] != '\n') i++;
        if (start >= i) return null;

        // Build the script-path string directly from the argument bytes. Using
        // args.Substring(start, i - start) routes through System.String.Substring,
        // which in this freestanding MiniCoreLib goes through FastAllocateString ->
        // RhNewString (the O8.14 RuntimeExport) and returns an empty string, while
        // BytesToString -> new string(char*, int) works correctly.
        var buf = stackalloc byte[260];
        int n = i - start;
        for (int k = 0; k < n; k++) buf[k] = (byte)args[start + k];
        return BytesToString(buf, n);
    }

    private static string ReadSourceFile(string path)
    {
#if TEMP_TRACE
        Syscall.PrintString("[KISS] ReadSourceFile enter\r\n");
#endif

        // Determine file size first so we allocate exactly what is needed,
        // not a fixed 64KB buffer that wastes ~118KB for typical KISS sources.
        if (!Syscall.ResolvePath(path, out uint _ino, out ushort _mode, out ushort _uid, out ulong fileSize))
        {
#if TEMP_TRACE
            Syscall.PrintString("[KISS] ResolvePath FAILED\r\n");
#endif
            return null;
        }

        if (fileSize == 0) return string.Empty;

        // Hard cap: refuse absurdly large sources rather than OOM silently.
        const ulong MaxSourceSize = 65536;
        if (fileSize > MaxSourceSize)
        {
#if TEMP_TRACE
            Syscall.PrintString("[KISS] Source too large\r\n");
#endif
            return null;
        }

        int handle = Syscall.Open(path);
#if TEMP_TRACE
        Syscall.PrintString("[KISS] Open done\r\n");
#endif
        if (handle < 0)
        {
            return null;
        }

        // Allocate exactly the source size (no padding, no overallocation).
        var contentChars = new char[(int)fileSize];
        int contentLen = 0;
        const int ChunkSize = 4096;
        var buffer = stackalloc byte[ChunkSize];

        while (contentLen < contentChars.Length)
        {
            int bytesRead = Syscall.Read(handle, buffer, ChunkSize);
            if (bytesRead <= 0) break;

            int toCopy = bytesRead;
            if (contentLen + toCopy > contentChars.Length)
                toCopy = contentChars.Length - contentLen;

            // Narrow bytes to chars (ASCII/UTF-8)
            for (int i = 0; i < toCopy; i++)
            {
                contentChars[contentLen++] = (char)buffer[i];
            }
        }

        Syscall.Close(handle);

        if (contentLen == 0) return string.Empty;
        var chars = stackalloc char[contentLen];
        for (int i = 0; i < contentLen; i++) chars[i] = contentChars[i];
        var result = new string(chars, contentLen);
        return result;
    }

    private static string BytesToString(byte* buf, int len)
    {
        var chars = stackalloc char[len];
        for (int i = 0; i < len; i++)
        {
            chars[i] = (char)buf[i];
        }
        return new string(chars, len);
    }

    /// <summary>
    /// TLS and NativeAOT helper stubs for freestanding OSB Ring3.
    /// </summary>
    internal static class OsbNative
    {
        [System.Runtime.InteropServices.DllImport("osbnative")]
        public static extern ulong osb_tls_tp();

        [System.Runtime.InteropServices.DllImport("osbnative")]
        public static extern ulong osb_tls_get_alloc();

        [System.Runtime.InteropServices.DllImport("osbnative")]
        public static extern ulong osb_tls_get_limit();

        [System.Runtime.InteropServices.DllImport("osbnative")]
        public static extern void osb_tls_set_alloc(ulong v);

        [System.Runtime.InteropServices.DllImport("osbnative")]
        public static extern void osb_tls_set_limit(ulong v);

        [System.Runtime.InteropServices.DllImport("osbnative")]
        public static extern void osb_gcstatics_init();
    }
}
