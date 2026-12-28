using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using Microsoft.Win32.SafeHandles;

namespace AlUmmahNow.Studio.Live;

/// <summary>An OBS profile that was written.</summary>
/// <param name="IsPrivate">Only this person can read it. False on a drive without permissions.</param>
public sealed record ObsExported(string ProfileName, string DirectoryPath, bool IsPrivate);

/// <summary>
/// Exports provider-neutral encoder settings (<see cref="StudioLiveIngest"/>) into an OBS Studio profile folder
/// (<c>basic.ini</c> + <c>service.json</c>) or standalone <c>service.json</c>, for both RTMP/SRT and HTTPS-HLS ingest.
/// The files are for this person only from their first byte, where the drive has permissions, and appear whole or not at all.
/// </summary>
public static class ObsProfileExport
{
    public const string HiddenKeyMask = "••••••••••••••••";
    public const string InlineSecretMask = "••••••••";
    private const string BaseProfilePrefix = AppBrand.Name;
    private const int MaxProfileFolderChars = 64;
    private const int MaxUniqueCollisionAttempts = 999;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private const int ErrnoEperm = 1;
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
    private const int ErrorNotSameDevice = 17;
    private const int ErrorFileExists = 80;
    private const int ErrorAlreadyExists = 183;
    private const uint MoveFileReplaceExisting = 0x00000001;
    private const int SeFileObject = 1;
    private const uint OwnerSecurityInformation = 0x00000001;
    private const uint DaclSecurityInformation = 0x00000004;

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
    /// OBS's <c>streamEncoder.json</c> for RTMP/SRT. A key frame every two seconds: OBS's own choice leaves about eight
    /// between them, and viewers get the stream that much later. Without scenecut=0 the encoder adds one wherever the picture
    /// changes at once, and the next come at other times than every two seconds.
    /// </summary>
    public static string StreamEncoderJson() => """
        {
          "rate_control": "CBR",
          "bitrate": 4500,
          "keyint_sec": 2,
          "preset": "veryfast",
          "x264opts": "scenecut=0"
        }

        """.ReplaceLineEndings("\n");

    /// <summary>
    /// Builds OBS <c>basic.ini</c> for <paramref name="ingest"/>. RTMP/SRT uses Advanced stream output;
    /// HTTPS-HLS uses Advanced Custom Output (FFmpeg) pushing MPEG-TS HLS segments over HTTP PUT.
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
            // What a real OBS on Windows streamed with, checked by .github/workflows/obs-live.yml: ffmpeg writes the master
            // list, the picture size's own list and the pieces where the server looks for them (%v becomes "720").
            // Without ignore_io_errors OBS stops for good at the first connection that is refused, as when the network is gone.
            // The master list is sent again and again: ffmpeg sends it once and does not see a refusal, and without it nobody can watch.
            // MPEG-TS pieces, as fMP4 needs an init file: sent once it can be lost, and sent again (hls_fmp4_init_resend) it is the
            // one request whose failure ends the output even with ignore_io_errors. OBS then stopped for good when the network
            // went just after a piece. ffmpeg's fifo recovers from that, but OBS makes no picture or sound for it.
            var target = ingest.Url.TrimEnd('/') + "/" + ingest.StreamKey;
            sb.Append($"""
                [Output]
                Mode=Advanced

                [AdvOut]
                TrackIndex=1
                RecType=FFmpeg
                FFOutputToFile=false
                FFURL={target}/%v/index.m3u8
                FFFormat=hls
                FFFormatMimeType=
                FFExtension=m3u8
                FFMCustom=hls_time=2 hls_list_size=6 hls_segment_type=mpegts hls_flags=independent_segments+program_date_time hls_start_number_source=epoch method=PUT http_persistent=0 ignore_io_errors=1 master_pl_publish_rate=3 master_pl_name=master.m3u8 var_stream_map=v:0,a:0,name:720 hls_segment_filename={target}/%v/seg_%d.ts
                FFVBitrate=2800
                FFVGOPSize=60
                FFVCustom=preset=veryfast tune=zerolatency profile=main sc_threshold=0
                FFUseRescale=false
                FFVEncoder=libx264
                FFVEncoderId=27
                FFABitrate=128
                FFAudioMixes=1
                FFAEncoder=aac
                FFAEncoderId=86018

                [Video]
                BaseCX=1920
                BaseCY=1080
                OutputCX=1280
                OutputCY=720
                FPSType=0
                FPSCommon=30

                """.ReplaceLineEndings("\n"));
        }
        else
        {
            // Advanced, as OBS has no key frame setting in Simple (see StreamEncoderJson)
            sb.Append("""
                [Output]
                Mode=Advanced

                [AdvOut]
                Encoder=obs_x264
                TrackIndex=1
                Track1Bitrate=128

                """.ReplaceLineEndings("\n"));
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
    /// Makes a new, uniquely named OBS profile folder in any folder the person can write to, with <c>basic.ini</c>,
    /// <c>service.json</c> and <c>streamEncoder.json</c> for this person only. When something fails, everything this call made is gone again.
    /// </summary>
    public static ObsExported WriteProfile(
        string profilesRootDirectory,
        StudioLiveIngest ingest,
        string? channelName,
        string? streamTitle = null)
    {
        if (string.IsNullOrWhiteSpace(profilesRootDirectory)) throw new ArgumentException("Target directory is required.", nameof(profilesRootDirectory));
        ValidateIngest(ingest);

        var made = new List<string>();
        var files = new List<string>();
        try
        {
            var root = Path.GetFullPath(profilesRootDirectory);
            MakeFolders(root, made);
            var baseName = ProfileName(channelName, streamTitle);
            for (var attempt = 1; attempt <= MaxUniqueCollisionAttempts; attempt++)
            {
                var profile = CandidateProfileName(baseName, attempt);
                var folder = Path.Combine(root, profile);
                if (!TryCreateExclusiveOwnerOnlyDirectory(folder)) continue;
                made.Add(folder);
                var isPrivate = true;
                foreach (var name in new[] { "basic.ini", "service.json", "streamEncoder.json" })
                {
                    // OBS's own Stream settings cannot reach this server: its Start Streaming asks for a service instead of failing
                    if (name != "basic.ini" && ingest.Protocol == StudioLiveProtocol.HttpsHls) continue;
                    var content = name switch
                    {
                        "basic.ini" => BasicIni(ingest, profile),
                        "service.json" => ServiceJson(ingest),
                        _ => StreamEncoderJson(),
                    };
                    var path = Path.Combine(folder, name);
                    isPrivate &= WriteSecretFile(path, content, overwrite: false);
                    files.Add(path);
                }

                return new(profile, folder, isPrivate);
            }

            throw new IOException("Could not find an unused OBS profile directory name.");
        }
        catch
        {
            foreach (var file in files) TryDeleteFile(file);
            for (var i = made.Count - 1; i >= 0; i--) TryDeleteEmptyDirectory(made[i]);
            throw;
        }
    }

    /// <summary>
    /// Writes a standalone OBS <c>service.json</c> for this person only: whole, or not at all. True when others who use the
    /// same drive cannot read it.
    /// </summary>
    public static bool WriteServiceFile(string filePath, StudioLiveIngest ingest, bool overwrite = false)
    {
        if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("File path is required.", nameof(filePath));
        ValidateIngest(ingest);

        var fullPath = Path.GetFullPath(filePath);
        var parent = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(parent)) throw new ArgumentException("File path must include a parent directory.", nameof(filePath));

        var made = new List<string>();
        try
        {
            MakeFolders(parent, made);
            return WriteSecretFile(fullPath, ServiceJson(ingest), overwrite);
        }
        catch
        {
            for (var i = made.Count - 1; i >= 0; i--) TryDeleteEmptyDirectory(made[i]);
            throw;
        }
    }

    /// <summary>Makes the folders that are missing, outermost first, and notes them in <paramref name="made"/>.</summary>
    private static void MakeFolders(string path, List<string> made)
    {
        if (Directory.Exists(path)) return;
        if (Path.GetDirectoryName(path) is { Length: > 0 } parent) MakeFolders(parent, made);
        Directory.CreateDirectory(path);
        made.Add(path);
    }

    /// <summary>
    /// Makes <paramref name="path"/> for this person only, where the drive has permissions. False when something of that
    /// name was already there: it is left as it is.
    /// </summary>
    public static bool TryCreateExclusiveOwnerOnlyDirectory(string path)
    {
        if (EntryOrLinkExists(path)) return false;
        if (OperatingSystem.IsWindows()) return TryCreateExclusiveOwnerOnlyDirectoryWindows(path);
        if (mkdir(path, 0x1C0u) == 0) return true;
        var err = Marshal.GetLastPInvokeError();
        return err == ErrnoEexist ? false : throw Failed("Could not create the directory", path, err);
    }

    [SupportedOSPlatform("windows")]
    private static bool TryCreateExclusiveOwnerOnlyDirectoryWindows(string path)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in TrustedWindowsSids())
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
            if (CreateDirectoryW(path, ref sa)) return true;
            var err = Marshal.GetLastWin32Error();
            if (err is ErrorAlreadyExists or ErrorFileExists) return false;
            // Some network drives take a folder but not its permissions
            sa.lpSecurityDescriptor = IntPtr.Zero;
            if (CreateDirectoryW(path, ref sa)) return true;
            err = Marshal.GetLastWin32Error();
            return err is ErrorAlreadyExists or ErrorFileExists ? false : throw Failed("Could not create the directory", path, err);
        }
        finally
        {
            Marshal.FreeHGlobal(sdPtr);
        }
    }

    /// <summary>The system's own reason, with its number: the page says which folder, the log says why.</summary>
    private static IOException Failed(string what, string path, int code) =>
        new($"{what} '{path}': {Marshal.GetPInvokeErrorMessage(code)} ({code})",
            OperatingSystem.IsWindows() ? unchecked((int)0x80070000) | code : code);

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
            VerifyMacAclEntries(acl, displayPath);
        }
        finally
        {
            _ = acl_free(acl);
        }
    }

    [SupportedOSPlatform("macos")]
    private static void VerifyMacAclEntries(IntPtr acl, string displayPath)
    {
        var currentUid = geteuid();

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

            if (mask == 0)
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
                && principalId == currentUid;

            if (!isTrustedOwner)
            {
                throw new IOException("OBS export refused: macOS ACL grants access to another principal on: " + displayPath);
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static SecurityIdentifier[] TrustedWindowsSids()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return
        [
            identity.User ?? throw new IOException("Current Windows user SID is unavailable."),
            new(WellKnownSidType.LocalSystemSid, null),
            new(WellKnownSidType.BuiltinAdministratorsSid, null),
        ];
    }

    /// <summary>
    /// Writes the file beside its place and then moves it there, so it is whole or not there at all, and one that was there
    /// is unchanged when this fails. True when only this person can read it: a drive without permissions (exFAT, some
    /// network drives) takes the file all the same.
    /// </summary>
    private static bool WriteSecretFile(string finalPath, string content, bool overwrite)
    {
        RejectIfLink(finalPath);
        if (!overwrite && EntryOrLinkExists(finalPath)) throw new IOException("Refusing to overwrite existing credential file: " + finalPath);

        var parent = Path.GetDirectoryName(finalPath) ?? throw new ArgumentException("Invalid file path.", nameof(finalPath));
        var tempPath = Path.Combine(parent, "." + Path.GetFileName(finalPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var bytes = Utf8NoBom.GetBytes(content);
            var isPrivate = OperatingSystem.IsWindows() ? WriteOwnerOnlyTempWindows(tempPath, bytes) : WriteOwnerOnlyTempUnix(tempPath, bytes);
            AtomicPublishSameVolume(tempPath, finalPath, overwrite);
            return isPrivate;
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    /// <summary>Whether a check that others have no access passes. It does not on a drive that has no permissions.</summary>
    private static bool Holds(Action check)
    {
        try
        {
            check();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException or NotSupportedException or InvalidOperationException)
        {
            Log.For("live").Info("this drive does not keep the file to one person: " + ex.Message);
            return false;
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

                throw Failed("Could not publish the credential file", finalPath, err);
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
                    throw Failed("Could not publish the credential file", finalPath, err);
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
                        throw Failed("Could not publish the credential file", finalPath, err);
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

            throw Failed("Could not replace the credential file", finalPath, err);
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
            // exFAT and some network drives have neither: look first, then move
            if (err is ErrnoEperm or ErrnoEnotsup or ErrnoEopnotsupp or LinuxErrnoEopnotsupp or LinuxErrnoEnosys or MacErrnoEnosys)
            {
                if (EntryOrLinkExists(finalPath)) throw new IOException("Refusing to overwrite existing credential file: " + finalPath);
                if (rename(tempPath, finalPath) == 0) return;
                err = Marshal.GetLastPInvokeError();
            }

            throw Failed("Could not publish the credential file", finalPath, err);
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
    private static bool WriteOwnerOnlyTempUnix(string tempPath, byte[] bytes)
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
        // Before the key is in it
        var isPrivate = Holds(() => VerifyOwnerOnlyHandleUnix(stream.SafeFileHandle, tempPath));
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush(flushToDisk: true);
        return isPrivate;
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

    [SupportedOSPlatform("windows")]
    private static bool WriteOwnerOnlyTempWindows(string tempPath, byte[] bytes)
    {
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in TrustedWindowsSids())
        {
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow));
        }

        using var stream = Open();
        // Before the key is in it
        var isPrivate = Holds(() => VerifyOwnerOnlyHandleWindows(stream.SafeFileHandle, tempPath));
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush(flushToDisk: true);
        return isPrivate;

        FileStream Open()
        {
            try
            {
                return FileSystemAclExtensions.Create(new FileInfo(tempPath), FileMode.CreateNew,
                    FileSystemRights.Write | FileSystemRights.ReadPermissions, FileShare.Read, 4096, FileOptions.None, security);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
            {
                // Some network drives take a file but not its permissions
                return new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            }
        }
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
