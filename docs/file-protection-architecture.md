# KEEPER File Protection — Architecture

## Current status

The existing KEEPER application encrypts files and folders into `.keeper` packages. That workflow is separate from Windows-level file protection.

This change adds the first UI and architecture boundary only. **It does not yet protect, lock, or encrypt files in place.** The new File Protection page must keep saying so until the Windows service and filesystem driver are implemented, installed, and verified.

## Product requirements

- A protected file keeps its original name, path, and extension in Explorer.
- Opening a protected file through Explorer or another application must require authentication.
- The authentication prompt is a small, focused dialog. It must not depend on the main KEEPER window being open.
- Files must be protected on disk, not merely hidden behind a password dialog.
- The existing `.keeper` Encrypt/Decrypt package workflow remains independent and unchanged.
- No password or plaintext file key is stored in the catalog.

## Target components

### 1. KEEPER Desktop (existing WPF app)

Owns configuration and the management UI: list protected items, start a protect/unprotect request, and show engine health. It is not the security enforcement point.

### 2. KEEPER Agent (per-user interactive process)

Runs in the signed-in user's session. It displays the minimal password prompt and communicates with the service over authenticated local IPC. It can start with Windows, but it must not be trusted to enforce access by itself.

The prompt UI added in this milestone is a presentation component only. A future broker must validate credentials before any access grant is issued.

### 3. KEEPER Service (Windows service)

Runs independently of the desktop window. It owns the protection catalog, coordinates authentication, issues short-lived access grants, and communicates with the driver. It must never try to display UI directly from Session 0.

### 4. KEEPER filesystem minifilter (Kernel Mode)

A Windows Filter Manager minifilter is the enforcement point for file opens and I/O. It detects protected file identities and denies or safely pends unauthorized access while the user-mode service/agent completes authentication. The kernel component never collects or validates passwords itself.

A minifilter is a native Windows driver project and requires the Windows Driver Kit, driver testing, and appropriate signing. It must be developed and tested separately from the .NET solution.

### 5. Protection catalog and key storage

The service maintains records keyed by stable file identity (volume identity + file ID), not path alone, so normal renames do not silently orphan a policy. Folder policies need explicit descendant and move/copy rules.

Each file receives a random data-encryption key. File contents are encrypted in authenticated chunks. The password-derived wrapping key protects the data key; password verifiers and wrapped keys are stored, never the password itself. The catalog is stored under a service-owned directory with restrictive ACLs. Key-protection and recovery design must be reviewed before real data is protected.

## Expected access flow

1. Explorer or an application requests access to a file.
2. The minifilter checks the file identity and policy.
3. If there is no valid grant for this open request, the driver prevents unauthorized plaintext access and asks the service to coordinate authentication.
4. The service asks the per-user Agent to show the prompt in the correct interactive session.
5. The Agent submits the entered secret to the service over authenticated local IPC.
6. The service verifies the credential and unwraps the file key.
7. The service grants narrowly scoped access for the pending open. The driver serves authenticated plaintext to the requesting application while keeping encrypted data on disk.
8. When the relevant access handle/session ends, its grant is invalidated according to the policy.

The kernel must not wait indefinitely for UI. Timeouts, cancellation, logoff, service failure, and agent absence must fail closed without corrupting the file.

## Preserving file names and extensions

The target design is transparent in-place protection: the directory entry remains `Report.pdf`, `Photo.jpg`, or the original folder name. The minifilter transforms file data at the I/O boundary. No renamed `.locked` or custom-extension copy is used.

A password dialog alone is not protection: if plaintext remains on disk, another process or boot environment can bypass the dialog. NTFS ACLs alone also do not meet the per-file password requirement for the same Windows account. The implementation therefore requires authenticated encryption at rest.

## Important Windows behavior to account for

A filesystem filter sees I/O, not a literal mouse double-click. Explorer preview handlers, indexing, antivirus, thumbnails, recent-file lists, memory-mapped I/O, backup tools, and other processes may request access without a direct user double-click. The policy must distinguish interactive opens from background requests without creating a bypass. This behavior needs dedicated tests before release.

Folder access is more complex than file access. The first release should define whether a folder grant covers descendants, how long it remains valid, and what happens when Explorer reuses a process or opens multiple windows. Do not silently grant permanent access to every child.

## Initial supported scope

Start with local NTFS volumes on supported Windows 10/11 x64 systems. Network shares, cloud-synced locations, removable media, ReFS, hard links, reparse points, and cross-volume moves remain unsupported until explicitly implemented and tested.

## Delivery milestones

1. **Foundation (this branch):** document the trust boundaries, add the File Protection navigation/page, and add the minimal access-prompt view. The page explicitly reports that the engine is not installed; no files are modified.
2. **Service contract and IPC:** design authenticated service/agent communication, session discovery, cancellation, timeout, and secure secret handling.
3. **Catalog and crypto format:** specify versioned metadata, per-file data keys, authenticated chunk format, atomic updates, recovery journal, and key rotation. Add tests before touching user files.
4. **Minifilter prototype:** build a separate WDK driver in a disposable VM. Begin with observability and deny-only tests; do not enable transparent writes to real user data.
5. **Transparent I/O:** add crash-safe authenticated read/write transformation, memory-mapped I/O behavior, rename/delete handling, and recovery tests.
6. **Folder policy and Explorer integration:** implement subtree policy and optional context-menu commands without replacing normal file associations.
7. **Release hardening:** driver signing, installer/uninstaller, upgrade/rollback, service recovery, performance testing, security review, and documented recovery procedures.

## Non-negotiable safety checks

- Never report an item as protected until the driver and service confirm the policy is active.
- Never store plaintext passwords or plaintext file keys.
- Fail closed on authentication/service failure, but preserve recoverability and never partially rewrite a file without a journaled recovery path.
- Test power loss, forced process termination, low disk space, interrupted writes, rename/move, and driver/service upgrades in a VM.
- Keep package Encrypt/Decrypt tests and behavior independent from this feature.
