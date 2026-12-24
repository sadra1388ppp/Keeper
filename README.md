# KEEPER

KEEPER is a Windows desktop utility that routes selected file double-clicks through a small password prompt.

## Protect a file

- Select an existing Word document, Excel workbook, PDF, image, or another file with an extension.
- Set and confirm a password in the **Protect File** page.
- KEEPER stores a salted PBKDF2 password verifier and remembers the file's normal desktop application.
- **Keep original file extension** is enabled by default. In this mode, the original path, extension, and contents are left unchanged.
- When that option is disabled, KEEPER appends `.keeper` to the filename. This is a filename-extension change only: the file's data is not converted or encrypted. KEEPER creates a hidden same-volume hard link with the original extension so Word, Excel, or the saved application can still open and save the same underlying file.
- KEEPER registers itself with the Windows Default Apps platform for the relevant extension.
- To make the password prompt appear on every double-click, the user must choose **KEEPER** as the default application for that extension in **Settings → Apps → Default apps**. Windows requires the user to approve default-app changes; KEEPER cannot silently force this selection. If KEEPER was launched through **Open with → Just once**, its password window displays a warning and a shortcut to Default Apps settings so the user can make the choice permanent.
- When a protected file is opened through the Explorer/Shell association, KEEPER starts only the small hacker-themed password window. A correct password opens the file in its saved application. The main KEEPER dashboard is not shown.
- If KEEPER is the default opener for an extension, unprotected files of the same type are forwarded to their saved original application.
- Removing protection removes the password record. If the optional `.keeper` extension was used, KEEPER also removes its hidden hard link and restores the original filename.

## Important scope limitation

This build implements an **Explorer/Shell double-click gate**, not Windows-wide file-system access control.

Windows file associations are per extension, not per individual file. Choosing KEEPER as the default opener for `.docx`, for example, routes all `.docx` double-clicks through KEEPER. Unprotected `.docx` files are forwarded to the saved Word executable.

Opening the protected path from inside Word/Excel/PDF software, another process, or a direct file API can bypass the Shell gate. In the optional `.keeper` mode, the hidden hard-link path can also be accessed directly by someone who discovers it. Moving or renaming files breaks their path-based records. The original file data is not encrypted, so this build must not be used as a security barrier for highly sensitive files.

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

The tests verify password hashing, metadata storage, and that the original file bytes remain unchanged in both extension modes. They do not prove system-wide file-access enforcement.
