// CallistoFOV - a standalone FOV slider + hotkey tool for The Callisto Protocol.
//
// What it does (plain English):
//   It attaches to the running game and patches the in-memory field-of-view
//   value the game computes each frame, adding an adjustable amount on top.
//   A slider + F5..F8 hotkeys change that amount live.
//
// How the patch works:
//   Original code at the hook site:  movss [rdi+18], xmm0   (F3 0F 11 47 18)
//   We redirect it into a small code cave that does:
//       addss xmm0, [FOV_Offset]     ; add our live offset to the FOV
//       movss [rdi+18], xmm0         ; then run the original store
//       jmp back
//   FOV_Offset is a float we keep writing to as the user moves the slider.
//
// No anti-cheat is present in the game (verified: no EAC / BattlEye / Denuvo),
// so this attaches cleanly with no launch workarounds.
//
// Language level: written for the in-box .NET Framework C# compiler (C# 5),
// so: no string interpolation, no ?. operator, no inline "out var", and all
// pointer math is done with longs (IntPtr has no + operator on Framework).

using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CallistoFOV
{
    static class Native
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr h);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, int size, out int read);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool WriteProcessMemory(IntPtr h, IntPtr addr, byte[] buf, int size, out int written);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr VirtualAllocEx(IntPtr h, IntPtr addr, IntPtr size, uint allocType, uint protect);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool VirtualFreeEx(IntPtr h, IntPtr addr, IntPtr size, uint freeType);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool VirtualProtectEx(IntPtr h, IntPtr addr, IntPtr size, uint newProtect, out uint oldProtect);

        [DllImport("kernel32.dll")]
        public static extern void GetSystemInfo(out SYSTEM_INFO si);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr VirtualQueryEx(IntPtr h, IntPtr addr, out MEMORY_BASIC_INFORMATION mbi, IntPtr len);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [StructLayout(LayoutKind.Sequential)]
        public struct SYSTEM_INFO
        {
            public ushort wProcessorArchitecture;
            public ushort wReserved;
            public uint dwPageSize;
            public IntPtr lpMinimumApplicationAddress;
            public IntPtr lpMaximumApplicationAddress;
            public IntPtr dwActiveProcessorMask;
            public uint dwNumberOfProcessors;
            public uint dwProcessorType;
            public uint dwAllocationGranularity;
            public ushort wProcessorLevel;
            public ushort wProcessorRevision;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MEMORY_BASIC_INFORMATION
        {
            public IntPtr BaseAddress;
            public IntPtr AllocationBase;
            public uint AllocationProtect;
            public IntPtr RegionSize;
            public uint State;
            public uint Protect;
            public uint Type;
        }

        public const uint PROCESS_VM_OPERATION = 0x0008;
        public const uint PROCESS_VM_READ = 0x0010;
        public const uint PROCESS_VM_WRITE = 0x0020;
        public const uint PROCESS_QUERY_INFORMATION = 0x0400;

        public const uint MEM_COMMIT = 0x1000;
        public const uint MEM_RESERVE = 0x2000;
        public const uint MEM_RELEASE = 0x8000;

        public const uint PAGE_NOACCESS = 0x01;
        public const uint PAGE_GUARD = 0x100;
        public const uint PAGE_EXECUTE_READWRITE = 0x40;

        public const int WM_HOTKEY = 0x0312;
    }

    public class MainForm : Form
    {
        // The game process (no ".exe").
        const string ProcessName = "TheCallistoProtocol-Win64-Shipping";

        // AOB pattern for the FOV-store instruction. "?" bytes are wildcards.
        //   FF 90 D8 06 00 00  F3 0F 11 47 18  ?? ?? ?? ??  48
        static readonly byte[] Pattern = new byte[] {
            0xFF, 0x90, 0xD8, 0x06, 0x00, 0x00, 0xF3, 0x0F, 0x11, 0x47, 0x18, 0x00, 0x00, 0x00, 0x00, 0x48
        };
        static readonly string Mask = "xxxxxxxxxxx????x";

        // The original instruction that lives at (matchAddress + 6).
        static readonly byte[] OriginalInstr = new byte[] { 0xF3, 0x0F, 0x11, 0x47, 0x18 };

        // Offset float lives this many bytes into the code cave.
        const long OFFSET_SLOT = 0x100;

        // Hotkey ids
        const int HK_TOGGLE = 1; // F5
        const int HK_RESET = 2;  // F6 -> +20
        const int HK_DOWN = 3;   // F7 -> -5
        const int HK_UP = 4;     // F8 -> +5

        const int VK_F5 = 0x74, VK_F6 = 0x75, VK_F7 = 0x76, VK_F8 = 0x77;

        const int MinOffset = 0, MaxOffset = 50, DefaultOffset = 15;

        // State
        IntPtr hProc = IntPtr.Zero;
        int pid = 0;
        long hookSite = 0;     // address of the movss we overwrite
        long caveBase = 0;     // our allocated code cave
        long offsetAddr = 0;   // caveBase + OFFSET_SLOT
        bool attached = false; // handle open + cave injected
        bool enabled = false;  // hook jmp currently written
        int currentOffset = LoadSavedOffset(DefaultOffset);

        // UI
        TrackBar slider;
        Label valueLabel;
        Label statusLabel;
        CheckBox enableBox;
        TextBox logBox;
        Timer watchTimer;

        public MainForm()
        {
            Text = "Callisto FOV";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(380, 320);
            // Normal window: it will NOT force itself above the game. Alt-Tab
            // to it (or click it in the taskbar) when you want the slider; use
            // the F5-F8 hotkeys while playing without leaving the game.
            TopMost = false;
            Font = new Font("Segoe UI", 9f);

            Label title = new Label();
            title.Text = "Field of View";
            title.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
            title.SetBounds(12, 10, 200, 22);
            Controls.Add(title);

            statusLabel = new Label();
            statusLabel.SetBounds(12, 34, 356, 20);
            statusLabel.ForeColor = Color.DimGray;
            statusLabel.Text = "Waiting for the game...";
            Controls.Add(statusLabel);

            slider = new TrackBar();
            slider.Minimum = MinOffset;
            slider.Maximum = MaxOffset;
            slider.TickFrequency = 5;
            slider.Value = currentOffset;
            slider.SetBounds(8, 60, 280, 45);
            slider.Scroll += new EventHandler(OnSlider);
            Controls.Add(slider);

            valueLabel = new Label();
            valueLabel.SetBounds(296, 68, 72, 28);
            valueLabel.Font = new Font("Segoe UI", 12f, FontStyle.Bold);
            valueLabel.Text = "+" + currentOffset;
            Controls.Add(valueLabel);

            enableBox = new CheckBox();
            enableBox.Text = "FOV mod ON  (F5 toggles)";
            enableBox.SetBounds(12, 110, 240, 22);
            enableBox.Checked = false;
            enableBox.CheckedChanged += new EventHandler(OnEnableBox);
            Controls.Add(enableBox);

            Label keys = new Label();
            keys.SetBounds(12, 136, 356, 40);
            keys.ForeColor = Color.DimGray;
            keys.Text = "Hotkeys (work while the game is focused):\r\n" +
                        "F5 = on/off    F6 = +20    F7 = narrower    F8 = wider";
            Controls.Add(keys);

            logBox = new TextBox();
            logBox.Multiline = true;
            logBox.ReadOnly = true;
            logBox.ScrollBars = ScrollBars.Vertical;
            logBox.SetBounds(12, 180, 356, 128);
            logBox.BackColor = Color.White;
            Controls.Add(logBox);

            Load += new EventHandler(OnLoad);
            FormClosing += new FormClosingEventHandler(OnClosing);
        }

        void OnLoad(object sender, EventArgs e)
        {
            Native.RegisterHotKey(this.Handle, HK_TOGGLE, 0, VK_F5);
            Native.RegisterHotKey(this.Handle, HK_RESET, 0, VK_F6);
            Native.RegisterHotKey(this.Handle, HK_DOWN, 0, VK_F7);
            Native.RegisterHotKey(this.Handle, HK_UP, 0, VK_F8);

            Log("Ready. Start the game (or it can already be running).");
            Log("When the game is detected I'll attach and turn the FOV mod on automatically.");
            Log("Last FOV setting restored: +" + currentOffset + ".");

            watchTimer = new Timer();
            watchTimer.Interval = 1000;
            watchTimer.Tick += new EventHandler(OnWatchTick);
            watchTimer.Start();
        }

        void OnClosing(object sender, FormClosingEventArgs e)
        {
            // Leave the game pristine: turn the hook off before we exit.
            try { if (enabled) DisableHook(); } catch { }
            Native.UnregisterHotKey(this.Handle, HK_TOGGLE);
            Native.UnregisterHotKey(this.Handle, HK_RESET);
            Native.UnregisterHotKey(this.Handle, HK_DOWN);
            Native.UnregisterHotKey(this.Handle, HK_UP);
            if (hProc != IntPtr.Zero) { Native.CloseHandle(hProc); hProc = IntPtr.Zero; }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                if (id == HK_TOGGLE) ToggleEnabled();
                else if (id == HK_RESET) { SetOffset(20); EnsureEnabled(); }
                else if (id == HK_DOWN) { SetOffset(currentOffset - 5); }
                else if (id == HK_UP) { SetOffset(currentOffset + 5); }
            }
            base.WndProc(ref m);
        }

        // ---- UI handlers ----

        void OnSlider(object sender, EventArgs e)
        {
            SetOffset(slider.Value);
        }

        void OnEnableBox(object sender, EventArgs e)
        {
            if (enableBox.Checked && !enabled) EnsureEnabled();
            else if (!enableBox.Checked && enabled) DisableHook();
        }

        // ---- Watch / attach loop ----

        void OnWatchTick(object sender, EventArgs e)
        {
            Process[] ps = null;
            try { ps = Process.GetProcessesByName(ProcessName); } catch { ps = null; }

            if (ps != null && ps.Length > 0)
            {
                int curPid = ps[0].Id;
                if (!attached || curPid != pid)
                {
                    if (attached) ResetState("Re-attaching to a new game instance...");
                    AttachAndInject(ps[0]);
                }
            }
            else
            {
                if (attached) ResetState("Game closed. Mod off.");
            }
        }

        void ResetState(string why)
        {
            enabled = false;
            attached = false;
            caveBase = 0;
            offsetAddr = 0;
            hookSite = 0;
            pid = 0;
            if (hProc != IntPtr.Zero) { Native.CloseHandle(hProc); hProc = IntPtr.Zero; }
            enableBox.Checked = false;
            SetStatus(why);
            Log(why);
        }

        void AttachAndInject(Process g)
        {
            pid = g.Id;
            long moduleBase, moduleSize;
            try
            {
                ProcessModule mm = g.MainModule;
                moduleBase = mm.BaseAddress.ToInt64();
                moduleSize = (long)mm.ModuleMemorySize;
            }
            catch (Exception ex)
            {
                SetStatus("Found game but can't read it.");
                Log("Could not read the game module: " + ex.Message);
                Log("If this keeps happening, right-click this tool and 'Run as administrator'.");
                pid = 0;
                return;
            }

            uint access = Native.PROCESS_VM_OPERATION | Native.PROCESS_VM_READ |
                          Native.PROCESS_VM_WRITE | Native.PROCESS_QUERY_INFORMATION;
            hProc = Native.OpenProcess(access, false, pid);
            if (hProc == IntPtr.Zero)
            {
                SetStatus("Found game but can't open it.");
                Log("OpenProcess failed (error " + Marshal.GetLastWin32Error() + "). Try 'Run as administrator'.");
                pid = 0;
                return;
            }

            Log("Game detected (pid " + pid + "). Scanning memory for the FOV code...");
            long match = ScanModule(moduleBase, moduleSize);
            if (match == 0)
            {
                SetStatus("Couldn't find the FOV code.");
                Log("Pattern not found. The game may have updated and changed the code pattern.");
                Native.CloseHandle(hProc); hProc = IntPtr.Zero; pid = 0;
                return;
            }
            hookSite = match + 6; // the movss [rdi+18], xmm0

            // Sanity-check the original bytes.
            byte[] check = new byte[5];
            int got;
            Native.ReadProcessMemory(hProc, (IntPtr)hookSite, check, 5, out got);
            if (!BytesEqual(check, OriginalInstr))
                Log("Note: bytes at the hook site weren't exactly what was expected, continuing anyway.");

            // Allocate a code cave within reach of a 32-bit relative jump.
            caveBase = AllocateNear(hookSite, 0x400);
            if (caveBase == 0)
            {
                SetStatus("Memory allocation failed.");
                Log("Could not allocate a code cave near the game's code.");
                Native.CloseHandle(hProc); hProc = IntPtr.Zero; pid = 0;
                return;
            }
            offsetAddr = caveBase + OFFSET_SLOT;

            if (!WriteCave())
            {
                SetStatus("Write failed.");
                Log("Could not write the code cave into the game.");
                Native.VirtualFreeEx(hProc, (IntPtr)caveBase, IntPtr.Zero, Native.MEM_RELEASE);
                caveBase = 0;
                Native.CloseHandle(hProc); hProc = IntPtr.Zero; pid = 0;
                return;
            }

            attached = true;
            Log("Attached and patched. Turning FOV mod ON at +" + currentOffset + ".");
            EnableHook();
        }

        // ---- The patch ----

        // Build and write the code cave (code at +0, offset float at +0x100).
        bool WriteCave()
        {
            byte[] cave = new byte[OFFSET_SLOT + 4];

            int p = 0;
            // addss xmm0, [rip + disp32]   F3 0F 58 05 <disp32>
            cave[p++] = 0xF3; cave[p++] = 0x0F; cave[p++] = 0x58; cave[p++] = 0x05;
            int disp = (int)(OFFSET_SLOT - 8); // rip is at caveBase+8 after this instr
            WriteInt(cave, p, disp); p += 4;
            // movss [rdi+18], xmm0          F3 0F 11 47 18  (the original instruction)
            cave[p++] = 0xF3; cave[p++] = 0x0F; cave[p++] = 0x11; cave[p++] = 0x47; cave[p++] = 0x18;
            // jmp back to (hookSite + 5)    E9 <rel32>
            cave[p++] = 0xE9;
            long ripAfterJmp = caveBase + 18; // this jmp ends at caveBase+18
            int relBack = (int)((hookSite + 5) - ripAfterJmp);
            WriteInt(cave, p, relBack); p += 4;

            // initial offset float at +0x100
            WriteFloat(cave, (int)OFFSET_SLOT, (float)currentOffset);

            int written;
            return Native.WriteProcessMemory(hProc, (IntPtr)caveBase, cave, cave.Length, out written) && written == cave.Length;
        }

        void EnableHook()
        {
            // Overwrite the 5-byte movss with: jmp caveBase
            byte[] hook = new byte[5];
            hook[0] = 0xE9;
            int rel = (int)(caveBase - (hookSite + 5));
            WriteInt(hook, 1, rel);
            if (WriteProtected(hookSite, hook))
            {
                enabled = true;
                enableBox.Checked = true;
                SetOffset(currentOffset);
                SetStatus("FOV mod ON  (+" + currentOffset + ")");
            }
            else
            {
                Log("Failed to write the hook.");
            }
        }

        void DisableHook()
        {
            if (WriteProtected(hookSite, OriginalInstr))
            {
                enabled = false;
                enableBox.Checked = false;
                SetStatus("FOV mod OFF  (game's normal FOV)");
                Log("FOV mod off.");
            }
        }

        void ToggleEnabled()
        {
            if (!attached) { Log("Game isn't running yet."); return; }
            if (enabled) DisableHook(); else EnableHook();
        }

        void EnsureEnabled()
        {
            if (!attached) { Log("Game isn't running yet."); return; }
            if (!enabled) EnableHook();
        }

        void SetOffset(int v)
        {
            if (v < MinOffset) v = MinOffset;
            if (v > MaxOffset) v = MaxOffset;
            currentOffset = v;
            SaveOffset(v); // remember across launches
            if (slider.Value != v) slider.Value = v;
            valueLabel.Text = "+" + v;
            if (attached && offsetAddr != 0)
            {
                byte[] f = new byte[4];
                WriteFloat(f, 0, (float)v);
                int written;
                Native.WriteProcessMemory(hProc, (IntPtr)offsetAddr, f, 4, out written);
                if (enabled) SetStatus("FOV mod ON  (+" + v + ")");
            }
        }

        // ---- Persistence: remember the FOV across launches ----

        static string SettingsFile()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "CallistoFOV");
            return Path.Combine(dir, "settings.txt");
        }

        static int LoadSavedOffset(int fallback)
        {
            try
            {
                string p = SettingsFile();
                if (File.Exists(p))
                {
                    int v;
                    if (int.TryParse(File.ReadAllText(p).Trim(), out v))
                    {
                        if (v < MinOffset) v = MinOffset;
                        if (v > MaxOffset) v = MaxOffset;
                        return v;
                    }
                }
            }
            catch { }
            return fallback;
        }

        static void SaveOffset(int v)
        {
            try
            {
                string p = SettingsFile();
                string dir = Path.GetDirectoryName(p);
                if (dir != null && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(p, v.ToString(CultureInfo.InvariantCulture));
            }
            catch { }
        }

        // Write into possibly read-only game code: flip to RWX, write, restore.
        bool WriteProtected(long addr, byte[] bytes)
        {
            uint old;
            Native.VirtualProtectEx(hProc, (IntPtr)addr, (IntPtr)bytes.Length, Native.PAGE_EXECUTE_READWRITE, out old);
            int written;
            bool ok = Native.WriteProcessMemory(hProc, (IntPtr)addr, bytes, bytes.Length, out written) && written == bytes.Length;
            uint tmp;
            Native.VirtualProtectEx(hProc, (IntPtr)addr, (IntPtr)bytes.Length, old, out tmp);
            return ok;
        }

        // ---- Memory scanning / allocation ----

        long ScanModule(long baseAddr, long size)
        {
            long addr = baseAddr;
            long end = baseAddr + size;
            int mbiSize = Marshal.SizeOf(typeof(Native.MEMORY_BASIC_INFORMATION));

            while (addr < end)
            {
                Native.MEMORY_BASIC_INFORMATION mbi;
                if (Native.VirtualQueryEx(hProc, (IntPtr)addr, out mbi, (IntPtr)mbiSize) == IntPtr.Zero)
                    break;

                long regBase = mbi.BaseAddress.ToInt64();
                long regSize = mbi.RegionSize.ToInt64();
                if (regSize <= 0) break;

                bool readable = mbi.State == Native.MEM_COMMIT
                                && (mbi.Protect & Native.PAGE_GUARD) == 0
                                && (mbi.Protect & Native.PAGE_NOACCESS) == 0
                                && mbi.Protect != 0;

                if (readable)
                {
                    long readStart = regBase < addr ? addr : regBase;
                    long regEnd = regBase + regSize;
                    long readEnd = regEnd < end ? regEnd : end;
                    int len = (int)(readEnd - readStart);
                    if (len > 0)
                    {
                        byte[] buf = new byte[len];
                        int got;
                        if (Native.ReadProcessMemory(hProc, (IntPtr)readStart, buf, len, out got) && got > 0)
                        {
                            int idx = IndexOfPattern(buf, got);
                            if (idx >= 0) return readStart + idx;
                        }
                    }
                }

                addr = regBase + regSize;
            }
            return 0;
        }

        static int IndexOfPattern(byte[] buf, int len)
        {
            int m = Pattern.Length;
            for (int i = 0; i + m <= len; i++)
            {
                bool ok = true;
                for (int j = 0; j < m; j++)
                {
                    if (Mask[j] == 'x' && buf[i + j] != Pattern[j]) { ok = false; break; }
                }
                if (ok) return i;
            }
            return -1;
        }

        // Allocate near 'near' so a 32-bit relative jump can reach it.
        long AllocateNear(long near, int size)
        {
            Native.SYSTEM_INFO si;
            Native.GetSystemInfo(out si);
            long gran = si.dwAllocationGranularity;
            if (gran <= 0) gran = 0x10000;
            long min = si.lpMinimumApplicationAddress.ToInt64();
            long max = si.lpMaximumApplicationAddress.ToInt64();
            const long RANGE = 0x70000000; // ~1.75 GB, safely inside rel32

            for (long delta = 0; delta < RANGE; delta += gran)
            {
                long up = near + delta;
                long down = near - delta;
                long[] tries = new long[] { up, down };
                for (int k = 0; k < tries.Length; k++)
                {
                    long cand = tries[k];
                    long aligned = cand - (cand % gran);
                    if (aligned < min || aligned > max) continue;
                    IntPtr res = Native.VirtualAllocEx(hProc, (IntPtr)aligned, (IntPtr)size,
                        Native.MEM_RESERVE | Native.MEM_COMMIT, Native.PAGE_EXECUTE_READWRITE);
                    if (res != IntPtr.Zero)
                    {
                        long r = res.ToInt64();
                        if (Math.Abs(r - near) < 0x7FFF0000) return r;
                        Native.VirtualFreeEx(hProc, res, IntPtr.Zero, Native.MEM_RELEASE);
                    }
                }
            }
            return 0;
        }

        // ---- small helpers ----

        static void WriteInt(byte[] buf, int at, int value)
        {
            byte[] b = BitConverter.GetBytes(value);
            for (int i = 0; i < 4; i++) buf[at + i] = b[i];
        }

        static void WriteFloat(byte[] buf, int at, float value)
        {
            byte[] b = BitConverter.GetBytes(value);
            for (int i = 0; i < 4; i++) buf[at + i] = b[i];
        }

        static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        void SetStatus(string s)
        {
            statusLabel.Text = s;
        }

        void Log(string s)
        {
            string line = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + s + "\r\n";
            logBox.AppendText(line);
        }

        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }
}
