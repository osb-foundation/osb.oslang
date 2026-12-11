using Osb.OSLang.Runtime;

// Host-side entry point for the FormatU64Hex regression test.
// Exercises the actual production FormatU64Hex implementation from
// OsbRuntimeExports.cs (not a copy). Returns the test result as the
// process exit code: 0 = all pass, nonzero = failure count.
return OsbRuntimeExports.TestFormatU64Hex();
