// Card 2.6 spike - reproducible freestanding NativeAOT array/reference storage probe.
//
// Purpose: determine whether the OSB freestanding NativeAOT runtime can store and
// retrieve object references and non-zero numeric values in arrays, and isolate the
// exact layer where the OSLANG "variables read back as NULL" symptom originates.
//
// Result (see O8.25 Card 2.6 report): arrays of int/ulong/bool/string/object all
// round-trip correctly, including reference identity. The defect is NOT array or
// reference storage. It is the ILC freestanding out-parameter copy of a >24-byte
// struct that contains a reference: only the first 24 bytes are copied, so a field
// at offset >= 24 is lost. The OSLANG Value struct places its 1-byte _kind at
// offset 24, so ValueMap.TryGetValue(key, out Value) returns Kind=Null while the
// indexer (which returns the full struct via the caller's return buffer) works.
//
// Build/run: engine/Probe/Freestanding/build-arraystorageprobe.sh, then stage the
// produced .EXE into the OSB image and run it (see the report).
//
// No BCL; MiniCoreLib + osbkt only. No Engine.Core dependency (keeps the repro
// minimal and independent of the interpreter).

using System;
using OsbKT;

namespace Osb.Probe.Freestanding;

internal static unsafe class ArrayStorageProbe
{
    private const ulong HeapBase = 0x2108000;
    private const ulong HeapLimit = 0x2200000;

    private static int _pass;
    private static int _fail;

    [System.Runtime.InteropServices.DllImport("osbnative")]
    private static extern void osb_tls_set_alloc(ulong v);
    [System.Runtime.InteropServices.DllImport("osbnative")]
    private static extern void osb_tls_set_limit(ulong v);

    private static void Out(string s) => Syscall.PrintString(s);
    private static void Ch(char c) => Syscall.PutChar(c);

    private static void Num(int n)
    {
        if (n == 0) { Ch('0'); return; }
        var buf = stackalloc char[12];
        int i = 0; int v = n;
        while (v > 0) { buf[i++] = (char)('0' + v % 10); v /= 10; }
        for (int j = i - 1; j >= 0; j--) Ch(buf[j]);
    }

    private static void Section(string s) { Out("--- "); Out(s); Out(" ---\r\n"); }

    private static void Check(string name, bool ok)
    {
        if (ok) { _pass++; Out("  PASS: "); Out(name); Out("\r\n"); }
        else { _fail++; Out("  FAIL: "); Out(name); Out("\r\n"); }
    }

    private static void TestInt()
    {
        Section("int[]");
        int[] a = new int[4];
        Check("int default zero", a[0]==0 && a[1]==0 && a[2]==0 && a[3]==0);
        a[0]=42; a[1]=-7; a[2]=123456; a[3]=0;
        Check("int non-zero", a[0]==42 && a[1]==-7 && a[2]==123456 && a[3]==0);
        a[0]=99;
        Check("int overwrite", a[0]==99);
    }

    private static void TestULong()
    {
        Section("ulong[]");
        ulong[] a = new ulong[4];
        Check("ulong default zero", a[0]==0 && a[1]==0 && a[2]==0 && a[3]==0);
        a[0]=42; a[1]=0xDEADBEEFUL; a[2]=ulong.MaxValue; a[3]=0;
        Check("ulong non-zero", a[0]==42 && a[1]==0xDEADBEEFUL && a[2]==ulong.MaxValue && a[3]==0);
        a[1]=7;
        Check("ulong overwrite", a[1]==7);
    }

    private static void TestBool()
    {
        Section("bool[]");
        bool[] a = new bool[4];
        Check("bool default false", !a[0]&&!a[1]&&!a[2]&&!a[3]);
        a[0]=true; a[1]=false; a[2]=true; a[3]=true;
        Check("bool store", a[0]&&!a[1]&&a[2]&&a[3]);
        a[1]=true;
        Check("bool overwrite", a[1]);
    }

    private static void TestString()
    {
        Section("string[]");
        string[] a = new string[3];
        Check("string default null", a[0]==null && a[1]==null && a[2]==null);
        a[0]="one"; a[1]="two"; a[2]="three";
        Check("string store", a[0]=="one" && a[1]=="two" && a[2]=="three");
        a[1]="TWO";
        Check("string overwrite", a[1]=="TWO");
    }

    private static void TestObject()
    {
        Section("object[]");
        object[] a = new object[4];
        Check("object default null", a[0]==null && a[1]==null && a[2]==null && a[3]==null);
        object o1 = new object();
        object o2 = "hello";
        object o3 = 42;
        a[0]=o1; a[1]=o2; a[2]=o3; a[3]=null;
        Check("object ref identity new", (a[0] == o1));
        Check("object ref identity string", (a[1] == o2));
        Check("object ref identity boxed", (a[2] == o3));
        Check("object null preserved", a[3]==null);
        Check("object boxed int type", a[2] is int);
        a[0]=o2;
        Check("object overwrite", (a[0] == o2));
    }

    private static void TestRepeated()
    {
        Section("repeated");
        int[] a = new int[8];
        bool ok = true;
        for (int r=0;r<50 && ok;r++)
        {
            for (int i=0;i<8;i++) a[i]=r*8+i;
            for (int i=0;i<8;i++) if (a[i]!=r*8+i) { ok=false; break; }
        }
        Check("repeated int 50x", ok);

        object[] o = new object[8];
        var objs = new object[8];
        for (int i=0;i<8;i++) objs[i]=new object();
        ok = true;
        for (int r=0;r<50 && ok;r++)
        {
            for (int i=0;i<8;i++) o[i]=objs[i];
            for (int i=0;i<8;i++) if (!(o[i] == objs[i])) { ok=false; break; }
        }
        Check("repeated object 50x", ok);
    }

    // ---- Out-parameter large-struct copy defect (the actual root cause) ----

    // Value-shape: readonly struct, 1-byte enum kind, ulong, object ref, int, int.
    // ILC lays this out with kind at offset 24 (sizeof 32). The freestanding out
    // copy only transfers 24 bytes, so kind is lost.
    private enum VK : byte { Null=0, Boolean, Number, String }
    private readonly struct ValueShape
    {
        public readonly VK kind;
        public readonly ulong payload;
        public readonly object heapRef;
        public readonly int a1;
        public readonly int a2;
        public ValueShape(VK k, ulong p, object h, int x, int y) { kind=k; payload=p; heapRef=h; a1=x; a2=y; }
    }
    private static ValueShape MakeValueShape(int i) => new ValueShape((VK)i, (ulong)i, null, i, i);
    private static bool TryValueShape(int i, out ValueShape v) { v = MakeValueShape(i); return true; }

    private static void TestValueShapeOut()
    {
        Section("Value-shape readonly struct out (kind at offset 24)");
        ValueShape v;
        bool f = TryValueShape(5, out v);
        Check("found", f);
        Check("payload (offset 8) copied", v.payload==5);
        Check("kind (offset 24) DROPPED -> FAIL expected", v.kind==VK.String);
        ValueShape g = MakeValueShape(7);
        Check("direct return kind ok", g.kind==(VK)7);
    }

    // 24-byte struct with a reference, kind at offset 16 (within copied 24 bytes).
    private readonly struct SmallRef
    {
        public readonly object r;
        public readonly ulong a;
        public readonly byte kind;
        public SmallRef(object r, ulong a, byte k) { this.r=r; this.a=a; kind=k; }
    }
    private static bool TrySmallRef(out SmallRef v) { v = new SmallRef(new object(), 7, 9); return true; }

    private static void TestSmallRefOut()
    {
        Section("24-byte ref struct out (kind at offset 16)");
        SmallRef v;
        bool f = TrySmallRef(out v);
        Check("found", f);
        Check("a copied", v.a==7);
        Check("kind (offset 16) copied", v.kind==9);
        Check("ref nonnull", v.r != null);
    }

    public static void Main()
    {
        osb_tls_set_alloc(HeapBase);
        osb_tls_set_limit(HeapLimit);

        Out("=== Card 2.6 Freestanding Array/Reference Storage Probe ===\r\n");
        TestInt();
        TestULong();
        TestBool();
        TestString();
        TestObject();
        TestRepeated();
        TestValueShapeOut();
        TestSmallRefOut();
        Out("=== "); Num(_pass); Out(" passed, "); Num(_fail); Out(" failed ===\r\n");
        Syscall.Exit(_fail==0 ? 0 : 1);
    }
}