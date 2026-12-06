using System.Runtime.InteropServices;
using System.Security.Principal;
using AntiPilot.Native;

namespace AntiPilot.Services;

public sealed record ProcessPrivilegeInfo(
    bool? IsElevated,
    int? IntegrityRid,
    bool AccessDenied);

public static class ElevationService
{
    private static readonly Lazy<bool> SelfElevatedLazy = new(ComputeSelfElevated);
    private static readonly Lazy<int?> SelfIntegrityLazy = new(() => QueryTokenPrivilege(Win32.GetCurrentProcess()).IntegrityRid);

    public static bool IsCurrentProcessElevated() => SelfElevatedLazy.Value;

    public static int? GetCurrentIntegrityRid() => SelfIntegrityLazy.Value;

    public static ProcessPrivilegeInfo GetProcessPrivilegeInfo(int processId)
    {
        if (processId <= 0)
            return new ProcessPrivilegeInfo(null, null, false);

        IntPtr hProc = Win32.OpenProcess(Win32.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)processId);
        if (hProc == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            if (err == Win32.ERROR_ACCESS_DENIED)
            {
                return new ProcessPrivilegeInfo(true, null, true);
            }
            return new ProcessPrivilegeInfo(null, null, false);
        }

        try
        {
            return QueryTokenPrivilege(hProc);
        }
        finally
        {
            Win32.CloseHandle(hProc);
        }
    }

    public static bool IsTargetBlockedByUipi(int targetProcessId, out ProcessPrivilegeInfo targetInfo)
    {
        targetInfo = GetProcessPrivilegeInfo(targetProcessId);

        int selfRid = GetCurrentIntegrityRid()
            ?? (IsCurrentProcessElevated() ? Win32.SECURITY_MANDATORY_HIGH_RID : Win32.SECURITY_MANDATORY_MEDIUM_RID);

        if (targetInfo.IntegrityRid.HasValue)
        {
            return targetInfo.IntegrityRid.Value > selfRid;
        }

        if (!IsCurrentProcessElevated() && (targetInfo.IsElevated == true || targetInfo.AccessDenied))
        {
            return true;
        }

        return false;
    }

    private static bool ComputeSelfElevated()
    {
        var info = QueryTokenPrivilege(Win32.GetCurrentProcess());
        if (info.IsElevated.HasValue)
            return info.IsElevated.Value;

        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static ProcessPrivilegeInfo QueryTokenPrivilege(IntPtr hProcess)
    {
        if (!Win32.OpenProcessToken(hProcess, Win32.TOKEN_QUERY, out IntPtr hToken))
        {
            int err = Marshal.GetLastWin32Error();
            if (err == Win32.ERROR_ACCESS_DENIED)
            {
                return new ProcessPrivilegeInfo(true, null, true);
            }
            return new ProcessPrivilegeInfo(null, null, false);
        }

        try
        {
            bool? isElevated = QueryTokenElevation(hToken);
            int? integrityRid = QueryTokenIntegrityRid(hToken);
            if (isElevated == false && integrityRid >= Win32.SECURITY_MANDATORY_HIGH_RID)
            {
                isElevated = true;
            }
            return new ProcessPrivilegeInfo(isElevated, integrityRid, false);
        }
        finally
        {
            Win32.CloseHandle(hToken);
        }
    }

    private static bool? QueryTokenElevation(IntPtr hToken)
    {
        int size = sizeof(int);
        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            if (Win32.GetTokenInformation(hToken, Win32.TOKEN_ELEVATION, buf, (uint)size, out _))
            {
                return Marshal.ReadInt32(buf) != 0;
            }
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static int? QueryTokenIntegrityRid(IntPtr hToken)
    {
        Win32.GetTokenInformation(hToken, Win32.TOKEN_INTEGRITY_LEVEL, IntPtr.Zero, 0, out uint needed);
        if (needed == 0)
            return null;

        IntPtr buf = Marshal.AllocHGlobal((int)needed);
        try
        {
            if (!Win32.GetTokenInformation(hToken, Win32.TOKEN_INTEGRITY_LEVEL, buf, needed, out _))
                return null;

            // TOKEN_MANDATORY_LABEL starts with SID_AND_ATTRIBUTES { IntPtr Sid; uint Attributes; }
            IntPtr pSid = Marshal.ReadIntPtr(buf, 0);
            if (pSid == IntPtr.Zero)
                return null;

            IntPtr pCount = Win32.GetSidSubAuthorityCount(pSid);
            if (pCount == IntPtr.Zero)
                return null;

            byte subCount = Marshal.ReadByte(pCount);
            if (subCount == 0)
                return null;

            IntPtr pRid = Win32.GetSidSubAuthority(pSid, (uint)(subCount - 1));
            if (pRid == IntPtr.Zero)
                return null;

            return Marshal.ReadInt32(pRid);
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }
}
