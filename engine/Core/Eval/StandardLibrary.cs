using System;
using System.Collections.Generic;
using Osb.Engine.Core.Collections;
using Osb.Engine.Core.Lang;
using Osb.Engine.Core.Values;
using Osb.Engine.Core.Heap;
using Osb.Engine.Core.Providers;

#if FREESTANDING
using Osb.OSLang.Runtime;
#endif

namespace Osb.Engine.Core.Eval;

/// <summary>
/// Standard library implementation (host-independent).
/// All platform services are injected via providers.
/// </summary>
public static class StandardLibrary
{
    // Return Value through the ABI return buffer; freestanding NativeAOT corrupts
    // 24-byte Value copies passed through out parameters.
    public static Value TryCall(string name, IReadOnlyList<Value> args, SourceLocation location, ExecutionContext ctx,
        IMathProvider math, ITimeProvider time, IRandomProvider random, IUtf8Provider utf8, out bool handled)
    {
        var upper = name.ToUpperInvariant();

#if FREESTANDING
        // OSB Card 24 Route C — deterministic fault injection. The limit is
        // set relative to the current bump pointer; the IntList then grows
        // past it. The JIT newarr failure path returns NULL, Add marks
        // OomSignal, and the interpreter stops the current operation.
        if (upper == "OSB_TEST_OOM")
        {
            handled = true;
            OsbRuntimeExports.OsbTestSetLimit(500000);
            var list = new IntList(100000);
            for (int i = 0; i < 1001; i++) list.Add(i);
            return Value.Number(list.Count);
        }

        if (upper == "OSB_TEST_OOM2")
        {
            handled = true;
            OsbRuntimeExports.OsbTestSetLimit(7000);
            int[] big = MakeBig(2000);
            if (big == null)
            {
                OomSignal.Mark();
                return Value.Number(0);
            }
            return Value.Number(big.Length);
        }
#endif

        // String functions
        if (upper == "STR")
        {
            handled = true;
            return args.Count == 1 ? Value.String(ctx.Heap.AllocString(args[0].ToString())) : Value.NullValue;
        }
        if (upper == "NUMBER")
        {
            if (args.Count != 1 || args[0].Kind != ValueKind.Number)
            {
                ctx.Throw("NUMBER expects a single numeric argument", location);
                handled = true;
                return Value.NullValue;
            }
            handled = true;
            return args[0];
        }
        if (upper == "BOOL")
        {
            handled = true;
            return Value.Boolean(args.Count > 0 && Interpreter.IsTruthy(args[0]));
        }
        if (upper == "COUNT")
        {
            int count = CollectionIteration.Count(args);
            Value countResult;
            if (count == 1)
                countResult = Count(CollectionIteration.Get(args, 0), location, ctx, utf8);
            else
                countResult = Value.Number(0);
            handled = true;
            return countResult;
        }
        if (upper == "TYPEOF")
        {
            handled = true;
            return args.Count == 1 ? Value.String(ctx.Heap.AllocString(args[0].Kind.ToString())) : Value.NullValue;
        }
        if (upper == "LEFT")
        {
            handled = true;
            return StringOp(args, (s, n) => Value.String(ctx.Heap.AllocString(s.SubstringByCodePoints(0, (int)n).ToString())), location, ctx, utf8);
        }
        if (upper == "RIGHT")
        {
            handled = true;
            return StringOp(args, (s, n) => Value.String(ctx.Heap.AllocString(s.SubstringByCodePoints(s.CodePointCount - (int)n, (int)n).ToString())), location, ctx, utf8);
        }
        if (upper == "TOUPPER") // SQ-002: ASCII-only
        {
            handled = true;
            return StringOp(args, s => Value.String(ctx.Heap.AllocString(AsciiToUpper(s, utf8))), location, ctx, utf8);
        }
        if (upper == "TOLOWER") // SQ-002: ASCII-only
        {
            handled = true;
            return StringOp(args, s => Value.String(ctx.Heap.AllocString(AsciiToLower(s, utf8))), location, ctx, utf8);
        }
        if (upper == "TRIM")
        {
            handled = true;
            return StringOp(args, s => Value.String(ctx.Heap.AllocString(s.ToString().Trim())), location, ctx, utf8);
        }
        if (upper == "PWD")
        {
            handled = true;
            return Value.String(ctx.Heap.AllocString(ctx.Host.GetCwd() ?? ""));
        }

        handled = false;
        return Value.NullValue;
    }

    public static Value TryCallNamespace(string ns, string method, IReadOnlyList<Value> args, SourceLocation location, ExecutionContext ctx,
        IMathProvider math, ITimeProvider time, IRandomProvider random, IUtf8Provider utf8, out bool handled)
    {
        var upperNs = ns.ToUpperInvariant();
        var upperMethod = method.ToUpperInvariant();

        if (upperNs == "MATH")
        {
            return MathNamespace.Call(upperMethod, args, location, ctx, math, time, random, utf8, out handled);
        }
        if (upperNs == "DATE" || upperNs == "TIME")
        {
            handled = DateTimeNamespace.Call(upperNs, upperMethod, args, location, ctx, math, time, random, utf8, out var result);
            return result;
        }
        if (upperNs == "OSL.CONSOLE")
        {
            var result = OsbConsoleNamespace.Call(upperMethod, args, location, ctx, out handled);
            return result;
        }
        if (upperNs == "OSL.FILE")
        {
            handled = OsbFileNamespace.Call(upperMethod, args, location, ctx, out var result);
            return result;
        }

        handled = false;
        return Value.NullValue;
    }

    public static Value TryCallOslNamespace(string fullNs, string method, IReadOnlyList<Value> args, SourceLocation location, ExecutionContext ctx,
        IMathProvider math, ITimeProvider time, IRandomProvider random, IUtf8Provider utf8, out bool handled)
    {
        return TryCallNamespace(fullNs, method, args, location, ctx, math, time, random, utf8, out handled);
    }

    private static Value Count(Value value, SourceLocation location, ExecutionContext ctx, IUtf8Provider utf8)
    {
        if (value.Kind is not (ValueKind.String or ValueKind.Array or ValueKind.Null))
        {
            ctx.Throw($"COUNT not supported for {value.Kind}", location);
            return Value.NullValue;
        }

        return value.Kind switch
        {
            ValueKind.String => Value.Number(value.AsString.CodePointCount), // SQ-001: code points
            ValueKind.Array => Value.Number(value.AsArray.Length),
            ValueKind.Null => Value.Number(0),
            _ => Value.NullValue,
        };
    }

    private static Value StringOp(IReadOnlyList<Value> args, Func<HeapString, Value> op, SourceLocation location, ExecutionContext ctx, IUtf8Provider utf8)
    {
        if (args.Count < 1 || args[0].Kind != ValueKind.String)
        {
            ctx.Throw("Expected a string argument", location);
            return Value.NullValue;
        }
        return op(args[0].AsString);
    }

    private static Value StringOp(IReadOnlyList<Value> args, Func<HeapString, double, Value> op, SourceLocation location, ExecutionContext ctx, IUtf8Provider utf8)
    {
        if (args.Count < 2 || args[0].Kind != ValueKind.String || args[1].Kind != ValueKind.Number)
        {
            ctx.Throw("Expected a string and a number argument", location);
            return Value.NullValue;
        }
        return op(args[0].AsString, args[1].AsNumber);
    }

    private static string AsciiToUpper(HeapString s, IUtf8Provider utf8)
    {
        // SQ-002: ASCII-only - operate on UTF-8 bytes directly, without mutating the source.
        var bytes = new byte[s.ByteLength];
        for (int i = 0; i < bytes.Length; i++)
            bytes[i] = s.Utf8Bytes[i];
        for (int i = 0; i < bytes.Length; i++)
        {
            byte b = bytes[i];
            if (b >= 0x61 && b <= 0x7A) // 'a'-'z'
                bytes[i] = (byte)(b - 0x20);
        }
        return utf8.GetString(bytes);
    }

    private static string AsciiToLower(HeapString s, IUtf8Provider utf8)
    {
        // SQ-002: ASCII-only - operate on UTF-8 bytes directly, without mutating the source.
        var bytes = new byte[s.ByteLength];
        for (int i = 0; i < bytes.Length; i++)
            bytes[i] = s.Utf8Bytes[i];
        for (int i = 0; i < bytes.Length; i++)
        {
            byte b = bytes[i];
            if (b >= 0x41 && b <= 0x5A) // 'A'-'Z'
                bytes[i] = (byte)(b + 0x20);
        }
        return utf8.GetString(bytes);
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static int[] MakeBig(int n)
    {
        return new int[n];
    }

}
