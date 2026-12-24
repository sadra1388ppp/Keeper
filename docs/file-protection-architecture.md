# KEEPER file password architecture

## Storage location

- Settings and activity history: `Desktop\\KEEPER\\`.
- Password records: `Desktop\\KEEPER\\Protection\\`.
- Diagnostic logs: `Desktop\\KEEPER\\Logs\\`.
- Hidden hard-link aliases used by the optional `.keeper` filename mode: `Desktop\\KEEPER\\Aliases\\`.
- On first launch, the app migrates all files from its former `%LOCALAPPDATA%\\Keeper` folder. Each copied file is verified byte-for-byte before the old copy is removed. Conflicting Desktop files are preserved under `MigrationBackups`.

## Current implementation: explicit protected-open command

1. The user selects an existing file in the **Protect File** page and enters a password.
2. KEEPER derives a verifier using PBKDF2-HMAC-SHA256 with a random salt. It stores the verifier, canonical file path, extension, and the original default application executable path in a local policy file.
3. KEEPER does not read or modify the original file contents. No package, alternate copy, or manual restore step is created when **Keep original file extension** is enabled.
4. KEEPER registers an **Open with KEEPER** verb under the file type's Explorer context-menu commands. It does not register itself as the default app, modify the Windows UserChoice association, or change the file type's default icon.
5. Selecting that context-menu command starts KEEPER with `--open-file <path>`. The app creates only the small `AccessPromptWindow`; it does not create the main dashboard.
6. The in-app **Open selected file** command invokes the same prompt for a selected protected record.
7. If the file has a policy record, a correct password starts the saved default application with the original path. Incorrect passwords keep the application from launching that file.
8. If no policy record is found, the context command forwards the file to the saved normal application for that extension, when one is available.
9. Removing a password deletes the local password record. If the optional `.keeper` filename extension was used, KEEPER restores the original filename and removes its hidden hard link.

## Scope and known bypasses

- The Windows default application and file-type icon remain unchanged. Ordinary double-click continues to open the user's existing default app.
- At startup, KEEPER removes its previous Open with/default-app registration metadata. If Windows still has KEEPER selected as the default app for an extension, KEEPER reports that extension; the user must select Word (or the previous app) once in Windows Default Apps because Windows protects that setting.
- The Explorer command is associated with a file type, so it may appear in the right-click menu for other files of that same type, even if those individual files are not protected.
- Opening the protected path from inside Word/Excel/PDF software, another process, or a direct file API does not trigger the password prompt.
- Moving or renaming the file breaks the path-based record.
- The optional `.keeper` filename mode requires the protected file and the Desktop folder to be on the same drive so its original-extension hard link can stay under `Desktop\\KEEPER\\Aliases`. For files on another drive, use **Keep original file extension**.
- The local metadata file is not protected against the current Windows user deleting or changing it.
- File contents are not encrypted. This build is a convenience prompt for explicit KEEPER opens, not an access-control boundary for sensitive data.

## Future requirement: double-click interception and system-wide enforcement

A normal Windows file association is per extension, not per individual file. Changing the default handler for `.docx`, for example, affects all Word documents and their normal Explorer icons. KEEPER intentionally does not do that.

To intercept all opens of only selected files while preserving normal app associations, and to prevent direct opens from applications, KEEPER needs a Windows file-system minifilter driver and companion user-mode service. A dedicated Explorer shell extension could improve per-file Explorer integration, but would still not provide system-wide enforcement.

The intended system-wide architecture is:

1. **Desktop application** — select files, set or change passwords, review protected-file status, and respond to access requests.
2. **User-mode service** — maintain protected-file policy, verify salted password verifiers, display the small password prompt when the filter requests authorization, and manage narrowly scoped access grants.
3. **Windows file-system minifilter** — register for relevant file I/O operations and deny unauthorized access before requests reach the file system.
4. **Filter/service communication** — use documented Filter Manager communication ports. The kernel component must not display UI or synchronously wait on arbitrary user-interface work without a carefully designed request lifecycle.
5. **Access-grant policy** — scope grants to the intended file and process/session, account for child processes and memory-mapped access, and expire grants predictably.

## Required validation before claiming full protection

- Direct path opens, Explorer opens, application file dialogs, previews, indexing, memory-mapped files, and concurrent access.
- Incorrect password, service crash, driver unload, sleep/resume, sign-out, and restart.
- Administrator and recovery behavior, backups, file ownership, and alternate data paths.
- Correct driver signing, supported Windows versions, install/update/uninstall, and a recovery route.
- File content, path, extension, and format remain intact after protection is enabled and removed.

The minifilter, service, and system-wide enforcement tests are **not implemented in this repository yet**.
