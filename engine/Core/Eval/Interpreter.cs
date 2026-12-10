using System.Collections.Generic;
using Osb.Engine.Core.Collections;
using Osb.Engine.Core.Lang;
using Osb.Engine.Core.Values;
using Osb.Engine.Core.Heap;
using Osb.Engine.Core.Providers;
using Osb.Engine.Core.Host;
#if DIAGNOSTICS || ARRAYTRACE || TEMP_TRACE
using OsbKT;
#endif

namespace Osb.Engine.Core.Eval;

/// <summary>
/// OSLANG interpreter.
/// Evaluates AST nodes using explicit frame stack (no C# exceptions for control flow).
/// Platform services (math, time, random, UTF-8) are injected via provider interfaces.
/// </summary>
public sealed class Interpreter
{
    internal readonly StatementExecutor _statements;
    internal readonly ExpressionEvaluator _expressions;

    internal readonly ExecutionContext _ctx;
    internal readonly StringMap<Lang.FunctionDecl> _functions = new(8, StringComparer.OrdinalIgnoreCase);
    internal readonly StringMap<HeapClass> _classes = new(8, StringComparer.OrdinalIgnoreCase);
    internal readonly StringMap<Lang.EnumDecl> _enums = new(8, StringComparer.OrdinalIgnoreCase);
    internal readonly UsingList _usings = new();
    internal readonly StringMap<NativeFunction> _extensions = new(8, StringComparer.OrdinalIgnoreCase);
    internal readonly ValueMap _globals = new(8, StringComparer.OrdinalIgnoreCase);

    internal readonly IMathProvider _math;
    internal readonly ITimeProvider _time;
    internal readonly IRandomProvider _random;
    internal readonly IUtf8Provider _utf8;

    internal readonly StringMap<int> _enumTypeIndices = new(8, StringComparer.OrdinalIgnoreCase);
    internal readonly StringList _enumNames = new();

    /// <summary>
    /// Roots the currently executing program's AST for the lifetime of the
    /// interpreter. HeapClass.Methods references MethodDecl objects from the
    /// AST; without this keep-alive, the NativeAOT GC may collect them after
    /// Execute's registration loop if the JIT marks the Program parameter as
    /// dead, leaving null entries in HeapClass.Methods and causing page faults
    /// on class instantiation in freestanding builds.
    /// </summary>
    private Lang.Program? _program;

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

    public Interpreter(EngineHeap heap, IHostApi host, IMathProvider math, ITimeProvider time, IRandomProvider random, IUtf8Provider utf8)
    {
        _ctx = new ExecutionContext(heap, host);
        _math = math;
        _time = time;
        _random = random;
        _utf8 = utf8;

        _statements = new StatementExecutor(this);
        _expressions = new ExpressionEvaluator(this);
    }

    public void RegisterFunction(Lang.FunctionDecl fn)
    {
#if DIAGNOSTICS
        DiagPrint("[DIAG] RegisterFunction: " + fn.Name + "\r\n");
#endif
        _functions[fn.Name] = fn;
    }

    public void RegisterClass(HeapClass cls)
    {
#if DIAGNOSTICS
        GCHandle clsHandle = GCHandle.Alloc(cls);
        try
        {
            DiagPrint("[DIAG] RegisterClass: " + cls.Name + " cls=" + ToHex((ulong)GCHandle.ToIntPtr(clsHandle)) + " Methods.Length=" + cls.Methods.Length.ToString() + "\r\n");
        }
        finally
        {
            clsHandle.Free();
        }
        for (int i = 0; i < cls.Methods.Length; i++)
        {
            var m = cls.Methods[i];
            if (m != null)
            {
                GCHandle mHandle = GCHandle.Alloc(m);
                try
                {
                    DiagPrint("[DIAG]   Methods[" + i.ToString() + "]: " + m.Name + " addr=" + ToHex((ulong)GCHandle.ToIntPtr(mHandle)) + "\r\n");
                }
                finally
                {
                    mHandle.Free();
                }
            }
            else
            {
                DiagPrint("[DIAG]   Methods[" + i.ToString() + "]: NULL\r\n");
            }
        }
#endif
        _classes[cls.Name] = cls;
#if DIAGNOSTICS
        // Verify after insertion
        if (_classes.TryGetValue(cls.Name, out var retrieved))
        {
            DiagPrint("[DIAG] RegisterClass: retrieved " + retrieved.Name + " Methods.Length=" + retrieved.Methods.Length.ToString() + "\r\n");
            for (int i = 0; i < retrieved.Methods.Length; i++)
            {
                var m = retrieved.Methods[i];
                DiagPrint("[DIAG]   Retrieved Methods[" + i.ToString() + "]: " + (m?.Name ?? "NULL") + "\r\n");
            }
        }
        else
        {
            DiagPrint("[DIAG] RegisterClass: FAILED to retrieve " + cls.Name + "\r\n");
        }
#endif
    }

    public void RegisterEnum(Lang.EnumDecl en) => _enums[en.Name] = en;
    public void RegisterUsing(Lang.UsingDecl u) => _usings.Add(u);
    public void RegisterExtension(string name, NativeFunction fn) => _extensions[name] = fn;
    public void SetGlobal(string name, Value value) => _globals[name] = value;

    /// <summary>
    /// Executes a program starting from MAIN().
    /// </summary>
    public Value Execute(Lang.Program program)
    {
#if DIAGNOSTICS
        DiagPrint("[DIAG] Execute: start\r\n");
#endif
#if TEMP_TRACE
        Syscall.PrintString("[KISS] Execute: start\r\n");
#endif
        // Root the program AST for the lifetime of this Interpreter so that
        // MethodDecl objects referenced by HeapClass.Methods are not collected
        // by the NativeAOT GC after registration completes.
        _program = program;

        // Freestanding-safe indexed iteration over the program collections.
        var functions = program.Functions;
#if TEMP_TRACE
        Syscall.PrintString("[KISS] Execute: registering functions\r\n");
#endif
        for (int i = 0; i < CollectionIteration.Count(functions); i++) RegisterFunction(CollectionIteration.Get(functions, i));
        var classes = program.Classes;
#if DIAGNOSTICS
        DiagPrint("[DIAG] Execute: registering " + CollectionIteration.Count(classes).ToString() + " classes\r\n");
#endif
#if TEMP_TRACE
        Syscall.PrintString("[KISS] Execute: registering classes\r\n");
#endif
        for (int i = 0; i < CollectionIteration.Count(classes); i++) RegisterClass(CreateHeapClass(CollectionIteration.Get(classes, i)));
        var enums = program.Enums;
#if TEMP_TRACE
        Syscall.PrintString("[KISS] Execute: registering enums\r\n");
#endif
        for (int i = 0; i < CollectionIteration.Count(enums); i++) RegisterEnum(CollectionIteration.Get(enums, i));

        // Built-in KEYCODE enum (PC key codes), used by KISS and other OSLANG programs.
        // Member values are stored as NumberLiteralExpr so EvaluateMemberAccess
        // returns Value.Number(memberValue) — matching Key.KEY (the raw key code).
        var keycodeMembers = new NodeList<Lang.EnumMemberDecl>();
        keycodeMembers.Add(new Lang.EnumMemberDecl("UNKNOWN", new Lang.NumberLiteralExpr(0, SourceLocation.Unknown), SourceLocation.Unknown));
        keycodeMembers.Add(new Lang.EnumMemberDecl("ENTER", new Lang.NumberLiteralExpr(13, SourceLocation.Unknown), SourceLocation.Unknown));
        keycodeMembers.Add(new Lang.EnumMemberDecl("ESC", new Lang.NumberLiteralExpr(27, SourceLocation.Unknown), SourceLocation.Unknown));
        keycodeMembers.Add(new Lang.EnumMemberDecl("BACKSPACE", new Lang.NumberLiteralExpr(8, SourceLocation.Unknown), SourceLocation.Unknown));
        keycodeMembers.Add(new Lang.EnumMemberDecl("TAB", new Lang.NumberLiteralExpr(9, SourceLocation.Unknown), SourceLocation.Unknown));
        keycodeMembers.Add(new Lang.EnumMemberDecl("SPACE", new Lang.NumberLiteralExpr(32, SourceLocation.Unknown), SourceLocation.Unknown));
        keycodeMembers.Add(new Lang.EnumMemberDecl("UP", new Lang.NumberLiteralExpr(101, SourceLocation.Unknown), SourceLocation.Unknown));
        keycodeMembers.Add(new Lang.EnumMemberDecl("DOWN", new Lang.NumberLiteralExpr(102, SourceLocation.Unknown), SourceLocation.Unknown));
        keycodeMembers.Add(new Lang.EnumMemberDecl("RIGHT", new Lang.NumberLiteralExpr(103, SourceLocation.Unknown), SourceLocation.Unknown));
        keycodeMembers.Add(new Lang.EnumMemberDecl("LEFT", new Lang.NumberLiteralExpr(104, SourceLocation.Unknown), SourceLocation.Unknown));
        keycodeMembers.Add(new Lang.EnumMemberDecl("HOME", new Lang.NumberLiteralExpr(105, SourceLocation.Unknown), SourceLocation.Unknown));
        keycodeMembers.Add(new Lang.EnumMemberDecl("END", new Lang.NumberLiteralExpr(106, SourceLocation.Unknown), SourceLocation.Unknown));
        keycodeMembers.Add(new Lang.EnumMemberDecl("PAGEUP", new Lang.NumberLiteralExpr(107, SourceLocation.Unknown), SourceLocation.Unknown));
        keycodeMembers.Add(new Lang.EnumMemberDecl("PAGEDOWN", new Lang.NumberLiteralExpr(108, SourceLocation.Unknown), SourceLocation.Unknown));
        keycodeMembers.Add(new Lang.EnumMemberDecl("DELETE", new Lang.NumberLiteralExpr(109, SourceLocation.Unknown), SourceLocation.Unknown));
        keycodeMembers.Add(new Lang.EnumMemberDecl("F1", new Lang.NumberLiteralExpr(110, SourceLocation.Unknown), SourceLocation.Unknown));
        keycodeMembers.Add(new Lang.EnumMemberDecl("F12", new Lang.NumberLiteralExpr(111, SourceLocation.Unknown), SourceLocation.Unknown));
        RegisterEnum(new Lang.EnumDecl("KEYCODE", keycodeMembers, SourceLocation.Unknown));
        var usings = program.Usings;
#if TEMP_TRACE
        Syscall.PrintString("[KISS] Execute: registering usings\r\n");
#endif
        for (int i = 0; i < CollectionIteration.Count(usings); i++) RegisterUsing(CollectionIteration.Get(usings, i));

        if (!_functions.TryGetValue("MAIN", out var mainFn))
        {
            _ctx.Throw("No MAIN function found", SourceLocation.Unknown);
            return Value.NullValue;
        }

#if DIAGNOSTICS
        DiagPrint("[DIAG] Execute: classes registered, calling MAIN\r\n");
#endif
#if TEMP_TRACE
        Syscall.PrintString("[KISS] Execute: calling MAIN\r\n");
#endif

        // Reference _program to keep it alive as a GC root for the duration of
        // interpretation (see field documentation).
        if (_program == null) throw new InvalidOperationException("program root is null");

#if DIAGNOSTICS
        DiagPrint("[DIAG] Execute: calling MAIN\r\n");
#endif
        return CallFunction(mainFn, [], SourceLocation.Unknown);
    }

    private HeapClass CreateHeapClass(Lang.ClassDecl decl)
    {
#if DIAGNOSTICS
        DiagPrint("[DIAG] CreateHeapClass: " + decl.Name + " members=" + CollectionIteration.Count(decl.Members).ToString() + "\r\n");
#endif
        var baseClasses = decl.BaseClasses;
        var members = decl.Members;
        var baseClass = CollectionIteration.Count(baseClasses) > 0 && _classes.TryGetValue(CollectionIteration.Get(baseClasses, 0), out var baseCls)
            ? baseCls : null;

        var fieldNames = new NodeList<string>();
        var methods = new NodeList<Lang.MethodDecl>();

        for (int mi = 0; mi < CollectionIteration.Count(members); mi++)
        {
            var member = CollectionIteration.Get(members, mi);
            switch (member)
            {
                case Lang.PropertyDecl prop:
                    fieldNames.Add(prop.Name);
#if DIAGNOSTICS
                    DiagPrint("[DIAG]   Field: " + prop.Name + "\r\n");
#endif
                    break;
                case Lang.MethodDecl method:
                    methods.Add(method);
#if DIAGNOSTICS
                    GCHandle mHandle = GCHandle.Alloc(method);
                    try
                    {
                        DiagPrint("[DIAG]   Method: " + method.Name + " addr=" + ToHex((ulong)GCHandle.ToIntPtr(mHandle)) + "\r\n");
                    }
                    finally
                    {
                        mHandle.Free();
                    }
#endif
                    break;
                case Lang.ConstructorDecl ctor:
                    var ctorMethod = new Lang.MethodDecl(
                        ctor.Visibility,
                        "CONSTRUCTOR",
                        ctor.Parameters,
                        ctor.Body,
                        ctor.Location
                    );
                    methods.Add(ctorMethod);
#if DIAGNOSTICS
                    GCHandle ctorHandle = GCHandle.Alloc(ctorMethod);
                    try
                    {
                        DiagPrint("[DIAG]   Constructor->Method: CONSTRUCTOR addr=" + ToHex((ulong)GCHandle.ToIntPtr(ctorHandle)) + "\r\n");
                    }
                    finally
                    {
                        ctorHandle.Free();
                    }
#endif
                    break;
            }
        }

#if DIAGNOSTICS
        DiagPrint("[DIAG] CreateHeapClass: before ToArray fieldCount=" + fieldNames.Count.ToString() + " methodCount=" + methods.Count.ToString() + "\r\n");
        for (int i = 0; i < methods.Count; i++)
        {
            var m = methods[i];
            GCHandle mHandle = GCHandle.Alloc(m);
            try
            {
                DiagPrint("[DIAG]   List[" + i.ToString() + "]: " + m.Name + " addr=" + ToHex((ulong)GCHandle.ToIntPtr(mHandle)) + "\r\n");
            }
            finally
            {
                mHandle.Free();
            }
        }
#endif

        var fieldNamesArray = fieldNames.ToArray();
        var methodsArray = methods.ToArray();

#if DIAGNOSTICS
        DiagPrint("[DIAG] CreateHeapClass: after ToArray fieldNames.Length=" + fieldNamesArray.Length.ToString() + " methods.Length=" + methodsArray.Length.ToString() + "\r\n");
        for (int i = 0; i < methodsArray.Length; i++)
        {
            var m = methodsArray[i];
            if (m != null)
            {
                GCHandle mHandle = GCHandle.Alloc(m);
                try
                {
                    DiagPrint("[DIAG]   Array[" + i.ToString() + "]: " + m.Name + " addr=" + ToHex((ulong)GCHandle.ToIntPtr(mHandle)) + "\r\n");
                }
                finally
                {
                    mHandle.Free();
                }
            }
            else
            {
                DiagPrint("[DIAG]   Array[" + i.ToString() + "]: NULL\r\n");
            }
        }
#endif

        var heapClass = _ctx.Heap.AllocClass(decl.Name, baseClass, fieldNamesArray, methodsArray);
#if DIAGNOSTICS
        DiagPrint("[DIAG] CreateHeapClass: returned heapClass=" + heapClass.Name + " Methods.Length=" + heapClass.Methods.Length.ToString() + "\r\n");
        for (int i = 0; i < heapClass.Methods.Length; i++)
        {
            var m = heapClass.Methods[i];
            DiagPrint("[DIAG]   HeapClass.Methods[" + i.ToString() + "]: " + (m?.Name ?? "NULL") + "\r\n");
        }
#endif
        return heapClass;
    }

    internal Value CallFunction(Lang.FunctionDecl fn, IReadOnlyList<Value> args, SourceLocation location)
    {
#if TEMP_TRACE
        Syscall.PrintString("[KISS] CallFunction: start fn=");
        Syscall.PrintString(fn.Name);
        Syscall.PrintString("\r\n");
#endif
        var parameters = fn.Parameters;
#if TEMP_TRACE
        Syscall.PrintString("[KISS] CallFunction: got parameters\r\n");
#endif
        var body = fn.Body;
#if TEMP_TRACE
        Syscall.PrintString("[KISS] CallFunction: got body\r\n");
#endif
        int argCount = CollectionIteration.Count(args);
        int paramCount = CollectionIteration.Count(parameters);
        if (argCount != paramCount)
        {
            _ctx.Throw($"Function '{fn.Name}' expects {paramCount} arguments, got {argCount}", location);
            return Value.NullValue;
        }

        var frame = new Frame(fn);
#if TEMP_TRACE
        Syscall.PrintString("[KISS] CallFunction: frame created\r\n");
#endif
        for (int i = 0; i < paramCount; i++)
        {
            frame.Locals[CollectionIteration.Get(parameters, i).Name] = CollectionIteration.Get(args, i);
        }

        _ctx.PushFrame(frame);
        _ctx.CurrentFlow = ControlFlow.Normal;

        for (int si = 0; si < CollectionIteration.Count(body); si++)
        {
#if TEMP_TRACE
            Syscall.PrintString("[KISS] CallFunction: executing statement\r\n");
#endif
            _statements.Execute(CollectionIteration.Get(body, si));
            if (_ctx.CurrentFlow != ControlFlow.Normal)
                break;
        }

        var retVal = _ctx.ReturnValue;
        _ctx.ReturnValue = Value.NullValue;
        _ctx.PopFrame();
        // Preserve a pending exception so the caller's control-flow guard propagates it.
        // Only normalize Return/Break/Continue/Normal; never swallow an Exception.
        if (_ctx.CurrentFlow != ControlFlow.Exception)
            _ctx.CurrentFlow = ControlFlow.Normal;

        return retVal;
    }

    internal Value CallMethod(HeapObject instance, Lang.MethodDecl method, IReadOnlyList<Value> args, SourceLocation location)
    {
#if DIAGNOSTICS
        DiagPrint("[DIAG] CallMethod: " + method.Name + " instance=" + instance.ToString() + "\r\n");
#endif
#if TEMP_TRACE
        Syscall.PrintString("[KISS] CallMethod enter ");
        Syscall.PrintString(method.Name);
        Syscall.PrintString(" alloc=");
        Syscall.PrintString(ToHex(OsbMain.OsbNative.osb_tls_get_alloc()));
        Syscall.PrintString("\r\n");
#endif
        var parameters = method.Parameters;
        var body = method.Body;
        int argCount = CollectionIteration.Count(args);
        int paramCount = CollectionIteration.Count(parameters);
        if (argCount != paramCount)
        {
            _ctx.Throw($"Method '{method.Name}' expects {paramCount} arguments, got {argCount}", location);
            return Value.NullValue;
        }

        var fn = new Lang.FunctionDecl(method.Name, method.Parameters, method.Body, location);

        var frame = new Frame(fn, instance);
        for (int i = 0; i < paramCount; i++)
        {
            frame.Locals[CollectionIteration.Get(parameters, i).Name] = CollectionIteration.Get(args, i);
        }

        _ctx.PushFrame(frame);
        _ctx.CurrentFlow = ControlFlow.Normal;

        for (int si = 0; si < CollectionIteration.Count(body); si++)
        {
            _statements.Execute(CollectionIteration.Get(body, si));
            if (_ctx.CurrentFlow != ControlFlow.Normal)
                break;
        }

        var retVal = _ctx.ReturnValue;
        _ctx.ReturnValue = Value.NullValue;
        _ctx.PopFrame();
        if (_ctx.CurrentFlow != ControlFlow.Exception)
            _ctx.CurrentFlow = ControlFlow.Normal;
#if TEMP_TRACE
        Syscall.PrintString("[KISS] CallMethod exit ");
        Syscall.PrintString(method.Name);
        Syscall.PrintString(" kind=");
        Syscall.PrintString(retVal.Kind.ToString());
        Syscall.PrintString(" alloc=");
        Syscall.PrintString(ToHex(OsbMain.OsbNative.osb_tls_get_alloc()));
        Syscall.PrintString("\r\n");
#endif
        return retVal;
    }

    /// <summary>
    /// Current interpreter control-flow state. Exception indicates a runtime error
    /// is pending and has not been consumed by a TRY/CATCH.
    /// </summary>
    public ControlFlow CurrentFlow => _ctx.CurrentFlow;

    /// <summary>
    /// The pending exception value, or NullValue when none is pending.
    /// </summary>
    public Value CurrentException => _ctx.CurrentException;

    /// <summary>
    /// The pending exception message, or null when none is pending.
    /// </summary>
    public string? CurrentExceptionMessage => _ctx.CurrentExceptionMessage;

    /// <summary>
    /// The source location of the pending exception, or Unknown when none is pending.
    /// </summary>
    public SourceLocation ExceptionLocation => _ctx.ExceptionLocation;

    internal Value Evaluate(Lang.Expr expr) => _expressions.Evaluate(expr);

    public void AssignToTarget(Lang.AssignTarget target, Value value)
    {
        switch (target)
        {
            case Lang.VariableTarget vt:
                if (_ctx.CurrentFrame.Locals.ContainsKey(vt.Name))
                {
                    _ctx.CurrentFrame.Locals[vt.Name] = value;
                }
                else if (!TrySetCurrentProperty(vt.Name, value))
                {
                    _ctx.CurrentFrame.Locals[vt.Name] = value;
                }
                break;
            case Lang.IndexTarget it:
            {
                var arr = Evaluate(it.Array);
                var idx = Evaluate(it.Index);
                if (arr.Kind == ValueKind.Array && idx.Kind == ValueKind.Number)
                {
                    int i = (int)idx.AsNumber;
                    if (i >= 0 && i < arr.AsArray.Length)
                    {
#if DIAGNOSTICS || ARRAYTRACE
                        DiagPrint("[TRACE] AssignIdx arrLen=" + arr.AsArray.Length +
                                  " i=" + i + " value=" + value.Kind + "/" + value.ToString() +
                                  " old=" + arr.AsArray.Items[i].Kind + "/" + arr.AsArray.Items[i].ToString() + "\r\n");
#endif
                        ValueArrayStore.Set(arr.AsArray.Items, i, value._kind, value._payload, value._heapRef);
#if DIAGNOSTICS || ARRAYTRACE
                        DiagPrint("[TRACE] AssignIdx after arrLen=" + arr.AsArray.Length +
                                  " item0=" + arr.AsArray.Items[0].Kind + "/" + arr.AsArray.Items[0].ToString() +
                                  " itemi=" + arr.AsArray.Items[i].Kind + "/" + arr.AsArray.Items[i].ToString() + "\r\n");
#endif
                    }
                }
                break;
            }
            case Lang.MemberTarget mt:
                var obj = Evaluate(mt.Object);
                if (obj.Kind == ValueKind.Object)
                    obj.AsObject.TrySetFieldComponents(mt.MemberName, value._kind, value._payload, value._heapRef);
                break;
        }
    }

    internal bool TryGetCurrentProperty(string name, out Value value)
    {
        var current = _ctx.CurrentFrame.ThisObject;
        if (current != null)
        {
            value = current.GetFieldValue(name, out bool found);
            if (found) return true;
        }

        value = Value.NullValue;
        return false;
    }

    private bool TrySetCurrentProperty(string name, Value value)
    {
        var current = _ctx.CurrentFrame.ThisObject;
        return current != null && current.TrySetFieldComponents(name, value._kind, value._payload, value._heapRef);
    }

    public static bool IsTruthy(Value value) => ValueUtilities.IsTruthy(value);

    public string ToDisplayString(Value value) => ValueUtilities.ToDisplayString(this, value);
}
