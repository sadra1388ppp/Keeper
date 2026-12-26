# KEEPER

KEEPER is a Windows desktop utility with two distinct file workflows: authenticated encryption of file contents, and an optional Windows Shell password prompt that does not alter file contents.

## Encrypt and decrypt file contents

Use **File Encryption** to create or restore encrypted copies of files:

- KEEPER encrypts the actual file contents with AES-256-GCM. A separate `.keeperenc` file is created; the selected source file is never overwritten or deleted.
- Password-based keys are derived with PBKDF2-HMAC-SHA256 (600,000 iterations) and a fresh random salt for each encrypted file. New passwords must be 12–1,024 characters. Existing encrypted files remain compatible with their original passwords (up to 65,536 characters).
- Files are processed in authenticated 4 MiB records, so large files do not need to be loaded into memory all at once. Each record is bound to the file header and its sequence number.
- The original filename and file length are stored inside encrypted metadata. Decryption restores the original filename in the selected output folder only after all records and the final integrity marker have been authenticated.
- Wrong passwords, modified records, missing final markers, truncated files, and unexpected trailing data are rejected. Incomplete temporary output is removed on failure or cancellation.
- KEEPER never overwrites an existing output file. Choose a different output folder when a restored filename already exists.
- The password is not stored by KEEPER and cannot be recovered. Keep a safe copy of it.

The `.keeperenc` format uses the versioned `KPRF0001` header. Keep the original encrypted file intact; do not edit or truncate it.

## Protect and open a file (without content encryption)

- Select an existing file in **Protect File** and set a password.
- New Protect File passwords must be 12–1,024 characters. Existing protected-file records remain compatible with their original passwords (up to 65,536 characters).
- KEEPER stores a salted PBKDF2 password verifier and remembers the file's normal desktop application.
- KEEPER settings, activity history, password records, and diagnostic logs are stored under `%LOCALAPPDATA%\\Keeper`. On the first launch after this update, ordinary data is copied back from `Desktop\\KEEPER` and verified before its old copy is removed. Existing hard-link aliases are moved by a directory rename to `Desktop\\Keeper Data\\Aliases`; KEEPER also updates their saved paths, preserving the links to the protected files. If `Desktop\\Keeper` is the Git source repository, KEEPER leaves that repository intact and moves only its KEEPER-owned `Aliases` directory. The data folder is removed automatically when its final protected file is unprotected.
- By default, KEEPER replaces the original filename extension with \`.KEEPER\` (for example, \`report.docx\` becomes \`report.KEEPER\`). This changes only the filename extension; it does not convert or encrypt the file contents. KEEPER creates a hidden same-volume hard link with the original extension so the saved application can still open and save the same underlying file.
- Before the first \`.KEEPER\` protection, KEEPER asks for permission to add one per-user Windows file association for the custom \`.KEEPER\` extension. This affects only \`.KEEPER\` files and never changes the default app for \`.docx\`, \`.pdf\`, or other original file types. The KEEPER icon is used for \`.KEEPER\` files.
- If the user declines, KEEPER makes no file-association change and cancels that protection operation.
- With the association approved, double-clicking a protected \`.KEEPER\` file starts the small KEEPER password prompt. A correct password opens the file through its saved application. An incorrect password does not launch the file.
- Files protected by older KEEPER versions with the \`.keeperprotected\` suffix remain listed and can still be unprotected; KEEPER does not rename those older files or remove their previous Windows association automatically.
- KEEPER does not automatically add or remove Explorer context-menu commands, change other extensions, or clean up registry entries at startup. Existing settings left by older versions are not silently changed.
- Removing protection restores the original filename and extension and removes the hidden hard link. Older records that kept their original extension remain accessible through **Open selected file**.

## Important scope limitation

The password prompt appears when a protected \`.KEEPER\` file is opened through its registered Windows file association or through **Open selected file** inside KEEPER. It does **not** intercept direct opens from inside Word/Excel/PDF readers, other processes, or direct file APIs. File contents are not encrypted, so this build is a convenience prompt, not a system-wide security boundary for sensitive data. Existing \`.keeperprotected\` records from previous versions continue to work with their previous association if it remains installed.

Windows can have a user-selected \`UserChoice\` for an extension. If another application is already selected for \`.KEEPER\`, KEEPER will not overwrite that choice; the user must decide how Windows should open that custom extension.

The `.KEEPER` workflow requires the protected file and the LocalAppData folder to be on the same drive because KEEPER stores its original-extension hard link under `%LOCALAPPDATA%\\Keeper\\Aliases`. Files on another drive must be moved to the LocalAppData drive before they can use the `.KEEPER` double-click workflow. Existing protected files keep using their updated `Desktop\\Keeper Data\\Aliases` paths until their protection is removed.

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

The automated tests cover password storage, text transforms, streaming file encryption and decryption, wrong passwords, tampering, truncated files, cancellation cleanup, output collision handling, and unchanged original files in the .KEEPER extension mode. They do not prove system-wide file-access enforcement.
