# Emergency resume: unfreezes Crysis 2 Remastered if the controller was killed while Crysis was frozen.
$src = @"
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
public static class FgResume {
    [DllImport("ntdll.dll")] static extern int NtResumeProcess(IntPtr h);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint a, bool i, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    public static string Run() {
        var ps = Process.GetProcessesByName("Crysis2Remastered");
        if (ps.Length == 0) return "Crysis2Remastered is not running";
        var h = OpenProcess(0x0800, false, ps[0].Id);
        if (h == IntPtr.Zero) return "OpenProcess failed";
        int st = NtResumeProcess(h);
        CloseHandle(h);
        return "NtResumeProcess pid=" + ps[0].Id + " status=0x" + st.ToString("X8");
    }
}
"@
Add-Type -TypeDefinition $src
[FgResume]::Run()
