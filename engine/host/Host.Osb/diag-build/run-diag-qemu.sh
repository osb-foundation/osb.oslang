#!/usr/bin/env bash
# Test script for OSLANG-DIAG.EXE in QEMU
# Uses the existing kernel ISO and modifies the disk image to include the diagnostic executable

set -euo pipefail

KERNEL_ROOT="/mnt/Data/Nextcloud/Projects/osb/osb.kernel"
OSLANG_DIAG_ROOT="/mnt/Data/Nextcloud/Projects/osb/osb.oslang/engine/host/Host.Osb/diag-build"
TEST_DIR="/tmp/oslang-diag-test"
ISO="$KERNEL_ROOT/osb.iso"
ORIG_IMG="$KERNEL_ROOT/osb.img"
TEST_IMG="$TEST_DIR/osb-test.img"

mkdir -p "$TEST_DIR"

echo "Copying original disk image..."
cp "$ORIG_IMG" "$TEST_IMG"

echo "Replacing OSLANG.EXE with OSLANG-DIAG.EXE..."
debugfs -w -R "write \"$OSLANG_DIAG_ROOT/OSLANG-DIAG.EXE\" /OSB/BIN/OSLANG.EXE" "$TEST_IMG"
debugfs -w -R "sif /OSB/BIN/OSLANG.EXE mode 0100755" "$TEST_IMG"

echo "Writing test script..."
debugfs -w -R "write \"$OSLANG_DIAG_ROOT/test_kiss.osl\" /OSB/BIN/TEST_KISS.OSL" "$TEST_IMG"

echo "Setting boot program to OSLANG.EXE with test script..."
# The kernel's boot.txt determines what program to spawn. We need to modify it.
# But the kernel build sets boot.txt to SHELL.EXE by default.
# We can override it by writing a new boot.txt to the image.
echo "A:\OSB\BIN\OSLANG.EXE A:\OSB\BIN\TEST_KISS.OSL" > "$TEST_DIR/boot.txt"
debugfs -w -R "write \"$TEST_DIR/boot.txt\" /OSB/CONF/BOOT" "$TEST_IMG"

echo "Running e2fsck..."
e2fsck -fy "$TEST_IMG" >/dev/null

echo "Running QEMU..."
cd "$KERNEL_ROOT"
exec qemu-system-x86_64 -cdrom "$ISO" -m 64M \
    -drive file="$TEST_IMG",if=ide,index=0 \
    -netdev user,id=net0 -device e1000,netdev=net0 \
    -vga std -display none -serial stdio -no-reboot