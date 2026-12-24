# KEEPER

KEEPER is a Windows desktop project focused on password-gated access to ordinary files while keeping each file at its original path, name, extension, and format.

## Product goal

- Choose an existing file such as a Word document, Excel workbook, PDF, or image.
- Assign an access password to that original file.
- When the file is opened from Windows or another application, require the password before access is granted.
- After successful access, let the file open in its normal application.
- Do not require users to create a different file type, move through a manual restore workflow, or change the file's visible extension.

## Current implementation status

The earlier package-based workflow and its related screens, services, and tests have been removed.

**The actual Windows file-access enforcement component is not implemented yet.** The current desktop app is a clean UI foundation for that work. It does not currently protect files, and no file should be treated as password-protected by this build.

A normal desktop window or a file-association prompt alone is not enough: another program could open the same path directly. Real enforcement must happen at the Windows file-system level. See [the file access architecture](docs/file-protection-architecture.md).

## Run

On Windows with the **.NET 10 SDK** and **.NET 10 Desktop Runtime**, open PowerShell in the repository root and run:

```powershell
dotnet run
```

The root launcher starts the WPF desktop application.

## Build and test

```powershell
dotnet restore .\Keeper.sln
dotnet build .\Keeper.sln -c Release
dotnet test .\Keeper.sln -c Release
```

The desktop application targets `net10.0-windows`. The current test project covers password utility behavior; it does not claim that Windows file access is enforced.
