# KEEPER File Protection — System Architecture

**Document status:** Architecture baseline / design under validation  
**Current implementation status:** WPF package encryption/decryption, current-user `.keeper` shell association, password prompt on `.keeper` package launch, default-app opening through a temporary decrypted working copy, and standalone authenticated-stream/copy-transaction prototypes. No Windows Service, interactive Agent, minifilter, or transparent file-system enforcement is installed.

> **Important:** This document describes the target design and the engineering decisions that must be validated. It is not evidence that KEEPER currently locks files. The existing <code>.keeper</code> package encryption feature remains separate and unchanged.

---

## Implementation status in the repository

The repository currently contains these pieces:

- The existing KEEPER WPF management UI and the original `.keeper` package encryption/decryption workflow.
- An access-prompt view used when a `.keeper` package is opened from Windows Explorer. The prompt collects the password; the existing package decryptor authenticates it before creating a temporary working copy. The prompt alone is not an access-control boundary.
- `Keeper.Protection.Security/ProtectionFileCipher`, a standalone stream-format prototype. It creates a random per-stream data key, wraps it with a password-derived key using PBKDF2-HMAC-SHA256, encrypts authenticated chunks with AES-GCM, and authenticates a footer that records length and chunk count.
- Unit tests for large-file round-trip, empty-file round-trip, wrong password, modified ciphertext, truncated input, and randomized output.

The stream cipher is deliberately **not connected to the Desktop UI and does not modify user files**. Its caller must decrypt into a temporary destination and commit only after the final footer/tag verifies. It is not yet a crash-safe in-place file transformation and must not be presented as a completed file-protection engine.

Still missing: the Windows Service, per-user Agent lifecycle and IPC, protection catalog and durable operation journal, a working native minifilter, the approved physical storage representation, a signed installer, and VM integration testing. The UI must continue to report that the protection engine is not installed until those components are deployed and verified.

---

## 1. Product contract

The feature is intended to provide password-based access control for individual files and folders from Windows Explorer and other applications.

### Required user experience

- The first practical release uses an encrypted <code>.keeper</code> package (for example, <code>Report.pdf.keeper</code>) so Windows can route a double-click to KEEPER without a kernel driver.
- Opening a <code>.keeper</code> package starts KEEPER, prompts for the password, authenticates/decrypts to a temporary working copy, and opens that copy with the default application associated with the original extension.
- The original source is moved to the Recycle Bin by default after KEEPER fully decrypts the new package and verifies that the restored bytes match the source; the user can uncheck this behavior. This is reversible and is not secure erasure.
- The password prompt is compact and professional: product name, item name, password field, Continue, Cancel. No decorative terminal output or dense status panels.
- Closing the main Desktop window does not stop protection. A per-user Agent and the Windows Service are independent processes.
- The user can create/open file packages from the KEEPER management UI and Windows Explorer. Transparent in-place file-system protection remains a separate future feature.
- The existing Encrypt / Decrypt workflow continues to create and open <code>.keeper</code> packages; it is not repurposed as the transparent protection engine.

### Security contract

- A password dialog by itself is not protection.
- An item is not considered protected until the enforcement driver and service have confirmed the policy is active and the on-disk data is encrypted.
- Unauthorized reads must not reveal plaintext, including to a process that bypasses Explorer and opens the path directly.
- No plaintext password or plaintext data-encryption key is persisted.
- An authorized application receives normal logical file bytes. The bytes stored on disk remain authenticated ciphertext.
- Authentication grants are short-lived and scoped. There is no global “unlock everything” state in the first release.
- Failure, cancellation, timeout, logoff, or service outage must never silently fall back to plaintext access.

---

## 2. System context — complete component map

The system is split into a **control plane** (management, policy, identity, UI) and a **data plane** (actual Windows file I/O). Only the minifilter is in the file-I/O enforcement path.

~~~mermaid
flowchart TB
    subgraph SESSION["Interactive Windows user session"]
        USER["User"]
        EXPLORER["Windows Explorer"]
        APPS["Normal applications<br/>PDF reader · Office · media player"]
        DESKTOP["KEEPER Desktop (WPF)<br/>Manage policies · status · settings"]
        AGENT["KEEPER Agent (per-user process)<br/>Shows the small password prompt"]
        USER --> EXPLORER
        USER --> APPS
        USER --> DESKTOP
        AGENT --> USER
    end

    subgraph USERMODE["Privileged / service user mode"]
        SERVICE["KEEPER Windows Service<br/>Policy broker · authentication · key management"]
        CATALOG[("Protection catalog<br/>SQLite / transactional metadata")]
        KEYPROTECTOR["Key protection provider<br/>OS-protected wrapping key"]
        JOURNAL[("Operation journal<br/>Protect / unprotect recovery")]
        SERVICE <--> CATALOG
        SERVICE <--> KEYPROTECTOR
        SERVICE <--> JOURNAL
    end

    subgraph KERNEL["Windows kernel and file-system stack"]
        FLTMGR["Microsoft Filter Manager"]
        MINIFILTER["KEEPER Minifilter<br/>Open enforcement · data transform"]
        NTFS["NTFS file system"]
        DISK[("Local volume")]
        FLTMGR <--> MINIFILTER
        MINIFILTER <--> NTFS
        NTFS <--> DISK
    end

    EXPLORER -->|"File and directory I/O"| FLTMGR
    APPS -->|"File and directory I/O"| FLTMGR
    DESKTOP <-->|"Authenticated local IPC"| SERVICE
    AGENT <-->|"Session-scoped authenticated IPC"| SERVICE
    MINIFILTER <-->|"Filter Manager communication port"| SERVICE

    classDef user fill:#eaf2ff,stroke:#5485c5,color:#142a45;
    classDef broker fill:#eaf7f1,stroke:#379b70,color:#173b2c;
    classDef kernel fill:#f3edff,stroke:#8a68c6,color:#30204c;
    class USER,EXPLORER,APPS,DESKTOP,AGENT user;
    class SERVICE,CATALOG,KEYPROTECTOR,JOURNAL broker;
    class FLTMGR,MINIFILTER,NTFS,DISK kernel;
~~~

### Component responsibilities

| Component | Responsibility | Must not do |
|---|---|---|
| KEEPER Desktop | User-facing management: choose files/folders, view policy state, request protect/unprotect, show engine health | Enforce file access itself or claim protection when the driver is absent |
| KEEPER Agent | Run in each signed-in user's session; display and collect the password prompt; relay the credential to the service | Store passwords, decide whether a password is valid, or grant access on its own |
| KEEPER Service | Own policy decisions, credential verification, key wrapping/unwrapping, session grants, recovery journal, audit events | Display UI from Session 0 or trust unverified UI messages |
| KEEPER Minifilter | Enforce open policy and transparently transform eligible file I/O | Display UI, prompt for passwords, store passwords, or make policy decisions based on UI appearance |
| Protection catalog | Persist policy metadata and object identities | Store plaintext passwords or plaintext file keys |
| Key protection provider | Protect the service's root wrapping key using an OS-backed mechanism | Pretend that an ACL alone is cryptographic key protection |
| Operation journal | Recover an interrupted protect/unprotect transaction | Be deleted until a committed operation is verified |

---

## 3. Trust boundaries and communication

~~~mermaid
flowchart LR
    subgraph T1["User session — lower trust"]
        UI["Desktop"]
        AG["Agent"]
    end
    subgraph T2["Service boundary"]
        SVC["KEEPER Service<br/>validates caller identity and requests"]
        DB[("Catalog + journal")]
        KMS["Key protection provider"]
    end
    subgraph T3["Kernel boundary"]
        DRV["KEEPER Minifilter"]
    end

    UI <-->|"Named pipe / RPC<br/>user SID + ACL + request validation"| SVC
    AG <-->|"Per-session IPC<br/>user SID + session binding"| SVC
    SVC <--> DB
    SVC <--> KMS
    SVC <-->|"Filter Manager port<br/>restricted to service identity"| DRV
~~~

### IPC rules

1. **Driver ↔ Service:** use Filter Manager communication ports. The port security descriptor must restrict connections to the intended service identity. The driver sends object/request metadata, not passwords.
2. **Agent ↔ Service:** use local authenticated IPC with an ACL bound to the signed-in user's SID and session. Reject remote clients. The service validates the actual pipe client token; it must not trust a PID, username, or session ID supplied only in message data.
3. **Desktop ↔ Service:** use a separately authorized management endpoint. Operations requiring installation or machine-wide configuration must be elevated by the installer/admin flow.
4. Message formats are versioned, length-bounded, validated, and replay-resistant. Each open challenge has a random request ID and a deadline.
5. Passwords and keys are never written to logs, telemetry, crash messages, command-line arguments, or the catalog.
6. If the Agent is unavailable, the Service is disconnected, or the driver communication port fails, protected content remains inaccessible. No plaintext fallback is allowed.

The Windows Service runs independently of the desktop window. The Agent is a per-user process started at user logon. Windows services run in Session 0; they must not attempt to show interactive dialogs directly to a logged-in user.

---

## 4. File-open and authentication sequence

The user experiences a password prompt after opening a protected item. The kernel does not receive a “double-click” event: it receives file-system I/O. A double-click normally causes Explorer to request an open, but previews, indexers, antivirus, and applications can also request opens.

~~~mermaid
sequenceDiagram
    actor User
    participant Explorer as Explorer / App
    participant FM as Filter Manager
    participant Driver as KEEPER Minifilter
    participant Service as KEEPER Service
    participant Agent as KEEPER Agent
    participant Catalog as Policy + Key Store

    User->>Explorer: Double-click protected item
    Explorer->>FM: Create/open request
    FM->>Driver: Pre-create callback
    Driver->>Driver: Check kernel policy cache
    alt Policy cache miss or stale entry
        Driver->>Service: Resolve policy (normalized name + request ID)
        Service->>Catalog: Lookup policy and object mapping
        Catalog-->>Service: Policy result
        Service-->>Driver: Protected policy / not protected
    else Cached policy entry
        Driver->>Driver: Use validated cached policy
    end
    Driver->>Driver: Check an existing scoped grant
    alt Valid grant already matches this open
        Driver->>FM: Continue open
        FM-->>Explorer: Open handle
    else No valid grant
        Driver->>Driver: Queue eligible request with deadline
        Driver->>Service: Open challenge (request ID + object identity)
        Service->>Agent: Prompt request for matching logon session
        Agent->>User: Compact KEEPER password window
        User->>Agent: Enter password
        Agent->>Service: Credential response (authenticated IPC)
        Service->>Catalog: Verify password and unwrap data key
        Catalog-->>Service: Verification result + key material
        alt Credential valid and request still active
            Service->>Driver: Scoped authorization + key material
            Driver->>Driver: Bind grant to open request / handle
            Driver->>FM: Complete pending open
            FM-->>Explorer: Open handle
        else Invalid, canceled, expired, or disconnected
            Service-->>Driver: Deny / cancel
            Driver->>FM: Complete open as denied
            FM-->>Explorer: Access denied
        end
    end
    Explorer->>FM: Read / write logical file data
    FM->>Driver: Read / write callbacks
    Driver->>Driver: Transform authenticated chunks
    Driver-->>FM: Plaintext to authorized handle / ciphertext to disk
~~~

### Rules for the open broker

- A successful password submission is **not** an authorization result. The Service must verify the credential, unwrap the data key, validate the request, and only then return an authorization grant.
- A grant is bound to the protected object, the current Windows logon session, the requesting open/handle, and a short validity window. It is not a permanent per-process bypass.
- Existing authorized handles may continue to use their handle-scoped key context until close/cleanup. A new open after close requires a new authentication challenge.
- No “remember password” option is included in the first release.
- Invalid attempts are rate-limited per policy/session. Rate limiting must not create a permanent lockout that can be used to deny the owner's access.
- Cancel, timeout, logoff, process termination, request cancellation, or service failure completes the request safely and removes pending state.
- The Service and Agent must correlate the prompt with the correct interactive session. A prompt must never appear on another user's desktop.

### Important I/O constraints

A minifilter can pend eligible IRP-based operations, but not every I/O operation can be pended. The documented deferred-work-item path does not support paging I/O and is not appropriate for indiscriminately pending most incoming I/O. The driver therefore needs a **bounded, cancel-safe queue for eligible open requests**, explicit deadlines, cancellation handling, and a separate fast path for already-authorized reads/writes. It must never wait indefinitely for a person to type a password.

The implementation must also account for the fact that the pre-create callback runs before the target file/stream is fully identified. A pre-create name lookup is useful for policy discovery, but the driver must verify the resolved file identity after the create completes and before the handle is allowed to expose plaintext. It cannot attach file/stream contexts at pre-create time.

---

## 5. Transparent data path and unchanged file names

The goal is to preserve the **Windows namespace**: the file continues to appear at the same path with the same visible name and extension. This does not mean the bytes stored on disk remain unchanged.

~~~mermaid
flowchart TB
    APP["Application<br/>expects normal PDF / DOCX / JPG bytes"]
    LOGICAL["Logical file view<br/>original name · original extension · logical EOF"]
    FILTER["KEEPER Minifilter<br/>valid grant + stream context"]
    CRYPTO["Authenticated chunk transform<br/>decrypt on read · encrypt on write"]
    PHYSICAL["Physical protected representation<br/>versioned header + encrypted chunks + tags"]
    DISK[("NTFS volume")]

    APP <-->|"Normal ReadFile / WriteFile semantics"| LOGICAL
    LOGICAL <--> FILTER
    FILTER <--> CRYPTO
    CRYPTO <--> PHYSICAL
    PHYSICAL <--> DISK
~~~

### Required I/O coverage

The driver cannot implement only “open” and then assume the rest is protected. The prototype must explicitly cover:

- Create/open, cleanup, and close.
- Read and write operations, including cached I/O, non-cached I/O, fast I/O, and paging I/O where applicable.
- File size and allocation metadata: logical end-of-file, valid-data length, and queries/updates that affect the visible stream.
- Rename, move, link, delete, truncate, and replacement semantics.
- Directory enumeration and metadata queries for protected folders.
- Memory-mapped files and section synchronization. Memory-mapped changes can use paging I/O rather than ordinary read/write calls.
- File-system interactions from backup software, antivirus, indexing, thumbnail generation, and preview handlers.

A memory-mapped file can bypass the ordinary read/write path, so a filter that does not correctly handle paging I/O can miss reads or writes. This is a release-blocking requirement, not an optional optimization.

### On-disk format — proposed, not frozen

Use a fresh random data-encryption key (DEK) per file. A password-derived key-encryption key (KEK) wraps the DEK. The password itself is never stored.

Proposed authenticated record structure:

| Field | Purpose |
|---|---|
| Magic + format version | Detect KEEPER-protected stream and support upgrades |
| File instance ID | Bind the format to the catalog policy |
| Crypto suite ID | Algorithm agility; no silent algorithm changes |
| KDF ID + parameters + salt | Re-derive the password wrapping key |
| Wrapped DEK + authentication data | Recover the per-file DEK after successful authentication |
| Chunk size + logical file length | Translate logical offsets and end-of-file |
| Chunk records | Unique nonce, ciphertext, authentication tag, and authenticated chunk index |
| Authenticated footer | Detect truncation, missing records, reordering, and inconsistent logical length |

The exact KDF, work parameters, chunk size, nonce construction, and crypto library must be selected by a dedicated security review and test vectors. Reuse of the existing <code>.keeper</code> package format is **not assumed**: a package format and a transparent file-system stream have different I/O and recovery requirements.

### Physical representation decision — unresolved

Keeping a filename and extension unchanged does not, by itself, determine where ciphertext is stored. Three designs must be evaluated before real files are touched:

| Candidate | What it means | Main trade-off |
|---|---|---|
| A. Encrypted logical stream at the original NTFS file | The minifilter virtualizes logical size/offsets and transforms the file's unnamed data stream | Closest to the desired behavior, but the most demanding for cached/paging I/O, metadata, crash recovery, and file-system compatibility |
| B. Original path as a protected stub plus encrypted backing object | The minifilter maps the visible file identity to a separate encrypted object | Can simplify encrypted storage, but creates mapping, rename, backup, hard-link, and recovery complexity |
| C. Encrypted vault/container | Files are stored inside a KEEPER-managed encrypted volume/container | Safer initial product boundary, but does not protect arbitrary files in their original locations |

**No candidate is approved yet.** The first WDK prototype must prove open/read/write/EOF/memory-map behavior and crash recovery on disposable test files. The architecture must not claim “same path, same extension, fully transparent” until one candidate passes that proof.

---

## 6. Protect and unprotect transactions

Protecting a file is a data migration, not merely writing a password record. A crash during conversion must never leave a half-encrypted file that KEEPER cannot recover.

~~~mermaid
stateDiagram-v2
    [*] --> Unprotected
    Unprotected --> Preparing: Protect requested
    Preparing --> Converting: Preconditions passed
    Preparing --> Unprotected: Canceled before data change
    Converting --> Verifying: Encrypted candidate written
    Verifying --> Committing: Tags + length + metadata verified
    Verifying --> RecoveryRequired: Verification failed
    Committing --> ProtectedLocked: Atomic commit confirmed
    Committing --> RecoveryRequired: Commit outcome uncertain
    ProtectedLocked --> Authenticating: New open request
    Authenticating --> ProtectedOpen: Password accepted + grant issued
    Authenticating --> ProtectedLocked: Cancel / wrong password / timeout
    ProtectedOpen --> ProtectedLocked: Last authorized handle closed
    ProtectedLocked --> PreparingUnprotect: Unprotect requested
    PreparingUnprotect --> Restoring: Authorization + preconditions passed
    Restoring --> VerifyingPlaintext: Plaintext candidate written
    VerifyingPlaintext --> Unprotected: Verified commit
    VerifyingPlaintext --> RecoveryRequired: Verification / commit failed
    RecoveryRequired --> ProtectedLocked: Recovery proves ciphertext valid
    RecoveryRequired --> Unprotected: Recovery proves original plaintext valid
~~~

### Protect transaction requirements

1. Validate the target, file system, volume, file type, and all unsupported conditions before changing data.
2. Acquire an exclusive per-object operation lock and prevent concurrent writes/renames while conversion is active.
3. Record a durable journal entry before the first destructive change.
4. Write the encrypted candidate or transformed stream using a versioned format.
5. Flush data and metadata to stable storage; verify every authentication tag and the logical length.
6. Commit the new representation using a crash-safe procedure appropriate to the selected physical design.
7. Update the policy catalog only after the data commit is verified.
8. Remove staging/journal material only after recovery no longer needs it.

Unprotect follows the inverse process: authenticate, prepare a plaintext candidate, verify it, commit it, and only then remove the protected policy/key record.

### Recovery rules

- Every operation has a durable transaction ID and monotonic state.
- On startup, the Service reconciles incomplete journals before accepting new protect/unprotect work.
- “Unknown commit result” is a recovery state, not a reason to delete the old or new copy.
- If free space is insufficient, refuse the operation before destructive changes.
- If the driver/service stops during a protected I/O operation, preserve ciphertext and deny further access until a consistent state is established.
- Recovery must not depend on the KEEPER Desktop window being open.

---

## 7. Folder protection and inheritance

A folder policy protects the directory and its descendants. Directory names and file names remain visible in the namespace unless a separate metadata-encryption feature is designed; the first release protects content and access, not filename secrecy.

~~~mermaid
flowchart TB
    ROOT["Personal folder<br/>Folder policy + password"]
    SUB["Documents folder<br/>inherits parent policy"]
    FILE1["Report.pdf<br/>encrypted content"]
    FILE2["Photo.jpg<br/>encrypted content"]
    NEW["New file created later<br/>inherits policy before data is exposed"]

    ROOT --> SUB
    ROOT --> FILE2
    SUB --> FILE1
    SUB -.-> NEW
~~~

### Folder policy semantics for v1

- Protecting a folder creates a root policy and protects all supported existing descendant files as one coordinated operation.
- New descendants inherit the nearest protected ancestor policy before plaintext can be committed.
- The folder password authorizes access to inherited descendants. A file-specific password override is a later capability, not an implicit behavior.
- Opening the folder requires authorization before directory enumeration exposes its contents.
- Opening a child directly by full path must enforce the same inherited policy. Hiding the folder in Explorer is not sufficient.
- A grant for a folder is scoped to the current user session and the folder view/open scope; it must not silently unlock all children forever.
- Rename within the same supported volume preserves policy. Moving a protected item outside its parent does not silently remove protection.
- Cross-volume moves and copies are treated as new-object operations and must remain protected throughout the transition.
- Hard links, junctions, symbolic links, reparse points, alternate data streams, and unusual namespace aliases are excluded from the first supported release until their policy behavior is explicit and tested.

---

## 8. Catalog and data model

The catalog stores policy metadata. Key material is encrypted/wrapped and protected separately. The model below is conceptual; schema and indexes are finalized after the physical storage design is selected.

~~~mermaid
erDiagram
    PROTECTION_POLICY ||--o{ WRAPPED_FILE_KEY : owns
    PROTECTION_POLICY ||--o{ OPERATION_JOURNAL : changes
    PROTECTION_POLICY ||--o{ AUDIT_EVENT : records
    PROTECTION_POLICY ||--o{ SESSION_GRANT : authorizes
    PROTECTION_POLICY ||--o{ PROTECTED_OBJECT : covers

    PROTECTION_POLICY {
        uuid policy_id PK
        string policy_type
        string state
        uuid parent_policy_id FK
        int policy_version
        datetime created_utc
        datetime updated_utc
    }
    PROTECTED_OBJECT {
        uuid object_id PK
        uuid policy_id FK
        string volume_identity
        string file_id
        string object_type
        string last_known_path
        string format_version
    }
    WRAPPED_FILE_KEY {
        uuid key_id PK
        uuid policy_id FK
        string kdf_id
        blob kdf_parameters
        blob salt
        blob wrapped_dek
        blob auth_tag
        int key_version
    }
    SESSION_GRANT {
        uuid grant_id PK
        uuid policy_id FK
        string logon_session_ref
        string process_ref
        string open_request_id
        datetime issued_utc
        datetime expires_utc
        string scope
    }
    OPERATION_JOURNAL {
        uuid operation_id PK
        uuid policy_id FK
        string operation_type
        string operation_state
        string staging_reference
        datetime updated_utc
    }
    AUDIT_EVENT {
        uuid event_id PK
        uuid policy_id FK
        string event_type
        string result
        datetime occurred_utc
    }
~~~

### Identity rules

- A path is a display and discovery attribute, not the sole identity of a protected file.
- The primary object identity is the volume identity plus the file ID, with explicit handling for hard links and file-ID reuse.
- The driver must resolve and verify the actual object identity around create/open; a path-only pre-create decision is not authoritative.
- Rename and move operations update the last-known path and preserve the object policy where supported.
- The catalog is transactional and stored in a service-owned directory with restrictive ACLs.
- Audit events contain no passwords, plaintext keys, or file contents. Paths may themselves be sensitive and need retention controls.

---

## 9. Threat model and explicit limitations

### Intended protection

The first target is protection against ordinary processes that do not possess the file password, including direct path opens that bypass KEEPER Desktop and Explorer UI tricks. Ciphertext at rest also protects data when the storage is inspected without the needed keys, subject to the chosen key-protection and recovery model.

### Not promised

- Protection against a malicious local administrator, kernel compromise, or an attacker who can replace/disable the driver.
- Protection after an authorized application has received plaintext. That application may copy, export, print, cache, or otherwise retain data.
- Prevention of screenshots, camera capture, clipboard capture, application autosave, or backups made by an authorized process.
- Filename secrecy. The file and folder names remain visible by design.
- Automatic recovery when the only password/key is lost. A recovery-key/escrow model must be explicitly designed and tested.
- Compatibility with every file system, cloud sync client, backup product, antivirus product, or application.

### Known risk areas

| Risk | Required mitigation / test |
|---|---|
| Explorer preview, thumbnails, indexing, antivirus | Define foreground vs background open policy; test actual Windows components. Do not rely on process-name allowlists alone. |
| Memory-mapped I/O | Correct paging-I/O and section synchronization coverage; test mapped reads and writes. |
| Fast I/O and cache manager | Test cached, non-cached, Fast I/O, paging I/O, and cache flush sequences. |
| Rename, hard link, reparse point | Resolve stable identity; explicitly support or reject each operation. |
| Service/Agent unavailable | Fail closed for protected content; never expose disk ciphertext as if it were the original file. |
| Driver unload / volume dismount | Drain pending work, release contexts/keys safely, and refuse unsafe unload states. |
| Power loss / disk full | Durable operation journal, flush ordering, restart reconciliation, and recovery tests. |
| Multiple signed-in users | Bind each challenge and grant to the actual Windows logon session and user token. |
| Wrong password attempts | Rate limit safely; avoid permanent denial-of-service lockouts. |

---

## 10. Windows-specific engineering constraints

- Build the minifilter as a separate native C/C++ Windows Driver Kit project. It is not a WPF class library and is not loaded by <code>dotnet run</code>.
- Register only the I/O callbacks required by the supported feature set; review pre-operation and post-operation behavior per operation.
- Use Filter Manager communication ports for driver/service messaging. Apply a restrictive security descriptor to the port.
- Use minifilter contexts for per-volume, stream, and stream-handle state where appropriate. Context lifetime and teardown must be explicit.
- A pre-create callback cannot query or set file/stream/stream-handle contexts for the not-yet-resolved target. Resolve policy before the open, then verify the object and attach context after successful create.
- Pending I/O is limited to eligible IRP-based operations. Do not use a generic deferred work item as an unbounded “wait for a human” mechanism. Use bounded queues, cancellation, timeouts, and explicit completion.
- Memory-mapped file access requires special attention to paging I/O; ordinary read/write callback coverage alone is insufficient.
- Driver altitude and installation metadata must follow Microsoft's allocation and signing requirements. Never invent an altitude or ship a production driver with test-signing assumptions.
- The installer, not the regular Desktop UI, is responsible for privileged driver/service installation and upgrade/rollback.
- Test the driver only in a disposable Windows VM with snapshots and non-valuable test files until crash recovery and verifier testing pass.

---

## 11. Proposed repository layout

This is the intended separation. The driver project is native and remains independent from the .NET solution build where appropriate.

~~~text
Keeper/
├─ docs/
│  ├─ file-protection-architecture.md
│  ├─ file-protection-threat-model.md          (next design document)
│  └─ decisions/
│     ├─ 0001-enforcement-boundary.md
│     ├─ 0002-encrypted-storage-format.md
│     └─ 0003-session-grant-policy.md
├─ src/
│  ├─ Keeper.Core/                             # Existing .keeper package crypto
│  ├─ Keeper.Desktop/                          # Existing WPF management UI
│  ├─ Keeper.Protection.Contracts/             # Versioned IPC DTOs and protocol
│  ├─ Keeper.Protection.Service/               # Windows Service / policy broker
│  ├─ Keeper.Protection.Agent/                 # Per-user interactive prompt
│  └─ Keeper.Protection.Security/              # Catalog, KDF, key wrapping, journal
├─ driver/
│  └─ Keeper.Minifilter/                       # Native C/C++ + WDK project
├─ installer/
│  └─ Keeper.Installer/                        # Service + driver install/upgrade/rollback
└─ tests/
   ├─ Keeper.Tests/                             # Existing package crypto tests
   ├─ Keeper.Protection.Tests/                 # Service/catalog/crypto tests
   └─ Keeper.Driver.Tests/                     # VM-only integration and I/O tests
~~~

The existing <code>Keeper.Core</code> must not become a dependency of kernel-mode code. Shared protocol DTOs may be used by user-mode projects only. Driver messages must use a versioned native contract with fixed-width fields and strict length validation.

---

## 12. Implementation roadmap and release gates

| Phase | Deliverable | Exit gate |
|---|---|---|
| 0. Architecture | This component map, threat model, storage decision, prompt policy | Unresolved decisions recorded; no UI claim of active protection |
| 1. User-mode contracts | IPC contracts, Agent session model, Service skeleton, status reporting | Unit tests for authentication flow, IPC ACLs, cancellation, timeout, multi-session isolation |
| 2. Catalog and crypto prototype | Versioned metadata, per-file DEK, password wrapping, authenticated chunk tests | Test vectors, tamper/truncation/reorder tests, key rotation and recovery plan |
| 3. Driver observability | WDK minifilter that reports supported I/O metadata only | Loads/unloads cleanly in VM; no user data modified |
| 4. Enforcement prototype | Deny-only policy checks on disposable files | Direct-path opens are denied; cancellation, background I/O, queue limits, and teardown tests pass |
| 5. Storage prototype | One approved physical representation with transparent logical reads/writes | Cached/non-cached/paging/memory-mapped I/O and crash recovery tests pass |
| 6. Protect/unprotect transactions | Journaled conversion and rollback/recovery | Power-loss and disk-full tests pass without data loss |
| 7. Folder inheritance | Directory enumeration, descendants, rename/move semantics | No child path or alias bypasses inherited policy |
| 8. Packaging and hardening | Installer, signing, upgrade/uninstall, telemetry-free audit, security review | Clean install/uninstall, driver verifier, performance, compatibility, and recovery gates pass |

### Minimum test matrix before real-user-file testing

- Small, large, empty, sparse, and fragmented files.
- Files with common extensions and files with no extension.
- Sequential and random reads/writes.
- Cached and non-cached I/O.
- Memory-mapped read/write.
- File-size and allocation changes.
- Multiple opens, multiple processes, multiple user sessions.
- Cancel, wrong password, timeout, Agent exit, Service exit, driver unload request.
- Rename, move, copy, delete, replacement, and folder inheritance.
- Disk full, forced process termination, service restart, and VM power loss at each journal stage.
- Explorer preview, thumbnails, indexing, antivirus, backup, and common file applications.
- Tampered ciphertext, missing chunk, reordered chunk, invalid tag, truncated file, and corrupt catalog.

No real-user-file rollout is allowed until every release gate relevant to the selected storage design is met.

---

## 13. Open architecture decisions

These decisions must be settled by small prototypes and written ADRs, not guesses:

1. **Physical encrypted representation:** original unnamed stream vs encrypted backing object vs vault/container. This is the highest-risk decision because the feature must preserve the visible path and extension while safely virtualizing file I/O.
2. **Prompt intent policy:** how to show prompts for user-initiated opens without prompting for every background access, while still denying all unauthorized plaintext reads.
3. **Key protection/recovery:** service identity, OS-backed root key protection, optional recovery key, and behavior after password loss.
4. **Folder password semantics:** one folder credential inherited by descendants, per-file overrides, and exact grant scope.
5. **Supported Windows / file-system matrix:** exact Windows builds, local NTFS volume rules, and unsupported namespace features.

Until those decisions are validated, the File Protection page must continue to say **“Protection engine is not installed”** (or an equally clear status). Never replace it with a fake “Protected” state.

---

## 14. Microsoft engineering references

- [Filter Manager concepts](https://learn.microsoft.com/en-us/windows-hardware/drivers/ifs/filter-manager-concepts)
- [Registering preoperation and postoperation callback routines](https://learn.microsoft.com/en-us/windows-hardware/drivers/ifs/registering-preoperation-and-postoperation-callback-routines)
- [Pending an I/O operation in a preoperation callback](https://learn.microsoft.com/en-us/windows-hardware/drivers/ifs/pending-an-i-o-operation-in-a-preoperation-callback-routine)
- [FltCreateCommunicationPort](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/fltkernel/nf-fltkernel-fltcreatecommunicationport)
- [FltSendMessage](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/fltkernel/nf-fltkernel-fltsendmessage)
- [Minifilter contexts](https://learn.microsoft.com/en-us/windows-hardware/drivers/ifs/managing-contexts)
- [Memory-mapped files in a file-system filter driver](https://learn.microsoft.com/en-us/windows-hardware/drivers/ifs/memory-mapped-files-in-a-file-system-filter-driver)
- [Loading and unloading a minifilter](https://learn.microsoft.com/en-us/windows-hardware/drivers/ifs/loading-and-unloading)
- [Load order groups and minifilter altitudes](https://learn.microsoft.com/en-us/windows-hardware/drivers/ifs/load-order-groups-and-altitudes-for-minifilter-drivers)
