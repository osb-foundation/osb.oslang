using System.Collections.Generic;
using Osb.Engine.Core.Collections;
using Osb.Engine.Core.Lang;
using Osb.Engine.Core.Values;
using Osb.Engine.Core.Providers;
using Osb.Engine.Core.Heap;

namespace Osb.Engine.Core.Eval;

/// <summary>
/// OSL.CONSOLE namespace calls. Delegates platform services to IHostApi.
/// No delegates are used (freestanding NativeAOT cannot compile them).
/// </summary>
public static class OsbConsoleNamespace
{
    // Reusable KeyEvent to avoid per-GETKEY heap allocation in freestanding
    // NativeAOT (no GC, ~32KB heap). Safe because Key is a local variable
    // immediately consumed by HandleKey — no cross-iteration references.
    private static HeapKeyEvent _keyEvent = new(0, '\0', false, false, false);

    public static Value Call(string method, IReadOnlyList<Value> args, SourceLocation location, ExecutionContext ctx, out bool handled)
    {
        var m = method.ToUpperInvariant();
        switch (m)
        {
            case "ENTER":
                ctx.Host.ConsoleEnter();
                return Handled(Value.Boolean(true), out handled);
            case "ALTERNATE":
                if (CollectionIteration.Count(args) != 1) return NotHandled(out handled);
                var alternate = CollectionIteration.Get(args, 0);
                if (alternate.Kind != ValueKind.Boolean) return NotHandled(out handled);
                ctx.Host.ConsoleAlternate(alternate.AsBoolean);
                return Handled(Value.Boolean(true), out handled);
            case "HIDECURSOR":
                ctx.Host.ConsoleHideCursor();
                return Handled(Value.Boolean(true), out handled);
            case "SHOWCURSOR":
                ctx.Host.ConsoleShowCursor();
                return Handled(Value.Boolean(true), out handled);
            case "EXIT":
                ctx.Host.ConsoleExit();
                return Handled(Value.Boolean(true), out handled);
            case "GETKEY":
                return Handled(GetKey(ctx), out handled);
            case "SIZE":
                return Handled(Size(ctx), out handled);
            case "BEGINFRAME":
                ctx.Host.ConsoleBeginFrame();
                return Handled(Value.Boolean(true), out handled);
            case "ENDFRAME":
                ctx.Host.ConsoleEndFrame();
                return Handled(Value.Boolean(true), out handled);
            case "WRITE":
                return Handled(Write(args, ctx), out handled);
            case "SETCURSOR":
                return Handled(SetCursor(args, ctx), out handled);
            case "SHOW":
                return Handled(Show(args, ctx), out handled);
            case "INPUT":
                return Handled(Input(ctx), out handled);
            default:
                return NotHandled(out handled);
        }
    }

    private static Value Handled(Value value, out bool handled)
    {
        handled = value.Kind != ValueKind.Null;
        return value;
    }

    private static Value NotHandled(out bool handled)
    {
        handled = false;
        return Value.NullValue;
    }

    private static Value GetKey(ExecutionContext ctx)
    {
        ctx.Host.ConsoleGetKey(out int keyCode, out char character, out bool ctrl);
        _keyEvent.KeyCode = keyCode;
        _keyEvent.Character = character;
        _keyEvent.Ctrl = ctrl;
        return Value.KeyEvent(_keyEvent);
    }

    private static Value Size(ExecutionContext ctx)
    {
        ctx.Host.ConsoleSize(out int width, out int height);
        var sizeClass = new HeapClass("Size", null, new[] { "WIDTH", "HEIGHT" }, new Lang.MethodDecl[0]);
        var instance = ctx.Heap.AllocObject(sizeClass);
        instance.Fields[0] = Value.Number(width);
        instance.Fields[1] = Value.Number(height);
        return Value.Object(instance);
    }

    private static Value Write(IReadOnlyList<Value> args, ExecutionContext ctx)
    {
        if (CollectionIteration.Count(args) != 3) return Value.NullValue;
        var rowValue = CollectionIteration.Get(args, 0);
        var colValue = CollectionIteration.Get(args, 1);
        var textValue = CollectionIteration.Get(args, 2);
        if (rowValue.Kind != ValueKind.Number || colValue.Kind != ValueKind.Number || textValue.Kind != ValueKind.String)
            return Value.NullValue;
        ctx.Host.ConsoleWrite((int)rowValue.AsNumber, (int)colValue.AsNumber, textValue.AsString.ToString());
        return Value.Boolean(true);
    }

    private static Value SetCursor(IReadOnlyList<Value> args, ExecutionContext ctx)
    {
        if (CollectionIteration.Count(args) != 2) return Value.NullValue;
        var rowValue = CollectionIteration.Get(args, 0);
        var colValue = CollectionIteration.Get(args, 1);
        if (rowValue.Kind != ValueKind.Number || colValue.Kind != ValueKind.Number)
            return Value.NullValue;
        ctx.Host.ConsoleSetCursor((int)rowValue.AsNumber, (int)colValue.AsNumber);
        return Value.Boolean(true);
    }

    private static Value Show(IReadOnlyList<Value> args, ExecutionContext ctx)
    {
        if (CollectionIteration.Count(args) != 1) return Value.NullValue;
        var textValue = CollectionIteration.Get(args, 0);
        if (textValue.Kind != ValueKind.String) return Value.NullValue;
        ctx.Host.ConsoleShow(textValue.AsString.ToString());
        return Value.Boolean(true);
    }

    private static Value Input(ExecutionContext ctx)
    {
        var text = ctx.Host.ConsoleInput();
        return Value.String(ctx.Heap.AllocString(text));
    }
}
