# Local storage and data transfer

## Choosing and upgrading a data directory

Desktop startup selects one root through `DesktopDataRootResolver`. Mobile uses its app-private root. Both call `DataStorageLayout.Prepare` before constructing services. An upgrade moves known directories within the same root and keeps unknown entries. An exclusive lease and a journal of move indices allow rollback in reverse order, including after an interrupted startup. The marker `database/layout-v1` commits the upgrade. Keep a backup before upgrading and avoid pointing an older app at a converted root.

| Physical location | Contents |
| --- | --- |
| `database/` | Configuration, lists, histories, current draw state, proofs and text libraries |
| `resources/` | Images, music, effects, animations, courses and language resources |
| `plugins/` | Installed plugins, private plugin configuration and disabled plugins |
| `backup/` | Automatic and manual backups, recovery snapshots and moved avatars. Existing ZIP files at this level remain discoverable. |
| `runtime/` | Logs, crash reports, generated speech, temporary files, updates and caches including pending plugin packages |

Use logical paths with `Utils.GetPath` for reads, `Utils.GetFilePath` to prepare a file's parent and `Utils.GetDirectoryPath` to create a directory. Call `DataPathReference.Resolve` when reading stored paths. Use the storage page to relocate an entire root, including plugins and private configuration.

## ZIP and JSON formats

The settings export is a v3 JSON envelope containing the non-credential `MainConfigModel` snapshot. The ZIP format uses `manifest.json` with the archive kind, producer version, file paths, lengths and SHA-256 digests. The ZIP keeps v3 logical paths such as `config/overview.json`, `list/roll_call.srl`, `history/`, `TEMP/` and `images/`. Export reads one SQLite snapshot of `database/list/draw.srl` and writes the two v2 stores `list/roll_call.srl` and `list/lottery.srl` when populated. History and progress use their legacy logical paths. Import merges the lists and converts the paths in staging before replacing live data. Settings and ZIP imports require a supported v3 producer. Legacy cloud backups and diagnostic packages cannot be restored.

Local ZIP files have a 2 GiB limit on both compressed and total expanded bytes, 512 MiB per entry, up to 20,000 entries including the manifest, and a maximum expansion ratio of 200. Settings JSON, overview JSON and the manifest each have a 16 MiB limit. Device transfer has a separate payload limit. Live SQLite databases use the SQLite backup API for a consistent snapshot, including committed WAL data.

Full-data exports include regular settings, overview statistics, orchestration, lists, histories, draw progress, proofs, text libraries, supported media, course schedules, language resources and logs. Device identity, account and security credentials, private voice references, generated speech, plugins, backups and crash reports are excluded. Restoring an older v3 ZIP preserves local device identity.

After inspection and confirmation, import stages files under `runtime/temp/.import-staging/`, checks authorization and writes a recovery ZIP under `backup/recovery/` before replacing live data. A snapshot failure stops the import. Logs are restored to a separate timestamped directory. Manual and automatic backups share `DataArchiveService.GetBackupRoots`. Only successful automatic backup creation triggers retention. Both count and size limits keep the newest automatic ZIP and leave manual and recovery files untouched.

## Maintenance

The desktop storage page reports sizes by directory. `StorageMaintenanceService` coordinates checks, compaction and cleanup with the archive engine. Automatic database compaction requires three minutes without recent writes and at least 8 MiB and 25% free pages. SQLite quick checks run before and after compaction. Generated speech is limited to 90 days and 256 MiB. The avatar review protects current and versioned references, rechecks the confirmed set and moves unused files to `backup/recovery/images/`. School-year export covers September through August and leaves the history in place.
