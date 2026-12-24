# Keeper

Keeper is a Windows desktop application for encrypting files into the custom `.keeper` format and opening decrypted copies with installed Windows applications.

## Version 1 scope

- Encrypt any file format independently into a `.keeper` package.
- Encrypt folders as authenticated ZIP archives inside a single `.keeper` package, then restore them as folders.
- Decrypt packages with the correct password.
- Chunked AES-256-GCM encryption with authenticated metadata and a verified end-of-file record.
- PBKDF2-HMAC-SHA256 password-based key derivation.
- Batch encryption and decryption.
- Open a temporary decrypted copy with the default or a selected application.
- Manually finish an editing session and re-encrypt the modified file.
- Local activity history and basic application settings.

## Open encrypted files from Windows Explorer

- On first launch, KEEPER registers the custom `.keeper` extension for the current Windows user. The registration can also be repeated from Settings.
- Encrypting `report.pdf` creates `report.pdf.keeper`. Double-click the `.keeper` package to open KEEPER's password prompt; after successful authentication, KEEPER opens a temporary decrypted copy with the default PDF application.
- Editing takes place in the temporary working copy. Keep KEEPER open; after closing the external app, use **Update original package** to save changes back into the encrypted package, or **Discard changes** to remove the temporary copy.
- The original source file is moved to the Recycle Bin after KEEPER decrypts the new package and verifies that the restored bytes match the original; this option is enabled by default and can be unchecked. This is reversible and is not secure erasure.
- This workflow protects the `.keeper` package. It does not intercept a double-click on the original `.pdf`, `.docx`, or other original extension.

## Security notes

- Losing a package password means the original data cannot be recovered.
- A file opened in another application exists temporarily in plaintext. Keeper removes its own temporary copy when the session is finished or the app exits, but cannot control copies created by Windows, Office AutoRecover, backups, screenshots, or the external application.
- Version 1 is a local desktop utility, not an independently audited security product. Do not treat it as certified or enterprise-audited software.

## Run

On Windows with the **.NET 10 SDK** and **.NET 10 Desktop Runtime**, open PowerShell in the repository root and run:

```powershell
dotnet run
```

The root launcher starts the WPF desktop application. `Keeper.Core` is built and used automatically as a project dependency; it does not run as a separate server.

## Build and test

```powershell
dotnet restore .\Keeper.sln
dotnet build .\Keeper.sln -c Release
dotnet test .\Keeper.sln -c Release
```

The WPF application targets `net10.0-windows`.
