#!/usr/bin/env bash
# Test script for OSLANG-DIAG.EXE in QEMU with automated login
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
# Delete existing file first, then write
debugfs -w -R "rm /OSB/BIN/OSLANG.EXE" "$TEST_IMG" 2>&1 | grep -v "^debugfs" || true
debugfs -w -R "write \"$OSLANG_DIAG_ROOT/OSLANG-DIAG.EXE\" /OSB/BIN/OSLANG.EXE" "$TEST_IMG" 2>&1 | grep -v "^debugfs"
debugfs -w -R "sif /OSB/BIN/OSLANG.EXE mode 0100755" "$TEST_IMG" 2>&1 | grep -v "^debugfs"

echo "Writing test script..."
debugfs -w -R "rm /OSB/BIN/TEST_KISS.OSL" "$TEST_IMG" 2>&1 | grep -v "^debugfs" || true
debugfs -w -R "write \"$OSLANG_DIAG_ROOT/test_kiss.osl\" /OSB/BIN/TEST_KISS.OSL" "$TEST_IMG" 2>&1 | grep -v "^debugfs"

echo "Setting boot program to OSLANG.EXE with test script..."
echo "A:\OSB\BIN\OSLANG.EXE A:\OSB\BIN\TEST_KISS.OSL" > "$TEST_DIR/boot.txt"
debugfs -w -R "rm /OSB/CONF/BOOT" "$TEST_IMG" 2>&1 | grep -v "^debugfs" || true
debugfs -w -R "write \"$TEST_DIR/boot.txt\" /OSB/CONF/BOOT" "$TEST_IMG" 2>&1 | grep -v "^debugfs"

echo "Running e2fsck..."
e2fsck -fy "$TEST_IMG" >/dev/null

echo "Running QEMU with automated login..."
cd "$KERNEL_ROOT"

# Use expect to automate the login and command execution
cat > "$TEST_DIR/auto_login.exp" << 'EXPECT_EOF'
#!/usr/bin/env expect
spawn qemu-system-x86_64 -cdrom "[file join $env(KERNEL_ROOT) osb.iso]" -m 64M \
    -drive file="[file join $env(TEST_DIR) osb-test.img]",if=ide,index=0,format=raw \
    -netdev user,id=net0 -device e1000,netdev=net0 \
    -vga std -display none -serial stdio -no-reboot

set timeout 60

# Wait for login prompt
expect "login:"
send "root\r"

# Wait for shell prompt
expect "A:\\>"
send "OSLANG TEST_KISS.OSL\r"

# Wait for completion or error
expect {
    "OSLANG_PARSE_OK" {
        puts "Parse OK"
        exp_continue
    }
    "A:\\>" {
        puts "Returned to shell"
    }
    timeout {
        puts "Timeout waiting for OSLANG completion"
    }
    eof {
        puts "QEMU exited"
    }
}

# Give it a moment to finish
sleep 1
send "POWEROFF\r"
expect eof
EXPECT_EOF

chmod +x "$TEST_DIR/auto_login.exp"
export KERNEL_ROOT TEST_DIR
expect "$TEST_DIR/auto_login.exp" 2>&1 || true