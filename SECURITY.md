# KEEPER security status

## Current release

The current build is a user-interface foundation only. It does **not** apply password protection to files and does not intercept Windows file-open or file-read requests.

Do not rely on this build to restrict access to private or sensitive files. A password box displayed by a desktop application is not sufficient protection: another application or process may access the original file path without opening KEEPER.

## Requirements before file protection can be claimed

A future release must include and validate a Windows file-system enforcement component and its companion user-mode service. The implementation must be tested against:

- Opening files from File Explorer and from inside applications.
- Direct path access, file previews, background indexing, and memory-mapped access.
- Concurrent access from multiple applications and Windows sessions.
- Incorrect passwords, expired access grants, service failure, and system restart.
- Driver installation, update, removal, and Windows security requirements.

A file must not be presented as protected until enforcement has been confirmed for that exact file.

## Reporting

Do not publish private documents, passwords, or personal data in bug reports. Use harmless sample files and sanitized logs when reporting reproducible defects.
