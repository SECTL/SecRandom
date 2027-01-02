# SecRandom.Shared/ AGENTS.md

<!--
Shared-contract supplement to ../AGENTS.md. Update this file when persisted model shapes,
contract interfaces, or path helper semantics change. AI agents touching those areas must
update this file in the same task.
-->

## OVERVIEW

Cross-project contract layer for shared config bases, profile/list/history models, attached-settings interfaces, and
utility extensions.

## STRUCTURE

```
SecRandom.Shared/
├── Abstraction/       # ConfigBase + ProfileConfigBase path/name contracts
├── ComponentModels/   # ObservableDictionary helper type
├── Extensions/        # Dependency-light helpers for shared interfaces
├── Interfaces/        # Attached settings contracts
├── Models/ControlNode/ # control-v1 frame/capability contracts (UI-free)
├── Models/Plugins/    # Signed plugin index contracts, including SupportedPlatforms and MinimumHostVersion. The app owns platform checks.
├── Models/Profile/    # Student/prize list/history data models
├── Models/            # AttachableSettingsObject base model
├── Updates/           # UI-free signed release manifest and package-marker DTOs
├── Utils.cs           # Shared file path helper used by config/data paths
└── SecRandom.Shared.csproj  # net8.0, nullable, CommunityToolkit.Mvvm
```

## WHERE TO LOOK
| Task | Location | Notes |
|------|----------|-------|
| Run/build/test | `SecRandom.sln`, `.github/workflows/Build.yml` | Use solution commands; no Makefile/CMake. |
| Desktop startup | `SecRandom.Desktop/Program.cs` | Process entry → Avalonia lifetime. |
| Platform capability contracts | `SecRandom.Platforms.Abstractions/`, `SecRandom.Platforms/` | App-internal platform root, window feature requests/results, startup context, and DI bridge. |
| Native window features | `SecRandom.Platforms.Windows/`, `SecRandom.Platforms.Linux/`, `SecRandom.Platforms.MacOs/` | Each platform owns native feature handling; views must not add platform API calls. |
| Mobile startup | `SecRandom/App.axaml.cs`, `SecRandom/Mobile/`, `SecRandom/Views/Mobile/`, `SecRandom.Android/`, `SecRandom.iOS/` | The shared `App` owns the one Host and branches by Avalonia lifetime; `SecRandom` owns the mobile root, routes, services, and platform-neutral seams while heads own entry points. |
| Mobile UI tests | `SecRandom.Mobile.Tests/` | Avalonia Headless smoke tests load mobile styles and lay out native shell controls at phone dimensions. |
| Mobile point-call orchestration | `SecRandom/Services/Mobile/MobileRollCallService.cs` | Mobile-only list/scope/count orchestration over existing Core filtering, sampling, and transactional commit services. |
| App composition / DI | `SecRandom/App.axaml.cs` | `BuildHost()` is the registration source of truth. |
| Main navigation | `SecRandom/Views/MainView.axaml.cs` | Default page `main.rollCall`; keyed DI page factory. Built-in draw pages are `main.rollCall` and `main.lottery`; quick draw opens from the floating window instead of the main sidebar. |
| Settings navigation | `SecRandom/Views/SettingsView.axaml.cs` | Default page `settings.overview`; has back stack + restart dialog. General group now includes `settings.general.basic`, `settings.general.privacy`, and `settings.general.backup`. |
| Page registration helpers | `SecRandom.Core/Extensions/Registry/` | `AddMainPage`, `AddSettingsPage`, group, and separator helpers. |
| ClassIsland notifications | `SecRandom/Services/Integration/`, `../SecRandom-CI/SecRandom4Ci/` | The paired SDK receiver handles committed results and optional animation on ClassIsland. Direct ClassIsland IPC remains for the timetable. |
| Crash recovery | `SecRandom/Services/CrashRecovery/`, `SecRandom/Views/CrashRecoveryWindow.axaml.cs` | Fatal/dispatcher crash report prompt, guarded auto-restart, and shared desktop relaunch logic. |
| Page registry state | `SecRandom.Core/Services/PagesRegistryService.cs` | Main/settings/group collections. |
| Cross-platform view engine | `SecRandom.Core/Views/` | Logical view/session contracts; desktop and mobile shells provide DI-registered physical hosts. |
| Fair draw logic | `SecRandom.Core/Services/Draw/` | Partial `DrawEngine`, weighted draw, filters, crypto RNG, plus `DrawCommitCoordinator` (`IDrawCommitService`) transactional commits and shared `DrawRepeatPolicy`/`DrawCandidateFilter`. |
| Config persistence | `SecRandom.Core/Services/Config/` | `FileConfigService` and handlers are host-internal Core runtime services; desktop uses the resolved data root. v3 backup/archive transfer lives in `SecRandom.Core/Services/Archive/` (`DataArchiveService`). |
| Audit tooling | `scripts/FairnessAudit/` | Standalone fairness/performance validation script and HTML report generator. |
| Release update signing | `scripts/ReleaseManifest/`, `.github/workflows/build_publish.yml`, `.github/workflows/build_ios.yml` | Ed25519 key-generation helper and CI manifest signer; private key is Actions-secret-only. Release intermediates and final artifacts are grouped under `artifacts/release/`. iOS is built out of band and its IPA is attached to the release afterwards together with a re-signed manifest. |
| Reusable controls/styles | `SecRandom.Core/Controls/`, `SecRandom.Core/Styles/`, `SecRandom.Core/StylesBase.axaml` | App style entrypoint includes Core bundle. |
| Localization rules | `SecRandom/Langs/`, `SecRandom.Core/Langs/`, `docs/localization.md` | Per-page resource folders; `.csproj` registers base resx/designer only. Privacy page resources live under `SecRandom/Langs/SettingsPages/General/Privacy/`. |
| Shared contracts | `SecRandom.Shared/` | Keep UI/runtime dependencies out. Profile list items use hidden stable `RecordId` keys; visible `Id`/student number/prize number is optional metadata. |
| Project rules | `docs/project_rules.md` | Strongest local convention source. |

## CODE MAP
Keep this map short and stable. When code moves, AI agents should re-read the moved files and update this map in the same task.

| Symbol | Type | Location | Role |
|--------|------|----------|------|
| `Program.Main` | entry | `SecRandom.Desktop/Program.cs` | Starts Avalonia desktop lifetime. |
| `UiAccessStartup` | startup helper | `SecRandom.Desktop/UiAccessStartup.cs` | When UIAccess topmost is configured on Windows, elevates a bootstrap process and starts a replacement process with a UIAccess token before Avalonia initializes. |
| `Program.BuildAvaloniaApp` | entry helper | `SecRandom.Desktop/Program.cs` | Platform detect, MiSans default font, trace logging. |
| `App` | Avalonia app | `SecRandom/App.axaml.cs`, `App.Consts.cs` | Culture, XAML load, Host/DI, windows, restart/stop, theme/font refresh. |
| `IAppHost` | static service access | `SecRandom.Core/Abstraction/IAppHost.cs` | Holds Host and exposes `GetService<T>()` / `TryGetService<T>()`. |
| `MainView` | shell view | `SecRandom/Views/MainView.axaml.cs` | Main NavigationView, drawer, default page, settings window bridge. |
| `SettingsView` | shell view | `SecRandom/Views/SettingsView.axaml.cs` | Settings NavigationView, history/back, restart prompt. |
| `PagesRegistryService` | registry | `SecRandom.Core/Services/PagesRegistryService.cs` | Static collections backing generated navigation menus. |
| `DrawEngine` | domain service | `SecRandom.Core/Services/Draw/DrawEngine*.cs` | Student/prize drawing, fairness weights, repeat/avg-gap filtering. |
| `WeightedDrawEngine<T>` | algorithm | `SecRandom.Core/Services/Draw/WeightedDrawEngine.cs` | Validates weights and samples without replacement. |
| `MainConfigHandler` | config handler | `SecRandom.Core/Services/Config/MainConfigHandler.cs` | Main config wrapper over `ConfigHandlerBase<MainConfigModel>`; persists the canonical `General` subtree and still loads legacy root `basic`/`backup` JSON. |
| `ProfileService` | runtime service | `SecRandom.Core/Services/Profiles/ProfileService.cs` | Current profile runtime state, active student-list/history switching, and persistence for desktop and mobile hosts. |
| `IProfileService` | service contract | `SecRandom.Core/Abstraction/Services/IProfileService.cs` | Current lists/history + student profile switch + profile save boundary. |
| `SettingsSearchService` | app service | `SecRandom/Services/Settings/SettingsSearchService.cs` | Indexes current settings controls via reflected localization resources; searchable visual targets use stable `x:Name` IDs and nested targets may be found through the visual tree. |
| `CrashRecoveryRuntime` | app service helper | `SecRandom/Services/CrashRecovery/CrashRecoveryRuntime.cs` | Reads crash recovery mode, writes bounded crash reports, and builds restart process plans. |
| `ISecurityService` | app service contract | `SecRandom/Services/Security/` | Owns credential verification, lockout policy, selected-factor authorization, and protected-operation gating. |
| `ProtocolCommandRouter` | app service | `SecRandom/Services/Ipc/ProtocolCommandRouter.cs` | Normalizes URL/IPC routes, routes protected commands, and returns structured IPC results. |
| `DeviceUuidStore` | app service | `SecRandom/Services/Config/DeviceUuidStore.cs` | Persists the pseudo-anonymous device UUID separately in `data/database/config/device-uuid.json` and migrates legacy settings values. |
| `AttachedSettingsRegistryService` | registry | `SecRandom.Core/Services/AttachedSettingsRegistryService.cs` | Static collections for attached-settings controls. |
| `ViewModelBase` | base VM | `SecRandom/ViewModels/ViewModelBase.cs` | Base VM exposing `MainConfig`; inherits `ObservableRecipient`. |
| `GlobalConstants` | constants | `SecRandom.Core/GlobalConstants.cs` | Version, platform, and development-mode constants. |
| `DrawCommitCoordinator` | domain service | `SecRandom.Core/Services/Draw/DrawCommitCoordinator.cs` | `IDrawCommitService` implementation: single `DrawRoundId`, temp→history commit order, snapshot compensation, serialized gate. |
| `DrawRepeatPolicy` / `DrawCandidateFilter` | draw rules | `SecRandom.Core/Services/Draw/` | Shared repeat-threshold and candidate-filter rules; replaces formerly duplicated copies. |
| `DataArchiveService` | domain service | `SecRandom.Core/Services/Archive/DataArchiveService.cs` | Platform-neutral v3 backup/archive engine: validation, staging commit/rollback, snapshots. |
| `IArchivePostImportHooks` | seam | `SecRandom.Core/Services/Archive/IArchivePostImportHooks.cs` | Platform follow-up after archive import; Core registers Null hooks, desktop overrides them. |
| `ProfileCatalogManager` | domain service | `SecRandom.Core/Services/Profiles/ProfileCatalogManager.cs` | List/profile CRUD and student/prize history clearing behind `IProfileCatalogManager`. |
| `RosterImportParser` | parser | `SecRandom.Core/Services/Profiles/RosterImportParser.cs` | Shared roster spreadsheet parsing and column mapping for desktop/mobile imports. |
| `MobileRollCallService` | mobile service | `SecRandom/Services/Mobile/MobileRollCallService.cs` | Mobile list/scope/count snapshots, multi-member draws, remaining list, and scoped temporary reset without changing the Core session contract. |
| `MobileMediaLibraryService` / `MobileDrawMediaService` | mobile services | `SecRandom/Services/Mobile/` | Mobile-private media import/reference cleanup and draw-time per-record image/music/voice orchestration through head-injected native playback. |

## CONVENTIONS

- Keep this project UI-free and Avalonia-free; it targets `net8.0` while app/Core target `net10.0`.
- Shared models are data contracts used across projects; avoid Host, logging, windows, or app service dependencies.
- Profile models may be observable/serializable contract types; keep property defaults safe for missing JSON.
- `Student` and `Prize` include hidden persisted `RecordId` values used as stable history/fairness identities. Keep visible `Id` optional; it is display/import metadata, not a required identity. Their `IsCandidate` checks require the item to be enabled and to have a nonblank `Id` or `Name`.
- `ProfileRecordIdentity` is the boundary helper for filling missing/duplicate `RecordId` values and resolving legacy `Id`/`Name` history keys without ambiguous fallback.
- `Student` and `Prize` include persisted optional metadata fields such as `Tags`; keep new fields backward-compatible with empty defaults.
- `ProfileListOrderingExtensions` is the shared presentation ordering for students and prizes: numeric IDs sort first, followed by other IDs, then records without IDs by `CurrentCulture` name order. Use it in list-management and remaining-list UI so every language and draw surface stays consistent.
- `ControlCapabilities.LockScreenSystem` is a handshake flag for `lockScreen`. Keep it out of the executable command list. Actual session support is determined by the desktop dispatcher.
- `Models/ControlNode/V4/ControlV4Protocol.cs` carries the v4 handshake. `applied_class_id` reports the current class ID or an empty string. A missing `class_id` in the reply preserves the local class, while explicit null releases it.
- `Models/ControlNode/` holds the `control-v1` node-channel contracts: one tolerant `ControlFrame` record (all fields nullable, unknown fields ignored, `desired_state_revision` as `long` because the service generates ~1.7×10¹² values), capability/frame-type/error-code/reject-reason string constants, and `ControlProtocolJson` for (de)serialization. `ControlFrame.CurrentClass` is **parse-only**: it stays so a frame from another implementation still deserializes, but the client must never populate it (班级/名单名不进控制平面). Keep them dependency-free and serialization-only: the transport, session, and draw-gate behavior live in `SecRandom.Core/Services/ControlNode/` and the app layer.
- IPC DTOs under `Models/Ipc/` are serialization-only contracts. Keep them free of UI/runtime services and do not emit internal `RecordId` values in external projections.
- Update DTOs under `Updates/` remain serialization-only. Manifest signature verification, network access, package extraction, and installer process execution belong in the app layer.
- Mobile Android releases use the same signed manifest with `android-apk` artifacts. The manifest contract remains distribution-neutral; downloading, package installation, and iOS distribution handling stay in the corresponding app layer.
- Draw proofs serialize their product algorithm release as `algorithmEngineVersion`; retain the nullable legacy `kernelVersion` reader only for historical proof files. User-visible labels must call it an algorithm engine version, not a kernel version.
- New proof files are locally `OfflineReproducible`; `DrawProofWitness` receipt fields are nullable so the same contract can carry a later server replay attestation without writing empty historical challenge fields. The receipt is excluded from the canonical proof hash, while challenge/key fields remain historical compatibility data.
- Proof format `secrandom-draw-proof/v2` adds the top-level `context` (`DrawProofContext`), a de-identified block of enumerations and counts that **is** covered by the attested hash: `WitnessClient.ComputeAttestedProofHash` appends it after `witness.keyId`, and the verifier mirrors that order byte for byte. `DrawProof.Format` defaults to v2 for new files; v1 files keep verifying forever and must hash without any context — never change the v1 field order, and never let a v1 document carry a `context`. No free text, name, path, device identifier, or user input may enter the block: every string is a closed vocabulary member, so an added field needs the vocabulary entry on both sides first (see `docs/proof-file-extension.md`). Three privacy rules ride with v2 and must not regress: the proof file name carries only the timestamp and the proof id (`DrawProofExportService.CreateFileName` no longer takes the export context, and nothing parses proof file names), `auditPayload.lastDrawnUtc` is day precision only, and `roster.digestFormat` is `v4` (per-proof published salt) while `v3` stays reproducible. `digestSalt` is appended to the attested hash only when present, so every proof issued before it keeps hashing to its signed digest.
- `HistoryItem.DrawRoundId` is an additive persisted field. New multi-record draws share one value so IPC history can group a logical draw; empty legacy values require conservative fallback grouping.
- `HistoryItem.CourseName` is an additive persisted course-history field. Empty values represent legacy/global history; new linkage writes use it only for a resolved subject or the stable `__break__` marker while record identity remains `RecordId`.
- `HistoryItem.HistoryGroup` is the additive persisted record-group marker (issue #294) and is orthogonal to `CourseName`: draw scoping intersects the two axes, so both are read together. Empty means the implicit default group, i.e. the legacy global behaviour, so an old history file loads unchanged. `StudentHistory.HistoryGroups` / `PrizeHistory.HistoryGroups` (`ObservableDictionary<string, HistoryGroupInfo>`) carry the registered groups of that profile; `HistoryGroupInfo` stores only `CreatedAt`/`LastUsedAt` because the group name *is* its identity and per-group counts are derived from the records rather than persisted (they would go stale on every import, move, and clear). Both additions live inside the existing history file and inside the existing `history` data root, so no new data root, no archive manifest change and no format version bump is needed; `RecordGroup` on the same type is already taken by the student's own group snapshot and must never be reused for this.
- Attached settings objects use `Guid` keys and `Dictionary<Guid, object?>`; coordinate changes with Core draw/settings
  consumers.
- Prefer small extension methods and plain contracts here; richer behavior belongs in `SecRandom.Core`.
- `ConfigBase` / `ProfileConfigBase` define paths and identity for persisted files; handlers and desktop storage live
  outside Shared.
- `DataRoot/DrawStorage.cs` defines the shared `draw.srl` name and keys for history, progress and list rows. Prefix the original name with `0_` for members or `1_` for inventory only at the storage boundary.
- Profile list/history paths validate `Name` through `ProfileConfigBase` before resolving a file path: only a portable single file name is accepted, with Windows reserved-name/invalid-character rules applied on every platform. Empty names remain valid model construction defaults, not valid persistence paths; never sanitize or rewrite a supplied name.
- `Utils.GetFilePath(...)` is the expected route for persistent data files. The desktop root is resolved by `DataRoot/DesktopDataRootResolver` with a fixed precedence (`--data-root` > `SECRANDOM_DATA_ROOT` > anchor `data-root.json` > legacy-location adoption > mode default): portable packages get `<package root>/data`, installed packages get a per-user standard root, and a user's chosen root is a `Custom` anchor mode. `Utils.ConfigureMobileDataRoot()` is a startup-only Android/iOS operation with a fixed `LocalApplicationData/SecRandom/data` target; shared `SecRandom.App` calls it exactly once in its mobile branch before any path is read. No Shared model, Core service, plugin, or desktop flow may change the root. Writing `data/database/config` also applies filesystem hiding: Windows uses `Hidden|System`, while Unix-like hosts maintain the parent `.hidden` entry because the stable `config` name cannot be changed.
- `DataRoot/DataStorageLayout.cs` is the single map between logical v3 names and disk paths. Both startup paths prepare the root before service construction. The move array is append-only because interrupted upgrades recover by journal index. `database/layout-v1` commits an upgrade. Use `Utils.GetPath` for reads that should not create folders. Retain support for legacy and current paths when rewriting references in a relocated data root.
- Normalize `AppContext.BaseDirectory` with `DataRootPaths.Normalize` before taking its parent in portable layout checks and package-root discovery. Otherwise a trailing separator makes the payload itself appear to be its parent, hiding the sibling launcher and `data` directory.
- A portable `package` anchor follows its package when the folder moves: use its new `data` directory when it contains data or the old location is absent, and repair anchored payload-local data into the package root. Preserve explicit `custom` anchors and avoid silently abandoning an existing old data root when the new package has no data.
- `Utils.PrepareDesktopDataRoot` separates pending portable choices, a failed `WriteProbeFailed` probe and layout/repair errors. Honor an established anchor first. Ignore the layout marker and the old startup log alone. Compare unanchored in-package copies by mapped relative path and full file contents. Only verified duplicates or a single source can be adopted automatically. Verify and upgrade staging before publication, persist the anchor, then retire migrated payload roots as `data.migrated-*`. Keep displaced package data in `data.previous-*`. Never retire unselected distinct sources. Revalidate pending choices under the repair lock. Explicit overrides and nonportable development defaults skip anchor writes.
- Paths persisted inside data files must stay root-relative: use `DataPathReference.ToStored(path, Utils.DataRoot)` when writing an attached draw image (`ImagePath`) or an attestation-queue `Path`, and `DataPathReference.Resolve` when reading. Rooted values are also accepted on read so a file written by an older build keeps working, and the migration rewrites them.
- `Utils.LauncherFileName` / `Utils.TryGetPortableLauncherPath(out ...)` resolve the stable `SecRandomLauncher` at the portable package root; the resolution only succeeds for the documented layout (an `app-*` directory whose marker says `portable-zip` plus an existing launcher beside it). Anything meant to outlive the running build — autostart entries, `secrandom://` registration — must use it instead of a path inside the activated payload, which an update replaces; in-app restart and crash recovery must not, because they relaunch the build that is already running.
- If adding a shared model that will be persisted, consider backward-compatible defaults and nullable behavior first.
- Comments should document serialization/backward-compatibility constraints, not obvious property names.

## ANTI-PATTERNS

- Do not reference `SecRandom` or `SecRandom.Core` from Shared.
- Do not add Avalonia/FluentAvalonia dependencies here.
- Do not hide persistence side effects inside Shared models; persistence belongs in Core/app config services.
- Do not change shared contract shapes casually; Core draw/profile/config code may deserialize persisted data into them.
- Do not make visible student/prize `Id` mandatory again; lists must support records with empty IDs.
- Do not add platform-specific path logic outside `Utils` / config abstractions.
