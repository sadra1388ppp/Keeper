using System.Diagnostics;

if (!OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("Keeper Desktop requires Windows because it uses WPF.");
    return 1;
}

var repositoryRoot = FindRepositoryRoot();

if (repositoryRoot is null)
{
    Console.Error.WriteLine("Could not locate Keeper.sln and the desktop project.");
    return 1;
}

var desktopProject = Path.Combine(
    repositoryRoot,
    "src",
    "Keeper.Desktop",
    "Keeper.Desktop.csproj");

if (!File.Exists(desktopProject))
{
    Console.Error.WriteLine($"Desktop project not found: {desktopProject}");
    return 1;
}

var startInfo = new ProcessStartInfo
{
    FileName = "dotnet",
    WorkingDirectory = repositoryRoot,
    UseShellExecute = false
};

startInfo.ArgumentList.Add("run");
startInfo.ArgumentList.Add("--project");
startInfo.ArgumentList.Add(desktopProject);

// The root launcher is also the executable registered for approved .KEEPER
// double-clicks. Forward file-open arguments to the WPF app after "--" so
// dotnet run does not consume them as launcher options.
if (args.Length > 0)
{
    startInfo.ArgumentList.Add("--");
    foreach (var argument in args)
        startInfo.ArgumentList.Add(argument);
}

try
{
    using var desktopProcess = Process.Start(startInfo);

    if (desktopProcess is null)
    {
        Console.Error.WriteLine("Failed to start Keeper Desktop.");
        return 1;
    }

    await desktopProcess.WaitForExitAsync();
    return desktopProcess.ExitCode;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"Could not start Keeper Desktop: {exception.Message}");
    return 1;
}

static string? FindRepositoryRoot()
{
    var locations = new[]
    {
        AppContext.BaseDirectory,
        Directory.GetCurrentDirectory()
    };

    foreach (var location in locations)
    {
        var directory = new DirectoryInfo(location);

        while (directory is not null)
        {
            var solutionFile = Path.Combine(directory.FullName, "Keeper.sln");
            var desktopDirectory = Path.Combine(directory.FullName, "src", "Keeper.Desktop");

            if (File.Exists(solutionFile) && Directory.Exists(desktopDirectory))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }
    }

    return null;
}
