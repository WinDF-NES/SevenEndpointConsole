using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace SevenEndpoint.Console.Services;

/// <summary>Authorization level an action can demand.</summary>
public enum AuthLevel
{
    /// <summary>No check at all — the default for every action.</summary>
    None = 0,
    /// <summary>Retired. Kept so old settings files still deserialise; the value
    /// is promoted to <see cref="Admin"/> on load.</summary>
    User = 1,
    /// <summary>Satisfied by the administrator method set.</summary>
    Admin = 2,
}

/// <summary>How an identity is proven.</summary>
public enum AuthMethod
{
    Password = 0,
    UsbKey = 1,
    WindowsHello = 2,
}

/// <summary>
/// Local access control: the password, the bound USB key, which methods satisfy
/// which level, and the per-action policy.
/// <para>
/// Deliberately local-only. The console is unpackaged and single-user, so there
/// is no directory to ask — this is the "don't let someone at the keyboard walk
/// off with the console" kind of protection, not an enterprise identity system,
/// and pretending otherwise would be worse than saying so.
/// </para>
/// </summary>
public static class AccessControl
{
    /// <summary>Protected actions. The strings are persisted, so they are stable
    /// identifiers, not labels.</summary>
    public const string ActOpen = "open";
    public const string ActExit = "exit";
    public const string ActSettings = "settings";
    public const string ActAuth = "auth";
    public const string ActLimits = "limits";
    public const string ActQuiet = "quiet";
    public const string ActPolicy = "policy";
    public const string ActReset = "reset";

    // ---- per-page locks ----
    // One action per destination, so "which pages may this person open" is
    // answered by the same list as everything else instead of a separate ACL.
    // The strings are persisted, so they never change once shipped.
    public const string ActPageDash = "page_dash";
    public const string ActPageNotis = "page_notis";
    public const string ActPageInter = "page_inter";
    public const string ActPageQuar = "page_quar";
    public const string ActPageChains = "page_chains";
    public const string ActPageLogs = "page_logs";
    public const string ActPageScan = "page_scan";
    public const string ActPageCloud = "page_cloud";
    public const string ActPageToolbox = "page_toolbox";
    public const string ActPageCleanup = "page_cleanup";
    public const string ActPageBoost = "page_boost";
    public const string ActToolAutorun = "tool_autorun";
    public const string ActToolUninstall = "tool_uninstall";
    public const string ActPageSettings = "page_settings";
    public const string ActPageAbout = "page_about";

    /// <summary>Order shown in Settings. The first four guard something the
    /// everyday user can reach; the last three guard the policy itself, so
    /// handing them out separately stops "may change one switch" from also
    /// meaning "may rewrite who has to authenticate". The page locks come last
    /// because they are a different question: which destinations are open.</summary>
    public static readonly string[] Actions =
    {
        ActOpen, ActSettings, ActAuth, ActLimits, ActQuiet, ActPolicy, ActReset, ActExit,
        ActPageDash, ActPageNotis, ActPageInter, ActPageQuar, ActPageChains, ActPageLogs,
        ActPageScan, ActPageCloud, ActPageToolbox, ActPageCleanup, ActPageBoost, ActToolAutorun, ActToolUninstall,
        ActPageSettings, ActPageAbout,
    };

    /// <summary>
    /// The policy that guards a destination, or null when the tag is not a
    /// destination (tool sub-pages reuse their parent's lock through the table
    /// below, so this covers everything the shell can navigate to).
    /// </summary>
    public static string? ActionForPage(string tag) => tag switch
    {
        "dash" => ActPageDash,
        "notis" => ActPageNotis,
        "inter" => ActPageInter,
        "quar" => ActPageQuar,
        "chains" => ActPageChains,
        "logs" => ActPageLogs,
        "scan" => ActPageScan,
        "cloud" => ActPageCloud,
        "toolbox" => ActPageToolbox,
        "cleanup" => ActPageCleanup,
        "boost" => ActPageBoost,
        "tool-autorun" => ActToolAutorun,
        "tool-uninstall" => ActToolUninstall,
        "set" => ActPageSettings,
        "about" => ActPageAbout,
        _ => null,
    };

    public const int DefaultIterations = 210_000;
    private const int MinPasswordLength = 4;

    /// <summary>Name of the marker file written to a bound key.</summary>
    private const string MarkerName = ".sevenkey";

    // ===================== password =====================

    public static bool HasPassword => !string.IsNullOrEmpty(AppSettings.PasswordHash)
                                      && !string.IsNullOrEmpty(AppSettings.PasswordSalt);

    /// <summary>True when the password typed now matches the stored digest.</summary>
    public static bool CheckPassword(string candidate)
    {
        if (!HasPassword) return false;

        try
        {
            var salt = Convert.FromBase64String(AppSettings.PasswordSalt!);
            var expected = Convert.FromBase64String(AppSettings.PasswordHash!);
            var actual = Derive(candidate, salt, AppSettings.PasswordIterations);
            // Fixed-time compare: a byte-by-byte early exit leaks how much of the
            // digest matched to anyone who can time the dialog.
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Sets or replaces the password. Returns false with a message key when the
    /// current password is wrong or the new one is unusable.
    /// </summary>
    public static bool SetPassword(string current, string next, out string errorKey)
    {
        errorKey = "";
        if (HasPassword && !CheckPassword(current))
        {
            errorKey = "PwdWrong";
            return false;
        }

        if (next is null || next.Length < MinPasswordLength)
        {
            errorKey = "PwdRequired";
            return false;
        }

        WritePassword(next);
        return true;
    }

    /// <summary>Removes the password and drops it from both method sets, so no
    /// level is left pointing at a method that can never pass.</summary>
    public static void RemovePassword()
    {
        AppSettings.SetPasswordRecord(null, null, DefaultIterations);
        SetMethods(AuthLevel.User, MethodsFor(AuthLevel.User).Where(m => m != AuthMethod.Password));
        SetMethods(AuthLevel.Admin, MethodsFor(AuthLevel.Admin).Where(m => m != AuthMethod.Password));
    }

    /// <summary>
    /// Replaces the password without asking for the old one. Only for callers
    /// that already proved themselves another way — today that is the recovery
    /// drive, which can lift a whole lockout, so it may certainly take the
    /// password back. Nothing else may call this: "no current password" is the
    /// difference between resetting and anyone walking up to an open console.
    /// </summary>
    public static bool ResetPassword(string next, out string errorKey)
    {
        errorKey = "";
        if (next is null || next.Length < MinPasswordLength)
        {
            errorKey = "PwdRequired";
            return false;
        }

        WritePassword(next);

        // A password no level may use is not a way back in. If removing it took
        // it out of every method set, put it back: the drive just proved the
        // machine belongs to whoever is setting it.
        if (!MethodsFor(AuthLevel.Admin).Contains(AuthMethod.Password)
            && !MethodsFor(AuthLevel.User).Contains(AuthMethod.Password))
        {
            SetMethods(AuthLevel.Admin, MethodsFor(AuthLevel.Admin).Append(AuthMethod.Password));
        }

        App.DevLog("password reset with the recovery drive");
        return true;
    }

    private static void WritePassword(string next)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Derive(next, salt, DefaultIterations);
        AppSettings.SetPasswordRecord(Convert.ToBase64String(hash), Convert.ToBase64String(salt), DefaultIterations);
    }

    private static byte[] Derive(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, 32);

    // ===================== USB key =====================

    public static bool HasUsbKey => !string.IsNullOrEmpty(AppSettings.UsbTag);

    public static string UsbLabel => AppSettings.UsbLabel ?? "";

    /// <summary>One ready removable volume. <see cref="Label"/> is the volume
    /// name — empty when the user never named the stick, which is the normal
    /// case for a freshly formatted one.</summary>
    public sealed record UsbDrive(string Root, string Label, string Detail)
    {
        /// <summary>"我的U盘 · E:" — or just "E:" when the volume has no name.
        /// One string for every list that shows a drive, so no list has to
        /// decide what to do with an nameless volume on its own.</summary>
        public string Display => string.IsNullOrWhiteSpace(Label) ? Detail : Label + "  ·  " + Detail;

        /// <summary>First line of a picker row: the name the owner gave the
        /// stick, or the letter when it never got one. Never both — the letter
        /// is on the second line, where the numbers are.</summary>
        public string DisplayName => string.IsNullOrWhiteSpace(Label) ? Detail : Label;

        /// <summary>"E:  ·  可用 128.4 GB / 230.8 GB" — free space is the one
        /// number that decides whether a stick is worth writing to. Falls back
        /// to the letter alone when the volume refuses to answer.</summary>
        public string CapacityLine
        {
            get
            {
                var trimmed = Root.TrimEnd('\\');
                var letter = trimmed.Length >= 2 && trimmed[1] == ':' ? trimmed[..2] : trimmed;
                try
                {
                    var info = new DriveInfo(Path.GetPathRoot(Root) ?? Root);
                    if (!info.IsReady) return letter;
                    return letter + "  ·  " + string.Format(
                        AuthStrings.T("RecoveryFree"),
                        Size(info.AvailableFreeSpace),
                        Size(info.TotalSize));
                }
                catch
                {
                    return letter;
                }
            }
        }

        private static string Size(long bytes)
        {
            const long Gb = 1L << 30;
            const long Mb = 1L << 20;
            if (bytes >= Gb) return (bytes / (double)Gb).ToString("0.#", CultureInfo.CurrentCulture) + " GB";
            return Math.Max(1, bytes / Mb).ToString("0", CultureInfo.CurrentCulture) + " MB";
        }
    }

    /// <summary>Ready removable drives, for the bind dialog.</summary>
    public static IReadOnlyList<UsbDrive> RemovableDrives()
    {
        var list = new List<UsbDrive>();

        // Test seam: a folder standing in for removable media. Without a USB
        // stick on the bench, neither binding a key nor creating a recovery
        // drive can be exercised at all — and an untested path is a broken one.
        var fake = Environment.GetEnvironmentVariable("SEVENENDPOINT_FAKE_RECOVERY");
        if (!string.IsNullOrWhiteSpace(fake))
        {
            // Test seam: a folder standing in for removable media. Without a USB
            // stick on the bench, neither binding a key nor creating a recovery
            // drive can be exercised at all — and an untested path is a broken one.
            //
            // It is the ONLY media the app sees while it is set. Mixing it with
            // whatever is plugged into the machine made the harness depend on
            // real hardware: with a stick attached, "bind" opened a drive picker
            // instead of binding the stand-in, and the test then waited forever
            // on a dialog it never expected.
            //
            // Several paths, separated by ';', stand for several sticks: the one
            // drive picker in the verification window can only be exercised with
            // more than one candidate on the bench.
            var n = 0;
            foreach (var part in fake.Split(';'))
            {
                if (string.IsNullOrWhiteSpace(part)) continue;
                var path = part.Trim();
                if (!Directory.Exists(path)) continue;
                n++;
                list.Add(new UsbDrive(Path.GetFullPath(path),
                                      n == 1 ? "TESTKEY" : "TESTKEY" + n,
                                      path));
            }
            if (n > 0) return list;
        }

        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (drive.DriveType != DriveType.Removable || !drive.IsReady) continue;
                    // The volume name, deliberately not the drive path: a stick
                    // with no name used to come back as "E:\" with the letter as
                    // its detail, which lists as "E:\  ·  E:".
                    list.Add(new UsbDrive(drive.RootDirectory.FullName,
                                          drive.VolumeLabel ?? "",
                                          drive.Name.TrimEnd('\\')));
                }
                catch
                {
                    // a drive that disappeared mid-enumeration is not an error
                }
            }
        }
        catch
        {
            // no drives at all
        }
        return list;
    }

    /// <summary>
    /// Binds the drive at <paramref name="root"/>: writes a random token to the
    /// marker file and stores serial + label + token as the fingerprint. The
    /// marker is what makes the check survive drive letters being reshuffled.
    /// </summary>
    public static bool BindUsb(string root, out string label)
    {
        label = "";
        try
        {
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            var marker = Path.Combine(root, MarkerName);
            File.WriteAllText(marker, token, Encoding.ASCII);
            label = new DriveInfo(root).VolumeLabel;
            if (string.IsNullOrWhiteSpace(label)) label = root.TrimEnd('\\');
            AppSettings.SetUsbKey(Fingerprint(root, token), label);
            return true;
        }
        catch (Exception ex)
        {
            App.DevLog("usb bind failed: " + ex.Message);
            return false;
        }
    }

    /// <summary>Unbinds the key and drops the method from both level sets.</summary>
    public static void RemoveUsbKey()
    {
        AppSettings.SetUsbKey(null, null);
        SetMethods(AuthLevel.User, MethodsFor(AuthLevel.User).Where(m => m != AuthMethod.UsbKey));
        SetMethods(AuthLevel.Admin, MethodsFor(AuthLevel.Admin).Where(m => m != AuthMethod.UsbKey));
    }

    /// <summary>True when the bound key is currently plugged in and its marker
    /// still carries the token written at bind time.</summary>
    public static bool UsbPresent()
    {
        if (!HasUsbKey) return false;
        foreach (var drive in RemovableDrives())
        {
            if (UsbMatches(drive.Root)) return true;
        }
        return false;
    }

    /// <summary>
    /// Proves one specific drive: the marker on it has to carry the token whose
    /// fingerprint is the stored tag. Used when the user picks which of several
    /// sticks to verify — checking "is any of them the key" would let a drive the
    /// user did not choose answer for the one they did.
    /// </summary>
    public static bool UsbMatches(string? root)
    {
        if (!HasUsbKey || string.IsNullOrWhiteSpace(root)) return false;
        try
        {
            var marker = Path.Combine(root, MarkerName);
            if (!File.Exists(marker)) return false;
            var token = File.ReadAllText(marker).Trim();
            if (string.IsNullOrEmpty(token)) return false;
            return Fingerprint(root, token) == AppSettings.UsbTag;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Root of the drive that currently answers to the bound tag, or
    /// null when the key is not plugged in. Lets the verification window start
    /// on the right drive instead of whichever one enumerates first.</summary>
    public static string? BoundUsbRoot()
    {
        if (!HasUsbKey) return null;
        foreach (var drive in RemovableDrives())
        {
            if (UsbMatches(drive.Root)) return drive.Root;
        }
        return null;
    }

    private static string Fingerprint(string root, string token)
    {
        var serial = VolumeSerial(root);
        var label = "";
        try { label = new DriveInfo(root).VolumeLabel ?? ""; } catch { }
        return serial + "|" + label + "|" + token;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeInformationW(
        string root, StringBuilder volumeName, int volumeNameSize,
        out uint serial, out uint maxComponent, out uint flags,
        StringBuilder fileSystem, int fileSystemSize);

    private static string VolumeSerial(string root)
    {
        try
        {
            var ok = GetVolumeInformationW(root, new StringBuilder(256), 256,
                                           out var serial, out _, out _,
                                           new StringBuilder(256), 256);
            if (ok) return serial.ToString("X8");
        }
        catch
        {
            // fall through to the drive name: a weaker fingerprint beats none
        }
        return root.TrimEnd('\\').ToUpperInvariant();
    }

    // ===================== methods per level =====================

    public static IReadOnlyList<AuthMethod> MethodsFor(AuthLevel level)
    {
        var raw = level == AuthLevel.Admin ? AppSettings.AdminMethods : AppSettings.UserMethods;
        return raw.Where(v => v is >= 0 and <= 2).Select(v => (AuthMethod)v).ToArray();
    }

    public static void SetMethods(AuthLevel level, IEnumerable<AuthMethod> methods)
    {
        if (level == AuthLevel.None) return;
        var list = methods.Distinct().OrderBy(m => (int)m).Select(m => (int)m).ToArray();
        AppSettings.SetMethods((int)level, list);

        // A level nobody can prove must not keep guarding actions: that would
        // leave the console with a policy it can never satisfy.
        if (list.Length == 0) ClearPolicyFor(level);
    }

    /// <summary>Downgrades every action that pointed at <paramref name="level"/>
    /// to "no authentication".</summary>
    public static void ClearPolicyFor(AuthLevel level)
    {
        foreach (var action in Actions)
        {
            if (LevelFor(action) == level) SetLevel(action, AuthLevel.None);
        }
    }

    /// <summary>True when the level has at least one usable method. A configured
    /// method whose backing secret was removed does not count.</summary>
    public static bool IsConfigured(AuthLevel level)
    {
        foreach (var method in MethodsFor(level))
        {
            switch (method)
            {
                case AuthMethod.Password when HasPassword:
                case AuthMethod.UsbKey when HasUsbKey:
                case AuthMethod.WindowsHello:
                    return true;
            }
        }
        return false;
    }

    /// <summary>Human summary for a level row: "密码 · U 盘密钥" or "未设置".</summary>
    public static string DescribeMethods(AuthLevel level)
    {
        var names = MethodsFor(level)
            .Where(m => m != AuthMethod.Password || HasPassword)
            .Where(m => m != AuthMethod.UsbKey || HasUsbKey)
            .Select(MethodName)
            .ToList();
        return names.Count == 0 ? AuthStrings.T("NotSet") : string.Join(" · ", names);
    }

    public static string MethodName(AuthMethod method) => AuthStrings.T(method switch
    {
        AuthMethod.Password => "M_Pwd",
        AuthMethod.UsbKey => "M_Usb",
        _ => "M_Hello",
    });

    // ===================== policy =====================

    public static AuthLevel LevelFor(string action)
    {
        return AppSettings.Policy.TryGetValue(action, out var v) && v is >= 0 and <= 2
            ? (AuthLevel)v
            : AuthLevel.None;
    }

    public static void SetLevel(string action, AuthLevel level) =>
        AppSettings.SetPolicy(action, (int)level);

    public static string ActionName(string action) => action switch
    {
        // Page locks borrow the navigation labels: the row the user ticks in
        // Settings then says exactly what the sidebar row says, in every one of
        // the eighteen languages, without a second copy to keep in sync.
        ActPageDash => Localization.T("Nav_Dashboard"),
        ActPageNotis => Localization.T("Nav_Notifications"),
        ActPageInter => Localization.T("Nav_Interceptions"),
        ActPageQuar => Localization.T("Nav_Quarantine"),
        ActPageChains => Localization.T("Nav_AttackChains"),
        ActPageLogs => Localization.T("Nav_Logs"),
        ActPageScan => Localization.T("Nav_Scan"),
        ActPageCloud => Localization.T("Nav_CloudScan"),
        ActPageToolbox => Localization.T("Nav_Toolbox"),
        ActPageCleanup => Localization.T("Nav_Cleanup"),
        ActPageBoost => Localization.T("Nav_Boost"),
        ActPageSettings => Localization.T("Nav_Settings"),
        ActPageAbout => Localization.T("Nav_About"),
        ActToolAutorun => Localization.T("Tool_AutorunTitle"),
        ActToolUninstall => Localization.T("Tool_UninstallTitle"),

        ActOpen => AuthStrings.T("Act_Open"),
        ActExit => AuthStrings.T("Act_Exit"),
        ActSettings => AuthStrings.T("Act_Settings"),
        ActAuth => AuthStrings.T("Act_Auth"),
        ActLimits => AuthStrings.T("Act_Limits"),
        ActQuiet => AuthStrings.T("Act_Quiet"),
        ActPolicy => AuthStrings.T("Act_Policy"),
        _ => AuthStrings.T("Act_Reset"),
    };

    // ===================== lockout + session =====================

    private static int _failures;
    private static DateTime _lockedUntilUtc = DateTime.MinValue;
    private static bool _hydrated;

    /// <summary>Set while the lockout has no deadline at all: the armed state
    /// that only a recovery drive can clear. Persisted as the sentinel string
    /// below, so it survives a kill or a reboot like a normal deadline does.</summary>
    private static bool _permanent;

    /// <summary>What <see cref="AppSettings.LockUntilUtc"/> holds for a permanent
    /// lockout. Not a date: DateTime.MaxValue round-trips through local time and
    /// overflows, which is a crash on the first tick after a restart.</summary>
    private const string ForeverUtc = "forever";

    /// <summary>True when the lockout has no end date — the disabled screen is
    /// then a permanent state rather than a countdown.</summary>
    public static bool LockPermanent
    {
        get
        {
            _ = LockRemainingSeconds;  // hydrates on first touch
            return _permanent;
        }
    }

    /// <summary>Seconds left on the current lockout, 0 when unlocked.</summary>
    public static int LockRemainingSeconds
    {
        get
        {
            // First ask after a restart: the deadline survives process death,
            // so a console that was killed mid-lockout re-arms on launch.
            if (!_hydrated)
            {
                _hydrated = true;
                if (string.Equals(AppSettings.LockUntilUtc, ForeverUtc, StringComparison.Ordinal))
                {
                    _permanent = true;
                }
                else if (DateTime.TryParse(AppSettings.LockUntilUtc,
                                      System.Globalization.CultureInfo.InvariantCulture,
                                      System.Globalization.DateTimeStyles.RoundtripKind,
                                      out var until) && until > _lockedUntilUtc)
                {
                    _lockedUntilUtc = until.ToUniversalTime();
                }
            }

            // No deadline to count to: the bar is full and the screen says so.
            if (_permanent) return int.MaxValue;

            return _lockedUntilUtc > DateTime.UtcNow
                ? (int)Math.Ceiling((_lockedUntilUtc - DateTime.UtcNow).TotalSeconds)
                : Expire();
        }
    }

    /// <summary>Drops the persisted deadline the first tick after it runs out,
    /// so the settings file does not carry a stale lock forever.</summary>
    private static int Expire()
    {
        _permanent = false;
        if (AppSettings.LockUntilUtc is not null)
        {
            AppSettings.SetLockUntilUtc(null);
        }
        return 0;
    }

    /// <summary>Length of one full lockout, in seconds — the denominator for the
    /// progress bar on the lock screen.</summary>
    public static int LockTotalSeconds =>
        LockPermanent ? int.MaxValue : Math.Max(1, AppSettings.LockMinutes * 60);

    /// <summary>Raised when an attempt-count lockout is armed. The shell answers
    /// it with the full-screen disabled screen.</summary>
    public static event Action? Locked;

    /// <summary>Counts one failed attempt, arming a lockout when the limit is hit.</summary>
    public static void RecordFailure()
    {
        _failures++;

        // Two reasons to stop here, and they point the same way: a policy with
        // no limit has nothing to count towards, and a count still short of the
        // limit is not the limit yet. Written the other way round this armed on
        // the FIRST wrong password and never on the fifth.
        if (AppSettings.FailLimit <= 0 || _failures < AppSettings.FailLimit) return;

        // Nothing to count: the screen stays up until a recovery drive says
        // otherwise, and no amount of waiting changes that.
        if (AppSettings.LockMinutes == AppSettings.LockMinutesForever)
        {
            _failures = 0;
            _permanent = true;
            _lockedUntilUtc = DateTime.MinValue;
            AppSettings.SetLockUntilUtc(ForeverUtc);
            App.DevLog("access control armed permanently");
            Locked?.Invoke();
            return;
        }

        if (AppSettings.LockMinutes > 0)
        {
            _lockedUntilUtc = DateTime.UtcNow.AddMinutes(AppSettings.LockMinutes);
            _failures = 0;
            // Persist: the countdown must survive the process being killed,
            // the machine being signed out, anything short of the deadline.
            AppSettings.SetLockUntilUtc(_lockedUntilUtc.ToString("o"));
            App.DevLog($"access control locked for {AppSettings.LockMinutes} min");
            Locked?.Invoke();
        }
    }

    public static void ResetFailures()
    {
        _failures = 0;
        _permanent = false;
        _lockedUntilUtc = DateTime.MinValue;
        AppSettings.SetLockUntilUtc(null);
    }

    // Session: one verification covers a level for the time the user stays on
    // the page it was raised for, so a run of related actions does not turn into
    // a password prompt each time. Admin also satisfies user — asking an
    // administrator to re-prove a lower level would be pointless ceremony.
    //
    // There is deliberately no timer here. A clock-based session means the
    // section can re-mask itself in the middle of an edit, which reads as the
    // lock "randomly" eating keystrokes; the window is closed by leaving the
    // page (see LockManagement) instead, which is both predictable and stricter.
    private static bool _userSession;
    private static bool _adminSession;

    public static bool SessionValid(AuthLevel level) => level switch
    {
        AuthLevel.None => true,
        AuthLevel.User => _userSession || _adminSession,
        AuthLevel.Admin => _adminSession,
        _ => false,
    };

    public static void OpenSession(AuthLevel level)
    {
        if (level == AuthLevel.Admin)
        {
            _adminSession = true;
            _userSession = true;
        }
        else if (level == AuthLevel.User)
        {
            _userSession = true;
        }
    }

    public static void CloseSessions()
    {
        _userSession = false;
        _adminSession = false;
    }

    // ---- recovery key ----
    //
    // The owner's last way back into a console nobody can prove anything on.
    // Deliberately invisible: the stick is an ordinary stick that happens to
    // carry one hidden file — random name, encrypted contents — so nothing on
    // it says what it is. No volume label, no telling file name, no plain text.
    //
    // It is bound to this PC. The key file is encrypted with a key derived from
    // this machine's identity, so a stick written here is a brick everywhere
    // else, and a stick written elsewhere decrypts to nothing here. The earlier
    // format was deliberately portable ("one stick opens every install") and
    // that is exactly the property to remove from something that resets the
    // password and lifts a permanent lockout: a drive lost in a bag would
    // otherwise be a master key to every machine running this console.

    /// <summary>Plain text inside the file, one prefix per format. Versioned so
    /// a later format can be told apart instead of being accepted as this one.
    /// <para><c>/1</c> is read-only now, for sticks already in the field.</para></summary>
    private const string RecoveryPlain = "SEVENENDPOINT-RECOVERY/2";
    private const string RecoveryPlainV1 = "SEVENENDPOINT-RECOVERY/1";

    /// <summary>The material every build ships with. It never leaves the binary,
    /// but on its own it opens the same door anywhere — which is why the key
    /// actually used is this folded with the machine id.</summary>
    private static readonly byte[] RecoverySecret =
        SHA256.HashData(Encoding.UTF8.GetBytes(
            "SevenEndpoint.Recovery.v1|4f1c9d2a7b3e5068|newera2625"));

    /// <summary>Identity of this PC, computed once. Declared before
    /// <see cref="RecoveryKey"/> on purpose: static field initialisers run in
    /// declaration order, and the key is derived from it.</summary>
    private static readonly Lazy<string> MachineIdSource =
        new(ComputeMachineId, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

    private static string MachineId => MachineIdSource.Value;

    /// <summary>The machine id, as a fixed-width token with no separator in it.
    /// It goes into the payload, which is a <c>|</c>-separated record — the raw
    /// id is itself two fields joined by <c>|</c>, so writing it verbatim split
    /// the record in the wrong place and made every key look foreign.</summary>
    private static readonly string MachineTag =
        Convert.ToHexString(
            HMACSHA256.HashData(RecoverySecret, Encoding.UTF8.GetBytes("tag|" + MachineId))[..8])
            .ToLowerInvariant();

    /// <summary>What the current format is encrypted with: the build's secret
    /// folded with this machine's id. A key file from another PC is not
    /// "rejected" — it simply cannot be decrypted here.</summary>
    private static readonly byte[] RecoveryKey =
        HMACSHA256.HashData(RecoverySecret, Encoding.UTF8.GetBytes("key|" + MachineId));

    /// <summary>First bytes of every key file, from either format: an HMAC over
    /// a fixed word with the build's secret. Machine-independent on purpose —
    /// it is how a foreign stick is recognised as "one of ours, wrong PC"
    /// instead of being dismissed as a random file.</summary>
    private static readonly byte[] RecoveryMagic =
        HMACSHA256.HashData(RecoverySecret, Encoding.ASCII.GetBytes("magic"))[..8];

    private const int RecoveryNonce = 12;
    private const int RecoveryTag = 16;

    /// <summary>
    /// Windows installation id plus the system volume's serial. Never written
    /// anywhere in the clear and never sent anywhere; it exists so that a stick
    /// made on another machine derives a different key.
    /// </summary>
    private static string ComputeMachineId()
    {
        var parts = new List<string>();
        try
        {
            using var baseKey = Microsoft.Win32.RegistryKey.OpenBaseKey(
                Microsoft.Win32.RegistryHive.LocalMachine,
                Microsoft.Win32.RegistryView.Registry64);
            using var cryptography = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            if (cryptography?.GetValue("MachineGuid") is string guid && guid.Length > 0)
            {
                parts.Add(guid.Trim().ToLowerInvariant());
            }
        }
        catch
        {
            // a locked-down hive is not a reason to refuse to work
        }

        try
        {
            var system = Path.GetPathRoot(Environment.SystemDirectory);
            if (!string.IsNullOrEmpty(system)) parts.Add(VolumeSerial(system));
        }
        catch
        {
            // same: one of the two parts is already enough to be machine-specific
        }

        if (parts.Count == 0)
        {
            // Last resort. Weaker than the two above, but a machine whose hive
            // and system volume are both unreadable still gets a bound key.
            parts.Add(Environment.MachineName.ToLowerInvariant());
        }

        return string.Join("|", parts);
    }

    // Scanning a USB stick once a second is a lot of I/O for a poll, and the
    // answer only has to be a second or two old for the screen to lift in time.
    private static DateTime _recoveryCheckedUtc = DateTime.MinValue;
    private static bool _recoveryCached;

    /// <summary>True when a recovery stick is attached.</summary>
    public static bool RecoveryPresent()
    {
        // Test seam: without removable hardware the recovery path cannot be
        // exercised at all, so an explicit path can stand in for a drive.
        var fake = Environment.GetEnvironmentVariable("SEVENENDPOINT_FAKE_RECOVERY");
        if (!string.IsNullOrWhiteSpace(fake))
        {
            var hit = HasRecoveryMarker(fake!);
            _recoveryCached = hit;
            _recoveryCheckedUtc = DateTime.UtcNow;
            return hit;
        }

        if (DateTime.UtcNow - _recoveryCheckedUtc < TimeSpan.FromSeconds(2))
        {
            return _recoveryCached;
        }

        var found = false;
        try
        {
            foreach (var drive in RemovableDrives())
            {
                try
                {
                    if (HasRecoveryMarker(drive.Root))
                    {
                        found = true;
                        break;
                    }
                }
                catch
                {
                    // a drive that vanished mid-check is not a recovery key
                }
            }
        }
        catch
        {
            // no drives at all
        }

        _recoveryCached = found;
        _recoveryCheckedUtc = DateTime.UtcNow;
        return found;
    }

    /// <summary>What a drive turned out to be carrying. Three answers, because
    /// "this is a key, but not for this PC" is a different sentence from "there
    /// is no key here" — and the second one sends the user looking for the
    /// wrong stick.</summary>
    public enum RecoveryKeyKind
    {
        None = 0,
        /// <summary>Made here: it opens this machine.</summary>
        Current = 1,
        /// <summary>One of ours, but bound to another PC.</summary>
        Foreign = 2,
        /// <summary>The oldest format: two plain words anyone can type. Kept
        /// only so the console can say why that stick stopped working.</summary>
        Legacy = 3,
    }

    /// <summary>
    /// Classifies what <paramref name="root"/> carries. Only hidden or
    /// dot-prefixed files are opened, a file has to start with this app's magic,
    /// and it only counts once its tag verifies <b>and</b> it names this
    /// machine — a truncated copy, a renamed photo, a stick from another PC and
    /// a file from a future format all fail closed.
    /// <para>
    /// A stick in the old format (no binding) is upgraded in place the first
    /// time it is seen on the machine that wrote it, so "works today" does not
    /// turn into "stopped working tomorrow". The even older plain-text format
    /// is <b>not</b> upgraded — see <see cref="RecoveryKeyKind.Legacy"/>.
    /// </para>
    /// </summary>
    public static RecoveryKeyKind RecoveryKeyOn(string root) => ScanKey(root, out _);

    /// <summary>True when <paramref name="root"/> carries a key made for this
    /// PC. A stick from another machine is <b>not</b> a key here.</summary>
    public static bool HasRecoveryMarker(string root) =>
        ScanKey(root, out _) == RecoveryKeyKind.Current;

    /// <summary>One key file's verdict, with the "made here, old format" case
    /// spelled out: that one is accepted and then upgraded, which is neither a
    /// straight yes nor a no.</summary>
    private enum KeyFileKind { None, Current, LegacyHere, Foreign }

    private static RecoveryKeyKind ScanKey(string root, out string otherMachine)
    {
        otherMachine = "";
        var kind = KeyFileKind.None;

        try
        {
            foreach (var file in Directory.EnumerateFiles(root))
            {
                try
                {
                    var name = Path.GetFileName(file);
                    var candidate = name.StartsWith(".", StringComparison.Ordinal)
                                    || (File.GetAttributes(file) & FileAttributes.Hidden) != 0;
                    if (!candidate) continue;

                    var found = ReadKeyFile(file, out var machine);
                    if (found == KeyFileKind.Current) return RecoveryKeyKind.Current;
                    if (found == KeyFileKind.Foreign && kind == KeyFileKind.None)
                    {
                        kind = KeyFileKind.Foreign;
                        otherMachine = machine;
                    }
                    else if (found == KeyFileKind.LegacyHere && kind == KeyFileKind.None)
                    {
                        kind = KeyFileKind.LegacyHere;
                    }
                }
                catch
                {
                    // one unreadable file must not stop the scan
                }
            }
        }
        catch (Exception ex)
        {
            App.DevLog("recovery scan failed: " + ex.Message);
        }

        // A key from before the binding, written on this PC: it still opens the
        // machine, so it is rewritten into the current format. Refusing it would
        // mean a stick that worked yesterday and does not work today.
        if (kind == KeyFileKind.LegacyHere)
        {
            UpgradeToCurrentFormat(root);
            return RecoveryKeyKind.Current;
        }

        if (kind == KeyFileKind.Foreign) return RecoveryKeyKind.Foreign;

        // The oldest format was a visible file holding two plain words. Two
        // words are not a key: anyone can type them, so honouring them would
        // make every stick above pointless. It is not upgraded either —
        // rewriting it would turn a file anyone can write into a real key for
        // this machine. It is only recognised, so the console can explain
        // itself instead of claiming the stick is empty.
        return HasLegacyPlainKey(root) ? RecoveryKeyKind.Legacy : RecoveryKeyKind.None;
    }



    // ---- the format before this one -------------------------------------
    //
    // Read-only. Whatever is found here is refused; the constants exist so the
    // refusal can name the format instead of guessing "empty stick".

    private const string LegacyFile = ".srecovery";
    private const string LegacyPlain = "SRECOVERY/1";
    private const string LegacyLabel = "Srecovery";

    /// <summary>One trip per drive per run through an upgrader: the lock screen
    /// scans every second, and rewriting a stick once a second would be
    /// absurd.</summary>
    private static readonly HashSet<string> Upgraded =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when the stick carries the plain-text marker. Nothing is
    /// written, nothing is deleted, and the answer is <b>not</b> a key.</summary>
    private static bool HasLegacyPlainKey(string root)
    {
        try
        {
            var legacy = Path.Combine(root, LegacyFile);
            if (!File.Exists(legacy)) return false;

            string? head = null;
            try { head = File.ReadLines(legacy).FirstOrDefault(); } catch { }
            return head is not null && head.StartsWith(LegacyPlain, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>The old build named the stick after the key. Undo that: a label
    /// is the one part of a drive everyone reads without opening anything.</summary>
    private static void BlankLegacyLabel(string root)
    {
        try
        {
            var info = new DriveInfo(root);
            if (string.Equals(info.VolumeLabel, LegacyLabel, StringComparison.OrdinalIgnoreCase))
            {
                info.VolumeLabel = "";
            }
        }
        catch
        {
            // a filesystem that cannot rename itself is not a failure of ours
        }
    }

    /// <summary>Reads the framing every key file shares (magic, nonce, tag,
    /// body) without deciding anything. <c>false</c> means "not one of ours" —
    /// wrong magic, too short, unreadable.</summary>
    private static bool TryReadKeyFrame(string path, out byte[] nonce, out byte[] tag, out byte[] body)
    {
        nonce = Array.Empty<byte>();
        tag = Array.Empty<byte>();
        body = Array.Empty<byte>();

        try
        {
            var info = new FileInfo(path);
            var headSize = RecoveryMagic.Length;
            if (info.Length < headSize + RecoveryNonce + RecoveryTag + 1) return false;

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

            var head = new byte[headSize];
            if (stream.Read(head, 0, headSize) != headSize) return false;
            if (!CryptographicOperations.FixedTimeEquals(head, RecoveryMagic)) return false;

            nonce = new byte[RecoveryNonce];
            tag = new byte[RecoveryTag];
            body = new byte[info.Length - headSize - RecoveryNonce - RecoveryTag];
            if (stream.Read(nonce, 0, nonce.Length) != nonce.Length) return false;
            if (stream.Read(tag, 0, tag.Length) != tag.Length) return false;
            if (stream.Read(body, 0, body.Length) != body.Length) return false;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryDecrypt(byte[] key, byte[] nonce, byte[] tag, byte[] body, out string plain)
    {
        plain = "";
        try
        {
            var bytes = new byte[body.Length];
            using var aes = new AesGcm(key, RecoveryTag);
            aes.Decrypt(nonce, body, tag, bytes);
            plain = Encoding.UTF8.GetString(bytes);
            return true;
        }
        catch
        {
            // wrong key (another PC) or wrong bytes: same answer, no key here
            return false;
        }
    }

    /// <summary>
    /// One key file's verdict.
    /// <para>
    /// The file is tried with this machine's key first; a file written elsewhere
    /// simply fails that, because the key it was written with does not exist on
    /// this PC. Files in the old portable format still decrypt with the build's
    /// secret, and then the machine name in the payload decides: ours (or
    /// unnamed, which is what the oldest build wrote) is upgraded, anyone
    /// else's is foreign.
    /// </para>
    /// </summary>
    private static KeyFileKind ReadKeyFile(string path, out string machine)
    {
        machine = "";
        if (!TryReadKeyFrame(path, out var nonce, out var tag, out var body)) return KeyFileKind.None;

        if (TryDecrypt(RecoveryKey, nonce, tag, body, out var plain))
        {
            if (!plain.StartsWith(RecoveryPlain, StringComparison.Ordinal)) return KeyFileKind.None;

            // "<prefix>|<utc>|<machineName>|<machineTag>" — the tag is checked as
            // well as derived into the key: if a future build changes how the
            // key is made, this line is what keeps a wrong answer out.
            var parts = plain.Split('|', 4);
            if (parts.Length >= 4 && parts[3] == MachineTag) return KeyFileKind.Current;
            machine = parts.Length >= 3 ? parts[2] : "";
            return KeyFileKind.Foreign;
        }

        if (TryDecrypt(RecoverySecret, nonce, tag, body, out var old))
        {
            if (!old.StartsWith(RecoveryPlainV1, StringComparison.Ordinal)) return KeyFileKind.None;
            var parts = old.Split('|');
            var name = parts.Length >= 3 ? parts[2] : "";
            if (string.IsNullOrEmpty(name) ||
                string.Equals(name, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
            {
                return KeyFileKind.LegacyHere;
            }

            machine = name;
            return KeyFileKind.Foreign;
        }

        // Magic matched but neither key opened it: a stick from another PC, or a
        // damaged copy. Both are "not a key for this machine", and pretending
        // otherwise would be a worse answer than saying so.
        return KeyFileKind.Foreign;
    }

    /// <summary>Magic match only, no decryption: what "delete the key off this
    /// drive" needs. A foreign key is still one of our files and is still worth
    /// wiping when the owner asks for the stick to be cleaned.</summary>
    private static bool IsOurKeyFile(string path) =>
        TryReadKeyFrame(path, out _, out _, out _);

    /// <summary>Rewrites a drive's old-format key into the bound format, once
    /// per drive per run: the lock screen scans every second.</summary>
    private static void UpgradeToCurrentFormat(string root)
    {
        lock (Upgraded)
        {
            if (!Upgraded.Add(root)) return;
        }

        try
        {
            if (!CreateRecoveryDrive(root, out _)) return;

            // The old file is now redundant, and leaving it would keep the drive
            // readable by any other install — the exact property being removed.
            foreach (var file in Directory.EnumerateFiles(root))
            {
                try
                {
                    var name = Path.GetFileName(file);
                    var candidate = name.StartsWith(".", StringComparison.Ordinal)
                                    || (File.GetAttributes(file) & FileAttributes.Hidden) != 0;
                    if (!candidate) continue;
                    if (ReadKeyFile(file, out _) == KeyFileKind.LegacyHere) File.Delete(file);
                }
                catch
                {
                    // one stubborn file must not undo the upgrade
                }
            }

            App.DevLog("recovery key upgraded to the machine-bound format at " + root);
        }
        catch (Exception ex)
        {
            App.DevLog("recovery upgrade failed: " + ex.Message);
        }
    }

    /// <summary>
    /// Writes the key file to <paramref name="root"/>. Nothing on the stick is
    /// labelled: the volume keeps whatever name it had, and the only trace is one
    /// hidden file with a random name and an encrypted payload.
    /// </summary>
    public static bool CreateRecoveryDrive(string root, out string label)
    {
        label = "";
        try
        {
            // The machine tag goes in the payload as well as into the key: the
            // encryption already makes the file useless elsewhere, and this
            // line is what lets a future format change (or a bug) be caught
            // instead of silently accepting somebody else's stick.
            var payload = Encoding.UTF8.GetBytes(
                RecoveryPlain + "|" + DateTime.UtcNow.ToString("o") + "|" +
                Environment.MachineName + "|" + MachineTag);

            var nonce = RandomNumberGenerator.GetBytes(RecoveryNonce);
            var body = new byte[payload.Length];
            var tag = new byte[RecoveryTag];
            using (var aes = new AesGcm(RecoveryKey, RecoveryTag))
            {
                aes.Encrypt(nonce, payload, body, tag);
            }

            // No extension, no telling name, no folder of its own.
            var name = "." + Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
            var path = Path.Combine(root, name);

            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            {
                stream.Write(RecoveryMagic);
                stream.Write(nonce);
                stream.Write(tag);
                stream.Write(body);
            }

            // Hidden and system: a way back in, not an advertisement.
            try { File.SetAttributes(path, FileAttributes.Hidden | FileAttributes.System); } catch (Exception ex) { App.DevLog("access: hide recovery key failed — " + ex.Message); }

            // A stick that used to be named after the key keeps the name for
            // ever unless writing to it takes the name away.
            BlankLegacyLabel(root);

            label = new DriveInfo(root).VolumeLabel;
            if (string.IsNullOrWhiteSpace(label)) label = root.TrimEnd('\\');

            _recoveryCached = true;
            _recoveryCheckedUtc = DateTime.UtcNow;
            App.DevLog("recovery key written at " + root);
            return true;
        }
        catch (Exception ex)
        {
            App.DevLog("recovery key write failed: " + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Takes the key file off <paramref name="root"/>: the drive goes back to
    /// being an ordinary stick. Returns how many key files were deleted, which
    /// is zero for a drive that never carried one.
    /// <para>
    /// Both formats are covered: a stick holding the old <c>.srecovery</c> is
    /// still a working back door, so "removed" has to mean removed rather than
    /// "the new file is gone and the upgrade path puts it back".
    /// </para>
    /// </summary>
    public static int RemoveRecoveryDrive(string root)
    {
        var removed = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(root))
            {
                try
                {
                    var name = Path.GetFileName(file);
                    var candidate = name.StartsWith(".", StringComparison.Ordinal)
                                    || (File.GetAttributes(file) & FileAttributes.Hidden) != 0;
                    if (!candidate) continue;
                    if (!IsOurKeyFile(file)) continue;
                    File.Delete(file);
                    removed++;
                }
                catch (Exception ex)
                {
                    App.DevLog("recovery key delete failed at " + file + ": " + ex.Message);
                }
            }

            var legacy = Path.Combine(root, LegacyFile);
            if (File.Exists(legacy))
            {
                File.Delete(legacy);
                removed++;
                BlankLegacyLabel(root);
            }
        }
        catch (Exception ex)
        {
            App.DevLog("recovery removal failed: " + ex.Message);
        }

        if (removed > 0)
        {
            lock (Upgraded) { Upgraded.Remove(root); }
        }

        // The poll cache still says "a key is here" for up to two seconds — and
        // the lock screen lifts the moment it sees one. Drop it now.
        _recoveryCached = false;
        _recoveryCheckedUtc = DateTime.MinValue;

        if (removed > 0)
        {
            // Nothing left on any attached drive: the settings row must stop
            // claiming a recovery drive exists, or it points at a stick that no
            // longer opens anything.
            if (!RecoveryPresent()) AppSettings.ClearRecoveryMade();
            App.DevLog($"recovery key removed at {root} ({removed} file(s))");
        }
        return removed;
    }

    /// <summary>
    /// Clears an armed lockout and opens an administrator session. Called only
    /// from the lock screen when the recovery key is detected — that is the
    /// entire point of the key: plug it in, screen lifts, console usable.
    /// </summary>
    public static void ForceRelease()
    {
        _lockedUntilUtc = DateTime.MinValue;
        _permanent = false;
        _failures = 0;
        AppSettings.SetLockUntilUtc(null);
        OpenSession(AuthLevel.Admin);
        App.DevLog("lockout released by recovery key");
    }

    // ---- Management section lock ----
    // The section is masked as a whole. It has no lifetime of its own any more:
    // once verified it stays open for as long as the page is on screen, and the
    // very next navigation away (or minimise / hide) puts the mask back. That is
    // stricter than a clock — walking away from the page with the section still
    // unlocked is exactly what the mask exists to prevent — and it removes the
    // one failure mode a timer always has: locking in the middle of an edit.
    private static bool _manageUnlocked;

    /// <summary>True while the Management section may show its controls.</summary>
    public static bool ManagementUnlocked => _manageUnlocked;

    /// <summary>Raised whenever <see cref="ManagementUnlocked"/> flips. The page
    /// rebuilds its cards from it — there is no polling timer any more, and the
    /// section can be locked from the window (minimise, hide to tray).</summary>
    public static event Action? ManagementLockChanged;

    /// <summary>Marks the section as verified. Called after a successful
    /// verification, and after every edit inside the section so a later refresh
    /// that rebuilds the cards does not accidentally re-mask it.</summary>
    public static void TouchManagement()
    {
        var changed = !_manageUnlocked;
        _manageUnlocked = true;
        if (changed) ManagementLockChanged?.Invoke();
    }

    /// <summary>Puts the mask back. Verified sessions die with it: the section is
    /// the only place they were raised for, so a stale session must not outlive
    /// the visit and let an action elsewhere skip its prompt.</summary>
    public static void LockManagement()
    {
        var changed = _manageUnlocked;
        _manageUnlocked = false;
        CloseSessions();
        if (changed) ManagementLockChanged?.Invoke();
    }
}
