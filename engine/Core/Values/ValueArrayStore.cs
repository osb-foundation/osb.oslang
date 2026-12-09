using System.Runtime.CompilerServices;

namespace Osb.Engine.Core.Values;

/// <summary>
/// Isolated, non-inlined element store for <see cref="Value"/> arrays.
///
/// In the freestanding NativeAOT build the code generator has been observed to
/// drop the 24-byte tail of a <see cref="Value"/> (the <c>_kind</c> tag at
/// offset 16) when a 24-byte <see cref="Value"/> crosses a call boundary or is
/// stored through a by-value helper. The payload and heap reference survive, so
/// the element reads back as Null while the source value is still correct.
///
/// Taking the components separately avoids the 24-byte struct parameter: the
/// helper constructs the complete tagged value locally and stores it in one
/// non-inlined call. The <see cref="Value"/> layout, tag semantics, heap
/// reference, and allocation behavior are unchanged.
/// </summary>
internal static class ValueArrayStore
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Set(Value[] items, int index, ValueKind kind, ulong payload, HeapObject? heapRef)
    {
        items[index] = new Value(kind, payload, heapRef);
    }
}