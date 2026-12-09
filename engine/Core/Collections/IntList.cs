namespace Osb.Engine.Core.Collections;

/// <summary>
/// Freestanding dynamic array for integers.
/// No BCL dependencies. Used for code point offsets in HeapString.
/// </summary>
public sealed class IntList
{
    private int[] _items;
    private int _count;

    public IntList(int initialCapacity = 4)
    {
        _items = new int[initialCapacity];
        _count = 0;
    }

    public int Count => _count;
    public int this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count) throw new IndexOutOfRangeException();
            return _items[index];
        }
        set
        {
            if ((uint)index >= (uint)_count) throw new IndexOutOfRangeException();
            _items[index] = value;
        }
    }

    public void Add(int item)
    {
        if (_count == _items.Length)
        {
            int[] grown = Grow();
            if (grown == null)
            {
                // OSB Card 24 Route C: the JIT newarr failure path returned
                // NULL. Record the non-throwing OOM and do not expose a
                // partially grown list or write past the old capacity.
                Osb.Engine.Core.Heap.OomSignal.Mark();
                return;
            }
            _items = grown;
        }
        _items[_count++] = item;
    }

    public void Clear()
    {
        _count = 0;
    }

    public int[] ToArray()
    {
        var result = new int[_count];
        // Manual copy: System.Array.Copy is unreliable in the freestanding
        // NativeAOT path (it dropped elements / copied zero bytes).
        for (int i = 0; i < _count; i++)
            result[i] = _items[i];
        return result;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private int[] Grow()
    {
        int newCapacity = _items.Length == 0 ? 4 : _items.Length * 2;
        var newItems = new int[newCapacity];
        // Manual copy: System.Array.Copy is unreliable in the freestanding
        // NativeAOT path (it dropped elements / copied zero bytes).
        for (int i = 0; i < _count; i++)
            newItems[i] = _items[i];
        return newItems;
    }
}