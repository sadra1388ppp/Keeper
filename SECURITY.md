# Keeper v1 security notes

## Cryptography

Keeper v1 uses PBKDF2-HMAC-SHA256 with a fixed 600,000-iteration work factor and a random 16-byte salt to derive a 256-bit key. File data and the original file name are encrypted and authenticated with AES-256-GCM.

The file is processed in 1 MiB chunks. Each chunk has a distinct 96-bit nonce composed of an 8-byte random per-package prefix and a 32-bit sequence number. The package header and record position/length are authenticated as associated data. A separately authenticated footer records the total plaintext length and number of chunks so truncation and trailing data are rejected.

Folder packages are temporary ZIP archives encrypted as a single Keeper package. During restoration, the .NET ZIP extraction API rejects entries that escape the chosen destination directory. Symbolic links and other reparse points are not followed during folder encryption.

## Operational limitations

- Passwords are not stored or recoverable. A lost password means the package cannot be decrypted.
- Keeper does not claim independent security certification or an external cryptographic audit.
- Files opened by external applications are temporarily decrypted to the current user's local application data directory. Windows, Office, other applications, backup software, indexing services, and endpoint security tools may create additional copies outside Keeper's control.
- The application makes best-effort cleanup of its own temporary working files at session completion, application exit, and next startup.
- Do not use the v1 editing workflow for highly sensitive files until it has been reviewed and tested in the intended environment.

## Reporting

Do not publish sensitive package contents or passwords in bug reports. Report reproducible defects with sanitized sample files.
