# Deploying Dib4t (.NET) on the NAS

Runbook for PLAN.md §10 Phase 6 (the last three steps) and §12. Everything here is done **on site** by the owner:
the NAS (`192.168.2.10`) and the label printers are not reachable from the development network (§5.1).
The legacy app (containers, ports 4000–4002, its database) is **never stopped or changed** by any step (C10).

| Step | What | PLAN.md |
|---|---|---|
| 0 | On-site check N1 (CPU, memory, disk, test start of mongo:9.0.8) | §5.1 N1 |
| 1 | Build the image on the development machine and copy it to the NAS | §12 |
| 2 | Prepare the folder, `.env` and keys on the NAS | §12, §4.6 |
| 3 | Start the new app **with NAS folders and printers off** (pilot) | §4.7, N4 |
| 4 | Import a fresh backup of the old app; pilot users try the new app | §4.7 |
| 5 | On-site checks N2 (NAS folders) and N3 (labels) | §5.1 N2, N3 |
| 6 | Switch-over | §10 Phase 6 |
| – | Rollback | §12 |

Files in this folder: `docker-compose.yml` (the two production containers), `dib4t.env.example` (the settings, to copy
to `.env`), `check-nas.sh` (step 0).

## 0. Check N1 on the NAS

Copy `check-nas.sh` to the NAS and run it there as an administrator (SSH):

```sh
sh check-nas.sh /share/<backup folder>/dib4t
```

It checks the CPU (x86-64 with **AVX**: MongoDB 9.0 cannot run without it), free memory (~1.5 GB for the two new
containers), free disk, the backup folder and its owner, that port 3010 is free, and starts a throwaway `mongo:9.0.8`
next to the running 4.1.4 (removed afterwards). It never touches the legacy containers. **All PASS** (WARNs read and
understood) → go on. Any FAIL → stop and send the output.

## 1. Build and copy the image (development machine)

```sh
tools/verify.sh                                        # all green first
docker build --platform linux/amd64 -t dib4t-dotnet:1.0.0 .
docker save dib4t-dotnet:1.0.0 | gzip > dib4t-dotnet-1.0.0.tar.gz
# if the NAS has no internet access, also: docker pull --platform linux/amd64 mongo:9.0.8 && docker save mongo:9.0.8 | gzip > mongo-9.0.8.tar.gz
```

Copy `dib4t-dotnet-1.0.0.tar.gz` and this `deploy/` folder to the NAS (e.g. `/share/Container/dib4t/`), then on the NAS:

```sh
cd /share/Container/dib4t
docker load -i dib4t-dotnet-1.0.0.tar.gz               # (and mongo-9.0.8.tar.gz if copied)
```

## 2. Folder, settings and keys (NAS)

```sh
mkdir -p /share/<backup folder>/dib4t
chown 1654 /share/<backup folder>/dib4t                # the app runs as uid 1654, never as root
cp dib4t.env.example .env && chmod 600 .env
openssl rand -hex 32                                   # paste as Jwt__Key in .env
```

Fill in `.env`: `DIB4T_BACKUP_DIR` (the folder above), `Jwt__Key`, the `Nas__*` SSH settings (same user as the old
app; **rotate that password first**: the legacy repository has it committed, §3.2) and `Nas__HostFingerprint`:

```sh
ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub       # on the NAS: copy the SHA256:… part
```

Keep `Nas__Enabled=false` and `LabelPrinter__Enabled=false` for now. `.env` holds secrets: never commit or e-mail it.

## 3. Start (pilot: NAS folders and printers off)

```sh
docker compose up -d
docker compose ps                                      # both "healthy" (dib4t-app after ~30 s: its first /health check)
docker compose logs dib4t-app                           # Production shows warnings and errors only: expect at most the
                                                       # Nas__HostFingerprint warning while it is empty
```

Open `http://192.168.2.10:3010` and sign in with the administrator the app seeded on its empty database (the legacy
default administrator, PLAN.md §7.2; its password is the legacy one, so do step 4 right away: the restore replaces
the users with the old app's). Definições → Registos must list the startup and, after a minute, a line
"Scheduled backup finished: dib4t-scheduled-….dibbak" (the catch-up of the first start); that file is now in the backup folder.

## 4. Import a fresh backup; pilot

1. Old app (`:4000`) → Definições → Base de dados → "Transferir Backup" (`dib4t-backup-….dibbak`).
2. New app (`:3010`) → Definições → Base de dados → "Restaurar Backup" with that file. The result dialog must say the verification
   found **no differences** (collections, counts, every document's checksum, indexes). Users and passwords are the
   old app's from now on.
3. Pilot users try the new app on this copy. **Daily work stays in the old app**: what is typed in the new app during
   the pilot is thrown away at the switch-over (§4.7). Report differences to the developer with the page, the record
   and a screenshot.
4. Repeat 1–2 whenever the pilot wants fresher data.

## 5. Checks N2 and N3 (with a test client/budget)

These need the NAS folders and printers **on**, so do them outside working hours, in one session, and switch them off
again afterwards (or do them right at the switch-over, step 6.4):

1. In `.env`: `Nas__Enabled=true`, `LabelPrinter__Enabled=true`; `docker compose up -d` (recreates only the app).
2. **N2** (folders, `/share/Orçamentos` and `/share/Obras`): with a test client, create a budget, clone it, rename
   revision 0, create a job from it. After each step compare the folders with what the old app makes for the same steps
   (same names, same place; the job moves `Documentos` and `Geometria`). Definições → Registos, category `Nas`, lists
   every command sent and its result.
3. **N3** (labels): "Imprimir" on that job with both templates (Produção, Maquinação) ticked. Both printers print,
   accented text (ç, ã, é…) is right. Category `Printer` in Registos lists every label sent.
4. Delete the test client/budget/job and its folders as you would in the old app.
5. Back to the pilot: `Nas__Enabled=false`, `LabelPrinter__Enabled=false`, `docker compose up -d`.

Record the result of N2 and N3 (date, OK or what differed) in PLAN.md §5.1.

## 6. Switch-over

1. Announce the time; everyone stops working in the old app.
2. Old app → download the **final** backup. Keep this file (it is the rollback point).
3. New app → restore it; the verification must show no differences.
4. In `.env`: `Nas__Enabled=true`, `LabelPrinter__Enabled=true`; `docker compose up -d`. Check Registos: no errors
   from `Nas` or `Printer` on the first budget/job of the day.
5. Users use `http://192.168.2.10:3010` from now on. The old app stays installed and unchanged; by agreement nobody
   works in it any more (read-only by agreement, no technical change).
6. Next morning: the backup folder holds a `dib4t-scheduled-<date>T…Z.dibbak` made at 03:00 Lisbon time (the name is in UTC:
   `T02-00` in summer, `T03-00` in winter), and Registos (category `Jobs`) shows "Scheduled backup finished".

## Rollback

Users go back to the old app, which was never changed: it still has the data of the final backup (step 6.2). Work done
in the new app since then is **not** in the old app and has to be typed in again there; the new app's backups (its
download, the daily `dib4t-scheduled-*` files) keep it. To remove the new app: `docker compose down` (keeps its
volumes), `docker compose down -v` (also deletes its database and log store).

## Day to day

| What | Where |
|---|---|
| Daily backup | `DIB4T_BACKUP_DIR`: `dib4t-scheduled-<UTC time>.dibbak`, 03:00 Lisbon, at most 5: with 5 already there the new one is written and the oldest deleted (`Backup__Keep`). A day missed (NAS or app off) is made up at the next start. A restore keeps its own `dib4t-pre-restore-*` copy of the database it replaced (newest 5). Files you put in the folder yourself are never deleted. |
| Restore one of those | Definições → Base de dados → "Restaurar Backup" with the `.dibbak` file. |
| Health | `docker compose ps` or the NAS's container UI: `dib4t-app` **healthy** while the app and its database answer (`GET /health`, checked every 30 s); **unhealthy** after 3 failed checks in a row (~1.5 min). Unhealthy does not restart anything: look at `docker compose logs dib4t-app` ("Health check mongo … Unhealthy" names the reason) and at `dib4t-db`. A crashed app is restarted by Docker (`restart: unless-stopped`). |
| Logs | Definições → Registos (one month kept, cleanup at 02:00); `docker compose logs dib4t-app` shows only warnings and errors. |
| Update to a new version | Step 1 with the new tag, `DIB4T_VERSION` in `.env`, `docker compose up -d`. The database and logs stay. |
| Everyone signed out / token leaked | Change `Jwt__Key`, `docker compose up -d`. |
