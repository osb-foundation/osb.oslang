using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Osb.Engine.Core.Collections;
using Osb.Engine.Core.Eval;
using Osb.Engine.Core.Heap;
using Osb.Engine.Core.Host;
using Osb.Engine.Core.Lang;
using Lang = Osb.Engine.Core.Lang;
using Osb.Engine.Core.Providers;
using Osb.Engine.Core.Values;

namespace CollectionTests;

/// <summary>
/// Regression coverage for freestanding-safe Value[] element storage.
///
/// The freestanding NativeAOT code generator has been observed to drop the
/// 24-byte Value tail (_kind) when the element store is performed by the
/// interpreter. These tests execute array literals and indexed assignments and
/// assert every element's kind, payload, and length after the write. They also
/// cover the adjacent ArrayPush/Pop/RemoveAt/InsertAt operations.
/// </summary>
internal static class InterpreterArrayStorageTests
{
    private static readonly SourceLocation Loc = SourceLocation.Unknown;

    internal static void RunAll()
    {
        Console.WriteLine("=== Interpreter Array Storage Tests (freestanding Value[] store) ===");
        NumericLiteralAllElements();
        StringLiteralAllElements();
        EmptyArray();
        SingleElementArray();
        MultipleElementsReadAll();
        NumericIndexedAssignment();
        StringIndexedAssignment();
        AssignmentPreservesOtherKind();
        AssignmentPreservesLength();
        PushPreservesAllElements();
        PopReturnsAndPreservesRemaining();
        RemoveAtOnlyIntendedElement();
        InsertAtCorrectPosition();
        MixedPushPreservesKinds();
        EmptyArrayPushPop();
        EmptyArrayPopReturnsNull();
        StringArrayOperations();
        NestedArrayReadPreservesKinds();
        ValueArrayToArrayPreservesComponents();
    }

    // ── helpers ──────────────────────────────────────────────────────

    private static Interpreter NewInterpreter()
    {
        using var provider = new BumpMemoryProvider();
        var heap = new EngineHeap(provider);
        return new Interpreter(heap, new StubHostApi(), new MathProvider(), new StubTimeProvider(),
            new StubRandomProvider(), new StubUtf8Provider());
    }

    private static (Interpreter interp, Value result) Run(params Stmt[] body)
    {
        var interp = NewInterpreter();
        var program = new Lang.Program(
            new[] { new Lang.FunctionDecl("MAIN", Array.Empty<Lang.ParameterDecl>(), new List<Stmt>(body), Loc) },
            Array.Empty<Lang.ClassDecl>(), Array.Empty<Lang.InterfaceDecl>(),
            Array.Empty<Lang.EnumDecl>(), Array.Empty<Lang.UsingDecl>(), Array.Empty<Lang.EventDecl>());
        var result = interp.Execute(program);
        return (interp, result);
    }

    private static Expr Num(double v) => new Lang.NumberLiteralExpr(v, Loc);
    private static Expr Str(string v) => new Lang.StringLiteralExpr(v, Loc);
    private static Expr Id(string name) => new Lang.IdentifierExpr(name, Loc);
    private static Expr Arr(params Expr[] elements) => new Lang.ArrayLiteralExpr(elements, Loc);
    private static Expr Index(Expr array, Expr index) => new Lang.IndexExpr(array, index, Loc);
    private static Expr Call(string name, params Expr[] args) => new Lang.CallExpr(name, args, Loc);
    private static Expr MethodCall(Expr obj, string method, params Expr[] args) =>
        new Lang.MethodCallExpr(obj, method, args, Loc);

    private static Stmt Var(string name) => new Lang.VarDeclStmt(name, null, Loc);
    private static Stmt Assign(string name, Expr value) =>
        new Lang.AssignStmt(new Lang.VariableTarget(name, Loc), value, Loc);
    private static Stmt ExprStmt(Expr expr) => new Lang.ExpressionStmt(expr, Loc);
    private static Stmt Ret(Expr? value) => new Lang.ReturnStmt(value, Loc);

    private static bool IsNumber(Value v, double expected) =>
        v.Kind == ValueKind.Number && v.AsNumber == expected;

    private static bool IsString(Value v, string expected) =>
        v.Kind == ValueKind.String && v.AsString.ToString() == expected;

    private static void CheckElements(string name, Value array, params (ValueKind Kind, object? Expected)[] expected)
    {
        var ok = array.Kind == ValueKind.Array && array.AsArray.Length == expected.Length;
        var detail = ok ? $"len={array.AsArray.Length}" : $"kind={array.Kind} len={(array.Kind == ValueKind.Array ? array.AsArray.Length : -1)}";
        if (ok)
        {
            for (int i = 0; i < expected.Length; i++)
            {
                var actual = array.AsArray.Items[i];
                bool matches = expected[i].Kind switch
                {
                    ValueKind.Number => IsNumber(actual, Convert.ToDouble(expected[i].Expected)),
                    ValueKind.String => IsString(actual, Convert.ToString(expected[i].Expected) ?? ""),
                    ValueKind.Null => actual.IsNull,
                    _ => false,
                };
                if (!matches)
                {
                    ok = false;
                    detail = $"elem[{i}] kind={actual.Kind} value={actual} expected={expected[i].Kind}/{expected[i].Expected}";
                    break;
                }
            }
        }
        Program.Check(name, ok, detail);
    }

    // ── primary array-storage tests ───────────────────────────────────

    private static void NumericLiteralAllElements()
    {
        var (_, result) = Run(
            Var("A"), Assign("A", Arr(Num(1), Num(2), Num(3))),
            Ret(Arr(Index(Id("A"), Num(0)), Index(Id("A"), Num(1)), Index(Id("A"), Num(2)))));
        CheckElements("ArrayStorage.NumericLiteral.AllElements", result,
            (ValueKind.Number, 1.0), (ValueKind.Number, 2.0), (ValueKind.Number, 3.0));
    }

    private static void StringLiteralAllElements()
    {
        var (_, result) = Run(
            Var("S"), Assign("S", Arr(Str("a"), Str("b"), Str("c"))),
            Ret(Arr(Index(Id("S"), Num(0)), Index(Id("S"), Num(1)), Index(Id("S"), Num(2)))));
        CheckElements("ArrayStorage.StringLiteral.AllElements", result,
            (ValueKind.String, "a"), (ValueKind.String, "b"), (ValueKind.String, "c"));
    }

    private static void EmptyArray()
    {
        var (_, result) = Run(Var("E"), Assign("E", Arr()), Ret(Id("E")));
        Program.Check("ArrayStorage.EmptyArray.Length", result.Kind == ValueKind.Array && result.AsArray.Length == 0,
            $"kind={result.Kind} len={result.AsArray.Length}");
        var (_, count) = Run(Var("E"), Assign("E", Arr()), Ret(Call("COUNT", Id("E"))));
        Program.Check("ArrayStorage.EmptyArray.Count", IsNumber(count, 0), $"value={count}");
    }

    private static void SingleElementArray()
    {
        var (_, result) = Run(Var("A"), Assign("A", Arr(Num(42))), Ret(Index(Id("A"), Num(0))));
        Program.Check("ArrayStorage.SingleElement.Value", IsNumber(result, 42), $"value={result} kind={result.Kind}");
    }

    private static void MultipleElementsReadAll()
    {
        var (_, result) = Run(
            Var("A"), Assign("A", Arr(Num(10), Num(20), Num(30), Num(40))),
            Ret(Arr(Index(Id("A"), Num(0)), Index(Id("A"), Num(1)), Index(Id("A"), Num(2)), Index(Id("A"), Num(3)))));
        CheckElements("ArrayStorage.MultipleElements.ReadAll", result,
            (ValueKind.Number, 10.0), (ValueKind.Number, 20.0), (ValueKind.Number, 30.0), (ValueKind.Number, 40.0));
    }

    private static void NumericIndexedAssignment()
    {
        var (_, result) = Run(
            Var("A"), Assign("A", Arr(Num(1), Num(2))),
            new Lang.AssignStmt(new Lang.IndexTarget(Id("A"), Num(0), Loc), Num(9), Loc),
            Ret(Arr(Index(Id("A"), Num(0)), Index(Id("A"), Num(1)))));
        CheckElements("ArrayStorage.NumericIndexedAssignment", result,
            (ValueKind.Number, 9.0), (ValueKind.Number, 2.0));
    }

    private static void StringIndexedAssignment()
    {
        var (_, result) = Run(
            Var("S"), Assign("S", Arr(Str("a"), Str("b"))),
            new Lang.AssignStmt(new Lang.IndexTarget(Id("S"), Num(1), Loc), Str("z"), Loc),
            Ret(Arr(Index(Id("S"), Num(0)), Index(Id("S"), Num(1)))));
        CheckElements("ArrayStorage.StringIndexedAssignment", result,
            (ValueKind.String, "a"), (ValueKind.String, "z"));
    }

    private static void AssignmentPreservesOtherKind()
    {
        var (_, result) = Run(
            Var("A"), Assign("A", Arr(Num(1), Num(2))),
            new Lang.AssignStmt(new Lang.IndexTarget(Id("A"), Num(0), Loc), Str("x"), Loc),
            Ret(Arr(Index(Id("A"), Num(0)), Index(Id("A"), Num(1)))));
        CheckElements("ArrayStorage.AssignmentPreservesOtherKind", result,
            (ValueKind.String, "x"), (ValueKind.Number, 2.0));
    }

    private static void AssignmentPreservesLength()
    {
        var (_, result) = Run(
            Var("A"), Assign("A", Arr(Num(1), Num(2), Num(3))),
            new Lang.AssignStmt(new Lang.IndexTarget(Id("A"), Num(1), Loc), Num(9), Loc),
            Ret(Arr(Index(Id("A"), Num(0)), Index(Id("A"), Num(1)), Index(Id("A"), Num(2)), Call("COUNT", Id("A")))));
        CheckElements("ArrayStorage.AssignmentPreservesLength", result,
            (ValueKind.Number, 1.0), (ValueKind.Number, 9.0), (ValueKind.Number, 3.0), (ValueKind.Number, 3.0));
    }

    private static void PushPreservesAllElements()
    {
        var (_, result) = Run(
            Var("A"), Assign("A", Arr()),
            ExprStmt(MethodCall(Id("A"), "PUSH", Num(1))),
            ExprStmt(MethodCall(Id("A"), "PUSH", Str("two"))),
            ExprStmt(MethodCall(Id("A"), "PUSH", Num(3))),
            Ret(Arr(Index(Id("A"), Num(0)), Index(Id("A"), Num(1)), Index(Id("A"), Num(2)), Call("COUNT", Id("A")))));
        CheckElements("ArrayStorage.PushPreservesAllElements", result,
            (ValueKind.Number, 1.0), (ValueKind.String, "two"), (ValueKind.Number, 3.0), (ValueKind.Number, 3.0));
    }

    private static void PopReturnsAndPreservesRemaining()
    {
        var (_, result) = Run(
            Var("A"), Assign("A", Arr(Num(1), Num(2), Num(3))),
            Assign("V", MethodCall(Id("A"), "POP")),
            Ret(Arr(Id("V"), Index(Id("A"), Num(0)), Index(Id("A"), Num(1)), Call("COUNT", Id("A")))));
        CheckElements("ArrayStorage.PopReturnsAndPreservesRemaining", result,
            (ValueKind.Number, 3.0), (ValueKind.Number, 1.0), (ValueKind.Number, 2.0), (ValueKind.Number, 2.0));
    }

    private static void RemoveAtOnlyIntendedElement()
    {
        var (_, result) = Run(
            Var("A"), Assign("A", Arr(Num(10), Num(20), Num(30))),
            ExprStmt(MethodCall(Id("A"), "REMOVEAT", Num(1))),
            Ret(Arr(Index(Id("A"), Num(0)), Index(Id("A"), Num(1)), Call("COUNT", Id("A")))));
        CheckElements("ArrayStorage.RemoveAtOnlyIntendedElement", result,
            (ValueKind.Number, 10.0), (ValueKind.Number, 30.0), (ValueKind.Number, 2.0));
    }

    private static void InsertAtCorrectPosition()
    {
        var (_, result) = Run(
            Var("A"), Assign("A", Arr(Num(10), Num(30))),
            ExprStmt(MethodCall(Id("A"), "INSERTAT", Num(1), Num(20))),
            Ret(Arr(Index(Id("A"), Num(0)), Index(Id("A"), Num(1)), Index(Id("A"), Num(2)), Call("COUNT", Id("A")))));
        CheckElements("ArrayStorage.InsertAtCorrectPosition", result,
            (ValueKind.Number, 10.0), (ValueKind.Number, 20.0), (ValueKind.Number, 30.0), (ValueKind.Number, 3.0));
    }

    private static void MixedPushPreservesKinds()
    {
        var (_, result) = Run(
            Var("A"), Assign("A", Arr(Num(1))),
            ExprStmt(MethodCall(Id("A"), "PUSH", Str("two"))),
            Ret(Arr(Index(Id("A"), Num(0)), Index(Id("A"), Num(1)))));
        CheckElements("ArrayStorage.MixedPushPreservesKinds", result,
            (ValueKind.Number, 1.0), (ValueKind.String, "two"));
    }

    private static void EmptyArrayPushPop()
    {
        var (_, result) = Run(
            Var("E"), Assign("E", Arr()),
            ExprStmt(MethodCall(Id("E"), "PUSH", Num(7))),
            Assign("V", MethodCall(Id("E"), "POP")),
            Ret(Arr(Id("V"), Call("COUNT", Id("E")))));
        CheckElements("ArrayStorage.EmptyArrayPushPop", result,
            (ValueKind.Number, 7.0), (ValueKind.Number, 0.0));
    }

    private static void EmptyArrayPopReturnsNull()
    {
        var (_, result) = Run(
            Var("E"), Assign("E", Arr()),
            Assign("V", MethodCall(Id("E"), "POP")),
            Ret(Id("V")));
        Program.Check("ArrayStorage.EmptyArrayPopReturnsNull", result.IsNull, $"value={result} kind={result.Kind}");
    }

    private static void StringArrayOperations()
    {
        var (_, result) = Run(
            Var("S"), Assign("S", Arr(Str("a"), Str("c"))),
            ExprStmt(MethodCall(Id("S"), "INSERTAT", Num(1), Str("b"))),
            ExprStmt(MethodCall(Id("S"), "REMOVEAT", Num(0))),
            Ret(Arr(Index(Id("S"), Num(0)), Index(Id("S"), Num(1)), Call("COUNT", Id("S")))));
        CheckElements("ArrayStorage.StringArrayOperations", result,
            (ValueKind.String, "b"), (ValueKind.String, "c"), (ValueKind.Number, 2.0));
    }

    private static void NestedArrayReadPreservesKinds()
    {
        var (_, result) = Run(
            Var("A"), Assign("A", Arr(Num(1), Num(2))),
            Var("B"), Assign("B", Arr(Index(Id("A"), Num(0)), Index(Id("A"), Num(1)))),
            Ret(Arr(Index(Id("B"), Num(0)), Index(Id("B"), Num(1)))));
        CheckElements("ArrayStorage.NestedArrayReadPreservesKinds", result,
            (ValueKind.Number, 1.0), (ValueKind.Number, 2.0));
    }

    private static void ValueArrayToArrayPreservesComponents()
    {
        using var provider = new BumpMemoryProvider();
        var heap = new EngineHeap(provider);
        var list = new ValueArray(4);
        list.Add(Value.Number(42));
        list.Add(Value.String(heap.AllocString("x")));
        var array = list.ToArray();
        Program.Check("ArrayStorage.ValueArrayToArray.Length", array.Length == 2, $"len={array.Length}");
        Program.Check("ArrayStorage.ValueArrayToArray.NumberKind", IsNumber(array[0], 42), $"value={array[0]} kind={array[0].Kind}");
        Program.Check("ArrayStorage.ValueArrayToArray.StringKind", IsString(array[1], "x"), $"value={array[1]} kind={array[1].Kind}");
    }

    // ── stubs ─────────────────────────────────────────────────────────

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
        public void Write(string text) { }
        public string? ReadLine() => null;
        public void Clear() { }
        public void Exit(int code = 0) { }
        public string? GetCwd() => null;
        public void ConsoleEnter() { }
        public void ConsoleAlternate(bool on) { }
        public void ConsoleHideCursor() { }
        public void ConsoleShowCursor() { }
        public void ConsoleExit() { }
        public void ConsoleGetKey(out int keyCode, out char character, out bool ctrl)
        {
            keyCode = 0;
            character = '\0';
            ctrl = false;
        }
        public void ConsoleSize(out int width, out int height)
        {
            width = 80;
            height = 25;
        }
        public void ConsoleBeginFrame() { }
        public void ConsoleEndFrame() { }
        public void ConsoleWrite(int row, int col, string text) { }
        public void ConsoleSetCursor(int row, int col) { }
        public void ConsoleShow(string text) { }
        public string ConsoleInput() => "";
        public bool FileExists(string path) => false;
        public string[] FileReadLines(string path) => [];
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
        public byte[] GetBytes(string s) => throw new NotImplementedException();
        public string GetString(byte[] bytes) => throw new NotImplementedException();
        public string GetString(ReadOnlySpan<byte> bytes) => throw new NotImplementedException();
        public bool IsValidUtf8(ReadOnlySpan<byte> bytes) => throw new NotImplementedException();
    }
}