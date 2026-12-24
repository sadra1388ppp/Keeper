# KEEPER file password architecture

## Current implementation: Explorer/Shell gate

The current product behavior is deliberately limited to the Windows Shell open route.

1. The user selects an existing file in the **Protect File** page and enters a password.
2. KEEPER derives a verifier using PBKDF2-HMAC-SHA256 with a random salt. It stores the verifier, the canonical file path, the extension, and the original default application executable path in a local policy file.
3. KEEPER does not read or modify the original file contents. No package, alternate extension, temporary decrypted copy, or manual restore step is created.
4. KEEPER adds itself to the Windows **Open with** list for the extension. Windows still requires the user to choose KEEPER as the default app if they want double-clicks routed through it.
5. The registered command starts KEEPER with `--open-file <path>`. The app creates only the small `AccessPromptWindow`; it does not create the main dashboard.
6. If the file has a policy record, a correct password starts the saved default application with the original path. Incorrect passwords keep the application from launching that file.
7. If KEEPER is the default opener for an unprotected file of that extension, it forwards the file directly to the saved original application.
8. Removing a password deletes the local password record but leaves the file and the saved extension-to-application mapping intact.

## Scope and known bypasses

- Windows file associations are per extension, not per file. Choosing KEEPER for `.docx` routes all `.docx` Shell opens through KEEPER.
- An application can open the same path through its own Open dialog or file APIs without using the Shell association. This does not trigger the password prompt.
- Moving or renaming the file breaks the path-based record.
- The local metadata file is not protected against the current Windows user deleting or changing it.
- The file contents are not encrypted. This build is a convenience gate for Explorer double-clicks, not an access-control boundary for sensitive data.

## Future requirement: system-wide enforcement without changing file contents

To protect a file from direct opens by arbitrary applications while retaining its original path and format, KEEPER needs a Windows file-system minifilter driver and companion user-mode service.

The intended architecture is:

1. **Desktop application** — select files, set or change passwords, review protected-file status, and respond to access requests.
2. **User-mode service** — maintain protected-file policy, verify salted password verifiers, display the small password prompt when the filter requests authorization, and manage narrowly scoped access grants.
3. **Windows file-system minifilter** — register for the relevant file I/O operations and deny unauthorized access before requests reach the file system.
4. **Filter/service communication** — use documented Filter Manager communication ports. The kernel component must not display UI or synchronously wait on arbitrary user-interface work without a carefully designed request lifecycle.
5. **Access-grant policy** — scope grants to the intended file and process/session, account for child processes and memory-mapped access, and expire grants predictably.

The minifilter model is the Windows-supported model for new file-system filter drivers. It supports pre-operation and post-operation callbacks, while Filter Manager communication ports provide a documented user-mode/kernel-mode messaging path. See the Microsoft documentation linked below.

## Required validation before claiming full protection

- Direct path opens, Explorer opens, application file dialogs, previews, indexing, memory-mapped files, and concurrent access.
- Incorrect password, service crash, driver unload, sleep/resume, sign-out, and restart.
- Administrator and recovery behavior, backups, file ownership, and alternate data paths.
- Correct driver signing, supported Windows versions, install/update/uninstall, and a recovery route.
- File content, path, extension, and format remain intact after protection is enabled and removed.

The minifilter, service, and system-wide enforcement tests are **not implemented in this repository yet**.
