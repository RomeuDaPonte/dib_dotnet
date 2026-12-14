# Dib4t (.NET)

Rewrite of the Dib4t ERP web app (`../back-end` Node/Express + `../front-end` React) on
ASP.NET Core 11 + Blazor WebAssembly. It runs side by side with the legacy app, on its own
MongoDB 9.0 database, and imports backups downloaded from the legacy app. The legacy app is
not changed.

See [PLAN.md](PLAN.md) for the full implementation plan.

## Build and test

```sh
dotnet build Dib4t.slnx
dotnet test --solution Dib4t.slnx        # xUnit v3 on Microsoft.Testing.Platform (global.json)
dotnet run --project src/Dib4t.Server    # http://localhost:3010
```

Unit, integration and E2E suites separately: `tests/unit.slnf`, `tests/integration.slnf`, `tests/e2e.slnf`.

The golden files (`tests/fixtures/golden`) are the new app's expected results. They were first recorded from the legacy
code, but the tests no longer compare with it: a deliberate behavior change edits them in the same change (PLAN.md §11,
item 2). `tests/fixtures/legacy` keeps only legacy inputs (the anonymized production backup, the data-shape inventory).

The E2E suite (`tests/Dib4t.E2E`) starts the new app on a Testcontainers `mongo:9.0.8` and loads the seed backup
into it; it does not run or compare with the legacy app (PLAN.md §11, item 7). `DIB4T_E2E_HEADED=1` shows the browser;
traces of failed tests go to `TestResults/e2e-artifacts/`.

`dotnet run` in Development uses the database of `docker-compose.dev.yml` (`dib4t-db`, `localhost:27018`). Load a
legacy backup into it with `curl -H 'Content-Type: application/octet-stream' --data-binary @<file>.dibbak
http://localhost:3010/api/database/restore` (open outside Production until the auth step).

Screenshots for the UAT review, every page at three sizes: `DIB4T_UAT_GALLERY=1 dotnet test --project
tests/Dib4t.E2E --filter-class '*UatGalleryTests'` → `TestResults/uat-gallery/index.html` (about 5 min).

Logging overhead check (PLAN.md §3.3, C11): `DIB4T_PERF=1 dotnet test --project tests/Dib4t.E2E --filter-class
'*LoggingOverheadTests'` (about 15 min, `DIB4T_PERF_ROUND_SECONDS` sets the round length) runs 20 simulated users on
the production fixture with logging on and off and simulates a month of logs → `TestResults/perf/logging-overhead.md`.
`DIB4T_E2E_LOGGING=off` runs the E2E suite with logging off (leave out `*LogsTests`, which need it).

The import compatibility suite (`tests/Dib4t.ImportCompatibility.Tests`) also restores a full, real production
backup byte for byte when `DIB4T_FULL_BACKUP=<path to .dibbak>` is set (never commit that file); skipped otherwise.
Its synthetic large backup is 32 MB; before a release run it at the legacy 1 GB limit with `DIB4T_LARGE_BACKUP_MB=1000`
(about 20 s for the restore).

Every restore first saves the current database to `Backup:Directory` (`dib4t-pre-restore-<UTC time>.dibbak`, the
last `Backup:PreRestoreKeep` = 5 kept): `/app/backups` in the container, `src/Dib4t.Server/backups/` with `dotnet run`.

## Docker

```sh
docker build --platform linux/amd64 -t dib4t-dotnet:1.0.0 .
docker compose -f docker-compose.dev.yml up -d --build                     # new app :3010 + mongo:9.0.8
docker compose -f docker-compose.dev.yml --profile legacy up -d --build    # legacy app :3000/:3001 + mongo:4.1.4
```

Production (the NAS, next to the legacy app): [`deploy/README.md`](deploy/README.md) is the runbook (on-site checks,
pilot with NAS/printers off, switch-over, rollback); `deploy/docker-compose.yml` and `deploy/dib4t.env.example`.

## Scheduled backup

In Production the app writes a full `.dibbak` every day at 03:00 Europe/Lisbon to `Backup__Directory` (`/app/backups`,
a NAS folder mounted there) as `dib4t-scheduled-<UTC time>.dibbak` and keeps at most 5 (PLAN.md §12): with 5 there, the new one is written and the oldest deleted. At startup it
catches up when the newest one is more than 24 h old. It waits while a backup or restore runs; a failure is logged as
an Error (Registos, category `Jobs`) and leaves no partial file. Other files in the folder are never deleted.

| Variable | Default | |
|---|---|---|
| `Backup__Schedule__Enabled` | `true` in Production | `false` switches it off; `true` runs it in any environment |
| `Backup__Schedule__At`, `Backup__Schedule__TimeZone` | `03:00`, `Europe/Lisbon` | after the 02:00 log cleanup |
| `Backup__Keep` | `5` | scheduled backups kept (the pre-restore ones: `Backup__PreRestoreKeep`, `5`) |
| `Backup__Schedule__BusyRetryInterval` | `00:01:00` | how often it tries again while the database is busy |

## NAS folders (Production only)

Budget create/clone make the budget's folder on the NAS over SSH, and renaming revision 0 renames it (PLAN.md §5).
This happens **only** with `ASPNETCORE_ENVIRONMENT=Production`; in every other environment the commands are only
written to the log (`Registos`, category `Nas`, "would run: …"). Settings (environment variables, never in the repo):

| Variable | Default | |
|---|---|---|
| `Nas__Enabled` | `true` in Production | `false` runs Production without touching the NAS (side-by-side run, PLAN.md §4.7) |
| `Nas__Host`, `Nas__Port` | –, `22` | required when enabled |
| `Nas__UserName`, `Nas__Password` | – | required when enabled; the password is never logged |
| `Nas__HostFingerprint` | empty | the NAS host key, `SHA256:…` as `ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub` prints it on the NAS; empty = any key accepted (as legacy) with a warning in the log |
| `Nas__ConnectTimeoutSeconds`, `Nas__CommandTimeoutSeconds` | `10`, `60` | |

The app refuses to start in Production with the NAS enabled and no host, user or password. Tests use a fake NAS
container (`tests/fixtures/nas-fake`), never the real one.

## Job folders and label printers (Production only)

Creating a job (`POST /api/job`, "Criar obra") moves the budget's `Documentos` and `Geometria` from
`/share/Orçamentos/…` into its new folder under `/share/Obras/…` over SSH (the same `Nas__*` settings), then sends the
two labels (`producao`, then `maquinacao`) to every printer of Settings → Impressoras over raw TCP (PLAN.md §5). As
with the NAS, this happens **only** with `ASPNETCORE_ENVIRONMENT=Production`; elsewhere the labels are only written
to the log (`Registos`, category `Printer`, "would send: …").

| Variable | Default | |
|---|---|---|
| `LabelPrinter__Enabled` | `true` in Production | `false` runs Production without printing (side-by-side run, PLAN.md §4.7) |
| `LabelPrinter__ConnectTimeoutMilliseconds`, `LabelPrinter__SendTimeoutMilliseconds` | `1500`, `2000` | |

"Imprimir" (budget row menu and jobs board options menu, `POST /api/job/print/:budgetId`) prints the labels of a
job again: the ticked templates (Produção, Maquinação) on every printer of that template. As legacy, it works only in
Production; elsewhere it answers "Só funciona em produção!". With `LabelPrinter__Enabled=false` it answers as usual and
only logs the labels.

A printer that cannot be reached is logged as an error and the job is still created (as legacy); "Imprimir" goes on
with the other printers. Tests use an in-test TCP listener, never a real printer.

## Before every commit

```sh
tools/verify.sh          # format, build, unit + coverage, integration, E2E, Docker image smoke test
tools/verify.sh --fast   # format, build, unit only
```

There is no CI: each feature is verified locally with `tools/verify.sh`, then committed.

Prerequisites: `tools/check-prereqs.sh`. Legacy app tooling: `tools/legacy/legacy.sh`.
