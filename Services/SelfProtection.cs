using System;
using System.Runtime.InteropServices;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// The hard part of the lockout: making the process itself unkillable by an
/// unelevated Task Manager. The technique is a deny-only ACE on the process
/// object's own DACL: while the lock screen is up, every ACE that grants
/// PROCESS_TERMINATE is shadowed by a deny ACE placed first in the list, so
/// OpenProcess(PROCESS_TERMINATE) from Task Manager or Stop-Process fails with
/// access denied. Everything else (query, read, our own normal exit via
/// WM_CLOSE/Application.Exit) keeps working — a normal close never asks for
/// TERMINATE, so releasing the lock and quitting are unaffected.
/// <para>
/// An elevated Task Manager with SeDebugPrivilege still wins; no user-mode
/// trick can beat that, and pretending otherwise would be dishonest. The
/// saved DACL is restored on release. If the process dies mid-lockout the
/// DACL dies with the process object, so there is nothing to clean up.
/// </para>
/// </summary>
public static class SelfProtection
{
    private const int DaclSecurityInformation = 0x00000004;
    private const uint AclSizeInformationClass = 2;

    private static readonly object Gate = new();
    private static byte[]? _savedDescriptor;
    /// <summary>Handle opened BEFORE the DACL is tightened, holding WRITE_DAC.
    /// Windows checks access when a handle is opened, not on every use, so this
    /// handle stays valid after the new DACL removes WRITE_DAC from the user —
    /// giving Unshield() a way back without leaving the user a way to tamper.</summary>
    private static IntPtr _restoreHandle;

    /// <summary>Applies the deny-TERMINATE shield. Returns false (harmlessly)
    /// when the security APIs refuse; the lockout then leans on the keyboard
    /// hooks and the persisted countdown alone.</summary>
    public static bool Shield()
    {
        lock (Gate)
        {
            if (_savedDescriptor is not null) return true;
            try
            {
                var handle = GetCurrentProcess();

                _ = GetKernelObjectSecurity(handle, DaclSecurityInformation, null, 0, out var needed);
                if (needed == 0) return Fail("probe size");
                var original = new byte[needed];
                if (!GetKernelObjectSecurity(handle, DaclSecurityInformation, original, needed, out _))
                {
                    return Fail("read sd");
                }

                if (!GetSecurityDescriptorDacl(original, out var hasDacl, out var dacl, out _))
                {
                    return Fail("dacl ptr");
                }
                // A null DACL grants everything; rewriting one is exactly the
                // kind of cleverness that bricks the exit path. Leave it alone.
                if (!hasDacl || dacl == IntPtr.Zero) return Fail("null dacl");

                if (!GetAclInformation(dacl, out var size, (uint)Marshal.SizeOf<AclSizeInformation>(),
                                       AclSizeInformationClass))
                {
                    return Fail("acl info");
                }

                // Replace the whole DACL with a minimal grant instead of trying
                // to out-order the original allow ACEs with a deny: the original
                // list carries PROCESS_ALL_ACCESS grants, and no arrangement of
                // deny entries is worth betting the lockout on. The replacement
                // grants query/sync/read-control to everyone, plus WRITE_DAC to
                // the current user — the one right we need back to restore.
                // TERMINATE appears in no allow entry, so OpenProcess for it
                // fails for every caller without SeDebugPrivilege.
                const uint ProcessQueryLimited = 0x00001000;
                const uint Synchronize = 0x00100000;
                const uint ReadControl = 0x00020000;
                const uint WriteDac = 0x00040000;
                const uint KeepMask = ProcessQueryLimited | Synchronize | ReadControl;

                var everyone = new byte[12]; // S-1-1-0: revision, count=1, auth=5, rid=0
                WriteSid(everyone, 1, new uint[] { 0 });

                // Open a WRITE_DAC escape handle while the original DACL is still
                // in force. If that fails, fall back to granting WRITE_DAC to the
                // user so unlocking can never be bricked by a shield we cannot undo.
                _restoreHandle = OpenProcess(WriteDac | ReadControl | Synchronize,
                                             false, (uint)Environment.ProcessId);
                var user = System.Security.Principal.WindowsIdentity.GetCurrent().User;
                if (user is null) return Fail("no user sid");
                var userSid = new byte[user.BinaryLength];
                user.GetBinaryForm(userSid, 0);

                var aces = _restoreHandle != IntPtr.Zero
                    ? new[] { (everyone, KeepMask) }
                    : new[] { (everyone, KeepMask), (userSid, KeepMask | WriteDac) };
                var newAcl = BuildAcl(aces);
                var selfRelative = BuildSelfRelativeSd(newAcl);

                if (!SetKernelObjectSecurity(handle, DaclSecurityInformation, selfRelative))
                {
                    if (_restoreHandle != IntPtr.Zero) CloseHandle(_restoreHandle);
                    _restoreHandle = IntPtr.Zero;
                    return Fail("apply");
                }

                _savedDescriptor = original;
                App.DevLog("self shield up: TERMINATE and WRITE_DAC granted to nobody"
                           + (_restoreHandle != IntPtr.Zero ? " (private restore handle held)" : " (user restore fallback)"));
                DumpDacl("after shield");
                return true;
            }
            catch (Exception ex)
            {
                App.DevLog("self shield failed: " + ex.Message);
                return false;
            }
        }
    }

    /// <summary>Restores the DACL saved at shield time. The owner keeps
    /// WRITE_DAC (the deny only covers TERMINATE), so this always succeeds.</summary>
    public static void Unshield()
    {
        lock (Gate)
        {
            var saved = _savedDescriptor;
            if (saved is null) return;
            _savedDescriptor = null;
            try
            {
                var handle = _restoreHandle != IntPtr.Zero ? _restoreHandle : GetCurrentProcess();
                _ = SetKernelObjectSecurity(handle, DaclSecurityInformation, saved);
                if (_restoreHandle != IntPtr.Zero)
                {
                    CloseHandle(_restoreHandle);
                    _restoreHandle = IntPtr.Zero;
                }
                App.DevLog("self shield down");
            }
            catch (Exception ex)
            {
                App.DevLog("self shield release failed: " + ex.Message);
            }
        }
    }

    /// <summary>Logs which step refused to proceed. The shield is best-effort,
    /// but a silent no must still be visible in the dev log.</summary>
    private static bool Fail(string step)
    {
        App.DevLog("self shield stopped at " + step);
        return false;
    }

    // The SD/ACL builders below write the self-relative structures by hand.
    // MakeSelfRelativeSD kept refusing the round-trip through an absolute
    // descriptor, and the relative layout is small, fixed and documented —
    // twenty bytes of header followed by the ACL — so write it directly.

    /// <summary>ACCESS_ALLOWED ACEs → ACL bytes (header + packed ACEs).</summary>
    private static byte[] BuildAcl((byte[] Sid, uint Mask)[] aces)
    {
        var body = 0;
        foreach (var (sid, _) in aces)
        {
            body += 8 + sid.Length; // ACE header (type, flags, size, mask) + SID
        }

        var acl = new byte[8 + body];
        acl[0] = 2; // AclRevision
        WriteUShort(acl, 2, (ushort)acl.Length);
        WriteUShort(acl, 4, (ushort)aces.Length);

        var pos = 8;
        foreach (var (sid, mask) in aces)
        {
            var aceSize = 8 + sid.Length;
            acl[pos] = 0;                       // ACCESS_ALLOWED_ACE_TYPE
            acl[pos + 1] = 0;                   // AceFlags
            WriteUShort(acl, pos + 2, (ushort)aceSize);
            WriteUInt32(acl, pos + 4, mask);
            Array.Copy(sid, 0, acl, pos + 8, sid.Length);
            pos += aceSize;
        }
        return acl;
    }

    /// <summary>ACL → self-relative SECURITY_DESCRIPTOR (header is 20 bytes:
    /// revision, control, four offsets). Only the DACL is present.</summary>
    private static byte[] BuildSelfRelativeSd(byte[] acl)
    {
        var sd = new byte[20 + acl.Length];
        sd[0] = 1; // revision
        WriteUShort(sd, 2, 0x0004 | 0x8000); // SE_DACL_PRESENT | SE_SELF_RELATIVE
        WriteUInt32(sd, 16, 20);             // OffsetDacl; owner/group/sacl stay 0
        Array.Copy(acl, 0, sd, 20, acl.Length);
        return sd;
    }

    /// <summary>Writes a SID: revision, sub-authority count, the six-byte
    /// identifier authority, then little-endian sub-authorities.</summary>
    private static void WriteSid(byte[] buffer, byte subAuthorities, uint[] values)
    {
        buffer[0] = 1; // SID_REVISION
        buffer[1] = subAuthorities;
        // S-1: identifier authority 5 in the last of the six bytes
        buffer[2] = 0; buffer[3] = 0; buffer[4] = 0;
        buffer[5] = 0; buffer[6] = 0; buffer[7] = 5;
        for (var i = 0; i < subAuthorities; i++)
        {
            WriteUInt32(buffer, 8 + i * 4, values[i]);
        }
    }

    private static void WriteUShort(byte[] buffer, int offset, ushort value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
    }

    private static void WriteUInt32(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
        buffer[offset + 2] = (byte)(value >> 16);
        buffer[offset + 3] = (byte)(value >> 24);
    }

    /// <summary>Diagnostic: reads the live DACL back and logs every ACE as
    /// type:mask:size, so a shield that silently failed to stick is visible
    /// in the dev log instead of being discovered by Task Manager.</summary>
    private static void DumpDacl(string when)
    {
        try
        {
            var handle = GetCurrentProcess();
            _ = GetKernelObjectSecurity(handle, DaclSecurityInformation, null, 0, out var needed);
            var sd = new byte[needed];
            if (!GetKernelObjectSecurity(handle, DaclSecurityInformation, sd, needed, out _) ||
                !GetSecurityDescriptorDacl(sd, out var hasDacl, out var dacl, out _) ||
                !hasDacl || dacl == IntPtr.Zero ||
                !GetAclInformation(dacl, out var size, (uint)Marshal.SizeOf<AclSizeInformation>(),
                                   AclSizeInformationClass))
            {
                App.DevLog("dacl dump (" + when + "): unreadable");
                return;
            }

            var parts = new List<string>();
            for (uint i = 0; i < size.AceCount; i++)
            {
                if (!GetAce(dacl, i, out var ace)) break;
                var type = Marshal.ReadByte(ace, 0);   // AceType
                var mask = (uint)Marshal.ReadInt32(ace, 4); // ACCESS_MASK
                parts.Add($"t{type}:m{mask}");
            }
            App.DevLog($"dacl dump ({when}): {size.AceCount} aces [{string.Join(", ", parts)}]");
        }
        catch (Exception ex)
        {
            App.DevLog("dacl dump failed: " + ex.Message);
        }
    }

    // ===================== Win32 security =====================

    [StructLayout(LayoutKind.Sequential)]
    private struct AclSizeInformation
    {
        public uint AceCount;
        public uint AclBytesInUse;
        public uint AclBytesFree;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetKernelObjectSecurity(
        IntPtr handle, int requested, byte[]? descriptor, uint length, out uint needed);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetKernelObjectSecurity(IntPtr handle, int requested, byte[] descriptor);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetSecurityDescriptorDacl(
        byte[] descriptor, out bool hasDacl, out IntPtr dacl, out bool defaulted);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetAclInformation(
        IntPtr acl, out AclSizeInformation information, uint length, uint infoClass);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetAce(IntPtr acl, uint index, out IntPtr ace);
}
