using OsbKT;

/// <summary>
/// Additional freestanding host API methods for OSL.CONSOLE and OSL.FILE
/// services used by KISS (Card 2). Implemented via osbkt INT 21h syscalls.
/// </summary>
internal sealed unsafe partial class OsbHostApi
{
#if DIAGNOSTICS
        private static void Diag(string text)
        {
            if (text == null) return;
            var pbuf = stackalloc byte[256];
            int plen = Narrow(text, pbuf, 256);
            if (plen > 0) Syscall.Write(pbuf, plen);
        }
#endif

    public string? GetCwd()
        {
            var buf = stackalloc byte[160];
            int n = Syscall.GetCwd(buf, 160);
            if (n <= 0) return null;
            var chars = stackalloc char[n];
            for (int i = 0; i < n; i++) chars[i] = (char)buf[i];
            return new string(chars, n);
        }

        // ---- Console (OSL.CONSOLE) ----

        public void ConsoleEnter()
        {
#if DIAGNOSTICS
            Diag("[KISS] CONSOLE.ENTER\r\n");
#endif
            /* alternate-screen enter: no-op on VGA */
        }
        public void ConsoleAlternate(bool on)
        {
#if DIAGNOSTICS
            Diag("[KISS] CONSOLE.ALTERNATE(" + (on ? "TRUE" : "FALSE") + ")\r\n");
#endif
            /* no-op on VGA */
        }
        public void ConsoleHideCursor()
        {
#if DIAGNOSTICS
            Diag("[KISS] CONSOLE.HIDECURSOR\r\n");
#endif
            Syscall.ConsCursorHide();
        }
        public void ConsoleShowCursor()
        {
#if DIAGNOSTICS
            Diag("[KISS] CONSOLE.SHOWCURSOR\r\n");
#endif
            Syscall.ConsCursorShow();
        }
        public void ConsoleExit()
        {
#if DIAGNOSTICS
            Diag("[KISS] CONSOLE.EXIT\r\n");
#endif
            /* alternate-screen exit: no-op on VGA */
        }

        public void ConsoleGetKey(out int keyCode, out char character, out bool ctrl)
        {
            keyCode = 0;
            character = '\0';
            ctrl = false;

#if DIAGNOSTICS
            Diag("[KISS] CONSOLE.GETKEY\r\n");
#endif

            // Blocking read of the next key event via CONS_KEY GETKEY (AH=0x7E, AL=0).
            // Replaces Syscall.GetChar() (AH=0x6E) which is non-blocking and returns
            // immediately with -1 when the input queue is empty.
            ulong keyEventPtr = Syscall.ConsKeyGet();

            // Validate the returned pointer: the kernel returns keyEventPtr on
            // success, or a negative error code as ulong (e.g. -2 for Ctrl+C marker,
            // -1 for invalid pointer). A zero pointer is also treated as an error.
            if (keyEventPtr == 0 || (long)keyEventPtr < 0)
            {
                return;
            }

            // Read the key event from the user window (12-byte structure written by
            // the kernel's WriteKeyEvent). Layout:
            //   [0-1] keyCode (ushort LE) = the character/key value from PopBlocking()
            //   [2-3] char field (ushort LE) = always 0 (kernel passes 0 as ch param)
            //   [4] ctrl (byte) = always 0 (kernel passes 0); use ConsMods() instead
            //   [5] alt, [6] shift, [7-9] reserved
            byte* p = (byte*)keyEventPtr;
            int code = p[0] | (p[1] << 8);
            int chVal = p[2] | (p[3] << 8);
            // byte ctrlByte = p[4]; // always 0 from kernel; use ConsMods() below

            keyCode = code;

            // Use keyCode for character when it is a printable ASCII value.
            if (code >= 32 && code <= 126)
                character = (char)code;
            else if (chVal >= 32 && chVal <= 126)
                character = (char)chVal;

            // Modifier state from the kernel's current modifier flags.
            ctrl = Syscall.ConsMods();

            // ESC (0x1B) may start an ANSI escape sequence from the kernel's
            // cooked input (arrow keys, home, end, delete, etc.). The kernel
            // translates PS/2 extended keys into ESC [ <char> sequences pushed
            // as individual bytes into the shared ring. Use non-blocking
            // ConsKeyRead() (AL=1) for the subsequent bytes.
            if (code == 0x1B || chVal == 0x1B)
            {
                if (Syscall.ConsKeyAvailable())
                {
                    ulong ptr2 = Syscall.ConsKeyRead();
                    if (ptr2 != 0 && (long)ptr2 >= 0)
                    {
                        byte* p2 = (byte*)ptr2;
                        int ch2 = p2[0] | (p2[1] << 8);
                        if (ch2 == '[' && Syscall.ConsKeyAvailable())
                        {
                            ulong ptr3 = Syscall.ConsKeyRead();
                            if (ptr3 != 0 && (long)ptr3 >= 0)
                            {
                                byte* p3 = (byte*)ptr3;
                                int ch3 = p3[0] | (p3[1] << 8);
                                switch (ch3)
                                {
                                    case (byte)'A': keyCode = 101; return; // KEYCODE.UP
                                    case (byte)'B': keyCode = 102; return; // KEYCODE.DOWN
                                    case (byte)'C': keyCode = 103; return; // KEYCODE.RIGHT
                                    case (byte)'D': keyCode = 104; return; // KEYCODE.LEFT
                                    case (byte)'H': keyCode = 105; return; // KEYCODE.HOME
                                    case (byte)'F': keyCode = 106; return; // KEYCODE.END
                                    case (byte)'3':
                                        if (Syscall.ConsKeyAvailable())
                                        {
                                            ulong ptr4 = Syscall.ConsKeyRead();
                                            if (ptr4 != 0 && (long)ptr4 >= 0)
                                            {
                                                byte* p4 = (byte*)ptr4;
                                                int ch4 = p4[0] | (p4[1] << 8);
                                                if (ch4 == '~') keyCode = 108; // KEYCODE.DELETE
                                            }
                                        }
                                        return;
                                }
                            }
                        }
                    }
                }
                keyCode = 27; // KEYCODE.ESC
                character = '\0';
                return;
            }

#if DIAGNOSTICS
            Diag("[KISS] GETKEY: code=" + keyCode + " char=" + character + "\r\n");
#endif
        }

        public void ConsoleSize(out int width, out int height)
        {
            width = 0;
            height = 0;
            if (!Syscall.ConsInfo(out ushort cols, out ushort rows)) return;
            width = cols;
            height = rows;
#if DIAGNOSTICS
            Diag("[KISS] CONSOLE.SIZE: " + width + "x" + height + "\r\n");
#endif
        }

        public void ConsoleBeginFrame()
        {
#if DIAGNOSTICS
            Diag("[KISS] CONSOLE.BEGINFRAME\r\n");
#endif
            Syscall.ConsBeginFrame();
        }
        public void ConsoleEndFrame()
        {
#if DIAGNOSTICS
            Diag("[KISS] CONSOLE.ENDFRAME\r\n");
#endif
            Syscall.ConsEndFrame();
        }

        public void ConsoleWrite(int row, int col, string text)
        {
            if (text == null || text.Length == 0) return;
            int len = text.Length;
            var buf = stackalloc byte[512];
            int n = len > 511 ? 511 : len;
            for (int i = 0; i < n; i++) buf[i] = (byte)text[i];
            Syscall.ConsWriteAt(row, col, buf, n);
#if DIAGNOSTICS
            Diag("[KISS] CONSOLE.WRITE(" + row + "," + col + ")\r\n");
#endif
        }

        public void ConsoleSetCursor(int row, int col)
        {
#if DIAGNOSTICS
            Diag("[KISS] CONSOLE.SETCURSOR(" + row + "," + col + ")\r\n");
#endif
            Syscall.ConsCursorSet(row, col);
        }
        public void ConsoleShow(string text) => Write(text);

        public string ConsoleInput()
        {
            var line = ReadLine();
            return line ?? string.Empty;
        }

        // ---- File (OSL.FILE) ----

        public bool FileExists(string path)
        {
            if (path == null) return false;
            var pbuf = stackalloc byte[260];
            int plen = Narrow(path, pbuf, 260);
            if (plen < 0) return false;
            uint ino; ushort mode, uid; ulong size;
            return Syscall.ResolvePath(pbuf, plen, out ino, out mode, out uid, out size);
        }

        public string[] FileReadLines(string path)
        {
            if (path == null) return new string[0];
            var pbuf = stackalloc byte[260];
            int plen = Narrow(path, pbuf, 260);
            if (plen < 0) return new string[0];
            int handle = Syscall.Open(pbuf, plen);
            if (handle < 0) return new string[0];

            const int ChunkSize = 4096;
            var readBuf = stackalloc byte[ChunkSize];
            var contentChars = new char[65536];
            int contentLen = 0;

            while (true)
            {
                int bytesRead = Syscall.Read(handle, readBuf, ChunkSize);
                if (bytesRead <= 0) break;
                for (int i = 0; i < bytesRead && contentLen < contentChars.Length - 1; i++)
                    contentChars[contentLen++] = (char)readBuf[i];
            }
            Syscall.Close(handle);

            if (contentLen == 0) return new string[0];

            var lines = new string[64];
            int lineCount = 0;
            int lineStart = 0;
            for (int i = 0; i < contentLen; i++)
            {
                if (contentChars[i] == '\n')
                {
                    int lineLen = i - lineStart;
                    var lineChars = stackalloc char[lineLen];
                    for (int j = 0; j < lineLen; j++) lineChars[j] = contentChars[lineStart + j];
                    lines[lineCount++] = new string(lineChars, lineLen);
                    lineStart = i + 1;
                }
            }
            if (lineStart < contentLen)
            {
                int lineLen = contentLen - lineStart;
                var lineChars = stackalloc char[lineLen];
                for (int j = 0; j < lineLen; j++) lineChars[j] = contentChars[lineStart + j];
                lines[lineCount++] = new string(lineChars, lineLen);
            }

            var result = new string[lineCount];
            for (int i = 0; i < lineCount; i++) result[i] = lines[i];
            return result;
        }

        public void FileWriteLines(string path, string[] lines)
        {
            if (path == null || lines == null) return;
            var pbuf = stackalloc byte[260];
            int plen = Narrow(path, pbuf, 260);
            if (plen < 0) return;
            int handle = Syscall.CreateFile(pbuf, plen);
            if (handle < 0) return;

            var lineBuf = stackalloc byte[512];
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i] ?? string.Empty;
                int len = line.Length;
                int n = len > 511 ? 511 : len;
                for (int k = 0; k < n; k++) lineBuf[k] = (byte)line[k];
                Syscall.WriteFile(handle, lineBuf, n);
                // Append newline (except we always include it for line-based files)
                byte nl = (byte)'\n';
                Syscall.WriteFile(handle, &nl, 1);
            }
            Syscall.Close(handle);
        }

        private static int Narrow(string s, byte* dst, int cap)
        {
            if (s == null) return 0;
            if (s.Length > cap) return -1;
            fixed (char* p = s)
            {
                for (int i = 0; i < s.Length; i++) dst[i] = (byte)p[i];
            }
            return s.Length;
        }
    }
