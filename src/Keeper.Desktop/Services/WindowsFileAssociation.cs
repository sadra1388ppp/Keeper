using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Keeper.Desktop.Services;

/// <summary>
/// Manages only KEEPER's private .KEEPER file type. Registration is never automatic:
/// the UI must obtain the user's explicit approval before calling RegisterKeeperFileAssociation.
/// </summary>
public static class WindowsFileAssociation
{
    public const string ProtectedFileExtension = ".KEEPER";
    private const uint AssociationChanged = 0x08000000;
    private const string KeeperExtensionPath = @"Software\Classes\.KEEPER";
    private const string KeeperProgId = "KEEPER.PasswordProtectedFile.KeeperV3";
    private const string KeeperProgIdPath = @"Software\Classes\KEEPER.PasswordProtectedFile.KeeperV3";
    private const string LegacyKeeperProgId = "Keeper.EncryptedPackage";
    private const string LegacyKeeperProgIdPath = @"Software\Classes\Keeper.EncryptedPackage";
    private const string UserChoicePath =
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.KEEPER\UserChoice";

    /// <summary>
    /// Read-only check. A different Windows UserChoice always takes precedence.
    /// </summary>
    public static bool IsKeeperFileAssociationRegistered()
    {
        if (!OperatingSystem.IsWindows())
            return false;

        using var extension = Registry.CurrentUser.OpenSubKey(KeeperExtensionPath, writable: false);
        var registeredProgId = extension?.GetValue(null) as string;
        if (!string.Equals(registeredProgId, KeeperProgId, StringComparison.OrdinalIgnoreCase))
            return false;

        using var userChoice = Registry.CurrentUser.OpenSubKey(UserChoicePath, writable: false);
        var selectedProgId = userChoice?.GetValue("ProgId") as string;
        if (!string.IsNullOrWhiteSpace(selectedProgId) &&
            !string.Equals(selectedProgId, KeeperProgId, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        using var command = Registry.CurrentUser.OpenSubKey(
            KeeperProgIdPath + @"\shell\open\command", writable: false);
        var commandLine = command?.GetValue(null) as string;
        return !string.IsNullOrWhiteSpace(commandLine) &&
               commandLine.Contains("--open-file", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Read-only detection for the historical KEEPER .KEEPER handler. It requires
    /// the exact legacy ProgID, KEEPER display name, and a KEEPER.exe open command.
    /// </summary>
    public static bool IsLegacyKeeperAssociationRegistered()
    {
        if (!OperatingSystem.IsWindows())
            return false;

        using var extension = Registry.CurrentUser.OpenSubKey(KeeperExtensionPath, writable: false);
        return IsLegacyKeeperProgId(extension?.GetValue(null) as string);
    }

    private static bool IsLegacyKeeperProgId(string? progId)
    {
        if (!string.Equals(progId, LegacyKeeperProgId, StringComparison.OrdinalIgnoreCase))
            return false;

        using var legacyProgram = Registry.CurrentUser.OpenSubKey(LegacyKeeperProgIdPath, writable: false);
        var displayName = legacyProgram?.GetValue(null) as string;
        using var legacyCommand = Registry.CurrentUser.OpenSubKey(
            LegacyKeeperProgIdPath + @"\shell\open\command", writable: false);
        var commandLine = legacyCommand?.GetValue(null) as string;

        return string.Equals(displayName, "KEEPER encrypted package", StringComparison.OrdinalIgnoreCase) &&
               !string.IsNullOrWhiteSpace(commandLine) &&
               commandLine.Contains("Keeper.exe", StringComparison.OrdinalIgnoreCase) &&
               commandLine.Contains("%1", StringComparison.Ordinal);
    }

    /// <summary>
    /// Adds a per-user association for the custom .KEEPER extension only.
    /// Call only after a clear user-consent dialog. Conflicting associations are never overwritten.
    /// </summary>
    public static void RegisterKeeperFileAssociation()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("KEEPER file association is available only on Windows.");

        EnsureNoConflictingAssociation();

        var openCommand = GetOpenCommand();
        var executablePath = GetCurrentExecutablePath();

        // Prepare the command and ProgID first. Do not activate the extension
        // mapping until all of its target keys have been written successfully.
        using (var progId = Registry.CurrentUser.CreateSubKey(KeeperProgIdPath, writable: true)
                            ?? throw new InvalidOperationException("Could not create the KEEPER file type registration."))
        {
            progId.SetValue(null, "KEEPER password-protected file", RegistryValueKind.String);
        }

        using (var icon = Registry.CurrentUser.CreateSubKey(KeeperProgIdPath + @"\DefaultIcon", writable: true)
                          ?? throw new InvalidOperationException("Could not register the KEEPER file icon."))
        {
            icon.SetValue(null, $"\"{executablePath}\",0", RegistryValueKind.String);
        }

        using (var command = Registry.CurrentUser.CreateSubKey(
                   KeeperProgIdPath + @"\shell\open\command", writable: true)
               ?? throw new InvalidOperationException("Could not register the KEEPER open command."))
        {
            command.SetValue(null, openCommand, RegistryValueKind.String);
        }

        // Re-check immediately before the final mapping write so a conflicting
        // association created during setup is never overwritten.
        EnsureNoConflictingAssociation();

        using (var extension = Registry.CurrentUser.CreateSubKey(KeeperExtensionPath, writable: true)
                              ?? throw new InvalidOperationException("Could not register the .KEEPER file extension."))
        {
            var existingProgId = extension.GetValue(null) as string;
            if (!string.IsNullOrWhiteSpace(existingProgId) &&
                !string.Equals(existingProgId, KeeperProgId, StringComparison.OrdinalIgnoreCase) &&
                !IsLegacyKeeperProgId(existingProgId))
            {
                throw new InvalidOperationException(
                    "The .KEEPER extension is already associated with another application. KEEPER did not overwrite it.");
            }

            // The caller reaches this method only after explicit user approval.
            // If the exact legacy KEEPER ProgID was present, only the .KEEPER
            // mapping is updated; old registration data is retained.
            extension.SetValue(null, KeeperProgId, RegistryValueKind.String);
        }

        SHChangeNotify(AssociationChanged, 0, IntPtr.Zero, IntPtr.Zero);
    }

    public static bool IsCurrentExecutable(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        try
        {
            return string.Equals(
                Path.GetFullPath(path),
                GetCurrentExecutablePath(),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static string? GetDefaultApplication(string extension)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(extension))
            return null;

        extension = NormalizeExtension(extension);

        try
        {
            uint length = 0;
            var result = AssocQueryString(0, 2, extension, "open", null, ref length);
            if (result != 1 || length == 0 || length > 32_768)
                return null;

            var buffer = new StringBuilder(checked((int)length));
            result = AssocQueryString(0, 2, extension, "open", buffer, ref length);
            if (result != 0)
                return null;

            var executable = buffer.ToString().Trim().Trim('"');
            return !string.IsNullOrWhiteSpace(executable) && File.Exists(executable)
                ? Path.GetFullPath(executable)
                : null;
        }
        catch (Exception exception) when (
            exception is DllNotFoundException
                or EntryPointNotFoundException
                or BadImageFormatException
                or ExternalException
                or ArgumentException)
        {
            return null;
        }
    }

    private static void EnsureNoConflictingAssociation()
    {
        using (var userChoice = Registry.CurrentUser.OpenSubKey(UserChoicePath, writable: false))
        {
            var selectedProgId = userChoice?.GetValue("ProgId") as string;
            if (!string.IsNullOrWhiteSpace(selectedProgId) &&
                !string.Equals(selectedProgId, KeeperProgId, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "Windows already has another app selected for .KEEPER. KEEPER will not change that selection.");
            }
        }

        using var extension = Registry.CurrentUser.OpenSubKey(KeeperExtensionPath, writable: false);
        var currentUserProgId = extension?.GetValue(null) as string;
        if (!string.IsNullOrWhiteSpace(currentUserProgId) &&
            !string.Equals(currentUserProgId, KeeperProgId, StringComparison.OrdinalIgnoreCase) &&
            !IsLegacyKeeperProgId(currentUserProgId))
        {
            throw new InvalidOperationException(
                "The .KEEPER extension is already registered by another application. KEEPER left it unchanged.");
        }

        if (string.IsNullOrWhiteSpace(currentUserProgId))
        {
            using var effectiveExtension = Registry.ClassesRoot.OpenSubKey(".KEEPER", writable: false);
            var machineProgId = effectiveExtension?.GetValue(null) as string;
            if (!string.IsNullOrWhiteSpace(machineProgId) &&
                !string.Equals(machineProgId, KeeperProgId, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "Another application already owns the .KEEPER extension. KEEPER will not replace its association.");
            }
        }
    }

    private static string GetOpenCommand()
    {
        var processPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(processPath) || !File.Exists(processPath))
            throw new InvalidOperationException("Could not locate the running KEEPER executable.");

        if (string.Equals(
                Path.GetFileNameWithoutExtension(processPath),
                "dotnet",
                StringComparison.OrdinalIgnoreCase))
        {
            var assemblyPath = Assembly.GetEntryAssembly()?.Location;
            if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
                throw new InvalidOperationException("Could not locate the running KEEPER application assembly.");

            return $"\"{processPath}\" \"{Path.GetFullPath(assemblyPath)}\" --open-file \"%1\"";
        }

        return $"\"{Path.GetFullPath(processPath)}\" --open-file \"%1\"";
    }

    private static string GetCurrentExecutablePath()
    {
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath) &&
            !string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(processPath))
        {
            return Path.GetFullPath(processPath);
        }

        var assemblyPath = Assembly.GetEntryAssembly()?.Location;
        if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
            throw new InvalidOperationException("Could not locate the KEEPER desktop executable.");

        return Path.GetFullPath(assemblyPath);
    }

    private static string NormalizeExtension(string extension)
    {
        return extension.StartsWith(".", StringComparison.Ordinal)
            ? extension.ToLowerInvariant()
            : "." + extension.ToLowerInvariant();
    }

    [DllImport("Shlwapi.dll", EntryPoint = "AssocQueryStringW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int AssocQueryString(
        int flags,
        int associationString,
        string association,
        string? extra,
        StringBuilder? output,
        ref uint outputLength);

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(
        uint eventId,
        uint flags,
        IntPtr item1,
        IntPtr item2);
}
