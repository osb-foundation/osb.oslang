using Osb.Engine.Core.Collections;
using Osb.Engine.Core.Lang;
using Osb.Engine.Core.Values;
using Osb.Engine.Core.Heap;
using Osb.Engine.Core.Providers;
#if DIAGNOSTICS || ARRAYTRACE || TEMP_TRACE
using OsbKT;
#endif

namespace Osb.Engine.Core.Eval;

/// <summary>
/// Expression evaluation logic.
/// </summary>
internal sealed class ExpressionEvaluator
{
#if DIAGNOSTICS || ARRAYTRACE || TEMP_TRACE
    private static void DiagPrint(string s)
    {
        if (s == null || s.Length == 0) return;
        Syscall.PrintString(s);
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
#endif
    private readonly Interpreter _interpreter;
    private readonly ExecutionContext _ctx;
    private readonly IMathProvider _math;
    private readonly ITimeProvider _time;
    private readonly IRandomProvider _random;
    private readonly IUtf8Provider _utf8;
    private readonly StringMap<Lang.FunctionDecl> _functions;
    private readonly StringMap<HeapClass> _classes;
    private readonly StringMap<Lang.EnumDecl> _enums;
    private readonly UsingList _usings;
    private readonly StringMap<NativeFunction> _extensions;
    private readonly StringMap<int> _enumTypeIndices;
    private readonly StringList _enumNames;

    public ExpressionEvaluator(Interpreter interpreter)
    {
        _interpreter = interpreter;
        _ctx = interpreter._ctx;
        _math = interpreter._math;
        _time = interpreter._time;
        _random = interpreter._random;
        _utf8 = interpreter._utf8;
        _functions = interpreter._functions;
        _classes = interpreter._classes;
        _enums = interpreter._enums;
        _usings = interpreter._usings;
        _extensions = interpreter._extensions;
        _enumTypeIndices = interpreter._enumTypeIndices;
        _enumNames = interpreter._enumNames;
    }

    public Value Evaluate(Lang.Expr expr)
    {
        if (_ctx.CurrentFlow != ControlFlow.Normal) return Value.NullValue;

        return expr switch
        {
            Lang.NumberLiteralExpr n => Value.Number(n.Value),
            Lang.StringLiteralExpr s => Value.String(_ctx.Heap.AllocString(s.Value)),
            Lang.DateLiteralExpr d => Value.Number(d.DaysSinceEpoch),
            Lang.TimeLiteralExpr t => Value.Number(t.MillisSinceMidnight),
            Lang.BooleanLiteralExpr b => Value.Boolean(b.Value),
            Lang.NullLiteralExpr => Value.NullValue,
            Lang.ArrayLiteralExpr a => EvaluateArray(a),
            Lang.IdentifierExpr id => ResolveIdentifier(id),
            Lang.CallExpr c => EvaluateCall(c),
            Lang.MethodCallExpr mc => EvaluateMethodCall(mc),
            Lang.MemberAccessExpr ma => EvaluateMemberAccess(ma),
            Lang.IndexExpr ix => EvaluateIndex(ix),
            Lang.NewExpr ne => EvaluateNew(ne),
            Lang.MeExpr => _ctx.CurrentFrame.ThisObject is { } thisObject ? Value.Object(thisObject) : Value.NullValue,
            Lang.BaseExpr => _ctx.CurrentFrame.Base,
            Lang.UnaryExpr u => EvaluateUnary(u),
            Lang.BinaryExpr b => EvaluateBinary(b),
            Lang.NamespaceExpr ns => NamespaceEvaluator.EvaluateNamespace(_interpreter, ns, _ctx, _math, _time, _random, _utf8),
            Lang.NamespaceCallExpr nsc => NamespaceEvaluator.EvaluateNamespaceCall(_interpreter, nsc, _ctx, _math, _time, _random, _utf8),
            Lang.PostfixExpr p => EvaluatePostfix(p),
            _ => throw new System.InvalidOperationException($"Unknown expression type: {expr.GetType().Name}"),
        };
    }

    private Value EvaluateArray(Lang.ArrayLiteralExpr expr)
    {
        var elements = expr.Elements;
        var count = CollectionIteration.Count(elements);
        var arr = _ctx.Heap.AllocArray(count);
#if DIAGNOSTICS || ARRAYTRACE
        DiagPrint("[TRACE] EvaluateArray elems=" + count + " elemType=" + (elements == null ? "null" : elements.GetType().Name) + "\r\n");
#endif
        for (int i = 0; i < count; i++)
        {
            var elem = CollectionIteration.Get(elements, i);
            var v = Evaluate(elem);
#if DIAGNOSTICS || ARRAYTRACE
            if (i < 4)
                DiagPrint("[TRACE] EvaluateArray i=" + i + " elem=" + (elem == null ? "null" : elem.GetType().Name) +
                          " v=" + v.Kind + "/" + v.ToString() + "\r\n");
#endif
            ValueArrayStore.Set(arr.Items, i, v._kind, v._payload, v._heapRef);
        }
#if DIAGNOSTICS || ARRAYTRACE
        DiagPrint("[TRACE] EvaluateArray arrLen=" + arr.Length +
                  " item0=" + (arr.Length > 0 ? arr.Items[0].Kind + "/" + arr.Items[0].ToString() : "n/a") +
                  " item1=" + (arr.Length > 1 ? arr.Items[1].Kind + "/" + arr.Items[1].ToString() : "n/a") + "\r\n");
#endif
        return Value.Array(arr);
    }

    private Value ResolveIdentifier(Lang.IdentifierExpr id)
    {
        var locals = _ctx.CurrentFrame.Locals;
        Value localValue = locals.GetValue(id.Name, out bool localFound);
        if (localFound)
            return localValue;

        var currentObject = _ctx.CurrentFrame.ThisObject;
        if (currentObject != null)
        {
            var property = currentObject.GetFieldValue(id.Name, out bool propertyFound);
            if (propertyFound)
                return property;
        }

        Value globalValue = _interpreter._globals.GetValue(id.Name, out bool globalFound);
        if (globalFound)
            return globalValue;

        if (_functions.TryGetValue(id.Name, out var fn))
        {
            return Value.Closure(_ctx.Heap.AllocClosure(fn, []));
        }

        if (_classes.TryGetValue(id.Name, out var cls))
        {
            return Value.Object(cls);
        }

        _ctx.Throw($"Undefined variable '{id.Name}'", id.Location);
        return Value.NullValue;
    }

    private Value EvaluateCall(Lang.CallExpr expr)
    {
        var args = new ValueArray();
        var callArgs = expr.Args;
        for (int ai = 0; ai < CollectionIteration.Count(callArgs); ai++)
        {
            var argument = Evaluate(CollectionIteration.Get(callArgs, ai));
            args.AddComponents(argument._kind, argument._payload, argument._heapRef);
            if (_ctx.CurrentFlow != ControlFlow.Normal) return Value.NullValue;
        }

        var result = StandardLibrary.TryCall(expr.Name, args, expr.Location, _ctx, _math, _time, _random, _utf8, out var handled);
        if (handled)
            return result;

        if (_extensions.TryGetValue(expr.Name, out var extFn))
            return extFn(args, expr.Location);

        if (_functions.TryGetValue(expr.Name, out var fn))
            return _interpreter.CallFunction(fn, args, expr.Location);

        if (_ctx.CurrentFrame.ThisObject is { IsObjectInstance: true } thisObject)
        {
            var method = thisObject.FindMethod(expr.Name);
            if (method != null)
                return _interpreter.CallMethod(thisObject, method, args, expr.Location);
        }

        _ctx.Throw($"Unknown function '{expr.Name}'", expr.Location);
        return Value.NullValue;
    }

    private Value EvaluateMethodCall(Lang.MethodCallExpr expr)
    {
        bool isNamespaceCall = TryGetNamespacePath(expr.Object, out string namespaceName);
        Value obj = Value.NullValue;
        if (!isNamespaceCall)
        {
            obj = Evaluate(expr.Object);
            if (_ctx.CurrentFlow != ControlFlow.Normal) return Value.NullValue;
        }

        var args = new ValueArray();
        var callArgs = expr.Args;
        for (int ai = 0; ai < CollectionIteration.Count(callArgs); ai++)
        {
            var argument = Evaluate(CollectionIteration.Get(callArgs, ai));
            args.AddComponents(argument._kind, argument._payload, argument._heapRef);
            if (_ctx.CurrentFlow != ControlFlow.Normal) return Value.NullValue;
        }

        if (isNamespaceCall)
        {
            var result = StandardLibrary.TryCallNamespace(namespaceName, expr.MethodName, args, expr.Location, _ctx, _math, _time, _random, _utf8, out bool namespaceHandled);
            if (namespaceHandled)
                return result;

            _ctx.Throw($"Method '{expr.MethodName}' not found in namespace '{namespaceName}'", expr.Location);
            return Value.NullValue;
        }

        if (obj.Kind == ValueKind.Array)
        {
            return ArrayMethods.Call(obj.AsArray, expr.MethodName, args, expr.Location, _ctx, _utf8);
        }

        if (obj.Kind == ValueKind.String)
        {
            return StringMethods.Call(obj.AsString, expr.MethodName, args, expr.Location, _ctx, _utf8);
        }

        if (obj.Kind == ValueKind.Object)
        {
            var heapObj = obj.AsObject;
            if (heapObj.IsObjectInstance)
            {
                var method = heapObj.FindMethod(expr.MethodName);
                if (method != null)
                {
                    return _interpreter.CallMethod(heapObj, method, args, expr.Location);
                }
            }
        }

        _ctx.Throw($"Method '{expr.MethodName}' not found on type '{obj.Kind}'", expr.Location);
        return Value.NullValue;
    }

    private static bool TryGetNamespacePath(Lang.Expr expr, out string namespaceName)
    {
        if (expr is Lang.NamespaceExpr ns)
        {
            namespaceName = ns.NamespaceName;
            return true;
        }

        if (expr is Lang.MemberAccessExpr member && TryGetNamespacePath(member.Object, out var parentNamespace))
        {
            namespaceName = parentNamespace + "." + member.MemberName;
            return true;
        }

        namespaceName = string.Empty;
        return false;
    }

    private Value EvaluateMemberAccess(Lang.MemberAccessExpr expr)
    {
        if (expr.Object is Lang.NamespaceExpr ns)
        {
            var result = StandardLibrary.TryCallNamespace(ns.NamespaceName, expr.MemberName, [], expr.Location, _ctx, _math, _time, _random, _utf8, out bool namespaceHandled);
            if (namespaceHandled)
                return result;
        }

        if (expr.Object is Lang.IdentifierExpr enumId)
        {
            if (_enums.TryGetValue(enumId.Name, out var enumDecl))
            {
                var members = enumDecl.Members;
                for (int i = 0; i < CollectionIteration.Count(members); i++)
                {
                    var member = CollectionIteration.Get(members, i);
                    if (member.Name.Equals(expr.MemberName, StringComparison.OrdinalIgnoreCase))
                    {
                        if (member.Value is Lang.NumberLiteralExpr numExpr)
                            return Value.Number(numExpr.Value);
                        int typeIndex = GetOrCreateEnumTypeIndex(enumId.Name);
                        return Value.Enum(typeIndex, i);
                    }
                }
            }
        }

        var obj = Evaluate(expr.Object);

        if (obj.Kind == ValueKind.Object)
        {
            var fieldValue = obj.AsObject.GetFieldValue(expr.MemberName, out bool found);
            if (found)
                return fieldValue;
        }

        if (obj.Kind == ValueKind.KeyEvent)
        {
#if TEMP_TRACE
            Syscall.PrintString("[KISS] MemberAccess KeyEvent obj.Kind=KeyEvent ");
            Syscall.PrintString(expr.MemberName);
            Syscall.PrintString(" alloc=");
            Syscall.PrintString(ToHex(OsbMain.OsbNative.osb_tls_get_alloc()));
            Syscall.PrintString("\r\n");
#endif
            var evt = obj.AsKeyEvent;
            var name = expr.MemberName.ToUpperInvariant();
            if (name == "KEY") return Value.Number(evt.KeyCode);
            if (name == "CHAR") return Value.String(_ctx.Heap.AllocString(evt.Character.ToString()));
            if (name == "CTRL") return Value.Boolean(evt.Ctrl);
            if (name == "ALT") return Value.Boolean(evt.Alt);
            if (name == "SHIFT") return Value.Boolean(evt.Shift);
        }

        _ctx.Throw($"Member '{expr.MemberName}' not found", expr.Location);
        return Value.NullValue;
    }

    private int GetOrCreateEnumTypeIndex(string enumName)
    {
        if (!_enumTypeIndices.TryGetValue(enumName, out var index))
        {
            index = _enumTypeIndices.Count;
            _enumTypeIndices[enumName] = index;
            _enumNames.Add(enumName);
        }
        return index;
    }

    private Value EvaluateIndex(Lang.IndexExpr expr)
    {
        var arr = Evaluate(expr.Array);
        var idx = Evaluate(expr.Index);

        if (arr.Kind == ValueKind.String)
        {
            if (idx.Kind != ValueKind.Number)
            {
                _ctx.Throw("String index must be a number", expr.Location);
                return Value.NullValue;
            }

            int strIndex = (int)idx.AsNumber;
            var str = arr.AsString;
            if (strIndex < 0 || strIndex >= str.CodePointCount)
            {
                _ctx.Throw("String index out of bounds", expr.Location);
                return Value.NullValue;
            }

            var codePointStr = str.GetCodePoint(strIndex);
            return Value.String(_ctx.Heap.AllocString(codePointStr.ToString()));
        }

        if (arr.Kind != ValueKind.Array)
        {
            _ctx.Throw("Index operator only supported on arrays and strings", expr.Location);
            return Value.NullValue;
        }

        if (idx.Kind != ValueKind.Number)
        {
            _ctx.Throw("Array index must be a number", expr.Location);
            return Value.NullValue;
        }

        int arrIndex = (int)idx.AsNumber;
        if (arrIndex < 0 || arrIndex >= arr.AsArray.Length)
        {
            _ctx.Throw("Array index out of bounds", expr.Location);
            return Value.NullValue;
        }

#if DIAGNOSTICS || ARRAYTRACE
        DiagPrint("[TRACE] ReadIdx arrLen=" + arr.AsArray.Length +
                  " idx=" + arrIndex + " item=" + arr.AsArray.Items[arrIndex].Kind + "/" +
                  arr.AsArray.Items[arrIndex].ToString() + "\r\n");
#endif
        return arr.AsArray.Items[arrIndex];
    }

    private Value EvaluateNew(Lang.NewExpr expr)
    {
        if (!_classes.TryGetValue(expr.ClassName, out var cls))
        {
            _ctx.Throw($"Class '{expr.ClassName}' not found", expr.Location);
            return Value.NullValue;
        }

        var args = new ValueArray();
        var callArgs = expr.Args;
        for (int ai = 0; ai < CollectionIteration.Count(callArgs); ai++)
        {
            var argument = Evaluate(CollectionIteration.Get(callArgs, ai));
            args.AddComponents(argument._kind, argument._payload, argument._heapRef);
            if (_ctx.CurrentFlow != ControlFlow.Normal) return Value.NullValue;
        }

        var ctor = cls.FindMethod("CONSTRUCTOR");
        var instance = _ctx.Heap.AllocObject(cls);

        if (ctor != null)
        {
            _interpreter.CallMethod(instance, ctor, args, expr.Location);
        }

        return Value.Object(instance);
    }

    private Value EvaluateUnary(Lang.UnaryExpr expr)
    {
        var operand = Evaluate(expr.Operand);
        return expr.Operator switch
        {
            "-" when operand.Kind == ValueKind.Number => Value.Number(-operand.AsNumber),
            "NOT" => Value.Boolean(!Interpreter.IsTruthy(operand)),
            _ => operand,
        };
    }

    private Value EvaluateBinary(Lang.BinaryExpr expr)
    {
        var left = Evaluate(expr.Left);
        if (_ctx.CurrentFlow != ControlFlow.Normal) return Value.NullValue;
        var right = Evaluate(expr.Right);
        if (_ctx.CurrentFlow != ControlFlow.Normal) return Value.NullValue;

        if (expr.Operator == "+" && left.Kind == ValueKind.String && right.Kind == ValueKind.String)
        {
            string combined = left.AsString.ToString() + right.AsString.ToString();
            return Value.String(_ctx.Heap.AllocString(combined));
        }

        if (left.Kind == ValueKind.Number && right.Kind == ValueKind.Number)
        {
            double l = left.AsNumber, r = right.AsNumber;
            if (expr.Operator == "/")
            {
                if (r == 0)
                {
                    _ctx.Throw("Division by zero.", expr.Location);
                    return Value.NullValue;
                }
                return Value.Number(l / r);
            }
            return expr.Operator switch
            {
                "+" => Value.Number(l + r),
                "-" => Value.Number(l - r),
                "*" => Value.Number(l * r),
                "%" => Value.Number(l % r),
                "**" => Value.Number(_math.Pow(l, r)),
                "=" => Value.Boolean(l == r),
                "<>" => Value.Boolean(l != r),
                "<" => Value.Boolean(l < r),
                ">" => Value.Boolean(l > r),
                "<=" => Value.Boolean(l <= r),
                ">=" => Value.Boolean(l >= r),
                _ => Value.NullValue,
            };
        }

        if (left.Kind == ValueKind.Boolean && right.Kind == ValueKind.Boolean)
        {
            if (expr.Operator == "AND") return Value.Boolean(left.AsBoolean && right.AsBoolean);
            if (expr.Operator == "OR") return Value.Boolean(left.AsBoolean || right.AsBoolean);
        }

        if (expr.Operator == "=" || expr.Operator == "<>")
        {
            bool eq = ValueUtilities.ValuesEqual(left, right);
            return Value.Boolean(expr.Operator == "=" ? eq : !eq);
        }

        _ctx.Throw($"Binary operator '{expr.Operator}' not supported for types {left.Kind} and {right.Kind}", expr.Location);
        return Value.NullValue;
    }

    private Value EvaluatePostfix(Lang.PostfixExpr expr)
    {
        var target = expr.Operand;
        if (target is Lang.IdentifierExpr id)
        {
            var locals = _ctx.CurrentFrame.Locals;
            Value current = locals.GetValue(id.Name, out bool found);
            if (!found)
            {
                _ctx.Throw($"Undefined variable '{id.Name}'", expr.Location);
                return Value.NullValue;
            }

            if (current.Kind != ValueKind.Number)
            {
                _ctx.Throw("Increment/decrement only supported on numbers", expr.Location);
                return Value.NullValue;
            }

            double newVal = expr.Operator == "++" ? current.AsNumber + 1 : current.AsNumber - 1;
            _ctx.CurrentFrame.Locals[id.Name] = Value.Number(newVal);
            return Value.Number(newVal);
        }

        _ctx.Throw("Increment/decrement only supported on variables", expr.Location);
        return Value.NullValue;
    }
}
