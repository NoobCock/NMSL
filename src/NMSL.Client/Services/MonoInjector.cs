using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace NMSL.Client.Services;

/// <summary>
/// Pure in-process Mono injection for Unity (mono-2.0-bdwgc). Loads a managed
/// assembly into the already-running game and invokes a static method — no
/// Doorstop, no BepInEx plugins folder.
/// </summary>
public sealed class MonoInjector : IDisposable
{
    private readonly IntPtr _hProcess;
    private readonly bool _is64;
    private bool _disposed;

    public MonoInjector(Process process)
    {
        if (process == null || process.HasExited)
            throw new InvalidOperationException("Target process is not running.");
        _hProcess = OpenProcess(ProcessAllAccess, false, process.Id);
        if (_hProcess == IntPtr.Zero)
            throw new InvalidOperationException("OpenProcess failed (run client as the same user / not blocked by antivirus).");
        _is64 = Environment.Is64BitOperatingSystem && IsWow64ProcessSafe(process);
        if (!_is64)
            throw new NotSupportedException("Only 64-bit Getting Over It is supported for mono inject.");
    }

    /// <summary>True when mono-2.0-bdwgc (or mono.dll) is mapped into the process.</summary>
    public static bool IsMonoLoaded(Process process)
    {
        try
        {
            if (process == null || process.HasExited)
                return false;
            return GetModuleBase(process.Id, "mono-2.0-bdwgc.dll") != IntPtr.Zero
                   || GetModuleBase(process.Id, "mono.dll") != IntPtr.Zero;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Inject <paramref name="assemblyPath"/> and call Namespace.Class.Method (static, 0 args).
    /// </summary>
    public void Inject(string assemblyPath, string nameSpace, string className, string methodName)
    {
        if (!File.Exists(assemblyPath))
            throw new FileNotFoundException("Inject assembly not found.", assemblyPath);

        IntPtr mono = GetModuleBase(GetProcessId(_hProcess), "mono-2.0-bdwgc.dll");
        if (mono == IntPtr.Zero)
            mono = GetModuleBase(GetProcessId(_hProcess), "mono.dll");
        if (mono == IntPtr.Zero)
            throw new InvalidOperationException("Mono runtime not loaded yet in the game process (retry).");

        IntPtr getRootDomain = GetProcOffset(mono, "mono_get_root_domain");
        IntPtr threadAttach = GetProcOffset(mono, "mono_thread_attach");
        IntPtr assemblyOpen = GetProcOffset(mono, "mono_domain_assembly_open");
        IntPtr assemblyImage = GetProcOffset(mono, "mono_assembly_get_image");
        IntPtr classFromName = GetProcOffset(mono, "mono_class_from_name");
        IntPtr methodFromName = GetProcOffset(mono, "mono_class_get_method_from_name");
        IntPtr runtimeInvoke = GetProcOffset(mono, "mono_runtime_invoke");

        if (getRootDomain == IntPtr.Zero || threadAttach == IntPtr.Zero || assemblyOpen == IntPtr.Zero
            || assemblyImage == IntPtr.Zero || classFromName == IntPtr.Zero || methodFromName == IntPtr.Zero
            || runtimeInvoke == IntPtr.Zero)
            throw new InvalidOperationException("Required mono exports missing.");

        // Root domain (no attach needed for this export).
        IntPtr domain = CallRemote(getRootDomain, argc: 0);
        if (domain == IntPtr.Zero)
            throw new InvalidOperationException("mono_get_root_domain returned null.");

        // Every subsequent remote thread must mono_thread_attach first — each
        // CreateRemoteThread is a new OS thread Mono has not seen.
        IntPtr Attach(IntPtr fn, int argc, params IntPtr[] a)
            => CallRemote(fn, argc, a, attach: threadAttach, domain: domain);

        // Paths / names in remote memory (UTF-8 for mono APIs).
        IntPtr pAsmPath = AllocWriteString(Path.GetFullPath(assemblyPath));
        IntPtr pNs = AllocWriteString(nameSpace);
        IntPtr pClass = AllocWriteString(className);
        IntPtr pMethod = AllocWriteString(methodName);

        IntPtr assembly = Attach(assemblyOpen, 2, domain, pAsmPath);
        if (assembly == IntPtr.Zero)
            throw new InvalidOperationException(
                "mono_domain_assembly_open failed. Ensure inject payload DLLs are readable and dependencies (BepInEx, 0Harmony) sit next to NMSL.Mod.dll.");

        IntPtr image = Attach(assemblyImage, 1, assembly);
        if (image == IntPtr.Zero)
            throw new InvalidOperationException("mono_assembly_get_image failed.");

        IntPtr klass = Attach(classFromName, 3, image, pNs, pClass);
        if (klass == IntPtr.Zero)
            throw new InvalidOperationException($"mono_class_from_name failed for {nameSpace}.{className}.");

        // param_count = 0 for Inject()
        IntPtr method = Attach(methodFromName, 3, klass, pMethod, IntPtr.Zero);
        if (method == IntPtr.Zero)
            throw new InvalidOperationException($"mono_class_get_method_from_name failed for {methodName}.");

        // mono_runtime_invoke(method, obj=null, params=null, exc=null)
        Attach(runtimeInvoke, 4, method, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hProcess != IntPtr.Zero)
            CloseHandle(_hProcess);
    }

    // ---------- remote call (x64) via CreateRemoteThread shellcode; RAX → ret buffer ----------

    private IntPtr CallRemote(IntPtr fn, int argc, IntPtr[]? args = null,
        IntPtr attach = default, IntPtr domain = default)
    {
        args ??= Array.Empty<IntPtr>();
        IntPtr a0 = argc > 0 ? args[0] : IntPtr.Zero;
        IntPtr a1 = argc > 1 ? args[1] : IntPtr.Zero;
        IntPtr a2 = argc > 2 ? args[2] : IntPtr.Zero;
        IntPtr a3 = argc > 3 ? args[3] : IntPtr.Zero;

        IntPtr retBuf = VirtualAllocEx(_hProcess, IntPtr.Zero, (UIntPtr)8, MemCommit | MemReserve, PageReadWrite);
        if (retBuf == IntPtr.Zero)
            throw new InvalidOperationException("VirtualAllocEx ret buffer failed.");

        try
        {
            byte[] code = BuildX64CallStoreRax(fn, a0, a1, a2, a3, argc, retBuf, attach, domain);
            IntPtr remoteCode = VirtualAllocEx(_hProcess, IntPtr.Zero, (UIntPtr)code.Length,
                MemCommit | MemReserve, PageExecuteReadWrite);
            if (remoteCode == IntPtr.Zero)
                throw new InvalidOperationException("VirtualAllocEx shellcode failed.");
            try
            {
                if (!WriteProcessMemory(_hProcess, remoteCode, code, (UIntPtr)code.Length, out _))
                    throw new InvalidOperationException("WriteProcessMemory shellcode failed.");
                IntPtr thread = CreateRemoteThread(_hProcess, IntPtr.Zero, UIntPtr.Zero, remoteCode, IntPtr.Zero, 0, out _);
                if (thread == IntPtr.Zero)
                    throw new InvalidOperationException("CreateRemoteThread failed.");
                try
                {
                    if (WaitForSingleObject(thread, 20000) != 0)
                        throw new TimeoutException("Remote mono call timed out.");
                }
                finally
                {
                    CloseHandle(thread);
                }

                byte[] buf = new byte[8];
                if (!ReadProcessMemory(_hProcess, retBuf, buf, 8, out _))
                    throw new InvalidOperationException("ReadProcessMemory return failed.");
                return (IntPtr)BitConverter.ToInt64(buf, 0);
            }
            finally
            {
                VirtualFreeEx(_hProcess, remoteCode, UIntPtr.Zero, MemRelease);
            }
        }
        finally
        {
            VirtualFreeEx(_hProcess, retBuf, UIntPtr.Zero, MemRelease);
        }
    }

    private static byte[] BuildX64CallStoreRax(IntPtr fn, IntPtr a0, IntPtr a1, IntPtr a2, IntPtr a3, int argc,
        IntPtr retBuf, IntPtr threadAttach, IntPtr domain)
    {
        using var ms = new MemoryStream();
        void U8(byte b) => ms.WriteByte(b);
        void U64(ulong v) { var d = BitConverter.GetBytes(v); ms.Write(d, 0, 8); }

        // sub rsp, 0x28  (shadow space)
        U8(0x48); U8(0x83); U8(0xEC); U8(0x28);

        // Optional: mono_thread_attach(domain) on this remote thread
        if (threadAttach != IntPtr.Zero && domain != IntPtr.Zero)
        {
            U8(0x48); U8(0xB9); U64((ulong)domain.ToInt64()); // mov rcx, domain
            U8(0x48); U8(0xB8); U64((ulong)threadAttach.ToInt64()); // mov rax, mono_thread_attach
            U8(0xFF); U8(0xD0); // call rax
        }

        if (argc >= 1) { U8(0x48); U8(0xB9); U64((ulong)a0.ToInt64()); } // rcx
        if (argc >= 2) { U8(0x48); U8(0xBA); U64((ulong)a1.ToInt64()); } // rdx
        if (argc >= 3) { U8(0x49); U8(0xB8); U64((ulong)a2.ToInt64()); } // r8
        if (argc >= 4) { U8(0x49); U8(0xB9); U64((ulong)a3.ToInt64()); } // r9

        U8(0x48); U8(0xB8); U64((ulong)fn.ToInt64()); // mov rax, fn
        U8(0xFF); U8(0xD0); // call rax

        U8(0x49); U8(0xBB); U64((ulong)retBuf.ToInt64()); // mov r11, retBuf
        U8(0x49); U8(0x89); U8(0x03); // mov [r11], rax

        U8(0x48); U8(0x83); U8(0xC4); U8(0x28); // add rsp, 0x28
        U8(0x31); U8(0xC0); // xor eax, eax
        U8(0xC3); // ret

        return ms.ToArray();
    }

    private IntPtr AllocWriteString(string s)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(s + "\0");
        IntPtr remote = VirtualAllocEx(_hProcess, IntPtr.Zero, (UIntPtr)utf8.Length, MemCommit | MemReserve, PageReadWrite);
        if (remote == IntPtr.Zero)
            throw new InvalidOperationException("VirtualAllocEx string failed.");
        if (!WriteProcessMemory(_hProcess, remote, utf8, (UIntPtr)utf8.Length, out _))
            throw new InvalidOperationException("WriteProcessMemory string failed.");
        return remote;
    }

    private IntPtr GetProcOffset(IntPtr moduleBase, string exportName)
    {
        // Resolve export in *this* process by loading the mono DLL from the game if needed,
        // OR parse the remote PE export table. Parsing remote PE is more reliable.
        return GetRemoteProcAddress(moduleBase, exportName);
    }

    private IntPtr GetRemoteProcAddress(IntPtr moduleBase, string name)
    {
        // Read DOS header
        byte[] dos = ReadBytes(moduleBase, 0x40);
        int e_lfanew = BitConverter.ToInt32(dos, 0x3C);
        byte[] nt = ReadBytes(moduleBase + e_lfanew, 0x108);
        // Optional header magic PE32+ = 0x20B
        int magic = BitConverter.ToUInt16(nt, 0x18);
        int exportRvaOffset = magic == 0x20B ? 0x88 : 0x78; // DataDirectory[0] Export
        int exportRva = BitConverter.ToInt32(nt, 0x18 + exportRvaOffset - 0x18); // careful
        // nt starts at signature; OptionalHeader at +0x18
        // Export Directory RVA at OptionalHeader + 0x70 for PE32+, +0x60 for PE32
        int optExportDir = magic == 0x20B ? 0x18 + 0x70 : 0x18 + 0x60;
        exportRva = BitConverter.ToInt32(nt, optExportDir);
        if (exportRva == 0)
            return IntPtr.Zero;

        IntPtr exportDir = moduleBase + exportRva;
        byte[] exp = ReadBytes(exportDir, 0x28);
        int numNames = BitConverter.ToInt32(exp, 0x18);
        int addrOfFuncs = BitConverter.ToInt32(exp, 0x1C);
        int addrOfNames = BitConverter.ToInt32(exp, 0x20);
        int addrOfOrdinals = BitConverter.ToInt32(exp, 0x24);

        for (int i = 0; i < numNames; i++)
        {
            int nameRva = BitConverter.ToInt32(ReadBytes(moduleBase + addrOfNames + i * 4, 4), 0);
            string expName = ReadNullString(moduleBase + nameRva);
            if (!string.Equals(expName, name, StringComparison.Ordinal))
                continue;
            short ordinal = BitConverter.ToInt16(ReadBytes(moduleBase + addrOfOrdinals + i * 2, 2), 0);
            int funcRva = BitConverter.ToInt32(ReadBytes(moduleBase + addrOfFuncs + ordinal * 4, 4), 0);
            return moduleBase + funcRva;
        }
        return IntPtr.Zero;
    }

    private byte[] ReadBytes(IntPtr addr, int len)
    {
        byte[] buf = new byte[len];
        if (!ReadProcessMemory(_hProcess, addr, buf, len, out _))
            throw new InvalidOperationException("ReadProcessMemory failed at 0x" + addr.ToString("X"));
        return buf;
    }

    private string ReadNullString(IntPtr addr)
    {
        var bytes = new List<byte>(64);
        for (int i = 0; i < 256; i++)
        {
            byte[] b = ReadBytes(addr + i, 1);
            if (b[0] == 0) break;
            bytes.Add(b[0]);
        }
        return Encoding.ASCII.GetString(bytes.ToArray());
    }

    private static bool IsWow64ProcessSafe(Process p)
    {
        try
        {
            // True if 64-bit process (not WOW64).
            if (!Environment.Is64BitOperatingSystem)
                return false;
            if (!IsWow64Process(p.Handle, out bool wow64))
                return Environment.Is64BitProcess;
            return !wow64; // not wow64 => 64-bit process
        }
        catch
        {
            return true;
        }
    }

    private static IntPtr GetModuleBase(int pid, string moduleName)
    {
        IntPtr snap = CreateToolhelp32Snapshot(0x18 /* TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32 */, (uint)pid);
        if (snap == IntPtr.Zero || snap == (IntPtr)(-1))
            return IntPtr.Zero;
        try
        {
            var me = new ModuleEntry32 { DwSize = (uint)Marshal.SizeOf<ModuleEntry32>() };
            if (!Module32First(snap, ref me))
                return IntPtr.Zero;
            do
            {
                if (string.Equals(me.SzModule, moduleName, StringComparison.OrdinalIgnoreCase))
                    return me.ModBaseAddr;
            } while (Module32Next(snap, ref me));
            return IntPtr.Zero;
        }
        finally
        {
            CloseHandle(snap);
        }
    }

    // ---------- win32 ----------

    private const uint ProcessAllAccess = 0x001F0FFF;
    private const uint MemCommit = 0x1000;
    private const uint MemReserve = 0x2000;
    private const uint MemRelease = 0x8000;
    private const uint PageReadWrite = 0x04;
    private const uint PageExecuteReadWrite = 0x40;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr addr, UIntPtr size, uint type, uint protect);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr addr, UIntPtr size, uint type);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr baseAddr, byte[] buffer, UIntPtr size, out UIntPtr written);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr baseAddr, [Out] byte[] buffer, int size, out UIntPtr read);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateRemoteThread(IntPtr hProcess, IntPtr attr, UIntPtr stack,
        IntPtr start, IntPtr param, uint flags, out uint id);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, uint ms);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeThread(IntPtr thread, out uint exit);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int GetProcessId(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsWow64Process(IntPtr hProcess, out bool wow64);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Module32First(IntPtr snap, ref ModuleEntry32 entry);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Module32Next(IntPtr snap, ref ModuleEntry32 entry);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ModuleEntry32
    {
        public uint DwSize;
        public uint Th32ModuleId;
        public uint Th32ProcessId;
        public uint GlblcntUsage;
        public uint ProccntUsage;
        public IntPtr ModBaseAddr;
        public uint ModBaseSize;
        public IntPtr HModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string SzModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string SzExePath;
    }
}
