using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Keeper.Desktop.Services;

/// <summary>
/// Adds a KEEPER command to the Explorer context menu for protected file types.
/// It never changes Windows' default application or the file type's icon.
/// </summary>
public static class WindowsFileAssociation
{
    private const uint AssociationChanged = 0x08000000;
    private const string ContextMenuVerb = "KEEPER.OpenProtectedFile";

    public static void RegisterContextMenuVerb(string extension)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Windows Explorer integration is available only on Windows.");

        extension = NormalizeExtension(extension);
        var executablePath = GetCurrentExecutablePath();
        var verbPath = GetContextMenuVerbPath(extension);
        var commandPath = verbPath + @"\command";

        using (var verb = Registry.CurrentUser.CreateSubKey(verbPath, writable: true)
                          ?? throw new InvalidOperationException("Could not register the KEEPER Explorer command."))
        {
            verb.SetValue("MUIVerb", "Open with KEEPER", RegistryValueKind.String);
            verb.SetValue("Icon", executablePath, RegistryValueKind.String);
            verb.SetValue("MultiSelectModel", "Single", RegistryValueKind.String);
        }

        using (var command = Registry.CurrentUser.CreateSubKey(commandPath, writable: true)
                             ?? throw new InvalidOperationException("Could not register the KEEPER Explorer command target."))
        {
            command.SetValue(
                string.Empty,
                $"\"{executablePath}\" --open-file \"%1\"",
                RegistryValueKind.String);
        }

        SHChangeNotify(AssociationChanged, 0, IntPtr.Zero, IntPtr.Zero);
    }

    public static void RemoveContextMenuVerb(string extension)
    {
        if (!OperatingSystem.IsWindows())
            return;

        extension = NormalizeExtension(extension);
        Registry.CurrentUser.DeleteSubKeyTree(GetContextMenuVerbPath(extension), throwOnMissingSubKey: false);
        SHChangeNotify(AssociationChanged, 0, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>
    /// Removes the previous version's Open with and Default Apps registrations.
    /// Windows protects the current per-extension UserChoice value, so this method
    /// reports any extension still assigned to KEEPER instead of rewriting it.
    /// </summary>
    public static IReadOnlyList<string> CleanupLegacyOpenWithRegistration()
    {
        if (!OperatingSystem.IsWindows())
            return Array.Empty<string>();

        var keeperDefaultExtensions = new List<string>();
        using (var classes = Registry.CurrentUser.OpenSubKey(@"Software\Classes", writable: true))
        {
            foreach (var extension in classes?.GetSubKeyNames()
                         .Where(name => name.StartsWith(".", StringComparison.Ordinal))
                         .ToArray() ?? Array.Empty<string>())
            {
                var currentApplication = GetDefaultApplication(extension);
                if (!string.IsNullOrWhiteSpace(currentApplication) && IsCurrentExecutable(currentApplication))
                    keeperDefaultExtensions.Add(extension);

                var openWithPath = $@"Software\Classes\{extension}\OpenWithProgids";
                var removeEmptyOpenWithKey = false;
                using (var openWith = Registry.CurrentUser.OpenSubKey(openWithPath, writable: true))
                {
                    if (openWith is not null)
                    {
                        openWith.DeleteValue("Keeper.PasswordProtectedFile", throwOnMissingValue: false);
                        removeEmptyOpenWithKey = openWith.ValueCount == 0 && openWith.SubKeyCount == 0;
                    }
                }

                if (removeEmptyOpenWithKey)
                    Registry.CurrentUser.DeleteSubKey(openWithPath, throwOnMissingSubKey: false);
            }
        }

        using (var registeredApplications = Registry.CurrentUser.OpenSubKey(
                   @"Software\RegisteredApplications", writable: true))
        {
            registeredApplications?.DeleteValue("KEEPER", throwOnMissingValue: false);
        }

        Registry.CurrentUser.DeleteSubKeyTree(
            @"Software\KEEPER\Capabilities", throwOnMissingSubKey: false);

        var executableNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
            executableNames.Add(Path.GetFileName(processPath));

        var assemblyPath = Assembly.GetEntryAssembly()?.Location;
        if (!string.IsNullOrWhiteSpace(assemblyPath))
            executableNames.Add(Path.GetFileName(assemblyPath));

        foreach (var executableName in executableNames)
        {
            Registry.CurrentUser.DeleteSubKeyTree(
                $@"Software\Classes\Applications\{executableName}", throwOnMissingSubKey: false);
        }

        if (keeperDefaultExtensions.Count == 0)
        {
            Registry.CurrentUser.DeleteSubKeyTree(
                @"Software\Classes\Keeper.PasswordProtectedFile", throwOnMissingSubKey: false);
        }

        SHChangeNotify(AssociationChanged, 0, IntPtr.Zero, IntPtr.Zero);
        return keeperDefaultExtensions
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(extension => extension, StringComparer.OrdinalIgnoreCase)
            .ToArray();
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

    private static string NormalizeExtension(string extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
            throw new ArgumentException("A file extension is required.", nameof(extension));

        return extension.StartsWith(".", StringComparison.Ordinal)
            ? extension.ToLowerInvariant()
            : "." + extension.ToLowerInvariant();
    }

    private static string GetContextMenuVerbPath(string extension)
    {
        return @"Software\Classes\SystemFileAssociations\" + extension +
               @"\shell\" + ContextMenuVerb;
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
