using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using Microsoft.Win32.SafeHandles;

namespace AlUmmahNow.Studio.Live;

/// <summary>
/// Exports provider-neutral encoder settings (<see cref="StudioLiveIngest"/>) into an OBS Studio profile folder
/// (<c>basic.ini</c> + <c>service.json</c>) or standalone <c>service.json</c>, for both RTMP/SRT and HTTPS-HLS ingest.
/// Credential files are verified owner-only on the open handle before writing and published atomically on the same volume.
/// </summary>
public static class ObsProfileExport
{
    public const string HiddenKeyMask = "••••••••••••••••";
    public const string InlineSecretMask = "••••••••";
    private const string BaseProfilePrefix = AppBrand.Name;
    private const int MaxProfileFolderChars = 64;
    private const int MaxUniqueCollisionAttempts = 999;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private const int ErrnoEnoent = 2;
    private const int ErrnoEexist = 17;
    private const int ErrnoExdev = 18;
    private const int ErrnoEnotsup = 45;
    private const int ErrnoEopnotsupp = 102;
    private const int MacErrnoEnosys = 78;
    private const uint MacRenameExcl = 0x00000004;
    private const int LinuxAtFdcwd = -100;
    private const uint LinuxRenameNoreplace = 1;
    private const int LinuxErrnoEinval = 22;
    private const int LinuxErrnoEnosys = 38;
    private const int LinuxErrnoEopnotsupp = 95;
    private const int AclTypeExtended = 0x00000100;
    private const int AclFirstEntry = 0;
    private const int AclNextEntry = -1;
    private const int AclExtendedAllow = 1;
    private const int AclExtendedDeny = 2;
    private const int MacIdTypeUid = 0;
    private const ulong MacAclUntrustedWriteMask =
        (1UL << 2)    // ACL_WRITE_DATA / ACL_ADD_FILE
        | (1UL << 4)  // ACL_DELETE
        | (1UL << 5)  // ACL_APPEND_DATA / ACL_ADD_SUBDIRECTORY
        | (1UL << 6)  // ACL_DELETE_CHILD
        | (1UL << 8)  // ACL_WRITE_ATTRIBUTES
        | (1UL << 10) // ACL_WRITE_EXTATTRIBUTES
        | (1UL << 12) // ACL_WRITE_SECURITY
        | (1UL << 13); // ACL_CHANGE_OWNER

    private const int ErrorNotSameDevice = 17;
    private const int ErrorFileExists = 80;
    private const int ErrorAlreadyExists = 183;
    private const uint MoveFileReplaceExisting = 0x00000001;
    private const int SeFileObject = 1;
    private const uint OwnerSecurityInformation = 0x00000001;
    private const uint DaclSecurityInformation = 0x00000004;

    [SupportedOSPlatform("windows")]
    private const FileSystemRights UntrustedWriteRights =
        FileSystemRights.WriteData
        | FileSystemRights.AppendData
        | FileSystemRights.Delete
        | FileSystemRights.DeleteSubdirectoriesAndFiles
        | FileSystemRights.ChangePermissions
        | FileSystemRights.TakeOwnership;

    /// <summary>Replaces occurrences of <paramref name="secret"/> in <paramref name="text"/> while the key is hidden.</summary>
    public static string MaskSecret(string? text, string? secret)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (string.IsNullOrEmpty(secret)) return text!;
        return text!.Replace(secret!, InlineSecretMask, StringComparison.Ordinal);
    }

    /// <summary>Safe OBS profile directory &amp; display name for <paramref name="channelName"/> and optional <paramref name="streamTitle"/>.</summary>
    public static string ProfileName(string? channelName, string? streamTitle = null)
    {
        var cleanedChannel = CleanFileComponent(channelName);
        var cleanedStream = CleanFileComponent(streamTitle);
        string combined;
        if (cleanedChannel.Length == 0 && cleanedStream.Length == 0)
        {
            combined = BaseProfilePrefix;
        }
        else if (cleanedStream.Length == 0 || string.Equals(cleanedChannel, cleanedStream, StringComparison.OrdinalIgnoreCase))
        {
            combined = BaseProfilePrefix + " - " + (cleanedChannel.Length > 0 ? cleanedChannel : cleanedStream);
        }
        else if (cleanedChannel.Length == 0)
        {
            combined = BaseProfilePrefix + " - " + cleanedStream;
        }
        else
        {
            combined = BaseProfilePrefix + " - " + cleanedChannel + " - " + cleanedStream;
        }

        return TrimFolderLength(combined, MaxProfileFolderChars);
    }

    /// <summary>
    /// Picks a non-colliding OBS profile name inside <paramref name="profilesRootDirectory"/>, appending <c>(2)</c>, <c>(3)</c>, etc.
    /// when a directory or file with the base name already exists.
    /// </summary>
    public static string UniqueProfileName(string profilesRootDirectory, string? channelName, string? streamTitle = null)
    {
        if (string.IsNullOrWhiteSpace(profilesRootDirectory)) throw new ArgumentException("Target directory is required.", nameof(profilesRootDirectory));
        var baseName = ProfileName(channelName, streamTitle);
        for (var attempt = 1; attempt <= MaxUniqueCollisionAttempts; attempt++)
        {
            var candidate = CandidateProfileName(baseName, attempt);
            if (!EntryOrLinkExists(Path.Combine(profilesRootDirectory, candidate))) return candidate;
        }

        throw new IOException("Could not find an unused OBS profile directory name.");
    }

    private static string CandidateProfileName(string baseName, int attempt)
    {
        if (attempt <= 1) return baseName;
        var suffix = $" ({attempt})";
        var stem = TrimFolderLength(baseName, Math.Max(1, MaxProfileFolderChars - suffix.Length));
        return stem + suffix;
    }

    /// <summary>Builds OBS <c>service.json</c> (<c>rtmp_custom</c>) for <paramref name="ingest"/>.</summary>
    public static string ServiceJson(StudioLiveIngest ingest)
    {
        ValidateIngest(ingest);
        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "rtmp_custom");
            writer.WriteStartObject("settings");
            writer.WriteString("server", ingest.Url);
            writer.WriteString("key", ingest.StreamKey);
            writer.WriteBoolean("use_auth", false);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(ms.ToArray()) + "\n";
    }

    /// <summary>
    /// Builds OBS <c>basic.ini</c> for <paramref name="ingest"/>. RTMP/SRT uses Simple stream output;
    /// HTTPS-HLS uses Advanced Custom Output (FFmpeg) pushing fMP4 HLS segments over HTTP PUT.
    /// </summary>
    public static string BasicIni(StudioLiveIngest ingest, string? profileName = null)
    {
        ValidateIngest(ingest);
        var cleanName = CleanSingleLine(string.IsNullOrWhiteSpace(profileName) ? BaseProfilePrefix : profileName!.Trim());
        var sb = new StringBuilder();
        sb.Append("[General]\n");
        sb.Append("Name=").Append(cleanName).Append("\n\n");

        if (ingest.Protocol == StudioLiveProtocol.HttpsHls)
        {
            var target = ingest.Url.TrimEnd('/') + "/" + ingest.StreamKey + "/720";
            sb.Append("[Output]\n");
            sb.Append("Mode=Advanced\n\n");
            sb.Append("[AdvOut]\n");
            sb.Append("TrackIndex=1\n");
            sb.Append("RecType=FFmpeg\n");
            sb.Append("FFOutputToFile=false\n");
            sb.Append("FFURL=").Append(target).Append("/index.m3u8\n");
            sb.Append("FFFormat=hls\n");
            sb.Append("FFFormatMimeType=application/vnd.apple.mpegurl\n");
            sb.Append("FFMCustom=hls_time=2 hls_list_size=6 hls_segment_type=fmp4 hls_flags=independent_segments+program_date_time hls_start_number_source=epoch method=PUT http_persistent=1 hls_fmp4_init_filename=init.mp4 hls_segment_filename=")
              .Append(target)
              .Append("/seg_%d.m4s\n");
            sb.Append("FFVBitrate=2800\n");
            sb.Append("FFVGOPSize=60\n");
            sb.Append("FFUseRescale=false\n");
            sb.Append("FFVEncoder=libx264\n");
            sb.Append("FFABitrate=128\n");
            sb.Append("FFAudioTrack=1\n");
            sb.Append("FFAEncoder=aac\n");
        }
        else
        {
            sb.Append("[Output]\n");
            sb.Append("Mode=Simple\n\n");
            sb.Append("[SimpleOutput]\n");
            sb.Append("VBitrate=4500\n");
            sb.Append("StreamEncoder=x264\n");
            sb.Append("ABitrate=128\n");
            sb.Append("Preset=veryfast\n");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Locates the local OBS Studio <c>basic/profiles</c> directory if OBS has created its configuration folder on this machine,
    /// or null when OBS is not present (so the UI can ask where to save).
    /// </summary>
    public static string? DetectObsProfilesDirectory(
        Func<string, string?>? getEnv = null,
        string? homeDirectory = null,
        string? appDataDirectory = null,
        bool? isWindows = null,
        bool? isMacOs = null)
    {
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        var win = isWindows ?? OperatingSystem.IsWindows();
        var mac = !win && (isMacOs ?? OperatingSystem.IsMacOS());
        var home = homeDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var candidates = new List<string>();
        if (win)
        {
            var appData = appDataDirectory ?? env("APPDATA") ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrEmpty(appData)) candidates.Add(Path.Combine(appData, "obs-studio"));
        }
        else if (mac)
        {
            if (!string.IsNullOrEmpty(home)) candidates.Add(Path.Combine(home, "Library", "Application Support", "obs-studio"));
        }
        else
        {
            var xdg = env("XDG_CONFIG_HOME");
            if (!string.IsNullOrEmpty(xdg)) candidates.Add(Path.Combine(xdg!, "obs-studio"));
            if (!string.IsNullOrEmpty(home))
            {
                candidates.Add(Path.Combine(home, ".config", "obs-studio"));
                candidates.Add(Path.Combine(home, ".var", "app", "com.obsproject.Studio", "config", "obs-studio"));
            }
        }

        foreach (var obsRoot in candidates)
        {
            if (Directory.Exists(obsRoot)) return Path.Combine(obsRoot, "basic", "profiles");
        }

        return null;
    }

    /// <summary>
    /// Atomically reserves a brand-new, uniquely named OBS profile directory under <paramref name="profilesRootDirectory"/>
    /// and publishes owner-only <c>basic.ini</c> and <c>service.json</c>. Retries with the next numeric suffix on race collisions
    /// and cleans up strictly the objects created by this attempt.
    /// </summary>
    public static (string ProfileName, string DirectoryPath) WriteProfile(
        string profilesRootDirectory,
        StudioLiveIngest ingest,
        string? channelName,
        string? streamTitle = null)
    {
        if (string.IsNullOrWhiteSpace(profilesRootDirectory)) throw new ArgumentException("Target directory is required.", nameof(profilesRootDirectory));
        ValidateIngest(ingest);

        var createdAncestors = new List<string>();
        string? reservedDir = null;
        var createdBasicIni = false;
        var createdServiceJson = false;

        try
        {
            var fullRoot = EnsureProtectedDestinationDirectory(profilesRootDirectory, createdAncestors);
            var baseName = ProfileName(channelName, streamTitle);
            string? profile = null;

            for (var attempt = 1; attempt <= MaxUniqueCollisionAttempts; attempt++)
            {
                var candidate = CandidateProfileName(baseName, attempt);
                var candidateDir = Path.Combine(fullRoot, candidate);
                if (TryCreateExclusiveOwnerOnlyDirectory(candidateDir))
                {
                    profile = candidate;
                    reservedDir = candidateDir;
                    break;
                }
            }

            if (profile == null || reservedDir == null)
            {
                throw new IOException("Could not reserve a unique OBS profile directory name.");
            }

            var basicIniPath = Path.Combine(reservedDir, "basic.ini");
            var serviceJsonPath = Path.Combine(reservedDir, "service.json");

            WriteSecretFile(basicIniPath, BasicIni(ingest, profile), overwrite: false);
            createdBasicIni = true;

            WriteSecretFile(serviceJsonPath, ServiceJson(ingest), overwrite: false);
            createdServiceJson = true;

            return (profile, reservedDir);
        }
        catch
        {
            if (reservedDir != null)
            {
                if (createdServiceJson) TryDeleteFile(Path.Combine(reservedDir, "service.json"));
                if (createdBasicIni) TryDeleteFile(Path.Combine(reservedDir, "basic.ini"));
                TryDeleteEmptyDirectory(reservedDir);
            }

            for (var i = createdAncestors.Count - 1; i >= 0; i--)
            {
                TryDeleteEmptyDirectory(createdAncestors[i]);
            }

            throw;
        }
    }

    /// <summary>
    /// Writes a standalone OBS <c>service.json</c> file created owner-only from byte zero inside a verified protected parent directory.
    /// </summary>
    public static void WriteServiceFile(string filePath, StudioLiveIngest ingest, bool overwrite = false)
    {
        if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("File path is required.", nameof(filePath));
        ValidateIngest(ingest);

        var fullPath = Path.GetFullPath(filePath);
        var parent = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(parent)) throw new ArgumentException("File path must include a parent directory.", nameof(filePath));

        var createdAncestors = new List<string>();
        try
        {
            EnsureProtectedDestinationDirectory(parent, createdAncestors);
            RejectIfLink(fullPath);
            if (!overwrite && EntryOrLinkExists(fullPath))
            {
                throw new IOException("OBS service file already exists: " + fullPath);
            }

            WriteSecretFile(fullPath, ServiceJson(ingest), overwrite);
        }
        catch
        {
            for (var i = createdAncestors.Count - 1; i >= 0; i--)
            {
                TryDeleteEmptyDirectory(createdAncestors[i]);
            }

            throw;
        }
    }

    private static string EnsureProtectedDestinationDirectory(string directoryPath, List<string> createdDirs)
    {
        var full = NormalizePath(directoryPath);
        var (parts, insideHome) = AncestorsFromBoundaryToTarget(full);

        for (var i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            var isTarget = i == parts.Count - 1;
            var mustOwn = insideHome || isTarget;

            RejectIfLink(part);
            if (File.Exists(part))
            {
                throw new IOException(part + " is a file, not a directory.");
            }

            if (!Directory.Exists(part))
            {
                if (TryCreateExclusiveOwnerOnlyDirectory(part))
                {
                    createdDirs.Add(part);
                }
                else
                {
                    // Concurrent creation of an intermediate ancestor: verify it without claiming cleanup ownership.
                    RejectIfLink(part);
                    if (!Directory.Exists(part)) throw new IOException("Destination directory does not exist: " + part);
                    VerifyProtectedDirectory(part, lockDown: false, mustOwn: true);
                }
            }
            else
            {
                VerifyProtectedDirectory(part, lockDown: false, mustOwn: mustOwn);
            }
        }

        return full;
    }

    private static (List<string> Parts, bool InsideHome) AncestorsFromBoundaryToTarget(string fullTarget)
    {
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string? home = null;
        var rawHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(rawHome))
        {
            home = NormalizePath(rawHome);
        }

        var insideHome = home != null
            && (string.Equals(fullTarget, home, cmp)
                || fullTarget.StartsWith(home + Path.DirectorySeparatorChar, cmp));

        var stopAt = insideHome ? home! : NormalizePath(Path.GetPathRoot(fullTarget) ?? throw new IOException("Invalid destination path: " + fullTarget));
        var parts = new List<string>();
        for (var cur = fullTarget; !string.IsNullOrEmpty(cur);)
        {
            parts.Add(cur);
            if (string.Equals(cur, stopAt, cmp))
            {
                parts.Reverse();
                return (parts, insideHome);
            }

            var next = Path.GetDirectoryName(cur);
            if (string.IsNullOrEmpty(next) || string.Equals(next, cur, cmp))
            {
                // Reached filesystem root
                if (!string.Equals(cur, stopAt, cmp)) parts.Add(stopAt);
                parts.Reverse();
                return (parts, insideHome);
            }

            cur = NormalizePath(next);
        }

        throw new IOException("Could not resolve ancestor directories for: " + fullTarget);
    }

    private static string NormalizePath(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return root != null && string.Equals(full, root, cmp) ? full : Path.TrimEndingDirectorySeparator(full);
    }

    /// <summary>
    /// Creates <paramref name="path"/> exclusively with owner-only permissions.
    /// Returns <c>true</c> if created by this call, or <c>false</c> if an entry already existed at <paramref name="path"/>.
    /// </summary>
    public static bool TryCreateExclusiveOwnerOnlyDirectory(string path)
    {
        RejectIfLink(path);
        if (OperatingSystem.IsWindows())
        {
            return TryCreateExclusiveOwnerOnlyDirectoryWindows(path);
        }

        return TryCreateExclusiveOwnerOnlyDirectoryUnix(path);
    }

    [UnsupportedOSPlatform("windows")]
    private static bool TryCreateExclusiveOwnerOnlyDirectoryUnix(string path)
    {
        const UnixFileMode OwnerAll = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        if (mkdir(path, 0x1C0u) != 0)
        {
            var err = Marshal.GetLastPInvokeError();
            if (err == ErrnoEexist) return false;
            throw new IOException($"Could not create protected directory '{path}' (errno {err}).");
        }

        try
        {
            File.SetUnixFileMode(path, OwnerAll);
            VerifyProtectedDirectoryUnix(path, lockDown: true, mustOwn: true);
            return true;
        }
        catch
        {
            TryDeleteEmptyDirectory(path);
            throw;
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool TryCreateExclusiveOwnerOnlyDirectoryWindows(string path)
    {
        var trusted = TrustedWindowsSids();
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in trusted)
        {
            security.AddAccessRule(new FileSystemAccessRule(
                sid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
        }

        var sdBytes = security.GetSecurityDescriptorBinaryForm();
        var sdPtr = Marshal.AllocHGlobal(sdBytes.Length);
        try
        {
            Marshal.Copy(sdBytes, 0, sdPtr, sdBytes.Length);
            var sa = new SECURITY_ATTRIBUTES
            {
                nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(),
                lpSecurityDescriptor = sdPtr,
                bInheritHandle = false,
            };

            if (!CreateDirectoryW(path, ref sa))
            {
                var err = Marshal.GetLastWin32Error();
                if (err is ErrorAlreadyExists or ErrorFileExists) return false;
                throw new IOException($"Could not create protected directory '{path}' (Win32 error {err}).");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(sdPtr);
        }

        try
        {
            VerifyProtectedDirectoryWindows(path, lockDown: true, mustOwn: true);
            return true;
        }
        catch
        {
            TryDeleteEmptyDirectory(path);
            throw;
        }
    }

    private static void VerifyProtectedDirectory(string path, bool lockDown, bool mustOwn)
    {
        RejectIfLink(path);
        if (OperatingSystem.IsWindows())
        {
            VerifyProtectedDirectoryWindows(path, lockDown, mustOwn);
        }
        else
        {
            VerifyProtectedDirectoryUnix(path, lockDown, mustOwn);
        }
    }

    [UnsupportedOSPlatform("windows")]
    private static void VerifyProtectedDirectoryUnix(string path, bool lockDown, bool mustOwn)
    {
        const UnixFileMode OwnerAll = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        UnixFileMode current;
        try
        {
            current = File.GetUnixFileMode(path);
            if (mustOwn || lockDown)
            {
                var target = lockDown ? OwnerAll : current;
                // Only the inode owner may set a directory's mode, proving ownership without mutating existing ancestor bits.
                File.SetUnixFileMode(path, target);
                current = File.GetUnixFileMode(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            throw new IOException("Destination directory is not owned by the current user or cannot be protected: " + path, ex);
        }

        if ((current & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0)
        {
            throw new IOException("Destination directory or an ancestor is writable by group or others: " + path);
        }

        if (lockDown && (current & ~OwnerAll) != 0)
        {
            throw new IOException("Could not restrict OBS profile directory permissions to owner-only: " + path);
        }

        if (OperatingSystem.IsMacOS())
        {
            VerifyAllowedAclOnPathMacOs(path, mustOwn: mustOwn, rejectAnyUntrustedAllow: lockDown);
        }
    }

    [SupportedOSPlatform("macos")]
    private static void VerifyAllowedAclOnPathMacOs(string path, bool mustOwn, bool rejectAnyUntrustedAllow)
    {
        Marshal.SetLastSystemError(0);
        var acl = acl_get_link_np(path, AclTypeExtended);
        if (acl == IntPtr.Zero)
        {
            var err = Marshal.GetLastPInvokeError();
            if (err is 0 or ErrnoEnoent or ErrnoEnotsup or ErrnoEopnotsupp) return;
            throw new IOException($"OBS export refused: could not inspect macOS ACL on '{path}' (errno {err}).");
        }

        try
        {
            VerifyMacAclEntries(acl, mustOwn, rejectAnyUntrustedAllow, path);
        }
        finally
        {
            _ = acl_free(acl);
        }
    }

    [SupportedOSPlatform("macos")]
    private static void VerifyAllowedAclOnFdMacOs(int fd, string displayPath)
    {
        Marshal.SetLastSystemError(0);
        var acl = acl_get_fd_np(fd, AclTypeExtended);
        if (acl == IntPtr.Zero)
        {
            var err = Marshal.GetLastPInvokeError();
            if (err is 0 or ErrnoEnoent or ErrnoEnotsup or ErrnoEopnotsupp) return;
            throw new IOException($"OBS export refused: could not inspect macOS ACL on open credential handle '{displayPath}' (errno {err}).");
        }

        try
        {
            VerifyMacAclEntries(acl, mustOwn: true, rejectAnyUntrustedAllow: true, displayPath);
        }
        finally
        {
            _ = acl_free(acl);
        }
    }

    [SupportedOSPlatform("macos")]
    private static void VerifyMacAclEntries(IntPtr acl, bool mustOwn, bool rejectAnyUntrustedAllow, string displayPath)
    {
        var currentUid = geteuid();
        var forbiddenMask = rejectAnyUntrustedAllow ? ~0UL : MacAclUntrustedWriteMask;

        for (var entryId = AclFirstEntry; acl_get_entry(acl, entryId, out var entry) == 0; entryId = AclNextEntry)
        {
            if (acl_get_tag_type(entry, out var tag) != 0)
            {
                throw new IOException("OBS export refused: could not read macOS ACL entry tag on: " + displayPath);
            }

            if (tag == AclExtendedDeny)
            {
                // Deny-only entries (e.g. macOS default "group:everyone deny delete" on ~, Documents, Downloads, Library) grant no access.
                continue;
            }

            if (tag != AclExtendedAllow)
            {
                throw new IOException("OBS export refused: unsupported macOS ACL entry tag on: " + displayPath);
            }

            if (acl_get_permset_mask_np(entry, out var mask) != 0)
            {
                throw new IOException("OBS export refused: could not read macOS ACL permissions on: " + displayPath);
            }

            if ((mask & forbiddenMask) == 0)
            {
                continue;
            }

            var qualifier = acl_get_qualifier(entry);
            if (qualifier == IntPtr.Zero)
            {
                throw new IOException("OBS export refused: could not read macOS ACL principal on: " + displayPath);
            }

            uint principalId;
            int idType;
            int mapRc;
            try
            {
                mapRc = mbr_uuid_to_id(qualifier, out principalId, out idType);
            }
            finally
            {
                _ = acl_free(qualifier);
            }

            var isTrustedOwner = mapRc == 0
                && idType == MacIdTypeUid
                && (principalId == currentUid || (!mustOwn && principalId == 0u));

            if (!isTrustedOwner)
            {
                throw new IOException("OBS export refused: macOS ACL grants write or admin permission to another principal on: " + displayPath);
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static SecurityIdentifier[] TrustedWindowsSids(bool includeTrustedInstaller = false)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new IOException("Current Windows user SID is unavailable.");
        return includeTrustedInstaller
            ? new[]
            {
                user,
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                new SecurityIdentifier("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"),
            }
            : new[]
            {
                user,
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            };
    }

    /// <summary>Returns <c>true</c> when a raw Windows security descriptor has no DACL or an unrestricted null DACL.</summary>
    [SupportedOSPlatform("windows")]
    public static bool HasNullDiscretionaryAcl(byte[] securityDescriptorBinaryForm)
    {
        if (securityDescriptorBinaryForm == null || securityDescriptorBinaryForm.Length == 0) return true;
        var raw = new RawSecurityDescriptor(securityDescriptorBinaryForm, 0);
        return (raw.ControlFlags & ControlFlags.DiscretionaryAclPresent) == 0 || raw.DiscretionaryAcl == null;
    }

    [SupportedOSPlatform("windows")]
    private static void VerifyProtectedDirectoryWindows(string path, bool lockDown, bool mustOwn)
    {
        var trusted = TrustedWindowsSids();
        var allowedOwners = TrustedWindowsSids(includeTrustedInstaller: !mustOwn);
        var info = new DirectoryInfo(path);
        if (lockDown)
        {
            var own = new DirectorySecurity();
            own.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            foreach (var sid in trusted)
            {
                own.AddAccessRule(new FileSystemAccessRule(
                    sid,
                    FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None,
                    AccessControlType.Allow));
            }

            try
            {
                info.SetAccessControl(own);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or InvalidOperationException)
            {
                throw new IOException("Destination directory cannot be restricted to the current user: " + path, ex);
            }
        }

        DirectorySecurity security;
        try
        {
            security = info.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new IOException("Could not inspect destination directory ACL: " + path, ex);
        }

        if (security.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner || !allowedOwners.Contains(owner))
        {
            throw new IOException("Destination directory belongs to another user: " + path);
        }

        if (HasNullDiscretionaryAcl(security.GetSecurityDescriptorBinaryForm()))
        {
            throw new IOException("Destination directory or an ancestor has an unrestricted null DACL: " + path);
        }

        foreach (FileSystemAccessRule rule in security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow || (rule.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
            var sid = (SecurityIdentifier)rule.IdentityReference;
            if (allowedOwners.Contains(sid)) continue;
            if (lockDown || (rule.FileSystemRights & UntrustedWriteRights) != 0)
            {
                throw new IOException("Destination directory or an ancestor is writable by other users: " + path);
            }
        }
    }

    private static void WriteSecretFile(string finalPath, string content, bool overwrite)
    {
        RejectIfLink(finalPath);
        if (!overwrite && EntryOrLinkExists(finalPath))
        {
            throw new IOException("Refusing to overwrite existing credential file: " + finalPath);
        }

        var parent = Path.GetDirectoryName(finalPath) ?? throw new ArgumentException("Invalid file path.", nameof(finalPath));
        var tempPath = Path.Combine(parent, "." + Path.GetFileName(finalPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        var bytes = Utf8NoBom.GetBytes(content);
        var published = false;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                WriteOwnerOnlyTempWindows(tempPath, bytes);
            }
            else
            {
                WriteOwnerOnlyTempUnix(tempPath, bytes);
            }

            RejectIfLink(finalPath);
            AtomicPublishSameVolume(tempPath, finalPath, overwrite);
            published = true;

            if (OperatingSystem.IsWindows())
            {
                VerifyOwnerOnlyPathWindows(finalPath);
            }
            else
            {
                VerifyOwnerOnlyPathUnix(finalPath);
            }
        }
        catch
        {
            TryDeleteFile(tempPath);
            // Only remove finalPath if this exact call created it exclusively and post-publish verification threw.
            if (published && !overwrite)
            {
                TryDeleteFile(finalPath);
            }

            throw;
        }
    }

    /// <summary>
    /// Publishes <paramref name="tempPath"/> to <paramref name="finalPath"/> using an atomic same-volume rename
    /// (preferring <c>renamex_np(RENAME_EXCL)</c> on macOS and <c>renameat2(RENAME_NOREPLACE)</c> on Linux when <paramref name="overwrite"/> is false,
    /// with checked <c>link</c>+<c>unlink</c> rollback as fallback). Fails closed across volumes or on existing targets.
    /// </summary>
    public static void AtomicPublishSameVolume(string tempPath, string finalPath, bool overwrite)
    {
        if (OperatingSystem.IsWindows())
        {
            var flags = overwrite ? MoveFileReplaceExisting : 0u;
            if (!MoveFileExW(tempPath, finalPath, flags))
            {
                var err = Marshal.GetLastWin32Error();
                if (err == ErrorNotSameDevice)
                {
                    throw new IOException("OBS export refused: temporary file and destination are on different volumes.");
                }

                throw new IOException($"Could not atomically publish credential file '{finalPath}' (Win32 error {err}).");
            }

            return;
        }

        if (!overwrite)
        {
            if (OperatingSystem.IsMacOS())
            {
                if (renamex_np(tempPath, finalPath, MacRenameExcl) == 0)
                {
                    return;
                }

                var err = Marshal.GetLastPInvokeError();
                if (err == ErrnoExdev)
                {
                    throw new IOException("OBS export refused: temporary file and destination are on different volumes.");
                }

                if (err is not (ErrnoEnotsup or ErrnoEopnotsupp or MacErrnoEnosys))
                {
                    throw new IOException($"Could not atomically publish credential file '{finalPath}' (errno {err}).");
                }
            }
            else if (OperatingSystem.IsLinux())
            {
                try
                {
                    if (renameat2(LinuxAtFdcwd, tempPath, LinuxAtFdcwd, finalPath, LinuxRenameNoreplace) == 0)
                    {
                        return;
                    }

                    var err = Marshal.GetLastPInvokeError();
                    if (err == ErrnoExdev)
                    {
                        throw new IOException("OBS export refused: temporary file and destination are on different volumes.");
                    }

                    if (err is not (LinuxErrnoEnosys or LinuxErrnoEinval or LinuxErrnoEopnotsupp))
                    {
                        throw new IOException($"Could not atomically publish credential file '{finalPath}' (errno {err}).");
                    }
                }
                catch (EntryPointNotFoundException)
                {
                    // Fall back to checked link+unlink on C libraries lacking renameat2.
                }
            }

            PublishHardLinkExclusiveUnix(tempPath, finalPath);
            return;
        }

        RejectIfLink(finalPath);
        if (rename(tempPath, finalPath) != 0)
        {
            var err = Marshal.GetLastPInvokeError();
            if (err == ErrnoExdev)
            {
                throw new IOException("OBS export refused: temporary file and destination are on different volumes.");
            }

            throw new IOException($"Could not atomically replace credential file '{finalPath}' (errno {err}).");
        }
    }

    /// <summary>
    /// Fallback Unix non-overwriting publish via <c>link</c> + checked <c>unlink</c>.
    /// If <c>unlink</c> of <paramref name="tempPath"/> fails after <c>link</c> succeeded, immediately removes
    /// <paramref name="finalPath"/> and throws <see cref="IOException"/> so two credential names never remain on disk.
    /// </summary>
    [UnsupportedOSPlatform("windows")]
    public static void PublishHardLinkExclusiveUnix(string tempPath, string finalPath, Func<string, int>? unlinkTempOverride = null)
    {
        if (link(tempPath, finalPath) != 0)
        {
            var err = Marshal.GetLastPInvokeError();
            if (err == ErrnoExdev)
            {
                throw new IOException("OBS export refused: temporary file and destination are on different volumes.");
            }

            throw new IOException($"Could not atomically publish credential file '{finalPath}' (errno {err}).");
        }

        var unlinkRc = unlinkTempOverride != null ? unlinkTempOverride(tempPath) : unlink(tempPath);
        if (unlinkRc != 0)
        {
            var unlinkErr = Marshal.GetLastPInvokeError();
            if (unlink(finalPath) != 0)
            {
                TryDeleteFile(finalPath);
            }

            throw new IOException($"Could not remove temporary credential file after hard-link publish (errno {unlinkErr}); rolled back '{finalPath}'.");
        }
    }

    [UnsupportedOSPlatform("windows")]
    private static void WriteOwnerOnlyTempUnix(string tempPath, byte[] bytes)
    {
        const UnixFileMode OwnerReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            UnixCreateMode = OwnerReadWrite,
        };

        using var stream = new FileStream(tempPath, options);
        VerifyOwnerOnlyHandleUnix(stream.SafeFileHandle, tempPath);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush(flushToDisk: true);
        VerifyOwnerOnlyHandleUnix(stream.SafeFileHandle, tempPath);
    }

    [UnsupportedOSPlatform("windows")]
    private static void VerifyOwnerOnlyHandleUnix(SafeFileHandle handle, string displayPath)
    {
        const UnixFileMode OwnerReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        UnixFileMode mode;
        try
        {
            // fchmod + fstat directly on the open file descriptor: proves ownership and 0600 on the inode itself.
            File.SetUnixFileMode(handle, OwnerReadWrite);
            mode = File.GetUnixFileMode(handle);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            throw new IOException("Could not verify open credential file handle permissions: " + displayPath, ex);
        }

        if ((mode & ~OwnerReadWrite) != 0)
        {
            throw new IOException("Credential file handle permissions are broader than 0600: " + displayPath);
        }

        if (OperatingSystem.IsMacOS())
        {
            VerifyAllowedAclOnFdMacOs((int)handle.DangerousGetHandle(), displayPath);
        }
    }

    [UnsupportedOSPlatform("windows")]
    private static void VerifyOwnerOnlyPathUnix(string path)
    {
        RejectIfLink(path);
        const UnixFileMode OwnerReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var mode = File.GetUnixFileMode(path);
        if ((mode & ~OwnerReadWrite) != 0)
        {
            throw new IOException("Credential file permissions are broader than 0600: " + path);
        }

        if (OperatingSystem.IsMacOS())
        {
            VerifyAllowedAclOnPathMacOs(path, mustOwn: true, rejectAnyUntrustedAllow: true);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void WriteOwnerOnlyTempWindows(string tempPath, byte[] bytes)
    {
        var trusted = TrustedWindowsSids();
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in trusted)
        {
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow));
        }

        using var stream = FileSystemAclExtensions.Create(
            new FileInfo(tempPath),
            FileMode.CreateNew,
            FileSystemRights.Write | FileSystemRights.ReadPermissions,
            FileShare.Read,
            4096,
            FileOptions.None,
            security);

        VerifyOwnerOnlyHandleWindows(stream.SafeFileHandle, tempPath);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush(flushToDisk: true);
        VerifyOwnerOnlyHandleWindows(stream.SafeFileHandle, tempPath);
    }

    [SupportedOSPlatform("windows")]
    private static void VerifyOwnerOnlyHandleWindows(SafeFileHandle handle, string displayPath)
    {
        var trusted = TrustedWindowsSids();
        var rc = GetSecurityInfo(
            handle,
            SeFileObject,
            OwnerSecurityInformation | DaclSecurityInformation,
            out _,
            out _,
            out _,
            out _,
            out var pSd);
        if (rc != 0 || pSd == IntPtr.Zero)
        {
            throw new IOException($"Could not inspect open credential handle ACL for '{displayPath}' (Win32 error {rc}).");
        }

        byte[] sdBytes;
        try
        {
            var len = GetSecurityDescriptorLength(pSd);
            if (len == 0) throw new IOException("Empty security descriptor on credential handle: " + displayPath);
            sdBytes = new byte[len];
            Marshal.Copy(pSd, sdBytes, 0, (int)len);
        }
        finally
        {
            _ = LocalFree(pSd);
        }

        var raw = new RawSecurityDescriptor(sdBytes, 0);
        if ((raw.ControlFlags & ControlFlags.DiscretionaryAclProtected) == 0)
        {
            throw new IOException("Credential file handle ACL inherits unprotected rules: " + displayPath);
        }

        if (raw.Owner == null || !trusted.Contains(raw.Owner))
        {
            throw new IOException("Credential file handle belongs to another user: " + displayPath);
        }

        if (raw.DiscretionaryAcl == null)
        {
            throw new IOException("Credential file handle has an unrestricted null DACL: " + displayPath);
        }

        for (var i = 0; i < raw.DiscretionaryAcl.Count; i++)
        {
            var ace = raw.DiscretionaryAcl[i];
            if (ace is QualifiedAce qa)
            {
                if (qa.AceQualifier == AceQualifier.AccessAllowed && !trusted.Contains(qa.SecurityIdentifier))
                {
                    throw new IOException("Credential file handle grants access to another user: " + displayPath);
                }
            }
            else
            {
                throw new IOException("Unexpected ACE type on credential file handle: " + displayPath);
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static void VerifyOwnerOnlyPathWindows(string path)
    {
        RejectIfLink(path);
        var trusted = TrustedWindowsSids();
        var info = new FileInfo(path);
        FileSecurity security;
        try
        {
            security = info.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new IOException("Could not verify credential file ACL: " + path, ex);
        }

        if (!security.AreAccessRulesProtected)
        {
            throw new IOException("Credential file ACL inherits unprotected rules: " + path);
        }

        if (security.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner || !trusted.Contains(owner))
        {
            throw new IOException("Credential file belongs to another user: " + path);
        }

        if (HasNullDiscretionaryAcl(security.GetSecurityDescriptorBinaryForm()))
        {
            throw new IOException("Credential file has an unrestricted null DACL: " + path);
        }

        foreach (FileSystemAccessRule rule in security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow) continue;
            if (!trusted.Contains((SecurityIdentifier)rule.IdentityReference))
            {
                throw new IOException("Credential file grants access to another user: " + path);
            }
        }
    }

    private static void RejectIfLink(string path)
    {
        var fileInfo = new FileInfo(path);
        if (fileInfo.LinkTarget != null) throw new IOException("Refusing to follow symbolic link: " + path);
        var dirInfo = new DirectoryInfo(path);
        if (dirInfo.LinkTarget != null) throw new IOException("Refusing to follow symbolic link: " + path);
        if (File.Exists(path) || Directory.Exists(path))
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("Refusing to follow reparse point: " + path);
            }
        }
    }

    private static bool EntryOrLinkExists(string path) =>
        File.Exists(path)
        || Directory.Exists(path)
        || new FileInfo(path).LinkTarget != null
        || new DirectoryInfo(path).LinkTarget != null;

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path) || new FileInfo(path).LinkTarget != null) File.Delete(path);
        }
        catch
        {
        }
    }

    private static void TryDeleteEmptyDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path) && new DirectoryInfo(path).LinkTarget == null)
            {
                Directory.Delete(path, recursive: false);
            }
        }
        catch
        {
        }
    }

    private static string TrimFolderLength(string value, int maxChars)
    {
        var trimmed = value.Length <= maxChars ? value : value.Substring(0, maxChars);
        return trimmed.TrimEnd(' ', '.');
    }

    private static void ValidateIngest(StudioLiveIngest ingest)
    {
        if (ingest == null) throw new ArgumentNullException(nameof(ingest));
        if (string.IsNullOrWhiteSpace(ingest.Url) || HasControlChars(ingest.Url))
        {
            throw new ArgumentException("Ingest URL is missing or contains invalid characters.", nameof(ingest));
        }

        if (string.IsNullOrWhiteSpace(ingest.StreamKey) || HasControlChars(ingest.StreamKey))
        {
            throw new ArgumentException("Stream key is missing or contains invalid characters.", nameof(ingest));
        }
    }

    private static bool HasControlChars(string value)
    {
        foreach (var ch in value)
        {
            if (ch < 0x20 || ch == 0x7F) return true;
        }

        return false;
    }

    private static string CleanSingleLine(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (ch >= 0x20 && ch != 0x7F) sb.Append(ch);
        }

        return sb.ToString();
    }

    private static string CleanFileComponent(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var invalid = new HashSet<char>(Path.GetInvalidFileNameChars()) { '/', '\\', ':', '*', '?', '"', '<', '>', '|' };
        var sb = new StringBuilder();
        foreach (var ch in raw!.Trim())
        {
            if (ch < 0x20 || ch == 0x7F || invalid.Contains(ch)) continue;
            sb.Append(ch);
        }

        return sb.ToString().Trim().Trim('.');
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bInheritHandle;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int mkdir([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);

    [DllImport("libc", SetLastError = true)]
    private static extern int link([MarshalAs(UnmanagedType.LPUTF8Str)] string oldPath, [MarshalAs(UnmanagedType.LPUTF8Str)] string newPath);

    [DllImport("libc", SetLastError = true)]
    private static extern int unlink([MarshalAs(UnmanagedType.LPUTF8Str)] string path);

    [DllImport("libc", SetLastError = true)]
    private static extern int rename([MarshalAs(UnmanagedType.LPUTF8Str)] string oldPath, [MarshalAs(UnmanagedType.LPUTF8Str)] string newPath);

    [DllImport("libc", SetLastError = true)]
    private static extern int renamex_np([MarshalAs(UnmanagedType.LPUTF8Str)] string from, [MarshalAs(UnmanagedType.LPUTF8Str)] string to, uint flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int renameat2(int olddirfd, [MarshalAs(UnmanagedType.LPUTF8Str)] string oldPath, int newdirfd, [MarshalAs(UnmanagedType.LPUTF8Str)] string newPath, uint flags);

    [DllImport("libc")]
    private static extern uint geteuid();

    [DllImport("libc", SetLastError = true)]
    private static extern IntPtr acl_get_link_np([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int type);

    [DllImport("libc", SetLastError = true)]
    private static extern IntPtr acl_get_fd_np(int fd, int type);

    [DllImport("libc", SetLastError = true)]
    private static extern int acl_get_entry(IntPtr acl, int entryId, out IntPtr entry);

    [DllImport("libc", SetLastError = true)]
    private static extern int acl_get_tag_type(IntPtr entry, out int tagType);

    [DllImport("libc", SetLastError = true)]
    private static extern int acl_get_permset_mask_np(IntPtr entry, out ulong mask);

    [DllImport("libc", SetLastError = true)]
    private static extern IntPtr acl_get_qualifier(IntPtr entry);

    [DllImport("libc")]
    private static extern int mbr_uuid_to_id(IntPtr uu, out uint uidOrGid, out int idType);

    [DllImport("libc", SetLastError = true)]
    private static extern int acl_free(IntPtr obj);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string lpPathName, ref SECURITY_ATTRIBUTES lpSecurityAttributes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileExW(string lpExistingFileName, string lpNewFileName, uint dwFlags);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint GetSecurityInfo(
        SafeFileHandle handle,
        int objectType,
        uint securityInfo,
        out IntPtr ppsidOwner,
        out IntPtr ppsidGroup,
        out IntPtr ppDacl,
        out IntPtr ppSacl,
        out IntPtr ppSecurityDescriptor);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern uint GetSecurityDescriptorLength(IntPtr pSecurityDescriptor);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
