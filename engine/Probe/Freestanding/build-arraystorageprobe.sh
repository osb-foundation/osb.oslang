#!/usr/bin/env bash
# Card 2.6 spike - build the freestanding ArrayStorageProbe.EXE.
#
# Pipeline (mirrors engine/host/Host.Osb/build-oslang.sh):
#   dotnet build -> ilc -> gcc(crt0.S, osb_tls_raw.S) -> ld.lld -> objcopy + mkosbx
#
# Requires: dotnet 10.x, ilc 10.0.11, gcc, ld.lld, objcopy, python3.
# Produces: <this dir>/ArrayStorageProbe.EXE (stage into the OSB image to run).
set -euo pipefail

ROOT="$(cd "$(dirname "$0")" && pwd)"
OSB_ROOT="$(cd "$ROOT/../../../.." && pwd)"
OBJ="${TMPDIR:-/tmp}/osb-arraystorageprobe"
OUT_EXE="$ROOT/ArrayStorageProbe.EXE"
DLL="$ROOT/bin/Release/net10.0/ArrayStorageProbe.dll"

ILC="$(ls -1d "$HOME"/.nuget/packages/runtime.linux-x64.microsoft.dotnet.ilcompiler/10.0.11/tools/ilc 2>/dev/null | tail -n1)"
if [[ -z "$ILC" || ! -x "$ILC" ]]; then
    echo "ERROR: ilc 10.0.11 not found in ~/.nuget/packages." >&2
    exit 1
fi

mkdir -p "$OBJ"

echo "[1/5] dotnet build ArrayStorageProbe.dll ..."
dotnet build -c Release "$ROOT/ArrayStorageProbe.csproj" -v q -nologo
test -f "$DLL" || { echo "ERROR: $DLL not produced"; exit 1; }

echo "[2/5] ilc -> ArrayStorageProbe.o ..."
"$ILC" "$DLL" -o "$OBJ/ArrayStorageProbe.o" \
    --systemmodule ArrayStorageProbe \
    --targetarch x64 --targetos linux \
    -O -g --directpinvoke:osbnative \
    --map "$OBJ/ArrayStorageProbe.map"

echo "[3/5] assemble crt0.S + osb_tls_raw.S ..."
gcc -c -nostdlib -ffreestanding -o "$OBJ/userspace.o" "$OSB_ROOT/osbkt/crt0.S"
gcc -c -nostdlib -ffreestanding -o "$OBJ/osb_tls_raw.o" "$ROOT/../../host/Host.Osb/osbnative/osb_tls_raw.S"

echo "[4/5] link ArrayStorageProbe.elf ..."
ld.lld -T "$OSB_ROOT/osbkt/user.ld" -o "$OBJ/ArrayStorageProbe.elf" \
    "$OBJ/userspace.o" "$OBJ/ArrayStorageProbe.o" "$OBJ/osb_tls_raw.o" \
    --no-relax \
    --defsym="osb_startup=ArrayStorageProbe__Module___StartupCodeMain" \
    --unresolved-symbols=ignore-all

echo "[5/5] objcopy + mkosbx -> ArrayStorageProbe.EXE ..."
objcopy -O binary "$OBJ/ArrayStorageProbe.elf" "$OBJ/ArrayStorageProbe.bin"
python3 "$OSB_ROOT/osbkt/mkosbx.py" "$OBJ/ArrayStorageProbe.bin" "$OUT_EXE" 0 >/dev/null
echo "OK -> $OUT_EXE"