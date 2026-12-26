# KEEPER security status

## Current build

The **File Encryption** workspace creates authenticated encrypted copies using AES-256-GCM with PBKDF2-HMAC-SHA256 key derivation (600,000 iterations), per-file random salt and nonce prefix, and authenticated 4 MiB records. New passwords must contain 12–1,024 characters; older encrypted packages can still be decrypted with their original passwords up to 65,536 characters. Encrypted files use the versioned `.keeperenc` format (`KPRF0001`). The filename metadata is encrypted and authenticated; decryption does not publish the restored file until the final authenticated record and end-of-file check pass. Existing outputs are never overwritten.

This content-encryption feature is separate from **Protect File** below. **Protect File** remains a Shell password prompt workflow and does not encrypt file contents.

The current build implements a **Windows Explorer/Shell double-click gate** for files registered through KEEPER.

- New Protect File passwords must contain 12–1,024 characters. Existing records continue to accept their original passwords up to 65,536 characters.
- KEEPER stores a salted PBKDF2-HMAC-SHA256 password verifier in the current user's local application data.
- The original file contents are not encrypted or rewritten.
- Windows file associations are per extension. If KEEPER is selected as the default opener for an extension, all files with that extension are routed through KEEPER when opened from Explorer.
- After successful password verification, KEEPER starts the previously saved desktop application with the original file path.

## Limitations

This is not operating-system-wide file access enforcement. Another application can open the same path directly through its own Open dialog or file APIs without going through the Windows Shell association. Moving or renaming the file also breaks its path-based record. The local policy file can be deleted or modified by the same Windows user.

**Do not rely on this build to protect confidential, sensitive, or otherwise important data from another process or user with access to the computer.** A password prompt in a Shell association is not a substitute for file-system enforcement.

## Requirements for full protection

A future release needs a properly designed and tested Windows file-system minifilter driver plus a companion user-mode service. The minifilter must enforce access at the file-system I/O boundary, and the service must manage password verification and access grants. Driver signing, installation, recovery, update, and removal must be handled before the feature can be described as system-wide protection.

The kernel driver must not display UI. It should communicate with the user-mode service through documented Filter Manager communication mechanisms.

## Reporting

Do not publish private documents, passwords, or personal data in bug reports. Use harmless sample files and sanitized logs when reporting reproducible defects.
