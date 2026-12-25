# KEEPER file password architecture

## Storage location

- Settings and activity history: `%LOCALAPPDATA%\\Keeper\\`.
- Password records: `%LOCALAPPDATA%\\Keeper\\Protection\\`.
- Diagnostic logs: `%LOCALAPPDATA%\\Keeper\\Logs\\`.
- New hidden hard-link aliases used for protected `.KEEPER` files: `%LOCALAPPDATA%\\Keeper\\Aliases\\`.
- On the first launch after the storage-path update, ordinary data is copied back from `Desktop\\KEEPER\\` and byte-verified before the old copies are removed. Conflicting LocalAppData files are backed up under `MigrationBackups`.
- The remaining legacy alias directory is moved to `Desktop\\Keeper Data\\Aliases\\` using directory moves, not file copies. KEEPER updates each saved `OpenFilePath` in its policy database to match the new location. This preserves existing NTFS hard links and the protected-file relationship. If `Desktop\\Keeper` contains `.git`, `Keeper.sln`, or `Keeper.csproj`, it is treated as a source repository: only known KEEPER data files are migrated and only its `Aliases` directory is moved.

## Explicit user consent for Windows integration

1. KEEPER does not write or delete Windows registry integration at application startup.
2. KEEPER does not register Explorer context-menu verbs automatically.
3. For double-click support, the app may add only the current user's \`.KEEPER\` file association under \`HKCU\Software\Classes\`.
4. The association is registered only after the user accepts a clear confirmation dialog.
5. The confirmation states that the change applies only to \`.KEEPER\` files; KEEPER does not replace the default app for \`.docx\`, \`.pdf\`, or other original extensions.
6. If Windows already has a conflicting \`.KEEPER\` association or a different protected \`UserChoice\`, KEEPER refuses to overwrite it.
7. Existing registry values left by previous KEEPER versions are not silently deleted or rewritten.

The per-user registry location is deliberate: Windows documents that \`HKEY_CURRENT_USER\Software\Classes\` contains file-association settings for the interactive user, while \`HKEY_CLASSES_ROOT\` is a merged view of per-user and machine registrations. See Microsoft Learn: [HKEY_CLASSES_ROOT Key](https://learn.microsoft.com/en-us/windows/win32/sysinfo/hkey-classes-root-key) and [File Types](https://learn.microsoft.com/en-us/windows/win32/shell/fa-file-types).

## Current implementation: .KEEPER double-click prompt

1. The user selects an existing file in the **Protect File** page and enters a password.
2. KEEPER derives a verifier using PBKDF2-HMAC-SHA256 with a random salt. It stores the verifier, canonical file path, extension, and the original default application executable path in a local policy file.
3. By default, KEEPER replaces the original filename extension with \`.KEEPER\` (for example, \`report.docx\` becomes \`report.KEEPER\`). This is a filename-extension change only. It does not convert or encrypt file contents.
4. To support double-click, the app asks the user before registering the custom \`.KEEPER\` association for the current Windows account.
5. When Windows launches KEEPER with \`--open-file <path>\`, the app creates only the small \`AccessPromptWindow\`; it does not create the main dashboard.
6. A correct password opens the original file path through the saved default application. An incorrect password does not launch the file.
7. Records created by older versions with the original extension preserved remain supported through the in-app **Open selected file** command.
8. Removing protection deletes the local password record, restores the original filename and extension, and removes its hidden hard link.

## File and system changes

- File data is never rewritten, encrypted, or converted by the password workflow.
- In `.KEEPER` mode, the original file is renamed by replacing its extension with `.KEEPER`; a hidden hard link is created under `%LOCALAPPDATA%\\Keeper\\Aliases` so the saved original application can open/save the same underlying data. Existing legacy aliases have been renamed to `Desktop\\Keeper Data\\Aliases` and their saved paths are migrated at startup.
- The .KEEPER workflow requires the protected file and LocalAppData folder to be on the same drive for newly created aliases. Existing protected files continue to use their migrated `Desktop\\Keeper Data\\Aliases` paths.
- No registry write occurs until the user accepts the one-time \`.KEEPER\` association confirmation. No association for common document formats is modified.
- If the user declines the confirmation, protection is canceled before the original file is renamed and before a password record is saved.

## Scope and known bypasses

- The prompt appears for \`.KEEPER\` double-clicks routed by the registered association and for in-app **Open selected file**. Legacy \`.keeperprotected\` files from earlier versions remain supported and their previous association is not modified automatically.
- Opening the original-extension hard link from inside Word/Excel/PDF software, another process, or a direct file API does not trigger a password prompt.
- Moving or renaming the protected file breaks the path-based record.
- The local metadata file is not protected against the current Windows user deleting or changing it.
- File contents are not encrypted. This build is a convenience prompt, not an access-control boundary for sensitive data.

## Future requirement: system-wide enforcement

True enforcement for direct application and file API opens requires a Windows file-system minifilter driver and companion user-mode service. Those components are not implemented in this repository. A dedicated Explorer shell extension could improve Explorer integration but would not provide system-wide enforcement.
