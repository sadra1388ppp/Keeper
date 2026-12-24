# KEEPER

KEEPER is a Windows desktop utility for adding a password prompt to selected files without changing their contents or replacing the normal Windows application for that file type.

## Protect and open a file

- Select an existing file in **Protect File** and set a password.
- KEEPER stores a salted PBKDF2 password verifier and remembers the file's normal desktop application.
- All KEEPER settings, activity history, password records, and diagnostic logs are stored under `Desktop\\KEEPER`. On the first launch after this update, existing KEEPER data is moved out of the old LocalAppData location and verified before the old folder is removed.
- **Keep original file extension** is enabled by default. In this mode, the original path, extension, contents, normal file icon, and Windows default app remain unchanged.
- When that option is disabled, KEEPER appends `.keeper` to the filename. This is a filename-extension change only: the file data is not converted or encrypted. KEEPER creates a hidden same-volume hard link with the original extension so the saved application can still open and save the same underlying file.
- KEEPER adds an **Open with KEEPER** command to File Explorer's right-click menu for file types that have protected files. It does not register itself as the default application and does not change Windows' file-type icons.
- To show the password prompt, right-click the file and choose **Open with KEEPER**. Alternatively, select the file in KEEPER and choose **Open selected file**.
- A correct password opens the original file in its saved application. An incorrect password does not launch the file.
- Removing protection deletes the password record. If the optional `.keeper` extension was used, KEEPER restores the original filename and removes its hidden hard link.

## Important scope limitation

This build provides an Explorer context-menu and in-app password prompt. It does **not** intercept ordinary double-clicks, direct opens from inside Word/Excel/PDF readers, or direct file APIs. Normal double-click remains assigned to the user's existing application. File contents are not encrypted, so this build is not a system-wide security boundary for sensitive data.

Windows file associations are per extension, not per file. KEEPER intentionally avoids changing that association so unprotected files retain their normal behavior and icon.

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

The tests verify password hashing, metadata storage, and that original file bytes remain unchanged in both extension modes. They do not prove system-wide file-access enforcement.
