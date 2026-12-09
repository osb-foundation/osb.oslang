#!/usr/bin/env bash
# Diagnostic build for OSLANG freestanding NativeAOT with array-literal/assignment traces.
# Produces OSLANG-ARRAYTRACE.EXE in the diag-build output directory.
# Does not overwrite the production OSLANG.EXE and does not enable the pre-existing
# DIAGNOSTICS/TEMP_TRACE host code, so this build is production-equivalent plus the
# small ARRAYTRACE prints only.

set -euo pipefail

ROOT="$(cd "$(dirname "$0")" && pwd)"
HOST_ROOT="$(cd "$ROOT/.." && pwd)"
ENGINE_ROOT="$(cd "$HOST_ROOT/.." && pwd)"
OSB_ROOT="$(cd "$ENGINE_ROOT/../../.." && pwd)"
OBJ="${TMPDIR:-/tmp}/osb1410-oslang-arraytrace"
OUT_EXE="$ROOT/OSLANG-ARRAYTRACE.EXE"
DLL="$HOST_ROOT/bin/Release/net10.0/OSLANG.dll"

ILC="$(ls -1d "$HOME"/.nuget/packages/runtime.linux-x64.microsoft.dotnet.ilcompiler/10.0.11/tools/ilc 2>/dev/null | tail -n1)"
if [[ -z "$ILC" || ! -x "$ILC" ]]; then
    echo "ERROR: ilc 10.0.11 not found in ~/.nuget/packages." >&2
    exit 1
fi

mkdir -p "$OBJ"

echo "[1/5] dotnet build OSLANG.dll (ARRAYTRACE) ..."
dotnet build -c Release "$HOST_ROOT/Osb.Engine.Osb.csproj" -v q -nologo -p:EnableArrayTrace=true
test -f "$DLL" || { echo "ERROR: $DLL not produced"; exit 1; }

echo "[2/5] ilc -> OSLANG.o ..."
"$ILC" "$DLL" -o "$OBJ/OSLANG.o" \
    --systemmodule OSLANG \
    --targetarch x64 --targetos linux \
    -O -g --directpinvoke:osbnative \
    --map "$OBJ/OSLANG.map"

echo "[3/5] assemble crt0.S + osb_tls_raw.S + gcstatics.S ..."
gcc -c -nostdlib -ffreestanding -o "$OBJ/userspace.o" "$OSB_ROOT/osbkt/crt0.S"
gcc -c -nostdlib -ffreestanding -o "$OBJ/osb_tls_raw.o" "$HOST_ROOT/osbnative/osb_tls_raw.S"
gcc -c -nostdlib -ffreestanding -o "$OBJ/gcstatics.o" "$HOST_ROOT/osbnative/gcstatics.S"

echo "[4/5] link OSLANG.elf ..."
ld.lld -T "$OSB_ROOT/osbkt/user.ld" -o "$OBJ/OSLANG.elf" \
    "$OBJ/userspace.o" "$OBJ/OSLANG.o" "$OBJ/osb_tls_raw.o" "$OBJ/gcstatics.o" \
    --no-relax \
    --defsym="osb_startup=OSLANG__Module___StartupCodeMain" \
    --unresolved-symbols=ignore-all

echo "[5/5] objcopy + mkosbx -> OSLANG-ARRAYTRACE.EXE ..."
objcopy -O binary "$OBJ/OSLANG.elf" "$OBJ/OSLANG.bin"
python3 "$OSB_ROOT/osbkt/mkosbx.py" "$OBJ/OSLANG.bin" "$OUT_EXE" 0 >/dev/null

echo "OK -> $OUT_EXE ($(stat -c %s "$OUT_EXE") bytes)"