# KEEPER

KEEPER is a Windows desktop utility that adds a password prompt to selected files without converting or encrypting their contents.

## Protect and open a file

- Select an existing file in **Protect File** and set a password.
- KEEPER stores a salted PBKDF2 password verifier and remembers the file's normal desktop application.
- All KEEPER settings, activity history, password records, and diagnostic logs are stored under \`Desktop\KEEPER\`. Existing data from the old LocalAppData location is migrated only as part of KEEPER's own data migration.
- By default, KEEPER appends \`.keeperprotected\` to the filename. This changes the filename extension only; it does not convert or encrypt the file contents. KEEPER creates a hidden same-volume hard link with the original extension so the saved application can still open and save the same underlying file.
- Before the first \`.keeperprotected\` protection, KEEPER asks for permission to add one per-user Windows file association for the custom \`.keeperprotected\` extension. This affects only \`.keeperprotected\` files and never changes the default app for \`.docx\`, \`.pdf\`, or other original file types. The KEEPER icon is used for \`.keeperprotected\` files.
- If the user declines, KEEPER makes no file-association change and cancels that protection operation.
- With the association approved, double-clicking a protected \`.keeperprotected\` file starts the small KEEPER password prompt. A correct password opens the file through its saved application. An incorrect password does not launch the file.
- Checking **Keep original file extension** leaves the original filename and extension unchanged. In that mode ordinary double-click still opens the original application; use **Open selected file** inside KEEPER to show the password prompt.
- KEEPER does not automatically add or remove Explorer context-menu commands, change other extensions, or clean up registry entries at startup. Existing settings left by older versions are not silently changed.
- Removing protection deletes the password record. If the \`.keeperprotected\` extension was used, KEEPER restores the original filename and removes its hidden hard link.

## Important scope limitation

The password prompt appears when a protected \`.keeperprotected\` file is opened through its registered Windows file association or through **Open selected file** inside KEEPER. It does **not** intercept direct opens from inside Word/Excel/PDF readers, other processes, or direct file APIs. File contents are not encrypted, so this build is a convenience prompt, not a system-wide security boundary for sensitive data.

Windows can have a user-selected \`UserChoice\` for an extension. If another application is already selected for \`.keeperprotected\`, KEEPER will not overwrite that choice; the user must decide how Windows should open that custom extension.

The optional \`.keeperprotected\` mode requires the protected file and the Desktop folder to be on the same drive because KEEPER stores its original-extension hard link under \`Desktop\KEEPER\Aliases\`. For files on another drive, choose **Keep original file extension** and use the in-app open command.

True system-wide enforcement while leaving file contents unchanged requires a Windows file-system minifilter driver and a companion service. Those components are not part of this build.

## Run

On Windows with the **.NET 10 SDK** and **.NET 10 Desktop Runtime**, open PowerShell in the repository root and run:

\`\`\`powershell
dotnet run
\`\`\`

The root launcher starts the WPF desktop application.

## Build and test

\`\`\`powershell
dotnet restore .\Keeper.sln
dotnet build .\Keeper.sln -c Release
dotnet test .\Keeper.sln -c Release
\`\`\`

The tests verify password hashing, metadata storage, and that original file bytes remain unchanged in both extension modes. They do not prove system-wide file-access enforcement.
