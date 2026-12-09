using Osb.Engine.Core.Values;

using Osb.Engine.Core.Eval;
using System.Collections;
using System.Collections.Generic;

namespace Osb.Engine.Core.Collections;

/// <summary>
/// Freestanding dynamic array for Value objects.
/// No BCL dependencies. Stores values in platform memory via EngineHeap.
/// </summary>
public sealed class ValueArray : IReadOnlyList<Value>
{
    // Wrap Value structs in reference objects. Freestanding NativeAOT can
    // misread struct elements in managed arrays; reference slots preserve the
    // complete Value tag and payload across argument-list storage.
    private sealed class Slot
    {
        public readonly ValueKind Kind;
        public readonly ulong Payload;
        public readonly HeapObject? HeapRef;

        public Slot(ValueKind kind, ulong payload, HeapObject? heapRef)
        {
            Kind = kind;
            Payload = payload;
            HeapRef = heapRef;
        }

        public Value ToValue() => Value.Make(Kind, Payload, HeapRef);
    }

    private Slot?[] _items;
    private int _count;

    public ValueArray(int initialCapacity = 4)
    {
        _items = new Slot?[initialCapacity];
        _count = 0;
    }

    public int Count => _count;
    public Value GetValue(int index)
    {
        if ((uint)index >= (uint)_count) throw new IndexOutOfRangeException();
        return _items[index]!.ToValue();
    }

    public Value this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count) throw new IndexOutOfRangeException();
            return _items[index]!.ToValue();
        }
        set
        {
            SetComponents(index, value._kind, value._payload, value._heapRef);
        }
    }

    public void SetComponents(int index, ValueKind kind, ulong payload, HeapObject? heapRef)
    {
        if ((uint)index >= (uint)_count) throw new IndexOutOfRangeException();
        _items[index] = new Slot(kind, payload, heapRef);
    }

    public void Add(Value item)
    {
        if (_count == _items.Length) Grow();
        _items[_count++] = new Slot(item._kind, item._payload, item._heapRef);
    }

    public void AddComponents(ValueKind kind, ulong payload, HeapObject? heapRef)
    {
        if (_count == _items.Length) Grow();
        _items[_count++] = new Slot(kind, payload, heapRef);
    }

    public void AddRange(ValueArray other)
    {
        EnsureCapacity(_count + other._count);
        for (int i = 0; i < other._count; i++)
            _items[_count + i] = new Slot(other._items[i]!.Kind, other._items[i]!.Payload, other._items[i]!.HeapRef);
        _count += other._count;
    }

    public void Clear()
    {
        // Don't zero out for performance - count is authoritative
        _count = 0;
    }

    public bool RemoveAt(int index)
    {
        if ((uint)index >= (uint)_count) return false;
        _count--;
        if (index < _count)
        {
            // Manual copy: System.Array.Copy is unreliable in freestanding NativeAOT.
            for (int i = index; i < _count; i++)
                _items[i] = _items[i + 1];
        }
        _items[_count] = null;
        return true;
    }

    public int IndexOf(Value item)
    {
        for (int i = 0; i < _count; i++)
            if (ValueUtilities.ValuesEqual(_items[i]!.ToValue(), item))
                return i;
        return -1;
    }

    public bool Contains(Value item) => IndexOf(item) >= 0;

    public Value[] ToArray()
    {
        var result = new Value[_count];
        for (int i = 0; i < _count; i++)
        {
            var slot = _items[i]!;
            ValueArrayStore.Set(result, i, slot.Kind, slot.Payload, slot.HeapRef);
        }
        return result;
    }

    public void EnsureCapacity(int capacity)
    {
        if (capacity > _items.Length) GrowTo(capacity);
    }

    private void Grow()
    {
        int newCapacity = _items.Length == 0 ? 4 : _items.Length * 2;
        GrowTo(newCapacity);
    }

    private void GrowTo(int capacity)
    {
        var newItems = new Slot?[capacity];
        // Manual copy: System.Array.Copy is unreliable in freestanding NativeAOT.
        for (int i = 0; i < _count; i++)
            newItems[i] = _items[i];
        _items = newItems;
    }

    public struct Enumerator : IEnumerator<Value>
    {
        private readonly ValueArray _array;
        private int _index;

        public Enumerator(ValueArray array) { _array = array; _index = 0; }

        public bool MoveNext() => _index < _array._count;
        public Value Current => _array._items[_index]!.ToValue();
        object IEnumerator.Current => Current;
        public void Reset() => _index = 0;
        public void Dispose() { }
    }

    public Enumerator GetEnumerator() => new Enumerator(this);

    IEnumerator<Value> IEnumerable<Value>.GetEnumerator() => GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
