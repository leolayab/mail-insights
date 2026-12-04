# Phase 7: manual backups and a tested restore

Real data now lives in the `mailinsights-data` volume. This phase adds dated, verified backups written to a host folder
outside Docker, a 7-day retention, and a restore that is covered by tests and by a documented drill.

Decisions taken while planning:

- **No scheduler.** Backups run only when you press **Back up now**, plus one automatic backup before a database
  migration (see 4).
- **The button lives on the Runs tab only.**
- **The file name is the date and time the backup was executed.**
- **Backups go to `C:\backups` by default**; the `BACKUP_DIR` environment variable changes the folder.
- **Data Protection keys are not backed up.** After a restore every Gmail account needs a reconnect, and the
  Settings tab turns red while no real mailbox is connected.
- **Retention: everything from the last 7 days.**
- **No health check changes.**

## 1. Back up now (Runs tab)

- A **Back up now** button in the Runs page header, next to the runs history. Not shown on any other page.
- Next to it: "Last backup: 2026-12-04 14:35 (1.2 MB)" or "No backups yet"; if the last attempt failed, its error in red.
- While a backup runs the button shows a spinner and is disabled. When it finishes, a short message gives the file
  name, size and row counts.
- Backups and runs are mutually exclusive: the button is disabled while a run is queued or running (`409` if called
  anyway), and **Run now** returns `409` while a backup is in progress. A backup takes seconds, so it always captures a
  settled state, never half a run.
- An expandable **Backups** section under the button lists every backup (date, size, kind, verified). Read-only:
  restore is not in the UI.

## 2. File name

```
mailinsights-backup-2026-12-04_14-35-12.zip
mailinsights-backup-2026-12-04_14-35-12-premigration.zip
```

- The moment the backup starts (`TimeProvider`), in `App:TimeZone`, so it matches the times on the dashboard.
- No `:` (valid on Windows) and sorts chronologically. The exact UTC instant and the offset are in `manifest.json`.
- Two backups in the same second get a `-2` suffix; an existing file is never overwritten.
- `MailInsights.Core/Backup/BackupFileName` formats and parses names; unit tests cover the time zone, DST, the suffix,
  the pre-migration kind and names that are not ours.

## 3. Contents and verification

A backup is one zip:

- `mailinsights.db`: a consistent snapshot made with `VACUUM INTO` (safe with WAL and an active connection; never a
  raw file copy, which can capture a torn state).
- `manifest.json`: format version, UTC and local time, kind (`manual` / `premigration`), triggered by
  (`App:LocalUserName`), app commit, last applied migration, SHA-256 of the db, row counts (Emails, Runs, MailAccounts)
  and the `PRAGMA integrity_check` result. No email content, no addresses.
- **Not included:** the Data Protection keys (`/data/keys`). The refresh tokens inside the db stay encrypted and are
  useless without them, so a backup file on its own exposes no Gmail access.

It is written as `*.zip.tmp`, verified (integrity check, row counts, checksum) and only then renamed. On failure the
temp file is deleted, retention does not run, and the error is shown on the Runs page.

### Destination: `C:\backups` by default, `BACKUP_DIR` to change it

- **Docker:** the host folder `C:\backups` is bind-mounted at `/backups` inside the container (`Backup:Path=/backups`).
  Set `BACKUP_DIR` in `.env` (or the shell) to use another folder, e.g. `BACKUP_DIR=D:/MailInsights/backups`. Compose
  uses the long bind syntax with `create_host_path: true`, so Docker Desktop creates the folder if it does not exist:

  ```yaml
  - type: bind
    source: ${BACKUP_DIR:-C:/backups}
    target: /backups
    bind:
      create_host_path: true
  ```

- **Local `dotnet run`:** `Backup:Path` defaults to `C:\backups` on Windows; override it with the environment variable
  `Backup__Path` (or user secrets). On Linux/macOS there is no `C:` drive, so the default there is `.local/backups`, and
  Docker on Linux needs `BACKUP_DIR` set (e.g. `BACKUP_DIR=./backups`, git-ignored).
- `.env.example` documents `BACKUP_DIR` with the `C:/backups` default; the Runs page shows the host folder so you know
  where to look (the API only sees `/backups`, so compose passes `BACKUP_DIR` through as `Backup__HostPath` for
  display only).
- A bind mount to a Windows folder is fine here: files are written once and never opened live (the live database stays
  in the named volume).
- Missing or not writable folder: `POST /api/backups` returns `503` with the folder name, and the Runs page shows it.

## 4. Pre-migration backup

At startup the API applies pending EF migrations (`RunStartup`). When at least one is pending, it first takes a
`premigration` backup to the same folder; if that backup fails, startup stops and nothing is migrated (the error says
why and how to skip it: `Backup:PreMigration=false`). On a normal startup with nothing to migrate it does nothing. A
brand-new empty database (first start) is not backed up.

## 5. Retention: last 7 days

After every verified backup (manual or pre-migration), backups **older than 7 days** are deleted
(`Backup:RetentionDays`, default 7). Pure function `BackupRetention.SelectForDeletion(backups, now)` in Core, with
safety rules each covered by a test:

- The newest backup is never deleted, even if it is older than 7 days (after a week without backups you still have one).
- Retention only runs after a new backup passes verification.
- Files whose names do not parse as ours (including `*.tmp` and anything you put there) are never touched.
- `pre-restore-*` safety copies (see 7) are never deleted automatically.

## 6. API

- `POST /api/backups`: creates a manual backup. `201` with file name, size and counts; `409` if a run or another
  backup is active; `503` with a clear message if `/backups` is not mounted or not writable.
- `GET /api/backups`: backups newest first, plus the last error.
- Metrics `mailinsights.backup.duration`, `mailinsights.backup.size`, `mailinsights.backup.runs{kind,outcome}` and one
  trace span per backup. Logs contain only file names, sizes and counts.

## 7. Restore (CLI only, API stopped)

New `ops` service in the `tools` profile (`MailInsights.Ops` console project), sharing `MailInsights.Data/Backup` with
the API. It mounts the volume read-write and `/backups` read-only.

```bash
docker compose stop api
docker compose run --rm ops list
docker compose run --rm ops restore /backups/mailinsights-backup-2026-12-04_14-35-12.zip
docker compose start api
```

`restore`:

1. Refuses while the API answers `http://api:8080/health/live` (only reads the existing endpoint).
2. Verifies the archive: checksum, integrity check, and the backup's last migration must be known to this build (older
   is fine, startup migrates it, taking a pre-migration backup first; newer is refused with a clear message).
3. Moves the current db (and its `-wal`/`-shm`) to `/data/pre-restore-<timestamp>/`, so a restore can be undone.
4. Extracts to a temp file in the volume and swaps it in with an atomic rename.
5. Prints the backup date and row counts, and reminds you to reconnect Gmail in Settings.

`ops verify <file>` runs the same restore into a temp folder, to drill without touching live data.

## 8. Restored accounts and the red Settings tab

Keys are not restored, so tokens in a restored database cannot be decrypted (and the same happens if `/data/keys` is
ever lost):

- A refresh token that fails to decrypt marks the account **Expired** ("Reconnect from Settings"), the same path as a
  revoked Google token: the run skips that mailbox, its watermark does not move, and nothing crashes. Reconnecting
  stores a new token with the current keys.
- The **Settings** item in the navigation turns **red** when no real mailbox is connected: zero Gmail accounts, or all
  of them expired / disconnected / undecryptable. The demo mailbox does not count. Driven by the existing accounts
  endpoint, no new API.

## 9. Tests (written first)

- `Unit/Core/Backup/`: file name format and parsing, retention rules.
- `Integration/Data/BackupRestoreTests`: round trip (seed with `SeedData`, back up, delete the db, restore, rows match);
  snapshot during an open write transaction is consistent; corrupt archive, checksum mismatch and newer migration are
  refused and live data is untouched; `.tmp` removed on failure; restore keeps a `pre-restore-*` copy.
- `Integration/Api/BackupEndpointTests`: `201`, `409` during a run, `409` for Run now during a backup, `503` without a
  destination, list endpoint, retention after a backup, pre-migration backup only when migrations are pending.
- Undecryptable token: restore with a fresh key ring, the account shows Expired, the run skips it without failing.
- Dashboard: button only on the Runs page and disabled during a run; Settings tab red with no connected Gmail account.
- **Manual drill** (README, done once before closing the phase): back up from the button, `docker compose down -v`,
  `docker compose up -d`, stop the API, restore, start it, check the stats are the same, reconnect Gmail, run once.

## 10. Commits

- **7a:** snapshot, manifest, verification, file naming.
- **7b:** endpoints, retention, pre-migration backup, Runs tab button.
- **7c:** `ops` restore/verify, undecryptable token → Expired, red Settings tab, restore tests.
- **7d:** README section (where backups live, restore, drill) and the drill itself.
