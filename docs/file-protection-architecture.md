# Native file password protection

## Product requirement

KEEPER is intended to place a password gate in front of an ordinary file without changing the file's visible path, name, extension, or format. A DOCX remains a DOCX, a PDF remains a PDF, and successful access should allow the normal application to open the original path.

The user must not have to create a separate KEEPER package or manually restore a file before opening it.

## Why a desktop prompt is insufficient

A WPF application can ask for a password when the user opens a file through KEEPER. However, that does not protect the original path. Word, Excel, a PDF reader, a preview handler, an indexing service, or another process may try to open the same file directly.

Registering KEEPER as the default application for selected extensions has the same limitation: applications can open paths without going through the Shell association.

For that reason, a password prompt must be backed by operating-system-level access enforcement. The application must never label a file as protected merely because it has displayed a dialog or stored a password setting.

## Intended Windows architecture

1. **Desktop application** — lets the user select original files, set or change an access password, review protected-file status, and respond to access requests.
2. **User-mode service** — owns the protected-file policy database, verifies password attempts using a salted one-way password verifier, manages authenticated access grants, and communicates with the driver. Passwords must not be stored in plain text.
3. **Windows file-system minifilter driver** — checks file open requests for paths registered as protected and denies unauthorized access before the requesting application can read the file.
4. **Driver/service communication** — uses a narrowly scoped, authenticated communication channel. The kernel component must not display UI; password prompts belong in the user-mode application/service.
5. **Access grants** — must be scoped and time-limited. The implementation must account for the target application and the child/background processes it legitimately uses, without granting unrestricted access to every process.

The original file remains at its original path and retains its normal file format. KEEPER does not need a custom file extension or a manual open/restore step.

## Security and reliability requirements

- Handle direct path opens, Shell opens, application file dialogs, previews, memory-mapped files, and concurrent opens.
- Fail closed when the enforcement component is unavailable; never silently bypass a protection rule.
- Protect policy data and password verifiers with appropriate Windows ACLs.
- Define behavior for administrator accounts, system services, backups, recovery, and file ownership. A local administrator may have ways to take ownership or remove a driver, so the product must explain its threat model.
- Avoid deadlocks and user-interface calls from kernel code. The driver should communicate a pending request to a user-mode service using documented filter-manager mechanisms.
- Require a properly signed and installable driver package, plus a clean uninstall and recovery path.
- Verify that every supported file path and access scenario is actually blocked before reporting a file as protected.

## Current status

The package-based workflow, conversion screens, related services, and old tests have been removed from the repository.

The desktop UI is only a foundation. The minifilter driver, user-mode service, password policy storage, and enforcement tests are **not implemented**. This repository must not currently be used as a file security barrier.
