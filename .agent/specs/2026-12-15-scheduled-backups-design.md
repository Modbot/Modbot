# Scheduled backups — design note

Built 2026-12-15 from `.agent/plans/2026-12-05-scheduled-backups.md` (GitHub issue #17). The plan
holds the background, the risks and the owner's answers; this note is the short list of decisions
the code now follows. User docs: `docs/content/docs/self-hosting/backups.mdx`.

## Decisions

1. **Modbot makes the dump itself**, running `pg_dump` as a child process over the same
   `DATABASE_URL` connection. PostgreSQL is a separate service on compose and Railway alike.
   Connection details go to the child as `PG*` environment variables, never on the command line.
2. **The image carries the tools**: `postgresql-client-18` from the PostgreSQL apt repository
   (signing key checked by checksum; the distribution's client on 32-bit Arm) and `age` from Ubuntu
   24.04. Every run compares pg_dump's major version with the server's first.
3. **Format** `pg_dump -Fc --no-owner --no-acl`, the whole database, evidence in PostgreSQL included
   (Q4 A).
4. **Locked with a recovery key** made by `age-keygen`. Only the public half is stored; the private
   half is shown once and never kept. Backups cannot be turned on until "I saved the recovery key"
   is ticked. Check my recovery key decrypts the start of the newest backup with a pasted key.
5. **Where**: automatic (bucket when there is one, folder until then — Q1 A), folder, bucket or
   both. Folder default `/app/data/backups`, files owner-only. Bucket: the evidence bucket under
   `modbot-backups/` (Q2 A), or a bucket for backups only (step 8b). Health says "same disk" while a
   folder is the only place.
6. **Names** `modbot-backup-<UTC yyyyMMdd-HHmmss>-<migration id>.dump.age`; listing, pruning and
   deleting only ever touch names that match.
7. **Keep newest N**, default 14, 2 to 90 (Q5 A); pruned only after a checked backup, never below 2,
   never the one just made.
8. **Schedule**: every day or week at a UTC hour, default daily 03:00. Due one period after the slot
   of the last good backup, so a missed hour catches up and the time does not creep. First backup at
   once. A failed run waits three hours. Session advisory lock against two Modbots on one database.
9. **Checks** every run: version, free space (2.5 × last backup, because the unlocked dump and the
   locked copy are both in the work folder for a moment), `pg_restore --list` with the key tables,
   read back and compare SHA-256 and size. Full test restore into a scratch database on the first
   good backup and every seventh; "not possible here" when the user cannot make databases.
10. **The unlocked dump** exists only in `/app/data/backup-work`, deleted after every run and at
    start-up, together with leftover scratch databases and runs left "running" (under the lock).
11. **Health**: Last backup line on the Database card; health check `backups` (Warning) is a problem
    when on and the newest good backup is older than one period plus 12 hours, or the last run
    failed. Off is never a problem. Watched by default the first time backups are turned on (Q6 A).
12. **No restore button, no download over HTTP** (Q7). Restore by hand with `age` and `pg_restore`,
    documented for compose and Railway.
13. **Bucket secrets** (backup and evidence alike) are reused only for the bucket, endpoint and
    access key they were saved for; a bucket test reports a fixed category and logs the endpoint's
    own words (security review, 2026-12-15).

## Known limits

- Railway's PostgreSQL major version and disk sizes were not checked; the run-time version check and
  the free-space check are what catch them (Q3).
- pg_restore 18 into PostgreSQL 16 prints one harmless `transaction_timeout` error; the test restore
  ignores that one line only.
