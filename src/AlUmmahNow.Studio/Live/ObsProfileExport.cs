using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Live;

/// <summary>
/// Exports provider-neutral encoder settings (<see cref="StudioLiveIngest"/>) into an OBS Studio profile folder
/// (<c>basic.ini</c> + <c>service.json</c>) or standalone <c>service.json</c>, for both RTMP/SRT and HTTPS-HLS ingest.
/// Credential files are created owner-only from the start and never written into shared/unprotected locations.
/// </summary>
public static class ObsProfileExport
{
    public const string HiddenKeyMask = "••••••••••••••••";
    public const string InlineSecretMask = "••••••••";
    private const string BaseProfilePrefix = "Al Ummah Now";
    private const int MaxProfileFolderChars = 64;
    private const int MaxUniqueCollisionAttempts = 999;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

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
        if (!EntryExists(Path.Combine(profilesRootDirectory, baseName))) return baseName;

        for (var i = 2; i <= MaxUniqueCollisionAttempts; i++)
        {
            var suffix = " (" + i + ")";
            var stem = TrimFolderLength(baseName, Math.Max(1, MaxProfileFolderChars - suffix.Length));
            var candidate = stem + suffix;
            if (!EntryExists(Path.Combine(profilesRootDirectory, candidate))) return candidate;
        }

        throw new IOException("Could not find an unused OBS profile directory name.");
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
    /// Creates a brand-new, uniquely named OBS profile directory under <paramref name="profilesRootDirectory"/>
    /// with owner-only <c>basic.ini</c> and <c>service.json</c>. Never overwrites an existing profile.
    /// </summary>
    public static (string ProfileName, string DirectoryPath) WriteProfile(
        string profilesRootDirectory,
        StudioLiveIngest ingest,
        string? channelName,
        string? streamTitle = null)
    {
        if (string.IsNullOrWhiteSpace(profilesRootDirectory)) throw new ArgumentException("Target directory is required.", nameof(profilesRootDirectory));
        ValidateIngest(ingest);
        var fullRoot = EnsureProtectedDestinationDirectory(profilesRootDirectory);
        var profile = UniqueProfileName(fullRoot, channelName, streamTitle);
        var targetDir = Path.Combine(fullRoot, profile);
        if (EntryExists(targetDir)) throw new IOException("OBS profile directory already exists: " + targetDir);

        CreateOwnerOnlyDirectory(targetDir, lockDownExisting: true);
        try
        {
            WriteSecretFile(Path.Combine(targetDir, "basic.ini"), BasicIni(ingest, profile), overwrite: false);
            WriteSecretFile(Path.Combine(targetDir, "service.json"), ServiceJson(ingest), overwrite: false);
            return (profile, targetDir);
        }
        catch
        {
            TryDeleteDirectory(targetDir);
            throw;
        }
    }

    /// <summary>
    /// Replaces an existing OBS profile directory only when <paramref name="confirmed"/> is explicitly <c>true</c>.
    /// </summary>
    public static (string ProfileName, string DirectoryPath) ReplaceProfile(
        string profilesRootDirectory,
        string profileName,
        StudioLiveIngest ingest,
        bool confirmed)
    {
        if (!confirmed) throw new InvalidOperationException("Explicit confirmation is required before replacing an OBS profile.");
        if (string.IsNullOrWhiteSpace(profilesRootDirectory)) throw new ArgumentException("Target directory is required.", nameof(profilesRootDirectory));
        ValidateIngest(ingest);

        var safeName = TrimFolderLength(CleanFileComponent(profileName), MaxProfileFolderChars);
        if (safeName.Length == 0) throw new ArgumentException("Profile name is invalid.", nameof(profileName));

        var fullRoot = EnsureProtectedDestinationDirectory(profilesRootDirectory);
        var targetDir = Path.Combine(fullRoot, safeName);
        CreateOwnerOnlyDirectory(targetDir, lockDownExisting: true);
        WriteSecretFile(Path.Combine(targetDir, "basic.ini"), BasicIni(ingest, safeName), overwrite: true);
        WriteSecretFile(Path.Combine(targetDir, "service.json"), ServiceJson(ingest), overwrite: true);
        return (safeName, targetDir);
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

        EnsureProtectedDestinationDirectory(parent);
        RejectIfLink(fullPath);
        if (!overwrite && EntryExists(fullPath))
        {
            throw new IOException("OBS service file already exists: " + fullPath);
        }

        WriteSecretFile(fullPath, ServiceJson(ingest), overwrite);
    }

    private static string EnsureProtectedDestinationDirectory(string directoryPath)
    {
        var full = Path.GetFullPath(directoryPath);
        var missing = new List<string>();
        var cursor = full;
        while (!string.IsNullOrEmpty(cursor) && !Directory.Exists(cursor))
        {
            if (File.Exists(cursor)) throw new IOException(cursor + " is a file, not a directory.");
            missing.Add(cursor);
            cursor = Path.GetDirectoryName(cursor);
        }

        if (string.IsNullOrEmpty(cursor))
        {
            throw new IOException("Destination root directory does not exist: " + full);
        }

        VerifyProtectedDirectory(cursor, lockDown: false);
        for (var i = missing.Count - 1; i >= 0; i--)
        {
            CreateOwnerOnlyDirectory(missing[i], lockDownExisting: true);
        }

        VerifyProtectedDirectory(full, lockDown: false);
        return full;
    }

    private static void CreateOwnerOnlyDirectory(string path, bool lockDownExisting)
    {
        RejectIfLink(path);
        if (!Directory.Exists(path))
        {
            if (OperatingSystem.IsWindows())
            {
                CreateOwnerOnlyDirectoryWindows(path);
            }
            else
            {
                Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        VerifyProtectedDirectory(path, lockDown: lockDownExisting);
    }

    private static void VerifyProtectedDirectory(string path, bool lockDown)
    {
        RejectIfLink(path);
        if (OperatingSystem.IsWindows())
        {
            VerifyProtectedDirectoryWindows(path, lockDown);
        }
        else
        {
            VerifyProtectedDirectoryUnix(path, lockDown);
        }
    }

    [UnsupportedOSPlatform("windows")]
    private static void VerifyProtectedDirectoryUnix(string path, bool lockDown)
    {
        const UnixFileMode OwnerAll = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        UnixFileMode current;
        try
        {
            current = File.GetUnixFileMode(path);
            var target = lockDown ? OwnerAll : current;
            // Only the owner can set the directory's mode; fails closed on directories owned by others (e.g. /tmp).
            File.SetUnixFileMode(path, target);
            current = File.GetUnixFileMode(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            throw new IOException("Destination directory is not owned by the current user or cannot be protected: " + path, ex);
        }

        if ((current & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0)
        {
            throw new IOException("Destination directory is writable by other users: " + path);
        }

        if (lockDown && (current & ~OwnerAll) != 0)
        {
            throw new IOException("Could not restrict OBS profile directory permissions to owner-only: " + path);
        }
    }

    [SupportedOSPlatform("windows")]
    private static SecurityIdentifier[] TrustedWindowsSids()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new IOException("Current Windows user SID is unavailable.");
        return new[]
        {
            user,
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
        };
    }

    [SupportedOSPlatform("windows")]
    private static void CreateOwnerOnlyDirectoryWindows(string path)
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

        FileSystemAclExtensions.Create(new DirectoryInfo(path), security);
    }

    [SupportedOSPlatform("windows")]
    private static void VerifyProtectedDirectoryWindows(string path, bool lockDown)
    {
        var trusted = TrustedWindowsSids();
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

        if (security.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner || !trusted.Contains(owner))
        {
            throw new IOException("Destination directory belongs to another user: " + path);
        }

        foreach (FileSystemAccessRule rule in security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow || (rule.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
            var sid = (SecurityIdentifier)rule.IdentityReference;
            if (trusted.Contains(sid)) continue;
            if (lockDown || (rule.FileSystemRights & UntrustedWriteRights) != 0)
            {
                throw new IOException("Destination directory is accessible/writable by other users: " + path);
            }
        }
    }

    private static void WriteSecretFile(string finalPath, string content, bool overwrite)
    {
        RejectIfLink(finalPath);
        if (!overwrite && EntryExists(finalPath))
        {
            throw new IOException("Refusing to overwrite existing credential file: " + finalPath);
        }

        var parent = Path.GetDirectoryName(finalPath) ?? throw new ArgumentException("Invalid file path.", nameof(finalPath));
        var tempPath = Path.Combine(parent, "." + Path.GetFileName(finalPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        var bytes = Utf8NoBom.GetBytes(content);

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
            File.Move(tempPath, finalPath, overwrite: overwrite);

            if (OperatingSystem.IsWindows())
            {
                VerifyOwnerOnlyFileWindows(finalPath);
            }
            else
            {
                VerifyOwnerOnlyFileUnix(finalPath);
            }
        }
        catch
        {
            TryDeleteFile(tempPath);
            if (!overwrite) TryDeleteFile(finalPath);
            throw;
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

        using (var stream = new FileStream(tempPath, options))
        {
            // Verify mode on the 0-byte file before writing secret bytes so non-POSIX mounts fail closed with zero leakage.
            VerifyOwnerOnlyFileUnix(tempPath);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(flushToDisk: true);
        }

        VerifyOwnerOnlyFileUnix(tempPath);
    }

    [UnsupportedOSPlatform("windows")]
    private static void VerifyOwnerOnlyFileUnix(string path)
    {
        RejectIfLink(path);
        const UnixFileMode OwnerReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        UnixFileMode mode;
        try
        {
            mode = File.GetUnixFileMode(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            throw new IOException("Could not verify credential file permissions: " + path, ex);
        }

        if ((mode & ~OwnerReadWrite) != 0)
        {
            throw new IOException("Credential file permissions are broader than 0600: " + path);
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

        using (var stream = FileSystemAclExtensions.Create(
            new FileInfo(tempPath),
            FileMode.CreateNew,
            FileSystemRights.Write,
            FileShare.Read,
            4096,
            FileOptions.None,
            security))
        {
            VerifyOwnerOnlyFileWindows(tempPath);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(flushToDisk: true);
        }

        VerifyOwnerOnlyFileWindows(tempPath);
    }

    [SupportedOSPlatform("windows")]
    private static void VerifyOwnerOnlyFileWindows(string path)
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
        if (EntryExists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException("Refusing to follow reparse point: " + path);
        }
    }

    private static bool EntryExists(string path) => File.Exists(path) || Directory.Exists(path);

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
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
}
