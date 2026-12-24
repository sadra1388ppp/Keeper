using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Keeper.Desktop.Services;

/// <summary>
/// Adds KEEPER to Windows' "Open with" list for a file extension.
/// The user still chooses whether to make KEEPER the default opener.
/// </summary>
public static class WindowsFileAssociation
{
    private const string ProgramId = "Keeper.PasswordProtectedFile";
    private const uint AssociationChanged = 0x08000000;

    public static void RegisterOpenWith(string extension)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Windows file associations are available only on Windows.");

        if (string.IsNullOrWhiteSpace(extension))
            throw new ArgumentException("A file extension is required.", nameof(extension));

        if (!extension.StartsWith(".", StringComparison.Ordinal))
            extension = "." + extension;

        extension = extension.ToLowerInvariant();

        var executablePath = GetCurrentExecutablePath();
        var executableName = Path.GetFileName(executablePath);
        var openCommand = $"\"{executablePath}\" --open-file \"%1\"";

        using (var program = Registry.CurrentUser.CreateSubKey(
                   @"Software\Classes\" + ProgramId,
                   writable: true)
               ?? throw new InvalidOperationException("Could not register the KEEPER file handler."))
        {
            program.SetValue(string.Empty, "KEEPER password gate", RegistryValueKind.String);
            program.SetValue("FriendlyTypeName", "KEEPER password gate", RegistryValueKind.String);
        }

        using (var command = Registry.CurrentUser.CreateSubKey(
                   @"Software\Classes\" + ProgramId + @"\shell\open\command",
                   writable: true)
               ?? throw new InvalidOperationException("Could not register the KEEPER open command."))
        {
            command.SetValue(string.Empty, openCommand, RegistryValueKind.String);
        }

        using (var openWith = Registry.CurrentUser.CreateSubKey(
                   $@"Software\Classes\{extension}\OpenWithProgids",
                   writable: true)
               ?? throw new InvalidOperationException("Could not add KEEPER to the Open with list."))
        {
            openWith.SetValue(ProgramId, string.Empty, RegistryValueKind.String);
        }

        using (var application = Registry.CurrentUser.CreateSubKey(
                   $@"Software\Classes\Applications\{executableName}\shell\open\command",
                   writable: true)
               ?? throw new InvalidOperationException("Could not register the KEEPER application command."))
        {
            application.SetValue(string.Empty, openCommand, RegistryValueKind.String);
        }

        using (var supportedTypes = Registry.CurrentUser.CreateSubKey(
                   $@"Software\Classes\Applications\{executableName}\SupportedTypes",
                   writable: true)
               ?? throw new InvalidOperationException("Could not register supported file types."))
        {
            supportedTypes.SetValue(extension, string.Empty, RegistryValueKind.String);
        }

        // Register KEEPER with the Windows Default Apps platform. This makes it
        // discoverable in Settings; Windows still requires the user to approve
        // the default-app choice interactively.
        using (var capabilities = Registry.CurrentUser.CreateSubKey(
                   @"Software\KEEPER\Capabilities",
                   writable: true)
               ?? throw new InvalidOperationException("Could not register KEEPER capabilities."))
        {
            capabilities.SetValue("ApplicationName", "KEEPER", RegistryValueKind.String);
            capabilities.SetValue("ApplicationDescription", "Password prompt for protected files", RegistryValueKind.String);
        }

        using (var fileAssociations = Registry.CurrentUser.CreateSubKey(
                   @"Software\KEEPER\Capabilities\FileAssociations",
                   writable: true)
               ?? throw new InvalidOperationException("Could not register KEEPER file associations."))
        {
            fileAssociations.SetValue(extension, ProgramId, RegistryValueKind.String);
        }

        using (var registeredApplications = Registry.CurrentUser.CreateSubKey(
                   @"Software\RegisteredApplications",
                   writable: true)
               ?? throw new InvalidOperationException("Could not register KEEPER with Windows Settings."))
        {
            registeredApplications.SetValue("KEEPER", @"Software\KEEPER\Capabilities", RegistryValueKind.String);
        }

        SHChangeNotify(AssociationChanged, 0, IntPtr.Zero, IntPtr.Zero);
    }

    public static bool IsKeeperDefault(string extension)
    {
        var currentApplication = GetDefaultApplication(extension);
        return !string.IsNullOrWhiteSpace(currentApplication) &&
               IsCurrentExecutable(currentApplication);
    }

    public static void OpenDefaultAppsSettings()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Windows Default Apps settings are available only on Windows.");

        // Windows 11 supports a deep link to the registered per-user app.
        // On Windows 10, use the general Default Apps page.
        var settingsUri = Environment.OSVersion.Version.Build >= 22000
            ? "ms-settings:defaultapps?registeredAppUser=" + Uri.EscapeDataString("KEEPER")
            : "ms-settings:defaultapps";

        Process.Start(new ProcessStartInfo
        {
            FileName = settingsUri,
            UseShellExecute = true
        });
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

        extension = extension.StartsWith(".", StringComparison.Ordinal)
            ? extension.ToLowerInvariant()
            : "." + extension.ToLowerInvariant();

        try
        {
            // AssocQueryStringW returns S_FALSE (1) when pszOut is null and
            // pcchOut receives the required character count.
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
            // Association lookup is optional. A missing shell API or association
            // must never terminate the WPF process while the Protect button runs.
            return null;
        }
    }

    private static string GetCurrentExecutablePath()
    {
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath) &&
            !string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetFullPath(processPath);
        }

        var assemblyPath = Assembly.GetEntryAssembly()?.Location;
        if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
            throw new InvalidOperationException("Could not locate the KEEPER desktop executable.");

        return Path.GetFullPath(assemblyPath);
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