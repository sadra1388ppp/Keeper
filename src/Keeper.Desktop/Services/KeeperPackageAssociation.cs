using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Keeper.Desktop.Services;

/// <summary>
/// Registers the .keeper package extension for the current Windows user.
/// This provides a simple shell entry point; it does not intercept ordinary
/// PDF, Word, image, or other original file extensions.
/// </summary>
public static class KeeperPackageAssociation
{
    private const string ExtensionKey = @"Software\Classes\.keeper";
    private const string ProgramIdKey = @"Software\Classes\Keeper.EncryptedPackage";
    private const string ProgramId = "Keeper.EncryptedPackage";
    private const uint AssociationChanged = 0x08000000;

    public static void RegisterForCurrentUser()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("KEEPER file association is available only on Windows.");

        var command = BuildOpenCommand();

        using (var extension = Registry.CurrentUser.CreateSubKey(ExtensionKey, writable: true)
            ?? throw new InvalidOperationException("Could not create the .keeper registry key."))
        {
            extension.SetValue(string.Empty, ProgramId, RegistryValueKind.String);
            extension.SetValue("Content Type", "application/x-keeper-package", RegistryValueKind.String);
        }

        using (var program = Registry.CurrentUser.CreateSubKey(ProgramIdKey, writable: true)
            ?? throw new InvalidOperationException("Could not create the KEEPER file type registry key."))
        {
            program.SetValue(string.Empty, "KEEPER encrypted package", RegistryValueKind.String);
            program.SetValue("FriendlyTypeName", "KEEPER encrypted package", RegistryValueKind.String);
        }

        using (var commandKey = Registry.CurrentUser.CreateSubKey(
            ProgramIdKey + @"\shell\open\command",
            writable: true)
            ?? throw new InvalidOperationException("Could not register the KEEPER open command."))
        {
            commandKey.SetValue(string.Empty, command, RegistryValueKind.String);
        }

        SHChangeNotify(AssociationChanged, 0, IntPtr.Zero, IntPtr.Zero);
    }

    private static string BuildOpenCommand()
    {
        var processPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(processPath))
            throw new InvalidOperationException("Could not determine the KEEPER application path.");

        if (string.Equals(
            Path.GetFileNameWithoutExtension(processPath),
            "dotnet",
            StringComparison.OrdinalIgnoreCase))
        {
            var assemblyPath = Assembly.GetEntryAssembly()?.Location;
            if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
                throw new InvalidOperationException("Could not locate the KEEPER desktop assembly.");

            return $"\"{processPath}\" \"{assemblyPath}\" \"%1\"";
        }

        return $"\"{processPath}\" \"%1\"";
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(
        uint eventId,
        uint flags,
        IntPtr item1,
        IntPtr item2);
}
