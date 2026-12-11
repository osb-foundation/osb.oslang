// Stub for the NativeAOT RuntimeExportAttribute, which is only recognized by ILC.
// Included so OsbRuntimeExports.cs (production source) compiles in a regular
// host-side .NET build for test purposes. This attribute has no effect outside
// of NativeAOT compilation and is never reflected upon by the host test.
namespace System.Runtime
{
    [AttributeUsage(AttributeTargets.Method)]
    internal sealed class RuntimeExportAttribute : Attribute
    {
        public RuntimeExportAttribute(string entryPoint) { }
    }
}
