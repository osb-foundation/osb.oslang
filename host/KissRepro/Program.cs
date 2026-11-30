using System;
using System.Runtime.InteropServices;
using Osb.Engine.Core.Eval;
using Osb.Engine.Core.Heap;
using Osb.Engine.Core.Host;
using Osb.Engine.Core.Lang;
using Osb.Engine.Core.Providers;
using Osb.Engine.Core.Values;

namespace KissRepro;

internal static class Program
{
    private static int _passed = 0;
    private static int _failed = 0;

    private static int Main(string[] args)
    {
        RunCase("Case A - Function only",
            """
            FUNCTION MAIN()
                PRINT "hi"
            END
            """, "hi\n");

        RunCase("Case B - Empty class + NEW",
            """
            CLASS TEST
            END

            FUNCTION MAIN()
                VAR T
                T = NEW TEST()
            END
            """, "");

        RunCase("Case C - Class with field + NEW",
            """
            CLASS TEST
                PRIVATE VAR X
            END

            FUNCTION MAIN()
                VAR T
                T = NEW TEST()
            END
            """, "");

        RunCase("Case D - Class with method + NEW",
            """
            CLASS TEST
                FUNCTION RUN()
                END
            END

            FUNCTION MAIN()
                VAR T
                T = NEW TEST()
            END
            """, "");

        RunCase("Case E - Class with field and method + NEW",
            """
            CLASS TEST
                PRIVATE VAR X

                FUNCTION RUN()
                END
            END

            FUNCTION MAIN()
                VAR T
                T = NEW TEST()
            END
            """, "");

        RunCase("Case F - Call method on instance",
            """
            CLASS TEST
                FUNCTION GETVAL()
                    RETURN 42
                END
            END

            FUNCTION MAIN()
                VAR T
                T = NEW TEST()
                PRINT T.GETVAL()
            END
            """, "42\n");

        RunCase("Case G - Multiple instances",
            """
            CLASS TEST
                PRIVATE VAR X

                FUNCTION SETX(V)
                    X = V
                END

                FUNCTION GETX()
                    RETURN X
                END
            END

            FUNCTION MAIN()
                VAR A
                VAR B
                A = NEW TEST()
                B = NEW TEST()
                A.SETX(10)
                B.SETX(20)
                PRINT A.GETX()
                PRINT B.GETX()
            END
            """, "10\n20\n");

        RunCase("Case H - COUNT(ARGS) condition with one argument",
            """
            FUNCTION MAIN()
                IF COUNT(ARGS) > 0 THEN
                    PRINT "NONEMPTY"
                ELSE
                    PRINT "EMPTY"
                END
            END
            """, "NONEMPTY\n", new[] { "one" });

        RunCase("Case I - COUNT(ARGS) condition with no arguments",
            """
            FUNCTION MAIN()
                IF COUNT(ARGS) > 0 THEN
                    PRINT "NONEMPTY"
                ELSE
                    PRINT "EMPTY"
                END
            END
            """, "EMPTY\n", Array.Empty<string>());

        RunCase("Case J - OSL.CONSOLE namespace service call",
            """
            USING OSL.CONSOLE

            FUNCTION MAIN()
                OSL.CONSOLE.ENTER()
                OSL.CONSOLE.ALTERNATE(TRUE)
                PRINT "CONSOLE_REACHED"
            END
            """, "CONSOLE_REACHED\n", verifyHost: host =>
                host.ConsoleEnterCount == 1 && host.ConsoleAlternateCount == 1 && host.LastAlternateState);

        RunCase("Case J2 - OSL.CONSOLE.WRITE argument dispatch",
            """
            FUNCTION MAIN()
                OSL.CONSOLE.WRITE(1, 1, "X")
                PRINT "WRITE_REACHED"
            END
            """, "WRITE_REACHED\n");

        RunCase("Case K - Root MATH namespace member",
            """
            FUNCTION MAIN()
                IF MATH.PI > 0 THEN
                    PRINT "ROOT_NAMESPACE_REACHED"
                END
            END
            """, "ROOT_NAMESPACE_REACHED\n");

        RunCase("Case L - Explicit, implicit, and case-insensitive Render method calls",
            """
            CLASS RENDERPROBE
                PRIVATE VAR Value
                FUNCTION RunImplicit()
                    Render()
                END
                FUNCTION A()
                END
                FUNCTION B()
                END
                FUNCTION C()
                END
                FUNCTION RENDER()
                    PRINT "RENDER_METHOD"
                END
            END

            FUNCTION MAIN()
                VAR Probe
                Probe = NEW RENDERPROBE()
                Probe.rEnDeR()
                Probe.RunImplicit()
            END
            """, "RENDER_METHOD\nRENDER_METHOD\n");

        RunCase("Case M - OSL.CONSOLE.SIZE field values",
            """
            USING OSL.CONSOLE

            FUNCTION MAIN()
                Size = OSL.CONSOLE.SIZE()
                PRINT Size.WIDTH
                PRINT Size.HEIGHT
            END
            """, "80\n25\n");

        RunCase("Case N - Class field assignment and readback",
            """
            CLASS FIELDPROBE
                PRIVATE VAR Height
                FUNCTION RUN()
                    Height = 25
                    PRINT Height
                END
            END

            FUNCTION MAIN()
                VAR Probe
                Probe = NEW FIELDPROBE()
                Probe.RUN()
            END
            """, "25\n");

        RunCase("Case O - MATH.MAX argument transport",
            """
            FUNCTION MAIN()
                Lines = [""]
                PRINT MATH.MAX(4, 2)
                PRINT MATH.MAX(4, COUNT(STR(COUNT(Lines))) + 1)
            END
            """, "4\n4\n");

        RunCase("Case P - String REPEAT argument transport",
            """
            FUNCTION MAIN()
                PRINT "x".REPEAT(3)
            END
            """, "xxx\n");

        RunCase("Case Q - Long String REPEAT",
            """
            FUNCTION MAIN()
                PRINT COUNT("x".REPEAT(76))
            END
            """, "76\n");

        ParseKissSource();

        Console.WriteLine();
        Console.WriteLine($"Results: {_passed} passed, {_failed} failed");
        return _failed > 0 ? 1 : 0;
    }

    private static void ParseKissSource()
    {
        try
        {
            var source = File.ReadAllText(Path.Combine("samples", "kiss", "main.osl"));
            var tokens = new Lexer(source).Tokenize();
            var program = new Parser(tokens).Parse();
            if (program.Classes.Count > 0 && program.Functions.Count > 0)
            {
                _passed++;
                Console.WriteLine("  PASS KISS source parses");
            }
            else
            {
                _failed++;
                Console.WriteLine("  FAIL KISS source parses - expected classes and functions");
            }
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"  FAIL KISS source parses - {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void RunCase(string name, string source, string expectedOutput, string[]? args = null,
        Func<StubHostApi, bool>? verifyHost = null)
    {
        try
        {
            var lexer = new Lexer(source);
            var tokens = lexer.Tokenize();
            var parser = new Parser(tokens);
            var program = parser.Parse();

            using var provider = new BumpMemoryProvider();
            var heap = new EngineHeap(provider);
            var host = new StubHostApi();
            var interpreter = new Interpreter(heap, host, new MathProvider(),
                new StubTimeProvider(), new StubRandomProvider(), new StubUtf8Provider());

            if (args != null)
            {
                var argArray = heap.AllocArray(args.Length);
                for (int i = 0; i < args.Length; i++)
                    argArray.Items[i] = Value.String(heap.AllocString(args[i]));
                interpreter.SetGlobal("ARGS", Value.Array(argArray));
            }
            interpreter.Execute(program);

            bool ok = interpreter.CurrentFlow == ControlFlow.Normal && host.Output == expectedOutput &&
                (verifyHost == null || verifyHost(host));
            if (ok)
            {
                _passed++;
                Console.WriteLine($"  PASS {name} (flow={interpreter.CurrentFlow})");
            }
            else
            {
                _failed++;
                Console.WriteLine($"  FAIL {name} - flow={interpreter.CurrentFlow} msg={interpreter.CurrentExceptionMessage} output={host.Output.Replace("\n", "\\n")}");
            }
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"  FAIL {name} - exception: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private sealed class BumpMemoryProvider : IMemoryProvider
    {
        private readonly byte[] _region = new byte[1024 * 1024];
        private int _bumpPtr;
        private readonly GCHandle _handle;

        public BumpMemoryProvider()
        {
            _handle = GCHandle.Alloc(_region, GCHandleType.Pinned);
        }

        public IntPtr BaseAddress => _handle.AddrOfPinnedObject();
        public int RegionSize => _region.Length;
        public byte[]? ManagedRegion => _region;

        public IntPtr Alloc(int sizeBytes, int alignment = 8)
        {
            if (sizeBytes <= 0) return IntPtr.Zero;
            int aligned = (_bumpPtr + alignment - 1) & ~(alignment - 1);
            int newPtr = aligned + sizeBytes;
            if (newPtr > _region.Length) return IntPtr.Zero;
            IntPtr result = BaseAddress + aligned;
            _bumpPtr = newPtr;
            return result;
        }

        public void Free(IntPtr ptr, int sizeBytes) { }
        public void Reset() { _bumpPtr = 0; }
        public void Collect() { }
        public void Dispose()
        {
            if (_handle.IsAllocated) _handle.Free();
        }
    }

    private sealed class StubHostApi : IHostApi
    {
        public int ConsoleEnterCount { get; private set; }
        public int ConsoleAlternateCount { get; private set; }
        public bool LastAlternateState { get; private set; }
        public string Output => _output.ToString();
        private readonly System.Text.StringBuilder _output = new();
        public void Write(string text) => _output.Append(text);
        public string? ReadLine() => null;
        public void Clear() { }
        public void Exit(int code = 0) { }
        public string? GetCwd() => null;
        public void ConsoleEnter() => ConsoleEnterCount++;
        public void ConsoleAlternate(bool on)
        {
            ConsoleAlternateCount++;
            LastAlternateState = on;
        }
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
        public string ConsoleInput() => string.Empty;
        public bool FileExists(string path) => false;
        public string[] FileReadLines(string path) => Array.Empty<string>();
        public void FileWriteLines(string path, string[] lines) { }
    }

    private sealed class MathProvider : IMathProvider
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

    private sealed class StubTimeProvider : ITimeProvider
    {
        public DateTime UtcNow => DateTime.UtcNow;
        public ulong Ticks => 0;
        public void Sleep(ulong ticks) { }
        public DateTime? CreateDate(int year, int month, int day) => null;
        public DateTime? CreateTime(int hour, int minute, int second, int millisecond = 0) => null;
        public (int Year, int Month, int Day, int DayOfWeek)? DaysToDate(long daysSinceEpoch) => null;
        public (int Hour, int Minute, int Second)? MillisToTime(long millisSinceMidnight) => null;
    }

    private sealed class StubRandomProvider : IRandomProvider
    {
        public int Next() => 0;
        public int Next(int maxValue) => 0;
        public int Next(int minValue, int maxValue) => minValue;
        public double NextDouble() => 0;
    }

    private sealed class StubUtf8Provider : IUtf8Provider
    {
        public byte[] GetBytes(string s) => System.Text.Encoding.UTF8.GetBytes(s);
        public string GetString(byte[] bytes) => System.Text.Encoding.UTF8.GetString(bytes);
        public string GetString(ReadOnlySpan<byte> bytes) => System.Text.Encoding.UTF8.GetString(bytes);
        public bool IsValidUtf8(ReadOnlySpan<byte> bytes) => true;
    }
}
