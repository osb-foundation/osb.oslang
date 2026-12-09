#!/usr/bin/env bash
# Card 2: freestanding string/array regression probe.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")" && pwd)"
OSB_ROOT="$(cd "$ROOT/../../../.." && pwd)"
OBJ="${TMPDIR:-/tmp}/osb-stringarrayprobe"
OUT_EXE="$ROOT/StringArrayProbe.EXE"
DLL="$ROOT/bin/Release/net10.0/StringArrayProbe.dll"

ILC="$(ls -1d "$HOME"/.nuget/packages/runtime.linux-x64.microsoft.dotnet.ilcompiler/10.0.11/tools/ilc 2>/dev/null | tail -n1)"
if [[ -z "$ILC" || ! -x "$ILC" ]]; then
    echo "ERROR: ilc 10.0.11 not found in ~/.nuget/packages." >&2
    exit 1
fi

mkdir -p "$OBJ"

echo "[1/5] dotnet build StringArrayProbe.dll ..."
dotnet build -c Release "$ROOT/StringArrayProbe.csproj" -v q -nologo
test -f "$DLL" || { echo "ERROR: $DLL not produced"; exit 1; }

echo "[2/5] ilc -> StringArrayProbe.o ..."
"$ILC" "$DLL" -o "$OBJ/StringArrayProbe.o" \
    --systemmodule StringArrayProbe \
    --targetarch x64 --targetos linux \
    -O -g --directpinvoke:osbnative \
    --map "$OBJ/StringArrayProbe.map"

echo "[3/5] assemble crt0.S + osb_tls_raw.S ..."
gcc -c -nostdlib -ffreestanding -o "$OBJ/userspace.o" "$OSB_ROOT/osbkt/crt0.S"
gcc -c -nostdlib -ffreestanding -o "$OBJ/osb_tls_raw.o" "$ROOT/../../host/Host.Osb/osbnative/osb_tls_raw.S"
gcc -c -nostdlib -ffreestanding -o "$OBJ/gcstatics.o" "$ROOT/../../host/Host.Osb/osbnative/gcstatics.S"

echo "[4/5] link StringArrayProbe.elf ..."
ld.lld -T "$OSB_ROOT/osbkt/user.ld" -o "$OBJ/StringArrayProbe.elf" \
    "$OBJ/userspace.o" "$OBJ/StringArrayProbe.o" "$OBJ/osb_tls_raw.o" "$OBJ/gcstatics.o" \
    --no-relax \
    --defsym="osb_startup=StringArrayProbe__Module___StartupCodeMain" \
    --unresolved-symbols=ignore-all

echo "[5/5] objcopy + mkosbx -> StringArrayProbe.EXE ..."
objcopy -O binary "$OBJ/StringArrayProbe.elf" "$OBJ/StringArrayProbe.bin"
python3 "$OSB_ROOT/osbkt/mkosbx.py" "$OBJ/StringArrayProbe.bin" "$OUT_EXE" 0 >/dev/null
echo "OK -> $OUT_EXE ($(stat -c %s "$OUT_EXE") bytes)"
