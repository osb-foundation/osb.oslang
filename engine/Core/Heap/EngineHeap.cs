using System;
using Osb.Engine.Core.Lang;
using Osb.Engine.Core.Providers;
using Osb.Engine.Core.Values;
#if DIAGNOSTICS || TEMP_TRACE
using OsbKT;
#endif

namespace Osb.Engine.Core.Heap;

/// <summary>
/// Engine heap with bump allocator for platform memory.
/// Managed object lifetime is owned by the runtime GC (NativeAOT or CLR).
/// EngineHeap no longer performs independent mark-sweep collection.
/// </summary>
public sealed class EngineHeap : IDisposable
{
    private readonly IMemoryProvider _memoryProvider;
    private int _bumpPtr;
    private readonly int _regionSize;

    private int _allocCount;
    private int _gcCycles;

    public EngineHeap(IMemoryProvider memoryProvider)
    {
        _memoryProvider = memoryProvider;
        _regionSize = memoryProvider.RegionSize;
        _bumpPtr = 0;
    }

    public int UsedBytes => (int)(_memoryProvider.TlsAllocPtr - (ulong)_memoryProvider.BaseAddress);
    public int CapacityBytes => _regionSize;
    public int FreeBytes => (int)(_memoryProvider.TlsAllocLimit - _memoryProvider.TlsAllocPtr);
    public int AllocCount => _allocCount;
    public int FreedCount => 0; // NativeAOT/CLR GC reclaims; EngineHeap does not sweep
    public int GcCycles => _gcCycles;

#if TEMP_TRACE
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

#if DIAGNOSTICS || TEMP_TRACE
    private static void DiagPrint(string s)
    {
        if (s == null || s.Length == 0) return;
        Syscall.PrintString(s);
    }

    private static void DiagPrintPtr(string prefix, object obj)
    {
        if (obj == null)
        {
            DiagPrint(prefix + " NULL\r\n");
        }
        else
        {
            // Use GCHandle to get a stable address
            GCHandle handle = GCHandle.Alloc(obj);
            try
            {
                DiagPrint(prefix + " " + ToHex((ulong)GCHandle.ToIntPtr(handle)) + "\r\n");
            }
            finally
            {
                handle.Free();
            }
        }
    }
#endif

    public T Allocate<T>(Func<T> factory) where T : HeapObject
    {
#if DIAGNOSTICS || TEMP_TRACE
        DiagPrint("[DIAG] EngineHeap.Allocate: entering\r\n");
#endif
#if TEMP_TRACE
        Syscall.PrintString("[KISS] Heap.Allocate entering alloc=");
        Syscall.PrintString(ToHex(OsbMain.OsbNative.osb_tls_get_alloc()));
        Syscall.PrintString("\r\n");
#endif
        T obj = factory();
#if TEMP_TRACE
        Syscall.PrintString("[KISS] Heap.Allocate result=");
        Syscall.PrintString(obj == null ? "NULL\r\n" : "OK\r\n");
        Syscall.PrintString("[KISS] Heap.Allocate after alloc=");
        Syscall.PrintString(ToHex(OsbMain.OsbNative.osb_tls_get_alloc()));
        Syscall.PrintString("\r\n");
#endif
        if (obj == null)
        {
            throw new OutOfMemoryException("Heap allocation failed: allocator returned a null object.");
        }
        _allocCount++;
#if DIAGNOSTICS
        DiagPrint("[DIAG] EngineHeap.Allocate: obj=" + obj.GetType().Name + " count=" + _allocCount.ToString() + "\r\n");
#endif
        return obj;
    }

    public HeapString AllocString(string text)
    {
#if DIAGNOSTICS
        DiagPrint("[DIAG] EngineHeap.AllocString: text=" + text + "\r\n");
#endif
        return Allocate(() => new HeapString(text));
    }

    public HeapArray AllocArray(int capacity)
    {
#if DIAGNOSTICS
        DiagPrint("[DIAG] EngineHeap.AllocArray: capacity=" + capacity.ToString() + "\r\n");
#endif
        return Allocate(() => new HeapArray(capacity));
    }

    public HeapClass AllocClass(string name, HeapClass? baseClass, string[] fieldNames, Lang.MethodDecl[] methods)
    {
#if DIAGNOSTICS
        DiagPrint("[DIAG] EngineHeap.AllocClass: name=" + name + " baseClass=" + (baseClass?.Name ?? "null") + " fieldCount=" + fieldNames.Length.ToString() + " methodCount=" + methods.Length.ToString() + "\r\n");
        for (int i = 0; i < methods.Length; i++)
        {
            var m = methods[i];
            DiagPrint("[DIAG]   Method[" + i.ToString() + "]: " + (m?.Name ?? "NULL"));
            if (m != null)
            {
                GCHandle handle = GCHandle.Alloc(m);
                try
                {
                    DiagPrint(" addr=" + ToHex((ulong)GCHandle.ToIntPtr(handle)) + "\r\n");
                }
                finally
                {
                    handle.Free();
                }
            }
            else
            {
                DiagPrint("\r\n");
            }
        }
#endif
        return Allocate(() => new HeapClass(name, baseClass, fieldNames, methods));
    }

    public HeapClosure AllocClosure(Lang.FunctionDecl function, Value[] captured)
    {
#if DIAGNOSTICS
        DiagPrint("[DIAG] EngineHeap.AllocClosure: function=" + function.Name + " captured=" + captured.Length.ToString() + "\r\n");
#endif
        return Allocate(() => new HeapClosure(function, captured));
    }

    public HeapObjectInstance AllocObject(HeapClass classDef)
    {
#if DIAGNOSTICS
        DiagPrint("[DIAG] EngineHeap.AllocObject: class=" + classDef.Name + "\r\n");
#endif
        return Allocate(() => new HeapObjectInstance(classDef));
    }

    /// <summary>
    /// Triggers garbage collection. In Hosted, invokes CLR GC.
    /// In NativeAOT, invokes the NativeAOT GC.
    /// EngineHeap no longer performs independent mark-sweep collection.
    /// </summary>
    public int Collect()
    {
        _gcCycles++;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return 0;
    }

    /// <summary>
    /// No-op: NativeAOT/CLR GC tracks managed references automatically.
    /// EngineHeap no longer maintains a separate root table.
    /// </summary>
    public void AddRoot(Value value) { }

    /// <summary>
    /// No-op: NativeAOT/CLR GC tracks managed references automatically.
    /// </summary>
    public void RemoveRoot(Value value) { }

    public void Dispose()
    {
        _memoryProvider.Reset();
        _bumpPtr = 0;
        _allocCount = 0;
    }
}
