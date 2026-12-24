# KEEPER

KEEPER is a Windows desktop utility for adding an Explorer double-click password prompt to selected original files.

## Current behavior

- Select an existing Word document, Excel workbook, PDF, image, or another file with an extension.
- Set and confirm a password in the **Protect File** page.
- KEEPER stores a salted PBKDF2 password verifier and remembers the file's current default desktop application.
- The original file is not renamed, copied, encrypted, rewritten, or deleted. Its path, extension, and contents remain unchanged.
- KEEPER registers itself in Windows' **Open with** list for that extension.
- To make double-clicks show the small KEEPER access dialog, choose **Open with → KEEPER → Always** for that file type in Windows.
- When a protected file is opened through that Explorer/Shell route, KEEPER starts only the small hacker-themed password window. A correct password opens the original path in the saved application. The main KEEPER dashboard is not shown.
- If KEEPER is the default opener for an extension, unprotected files of the same type are forwarded to their saved original application.
- Removing a password removes only KEEPER's local password record; it does not modify the original file.

## Important scope limitation

This build implements an **Explorer/Shell double-click gate**, not Windows-wide file-system access control.

Windows file associations are per extension, not per individual file. Choosing KEEPER as the default opener for `.docx`, for example, routes all `.docx` double-clicks through KEEPER. Unprotected `.docx` files are forwarded to the saved Word executable.

Opening the protected path from inside Word/Excel/PDF software, another process, or a direct file API can bypass the Shell gate. Moving or renaming a file also breaks its path-based record. The original file data is not encrypted, so this build must not be used as a security barrier for sensitive files.

True system-wide enforcement while leaving the file contents unchanged requires a Windows file-system minifilter driver and a companion service. Those components are not part of this build.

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

The tests verify password hashing, metadata storage, and that the original file bytes remain unchanged. They do not prove system-wide file-access enforcement.
