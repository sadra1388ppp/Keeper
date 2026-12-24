# Copy-Based Protection Stream Prototype

**Status:** Implemented as a library and covered by automated tests. Not exposed as the Windows file-system protection feature.

## What it does

`ProtectionFileTransactions` provides two operations:

- `CreateEncryptedCopyAsync(sourcePath, destinationPath, password)`: writes a new authenticated encrypted stream at the destination.
- `RestoreDecryptedCopyAsync(protectedPath, destinationPath, password)`: restores a new plaintext file after the entire encrypted stream has passed authentication.

The source is never deleted, renamed, or overwritten. The destination must not already exist. The helper creates a uniquely named temporary file in the destination directory, writes and flushes the data, then moves that temporary file to the final destination. This keeps the final output name absent when encryption/decryption fails, the password is wrong, the ciphertext is modified, or cancellation occurs before commit.

## Important boundaries

This is intentionally a **copy workflow**, not a file lock:

- Creating an encrypted copy does not make the original inaccessible.
- It does not preserve the original file as an encrypted object at the same path.
- It does not intercept Windows Explorer, direct-path reads, or application opens.
- It does not protect folders or descendants.
- It does not provide power-loss recovery through a durable operation journal.
- It is not integrated into the Desktop UI.

The prototype is useful for validating the authenticated stream format and safe output handling. Do not treat it as the promised password prompt / transparent file protection feature, and do not test it on valuable source files until the complete protection engine is available.
