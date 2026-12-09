using Osb.Engine.Core.Collections;
using Osb.Engine.Core.Lang;
using Osb.Engine.Core.Values;
using Osb.Engine.Core.Heap;
using Osb.Engine.Core.Host;

namespace Osb.Engine.Core.Eval;

/// <summary>
/// Interpreter control flow results.
/// </summary>
public enum ControlFlow
{
    Normal,
    Return,
    Break,
    Continue,
    Exception,
    OOM,
}

/// <summary>
/// Interpreter execution state.
/// </summary>
public sealed class ExecutionContext
{
    public readonly EngineHeap Heap;
    public readonly IHostApi Host;
    public readonly FrameStack Frames = new();
    public readonly ValueArray Globals = new(); // GLOBAL variables
    public Value CurrentException;
    public string CurrentExceptionMessage;
    public SourceLocation ExceptionLocation;
    public ControlFlow CurrentFlow = ControlFlow.Normal;
    private HeapObject? _returnHeapRef;
    private ulong _returnPayload;
    private ValueKind _returnKind;
    public Value ReturnValue
    {
        get => new Value(_returnKind, _returnPayload, _returnHeapRef);
        set
        {
            _returnHeapRef = value._heapRef;
            _returnPayload = value._payload;
            _returnKind = value._kind;
        }
    }
    public int LoopDepth = 0;
    public bool InSwitch = false;

    public ExecutionContext(EngineHeap heap, IHostApi host)
    {
        Heap = heap;
        Host = host;
    }

    public void PushFrame(Frame frame) => Frames.Push(frame);
    public Frame PopFrame() => Frames.Pop();
    public Frame CurrentFrame => Frames.Current;

    public void Throw(string message, SourceLocation location)
    {
        CurrentException = Value.String(Heap.AllocString(message));
        CurrentExceptionMessage = message;
        ExceptionLocation = location;
        CurrentFlow = ControlFlow.Exception;
    }

    /// <summary>
    /// Records a non-throwing allocation failure (OSB Card 24 Route C). The
    /// JIT failure path returns NULL; the owner of the allocation calls this
    /// after observing the NULL. No exception is thrown and nothing is
    /// allocated here.
    /// </summary>
    public void SignalOom(string message)
    {
        OomMessage = message;
        CurrentFlow = ControlFlow.OOM;
    }

    public string OomMessage;
}

/// <summary>
/// Stack frame for function/method execution.
/// </summary>
public sealed class Frame
{
    public readonly Lang.FunctionDecl Function;
    public readonly HeapObject? ThisObject; // ME for methods, null for functions
    public readonly Value Base; // BASE for constructors
    public readonly ValueMap Locals = new(8, StringComparer.OrdinalIgnoreCase);
    public int InstructionPointer = 0;
    public int LoopDepth = 0;
    public bool InTry = false;
    public int TryCatchFrameIndex = -1;

    public Frame(Lang.FunctionDecl function, HeapObject? thisObject = null, Value baseRef = default)
    {
        Function = function;
        ThisObject = thisObject;
        Base = baseRef;
    }
}
