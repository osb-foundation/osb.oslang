// OSB Card 24 Route C — non-allocating OOM signal.
//
// The JIT inserts a null check after heap newarr calls. When the allocation
// helper returns NULL, the generated failure block returns NULL (reference
// returns) or, for out-of-scope void/constructor sites, does not emit a check.
// The OSLANG caller that owns the allocation observes the NULL and marks this
// static flag. The flag is a single bool: it allocates nothing, throws nothing,
// and does not depend on a fixed address. The interpreter checks it after each
// statement and stops the current operation with ControlFlow.OOM.
namespace Osb.Engine.Core.Heap;

public static class OomSignal
{
    public static volatile bool Oom;

    public static void Mark() => Oom = true;

    public static bool IsSet() => Oom;

    public static void Clear() => Oom = false;
}