# Scheduled backups (GitHub issue #17)

Status: built on staging 2026-12-15, steps 1-9 (8a and 8b included). Step 10, the testing pass, is still to do. Design note: `.agent/specs/2026-12-15-scheduled-backups-design.md`.

## Goal

Backups happen by themselves. A self-hoster whose disk dies, or who ruins the database during an
update, gets everything back, including the key that protects saved tokens. Modbot:

1. makes a full database backup on a schedule,
2. writes it to a folder on disk or to a storage bucket,
3. checks each backup can be restored,
4. shows "Last backup" on the Health page,
5. warns (on Health and by the existing alert emails) when backups are old or failing.

## What exists today

**Backups are only a documentation paragraph.** `docs/content/docs/self-hosting/postgres.mdx:100-114`
says "a backup of the database is a backup of your Modbot" and tells the operator to do it. Nothing in
`src/` runs `pg_dump` (grep over `src/` finds no `pg_dump` / `pg_restore`). `updating.mdx:38-39`
and `install-script.mdx:65` send people to that paragraph.

**Hosting.**

| Host | Modbot | PostgreSQL | Disk | Source |
|---|---|---|---|---|
| Docker compose (self-host) | service `modbot`, image built from the `Dockerfile` | separate service `postgres:16-alpine`, reached as `Host=postgres` over the compose network | volumes `modbot-logs`, `modbot-data` (`/app/data`), `postgres-data` | `docker-compose.yml:23-97` |
| Railway | one service, 1 replica | a separate Postgres service in the same project; Modbot sees it only through `DATABASE_URL` | container disk thrown away on redeploy unless a volume is mounted | `.railway/railway.ts:12-47`, `railway.mdx:129-147` |

In both, **Postgres is a separate container/service, never inside the Modbot container.** The app
reaches it only by `DATABASE_URL` (`Program.cs:158-160`, `Server/Data/DatabaseUrl.cs:24`). That is the
connection a dump must use. Compose gives it as a keyword string
(`docker-compose.yml:30`: `Host=postgres;Port=5432;...`), Railway as a `postgres://` URL, so the dump
code cannot pass `DATABASE_URL` to `pg_dump` as is.

**The image cannot make a backup.** The runtime image (`Dockerfile:114-121`) is
`mcr.microsoft.com/dotnet/aspnet:10.0` (Debian) plus only `libgssapi-krb5-2` and `curl`. There is no
`pg_dump`, `pg_restore` or `psql` in it. `Dockerfile:132` already makes `/app/data/dumps`, and the
entry point (`Dockerfile:161`) chowns `/app/logs` and `/app/data` and drops to an unprivileged user,
so a new folder under `/app/data` is writable on a volume.

**Version match.** `pg_dump` must be the same major version as the server or newer. Compose runs 16
(`docker-compose.yml:78`); the docs say 16 or newer (`postgres.mdx:13`). The Debian default client in
the base image would be whatever the base release carries, not necessarily newer than a managed
Postgres. Railway's Postgres major version is not written anywhere in the repo (NOT CHECKED).

**The protecting key lives in the database.** Saved secrets go through `ISecretProtector`, AES-256-GCM,
key in table `protector_key` (`ModbotContext.cs:664`, `security.mdx:124-127`). The ASP.NET key ring
(sign-in cookies) is in `data_protection_keys` (`Program.cs:326-332`). A full dump therefore carries
the keys next to the data they protect. `security.mdx:137` already says anyone who reads the whole
database can decrypt the secrets. Consequence for backups: **a backup file is as sensitive as the live
database and must be encrypted with something that is not in the database.** This also answers the
issue's "how the protecting key is kept": the key travels inside the backup, and the backup is locked
with a separate recovery key.

**Storage bucket code.** `IEvidenceStore` (`Evidence/Storage/IEvidenceStore.cs:60`) is a
content-addressed, append-only store; it is not a general file store, so backups do not go through it.
`S3EvidenceStore` (`S3EvidenceStore.cs:46-56`) builds an `AmazonS3Client` from `S3EvidenceOptions`
(`Options/S3EvidenceOptions.cs:21`; AWSSDK.S3 4.0.16, `Directory.Packages.props:64`). The bucket
settings are columns on `Settings`: `EvidenceS3Bucket`, `Endpoint`, `AccessKeyId`, `Region`, `Prefix`,
`UsePathStyle`, `SecretAccessKeyEncrypted` (`Settings.cs:1880-1896`). Evidence keys live under
`sha256/` and `staging/` (`EvidenceKeys.cs:15-18`); the staging sweeper only looks at staging
(`StagingSweeper.cs:63`). A `backups/` prefix beside them does not collide (listing behaviour NOT
fully checked, step 4 checks it). Bucket is optional; Railway sets bucket variables only when a bucket
is added (`railway.mdx:114-127`).

**Background job pattern.** `BackgroundService` per job, registered in `AddModbot...` extension
methods called from `Program.cs`. The closest model is `StorageHistoryService`
(`Analytics/Storage/StorageHistoryService.cs:21-72`): wake hourly, ask the database "is it due", run,
log failures and retry next hour, never crash the host. Time is read through `IModbotClock`
(`Shared/Time/IModbotClock.cs`).

**Health.** The page is `Web/src/pages/Health.tsx`, fed by `SyncHealth`
(`Api/Features/Health/HealthContracts.cs:210`) from `SyncHealthEndpoints.cs:96`. It has a **Database**
card (`health.mdx:96-102`). Alert emails come from `HealthAlertChecker`
(`Health/Alerts/HealthAlertChecker.cs:63-338`), which reads named checks (`HealthChecks` in
`Core/Data/Entities/HealthAlert.cs:23-58`: vrchat, discord-bot, sync, storage, ai-spend, email,
log-shipping), switched on per check on the Health alerts card (`HealthAlertsCard.tsx`). The checker
already knows how to say a problem once, repeat after a quiet time, and say recovery.

**Partitioned tables.** The fact log is partitioned and new partitions are created ahead by
`EventPartitionMaintenanceService`. `pg_dump` handles partitioned tables (parent plus partitions).

**Evidence inside PostgreSQL** is stored as `bytea` in the same database (`DatabaseEvidenceSchema.cs`),
so a full dump includes every video (`postgres.mdx:108-109`).

## Design

### Decided

1. **The dump is made by the Modbot process, with `pg_dump` run as a child process against the
   `DATABASE_URL` connection.** Same code on compose and Railway: Postgres is a separate service
   reachable by connection string in both, and the app already connects to it. No second container,
   no Docker socket, no Railway API.
2. **The image gets the Postgres client tools and `age`.** Dockerfile installs `postgresql-client`
   from the PostgreSQL project's own apt repo at one pinned major (a build argument, starting at the
   newest, 18), because a newer client can dump an older server and an older one cannot. `age` (and
   `age-keygen`) from Debian's own repo. The app checks every run: server `SHOW server_version_num`
   against `pg_dump --version`; if the tool is older, the run fails with one sentence and Health says
   so, rather than a half-valid file. Image grows by tens of MB (to be measured in step 1).
3. **Connection details go to the child by environment** (`PGHOST`, `PGPORT`, `PGUSER`,
   `PGPASSWORD`, `PGDATABASE`, `PGSSLMODE`), built from the Npgsql connection string the app already
   parses. Never on the command line, never in a log line. Both URL and keyword forms of
   `DATABASE_URL` are covered.
4. **Format: `pg_dump -Fc` (custom, compressed)** of the whole database, no owner/ACL (`--no-owner
   --no-acl`) so it restores into a database with a different user. One file per backup.
5. **Locked with a recovery key, not with anything in the database.** When backups are turned on,
   Modbot runs `age-keygen`, keeps only the **public** half in settings, and shows the **private** half
   (the "recovery key") once, with Copy and Download. Each backup is encrypted to the public half
   (`age -r`). So: a leaked backup file is unreadable; a hacked running Modbot still cannot read old
   backups; the key that protects saved tokens is inside the backup and comes back with it. The
   operator must keep the recovery key somewhere that is not this server (password manager). It cannot
   be shown again. We use `age` rather than writing our own file encryption.
   - "Turn on" is refused until the operator ticks **I saved the recovery key**, and the page has a
     **Check my recovery key** button: paste the key, Modbot decrypts the first part of the newest
     backup with it and says yes or no. The pasted key is used in memory and never stored.
6. **Where backups go** (a choice, may be set to both):
   - **Folder on disk**: default `/app/data/backups` (inside the existing `modbot-data` volume,
     `docker-compose.yml:79-80`). Docs say plainly that a folder on the same drive as PostgreSQL does not
     survive that drive dying; mount another drive or share on it. Files are mode 0600 owned by the app
     user.
   - **Storage bucket**: key prefix `modbot-backups/` under the same bucket and prefix the evidence
     settings already use, when evidence is in a bucket. A separate bucket (own fields) is step 6.
   - On Railway the default choice is the bucket, because the container disk does not last.
7. **File name:** `modbot-backup-<UTC yyyyMMdd-HHmmss>-<migration id>.dump.age`, time from
   `IModbotClock`. Files are listed by name pattern; pruning only ever deletes names matching it.
8. **How many kept: the newest N, default 14, allowed 2 to 90.** Pruning runs only after a new backup
   has passed its checks, never deletes the newest passing backup, and never goes below 2.
9. **Schedule:** **Every** day or week, **At** an hour (UTC shown with the local time beside it),
   default daily at 03:00. Off by default (it cannot be on before the recovery key exists). A
   `BackgroundService` wakes hourly like `StorageHistoryService`, and runs when "now minus last
   successful backup is at least the period and the hour has come", so a Modbot that was down at 03:00
   catches up when it starts. A Postgres advisory lock stops two runs overlapping (a Railway deploy can
   overlap two containers for a moment). **Back up now** button for a manual run.
10. **Where the dump is staged:** a temp file under `/app/data/backup-work/`, then encrypted into its
    final place, then the temp file is deleted (also on failure and at start-up). It needs disk; the run
    first checks free space against the last backup's size times 1.5 and fails with "Not enough room on
    the disk" otherwise. On Railway without a volume the disk is small and ephemeral (limit NOT
    CHECKED), see Risks.
11. **Restore check (every run, automatic):**
    - `pg_restore --list` on the dump must succeed and name the key tables (`settings`,
      `protector_key`, `data_protection_keys`, `__EFMigrationsHistory`, at least the table count the
      live database has minus partitions).
    - After writing the encrypted file, read it back from the folder/bucket and compare its SHA-256 and
      size to what was sent. Bucket uploads are read back with a ranged GET of the whole object, hashed
      as a stream.
    - **Full test restore, every 7th backup, on the unlocked temp file** (so no recovery key needed):
      create a scratch database, `pg_restore` into it, compare row counts of a short list of tables,
      drop it. If the database user cannot create databases, the run records "full restore test not
      possible here" and that is not a failure.
    A backup is "checked" only when all that applies has passed.
12. **Restore is by hand, documented, not a button.** An app overwriting its own live database is the
    wrong risk for v1. Steps are in the docs (below). Because the image now holds `age` and
    `pg_restore`, on Railway the operator can run them inside the Modbot service shell against
    `DATABASE_URL`, and on compose through `docker compose exec`.
13. **Health:**
    - **Database** card gets a line **Last backup**: `3 hours ago, 412 MB, checked` (or `failed: <one
      sentence>`, or `none yet`, or `off`). No explanatory text.
    - New health check `backups` (`HealthChecks.Backups`, label "Backups") in
      `HealthAlertChecker`, severity Warning like Storage/AI spend. It is a problem when backups are
      on and: the newest checked backup is older than twice the period (minimum 36 hours for daily),
      or the last run failed and nothing newer passed. Detail sentence, e.g. "Last good backup was 4
      days ago." Off when backups are off, so a deployment that chose no backups is not nagged by email.
      A one-line "Backups are off" shows on the card only.
    - The check is added to the list on the Health alerts card (`HealthAlertsCard.tsx`).
14. **Settings location:** a **Backups** card on Settings, Server tab (where "Storage" already lives,
    `postgres.mdx:95`), needs the Change settings permission. Controls only: On, Where, Folder,
    Every, At, Keep newest, Back up now, Check my recovery key, Test restore result. Plain names; no
    help text.
15. **No download through the app in v1.** Files are taken from the folder or the bucket directly.
    Backups are not served over HTTP (they hold every secret).
16. **Run history:** table `backup_runs` (id, started at, finished at, outcome, file name, where,
    bytes, checked at, check result, full restore test result, one-sentence error, schema migration id,
    app version). It is in the database and so is lost with it; the truth for "what exists" at restore
    time is the folder/bucket listing, and the docs say so.
17. **New project `src/Modbot.Backups`** (same shape as `Modbot.Evidence` / `Modbot.Analytics`),
    registered from `Program.cs` next to the other hosted services, listed in `Modbot.slnx`.
18. **Backups hold deleted people's data until pruned.** Privacy docs get one line stating it (backups
    are kept N copies, then overwritten); `privacy.mdx:362` and `PRIVACY_POLICY.md` are the places to
    check.

## Steps (one builder run each)

Each step ends with `dotnet build -c Release`, and the web steps with typecheck, lint and build, and a
model step with `dotnet ef migrations has-pending-model-changes`. Tests are written, not run, per
CLAUDE.md "Tests and CI come at the end".

**Step 1: Image and tool wrapper.**
Dockerfile: add the Postgres client (pinned-major build arg) and `age`; make `/app/data/backups` and
`/app/data/backup-work`. New `Modbot.Backups` project with `BackupTools` (find binaries, read versions,
build `PG*` environment from the connection string, run a child with cancellation, kill on shutdown,
capture stderr safely). Version-match check.
Acceptance: image builds; in the running container `pg_dump --version`, `pg_restore --version`,
`age --version` answer; a throwaway call dumps the local compose database to a temp file using a
keyword-form `DATABASE_URL` and again with a `postgres://` form; the image size change is reported;
confirm `age` exists in the base image's Debian release (if not, report and stop). Tests written for
the environment builder.

**Step 2: Data and the recovery key.**
Settings columns (on, where, folder, every, at hour, keep newest, public recovery key, "saved" tick),
`backup_runs` table, migration. `age-keygen` wrapper. Endpoints: read settings, save settings, "turn
on" returning the private key once, "check my recovery key" (not yet usable until step 3 produces a
file; returns "no backup yet").
Acceptance: build; `has-pending-model-changes` clean; the private key never appears in any log line or
stored column (grep + test written); OpenAPI regenerated.

**Step 3: The backup run to a folder, with the checks.**
`BackupRunner`: advisory lock, free-space check, dump to temp, list check, encrypt, write, read-back
hash, record run, prune, delete temp. All time from `IModbotClock`.
Acceptance: build; a manual run on local compose produces a `.dump.age` file; decrypting it with the
recovery key and `pg_restore` into a scratch database gives the same table list; a deliberately
truncated file is reported as failed; temp file is gone after success and after a forced failure.

**Step 4: Bucket target.**
Upload to the evidence bucket under `modbot-backups/` with bounded memory (multipart, 16 MB parts;
`TransferUtility` if it takes an unknown-length stream, else manual multipart), read-back hash, list
and prune by name pattern.
Acceptance: build; against a local S3-compatible container (MinIO is used for evidence tests if
present, otherwise noted): upload, read-back, prune keeps N; the evidence store's own listing and
staging sweep leave backup objects alone; a bucket write failure is recorded in one sentence.

**Step 5: Schedule and Back up now.**
`BackupService` (`BackgroundService`, hourly wake, due check from the last successful run, catch-up).
Back up now endpoint (runs in the background, returns at once, refuses while one is running).
Registered in `Program.cs` and `Modbot.slnx`.
Acceptance: build; with the period shortened in a local run the service takes a backup by itself,
skips when not due, catches up after a restart past the due time, and does not run twice at once.

**Step 6: Health.**
`SyncHealth` gets a backup block; `SyncHealthEndpoints` fills it; Health page Database card shows the
**Last backup** line; `HealthChecks.Backups` + `HealthAlertChecker` reading + label + severity;
`HealthAlertsCard.tsx` toggle.
Acceptance: build + web checks; Health shows the five states (off, none yet, ok, old, failed) by
setting the data; the check raises one alert and one recovery in a test written for the checker; no
new text beyond labels and the one error sentence.

**Step 7: Backups card in Settings and the recovery key flow.**
React card with the controls from Decided 14, recovery key shown once with Copy and Download, the
"saved" tick, **Check my recovery key**, last runs list. Link previews need nothing (no new page).
Acceptance: web checks; checked in a browser at desktop and phone width on the local stack
(`http://localhost:8080`, localhost sign-in per CLAUDE.md); the key is not in the page after the first
view.

**Step 8: Full test restore and separate bucket (smaller follow-ups, may split into 8a and 8b).**
8a: every 7th run, restore the temp dump into a scratch database, compare row counts, drop; handle "no
permission". 8b: own bucket fields for backups (bucket, endpoint, keys, prefix, path-style), reusing the
secret protector and the "Test and save" pattern from `EvidenceSettingsService`.
Acceptance: build; 8a on local compose reports "restored, N tables, row counts match" and leaves no
scratch database behind, including after a kill mid-run; 8b saved settings round-trip with the secret
shown as "(stored)" only.

**Step 9: Docs** (see list below), `docs/openapi/modbot.json` regenerated, docs build passes.
Acceptance: docs build; every new setting named in the page; links from the overview pages exist;
`not-built-yet.mdx` has no backup entry left.

**Step 10 (not a builder; the testing pass).** Run every suite and web check, including the tests
written in steps 1-8, fix failures, take CI green on master. Hand test by the owner: a real restore on
a throwaway compose project from a real backup using only the docs.

## Risks

- **Large databases.** `pg_dump` holds one snapshot for the whole run; on a busy server a multi-hour
  dump keeps old rows from being cleaned up and adds read load. Mitigations: run at a quiet hour, one
  at a time, a run time limit (default 4 hours, then cancel and fail with a sentence), child process
  at low priority (`nice`). The fact log is the big table and grows forever until a retention period is
  set (`data-retention.mdx`), so the Backups card should show the last backup's size and duration.
- **Evidence inside PostgreSQL** makes every backup contain every video (`postgres.mdx:108`); with 14
  kept that multiplies. Decided: include it (excluding silently would produce backups that restore
  without the files, which is worse). Open question Q4.
- **Disk for the temp file** (needs about one compressed database of free space), and on Railway with
  no volume the container disk is small and wiped on redeploy. The free-space check fails early with a
  plain sentence; docs tell Railway users to mount a volume at `/app/data` (they already may for crash
  dumps, `railway.mdx:154`). Whether Railway's Postgres or service disk is big enough for a given
  database is NOT CHECKED.
- **Bucket costs.** N full copies in the bucket plus evidence. Defaults are 14 daily copies; a 5 GB
  database is 70 GB stored. The card shows total stored by backups. Railway buckets have no
  versioning (`IEvidenceStore.cs:107-110`) so our pruning is final; only names matching the backup
  pattern are touched, never evidence objects.
- **Secrets in backups.** A backup holds every saved secret and the key to open them, plus staff
  emails, hashes, Discord/VRChat data. Controls: encrypted to a key not on the server; temp file 0600
  and deleted; `PGPASSWORD` only in the child's environment; stderr from `pg_dump`/`pg_restore` is
  trimmed before logging; no backup is served over HTTP; the recovery key is shown once and never
  stored. Residual: the S3 secret inside the database is needed to reach the bucket after a disaster
  and comes back only from the backup itself; docs say to keep the bucket details from the provider.
  Losing the recovery key makes every backup unreadable; hence the "saved" tick and the check button.
- **Version mismatch** (server newer than the pinned client): handled by the run-time check, but then
  the image must be rebuilt. Railway version NOT CHECKED (Q3).
- **Restoring into a different Modbot version.** A backup from a newer version restored under an older
  Modbot fails on schema; docs say restore with the same or a newer version
  (`updating.mdx:38-39` says the same of rolling back).
- **Two Modbots on one database** (docs forbid it) would both back up; the advisory lock makes one wait.
- **age availability** in the base image is not yet confirmed; if missing, fall back to the PostgreSQL
  apt repo is not an option for age, so step 1 would use the project's static release binary pinned by
  checksum in the Dockerfile.
- **Partitions.** The partition service creates future partitions; a restore needs no extra step, but
  the full test restore (Decided 11) is what proves it. Dumped parent and child tables restore in
  order under `pg_restore`.

## Docs to update

Per CLAUDE.md, every feature gets its page or an update, one line in its section overview, and a
Introduction mention if main.

- `docs/content/docs/self-hosting/backups.mdx` (new): what is backed up, turning it on, the recovery
  key, where backups go, keeping N, the Last backup line and warning, **restore steps** for compose
  and Railway, restoring an old backup into a new server, losing the recovery key.
- `self-hosting/index.mdx` overview: one line for Backups; `meta.json` ordering.
- `self-hosting/postgres.mdx:100-114`: replace the manual paragraph, keep the evidence notes, link.
- `self-hosting/updating.mdx:38-39`, `install-script.mdx:65`: point to the page and **Back up now**.
- `self-hosting/railway.mdx`: bucket for backups, volume at `/app/data`, restore from the service shell.
- `self-hosting/docker.mdx`: volume, bind-mounting another drive on `/app/data/backups`, compose note.
- `self-hosting/health.mdx` (Database card line, the new check), `self-hosting/alerts.mdx` (new check
  in the list).
- `self-hosting/storage-buckets.mdx`: backups share the bucket under their own prefix; separate bucket.
- `self-hosting/data-retention.mdx`: backups outlive a retention period until pruned.
- `security.mdx:124-144`: the key travels in the backup; backups are locked with the recovery key; what
  that does and does not protect.
- `privacy.mdx` (near line 362) and `PRIVACY_POLICY.md`: backups hold deleted data until overwritten.
- `docs/content/docs/index.mdx` Introduction: name backups in the self-hosting paragraph.
- `docker-compose.yml` header comment and `.env.example` if a variable is added; `docs/openapi/modbot.json`
  regenerated; `src/Modbot.Server/README.md` only if a variable is added (none planned).
- `.agent/specs/`: a short design note for backups carrying the Decided list above.

Assumptions checked: issue #17 text read from the API; `Dockerfile:114-132,161` has no Postgres client
(read); both hosts keep Postgres as a separate service reached by `DATABASE_URL` (read compose and
`railway.ts`; Railway wiring not exercised); keys are in the same database (read `Program.cs:326-332`,
`security.mdx:124-137`); evidence bucket settings and key prefixes (read); health check and alert
patterns (read). NOT checked: Railway's Postgres major version, Railway disk limits, that `age` is in
the base image's Debian release, that `TransferUtility` takes an unknown-length stream, that
`pg_restore --list` can read a piped dump (a temp file is used, so not needed), and the evidence
listing's behaviour next to a `modbot-backups/` prefix.

## Open questions for the owner

**Q1. Where do backups go by default on a server with no bucket?**
Background: the container disk is thrown away on Railway redeploys and shares a drive with Postgres on
most self-hosts, so a folder only protects against mistakes, not a dead disk.
- A: folder on disk only until the operator adds a bucket, with a Health line saying "same disk"
- B: refuse to turn backups on without a bucket or a folder on another drive
- C: folder is fine, docs warn
Recommendation: A.

**Q2. Separate backup bucket in the first release?**
Background: reusing the evidence bucket is zero new settings, but a Railway user with evidence on disk
or in Postgres has no bucket at all.
- A: ship reuse first (steps 1-7), separate bucket as step 8b right after
- B: ship the separate bucket form in the first release
- C: never, reuse only
Recommendation: A.

**Q3. Which Postgres version does the live Railway project run?**
Background: the backup tool must be the same major or newer; the plan pins the newest (18). If the
Railway database is newer than that, the pin moves.
- A: you tell me / look at the Postgres service in Railway
- B: the first builder reads `SHOW server_version` from the live site's database through a read-only
  route
Recommendation: A (one number).

**Q4. Include evidence stored in PostgreSQL in every backup?**
Background: it makes backups large (all videos x 14 copies) but a restore is complete.
- A: always include (simple, honest)
- B: leave it out and say so on the card; evidence in the database is then not backed up
- C: a switch, default include
Recommendation: A for v1, C if anyone complains about size.

**Q5. Keep how many by default?**
- A: newest 14 (two weeks daily)
- B: 7 daily plus 4 weekly plus 3 monthly (more history, more rules)
- C: newest 7
Recommendation: A.

**Q6. Should the old-backup warning also email, by default?**
Background: the existing alert emails are opt-in per check (`HealthAlertsCard`); data loss is
silent until it matters.
- A: new check is on by default for accounts that already get health alert emails
- B: off like the others, shown only on the Health page
Recommendation: A.

**Q7. Add an in-app Restore button later?**
Background: a button that overwrites the live database from inside the app is risky; v1 documents the
commands only.
- A: no button, ever
- B: later, only into an empty database during the setup wizard (new server from backup)
Recommendation: B, as its own plan after v1.

## Owner's answers (2026-12-15)

The owner accepted every recommendation:

- **Q1: A.** Folder on disk by default until a bucket is added ("Automatic"), with a "same disk" line
  on Health while the folder is the only place.
- **Q2: A.** Reuse the evidence bucket first; a separate backup bucket as step 8b, built in the same
  run.
- **Q3.** Pin `postgresql-client-18` and rely on the run-time version check.
- **Q4: A.** Always include evidence stored in PostgreSQL.
- **Q5: A.** Keep the newest 14.
- **Q6: A.** The backups check is on by default for the accounts that already get health alert emails
  (the watch is created the first time backups are turned on; one turned off stays off).
- **Q7.** No Restore button in v1.

## What was built differently from the plan

- Table `backup_run` (singular like the other tables) rather than `backup_runs`.
- Free space needed is 2.5 × the last backup, not 1.5: the unlocked dump and the locked copy are both
  in the work folder for a moment.
- The old-backup warning fires after one period plus 12 hours (36 hours daily, 7.5 days weekly),
  keeping the plan's 36 hours for daily while making a missed weekly backup show the same day.
- The first backup is made as soon as backups are turned on; the full test restore runs on the first
  good backup and every seventh after it.
- The base image is Ubuntu 24.04, not Debian; `age` is in its own repository, so no static binary was
  needed. The image grows by about 17 MB.

