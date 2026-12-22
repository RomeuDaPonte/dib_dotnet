# Deploying Dib4t (.NET) on the NAS

How to install the new app on the NAS (`192.168.2.10`, QNAP QTS) next to the old app, and how to install later
versions. The old app (its containers, ports 4000–4002 and its MongoDB 4.1.4) is **never stopped or changed** by any
step here. PLAN.md §10 Phase 6 and §12 hold the background.

Files in this folder:

| File | What it is |
|---|---|
| `docker-compose.yml` | The two containers of the new app: `dib4t-db` (MongoDB 9.0.8) and `dib4t-app`. |
| `dib4t.env.example` | Every setting, as a template for `.env`. |
| `check-nas.sh` | Check N1 (CPU, memory, disk, MongoDB test start). Already passed. |
| `.env` | Your filled-in settings. **Never committed** (`.gitignore`): it holds the keys. |

Contents: [1. The values](#1-the-values-for-env) · [2. Create .env](#2-create-env-on-the-pc) ·
[3. Backup folder](#3-the-backup-folder) · [4. Images](#4-the-images) · [5. Start](#5-start) ·
[6. Opening the app](#6-opening-the-app) · [7. Import the old app's data](#7-import-the-old-apps-data) ·
[8. Checks N2 and N3](#8-checks-n2-and-n3) · [9. Switch-over](#9-switch-over) · [10. New versions](#10-deploying-a-new-version) ·
[11. Troubleshooting](#11-troubleshooting) · [Rollback](#rollback)

On the NAS every command runs in an SSH session as an administrator, in the app's folder (here
`/share/Container/dib4t`). Use your own paths where they differ.

## 1. The values for .env

| `.env` key | Value | How to get it |
|---|---|---|
| `DIB4T_VERSION` | e.g. `1.0.0` | The **tag** of the app image loaded on the NAS: `docker images` lists `<name>  <tag>`. The name must be `dib4t-dotnet` (see [4](#4-the-images)). |
| `DIB4T_PORT` | e.g. `3010` | The NAS port of the app (any free port). Inside the container the app always listens on 3010. Free = `docker ps --format '{{.Ports}}' \| grep ':<port>->'` and `netstat -tln \| grep ':<port> '` print nothing. Avoid 4000–4002 (old app), 8080 and 443 (QTS). Users open `http://<NAS IP>:<DIB4T_PORT>` ([6](#6-opening-the-app)). |
| `DIB4T_BACKUP_DIR` | e.g. `/share/DIB4TwebApp/Backup_BD` | A folder on a NAS share, writable by the container's user ([3](#3-the-backup-folder)). Always under `/share`: outside it is the NAS system area, partly rebuilt at every restart. |
| `Jwt__Key` | 64 hex characters | Generate once (PowerShell below, or `openssl rand -hex 32` on the NAS). Changing it later signs everyone out. |
| `Nas__Host` | `192.168.2.10` | The NAS IP: QTS Control Panel → Network & Virtual Switch, or `ip -4 addr show`. |
| `Nas__Port` | `22` | QTS Control Panel → Network & File Services → Telnet / SSH. |
| `Nas__UserName` | the NAS account | The same account the old app uses for the budget/job folders (in the old app's configuration). |
| `Nas__Password` | its password | The current password. It is committed in the old app's repository: change it on switch-over day ([9](#9-switch-over)). Changing it earlier stops the old app creating folders. |
| `Nas__HostFingerprint` | `SHA256:…` | From a PC: `ssh-keyscan -t ed25519 192.168.2.10 \| ssh-keygen -lf -`, or the "ED25519 key fingerprint is SHA256:…" line of a first `ssh` login. On the NAS: `ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub`. Empty = any key accepted, with a warning in the log. |
| `Nas__Enabled` | `false`, then `true` | `false` while users still work in the old app; `true` from the switch-over (see below). |
| `LabelPrinter__Enabled` | `false`, then `true` | Same as `Nas__Enabled`. |

Not in `.env`: the database address (set in `docker-compose.yml`), the label printers' addresses (stored in the
database, Definições → Impressoras, they arrive with the old app's backup) and the backup schedule (every day at 03:00
Europe/Lisbon, newest 5 kept; `Backup__Keep` and `Backup__Schedule__At` in the example file change that).

**Why `Nas__Enabled` and `LabelPrinter__Enabled` stay `false` until the switch-over.** During the pilot the new app
works on a *copy* of the old app's data, while real work goes on in the old app, and both would act on the **same real
folders** in `/share/Orçamentos` and `/share/Obras`. With `true`, a test budget would create real folders, both apps
would hand out the same budget numbers for different budgets (same folder path), creating a job would move the real
`Documentos` and `Geometria` folders, and labels for test jobs would be printed. With `false` the app only logs each
folder command and label it would send (Definições → Registos, categories Nas and Printer). Set them `true` briefly for
checks N2/N3, and for good at the switch-over. Going straight to the switch-over without a pilot: `true` from the start.

## 2. Create .env (on the PC)

`.env` is filled in on the PC and uploaded to the NAS, next to `docker-compose.yml`.

1. Copy the template: `Copy-Item dib4t.env.example .env` in PowerShell. In Explorer, first turn on View → Show →
   File name extensions, or Windows saves it as `.env.txt`.
2. Open `.env` in VS Code or Notepad++ and fill in the values of section 1.
3. `Jwt__Key`: generate it in PowerShell and paste the 64 characters:
   ```powershell
   $b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); -join ($b | % { $_.ToString('x2') })
   ```
4. Save with **LF** line endings (VS Code: `LF`/`CRLF` in the status bar; Notepad++: Edit → EOL Conversion → Unix).
   With CRLF every value ends in an invisible character: the image tag is not found
   ("pull access denied for dib4t-dotnet"), and the password and key do not match.
5. Upload `.env` to `/share/Container/dib4t` (File Station, the shared folder, or
   `scp .env <admin user>@192.168.2.10:/share/Container/dib4t/`). Then delete the PC copy, or keep it only in a safe
   place: it holds the secrets.

On the NAS:

```sh
cd /share/Container/dib4t
chmod 600 .env                         # only your account may read it
ls -la .env                            # -rw-------  (a name starting with a dot is hidden from a plain ls)
grep -c "$(printf '\r')" .env          # must print 0 (LF line endings); fix with: sed -i 's/\r$//' .env
docker compose config -q               # prints nothing when the settings are valid
```

## 3. The backup folder

The app runs inside its container as user **1654** (the `app` user of Microsoft's .NET image, `USER $APP_UID` in the
`Dockerfile`), whatever NAS account starts it. Your own NAS account (e.g. uid 1010) being able to write to the folder
proves nothing for the app. Give user 1654 the right to write:

```sh
ls -ldn /share/DIB4TwebApp/Backup_BD          # third column = owner's number; 1654 = nothing to do
sudo chown 1654 /share/DIB4TwebApp/Backup_BD  # "Operation not permitted" without sudo (only root may change an owner)
```

- `chown` still refused as root: `df -T <folder>` must show `ext4` or `btrfs`. A USB disk (`exfat`, `ntfs`, `vfat`)
  or a network folder (`cifs`, `nfs`) has no Linux owners: use a folder on an internal disk.
- Last resort, for that one folder: `sudo chmod 777 <folder>` (then every NAS user may change or delete the backups).
- QTS "Advanced Folder Permissions" or Windows ACLs on the share can still block the container: use a share without them.

Check from inside the container, once it runs ([5](#5-start)):

```sh
docker compose exec dib4t-app sh -c 'id; touch /app/backups/test && echo WRITE-OK && rm /app/backups/test'
```

Copy the backups **off the NAS** regularly (Hybrid Backup Sync, another machine, the cloud): a NAS failure takes the
folder with it.

## 4. The images

**App image.** It is not in any online registry: it is loaded from the file built on the development machine.

```sh
# development machine (tools/verify.sh green first)
docker build --platform linux/amd64 -t dib4t-dotnet:1.0.0 .
docker save dib4t-dotnet:1.0.0 | gzip > dib4t-dotnet-1.0.0.tar.gz

# NAS, after copying the file into /share/Container/dib4t
docker load -i dib4t-dotnet-1.0.0.tar.gz       # must end with "Loaded image: dib4t-dotnet:1.0.0"
docker image inspect dib4t-dotnet:1.0.0 --format '{{.Os}}/{{.Architecture}}'   # linux/amd64
```

`docker-compose.yml` uses the image `dib4t-dotnet:<DIB4T_VERSION>`. An image loaded under another name or tag gets that
name with `docker tag` (no copy, a second name for the same image):

```sh
docker images                                   # find its name and tag
docker tag <its name>:<its tag> dib4t-dotnet:1.0.0
# "Loaded image ID: sha256:..." (saved without a name):  docker tag sha256:<id> dib4t-dotnet:1.0.0
```

Without the right name, `docker compose up -d` tries to download it and fails with
"pull access denied for dib4t-dotnet, repository does not exist".

**Database image (`mongo:9.0.8`).** It needs no settings: no password, no port, nothing in `.env`.
`docker-compose.yml` defines it completely (1 GB memory limit, data in the Docker volume `dib4t-db-data`, a health
check, no port on the NAS: only the app reaches it). The NAS has internet access, so:

```sh
docker images mongo              # mongo 9.0.8 listed? The N1 check usually pulled it already
docker pull mongo:9.0.8          # only if not listed; "docker compose up -d" also pulls it by itself
```

Run these on the NAS (in SSH), not on the PC: a pull on the PC puts the image in the PC's Docker.
The app creates its database `dib4t` with the default data at its first start; [7](#7-import-the-old-apps-data)
fills it. The data survives restarts and new versions; only `docker compose down -v` deletes it.
To look inside: `docker compose exec dib4t-db mongosh dib4t`.

## 5. Start

```sh
cd /share/Container/dib4t
docker compose up -d
docker compose ps                # after about a minute: both "healthy"; dib4t-app shows 0.0.0.0:<DIB4T_PORT>->3010/tcp
curl -s -w ' %{http_code}\n' http://127.0.0.1:<DIB4T_PORT>/health    # Healthy 200
```

`docker compose logs dib4t-app` shows only warnings and errors. Expected and harmless at every start:
"Storing keys in a directory '/home/app/.aspnet/DataProtection-Keys'…" and "No XML encryptor configured" (ASP.NET's own
keys; the app's logins use `Jwt__Key`). Once, at the first start: "Slow Mongo insert dib4t.prices".

Within a minute of the first start the backup folder holds `dib4t-scheduled-<UTC time>.dibbak` (the catch-up backup).
Definições → Registos (category Jobs) shows "Scheduled backup finished: …"; the console log shows nothing when it
succeeds.

## 6. Opening the app

Users open **`http://<NAS IP>:<DIB4T_PORT>`**: plain HTTP by IP, like the old app (ADR-0001). For example, with the NAS
at `192.168.2.10` and `DIB4T_PORT=3010`: `http://192.168.2.10:3010`. Allow that port in the QTS firewall (QuFirewall)
if it is on. Nothing else to set up: no certificate, no reverse proxy.

The .NET runtime in the browser checks for `crypto.subtle`, which browsers only offer over `https://` or on
`localhost`. Over plain HTTP the app's page puts a stand-in in its place (`src/Dib4t.Server/Components/App.razor`), so
the app starts on any address.

### Optional: HTTPS through the QTS reverse proxy

Not needed. Only if you want HTTPS anyway (no change to the app or the image): QTS → Control Panel → Network & File
Services → Network Access → **Reverse Proxy** → Add:

| Field | Value |
|---|---|
| Source protocol / host / port | `HTTPS` / `*` (or the NAS IP) / a free port, e.g. `8443` |
| Destination protocol / host / port | `HTTP` / `127.0.0.1` / `<DIB4T_PORT>` |

Users then open `https://192.168.2.10:8443`. Allow that port in the QTS firewall (QuFirewall) if it is on.

**Certificate.** The proxy uses the NAS certificate (Control Panel → Security → SSL Certificate & Private Key):

- the NAS's self-signed certificate: each browser shows a security warning once, users accept it ("Advanced" →
  "Continue"); test on one PC that the app starts after that;
- a trusted certificate, no warning: Let's Encrypt through myQNAPcloud (needs a domain name for the NAS), or your own
  certificate installed on every PC and phone.

**Check after setting it up:** sign in, open a budget and a job, and do one restore through `https://…:8443`
([7](#7-import-the-old-apps-data)): the restore uploads a large file, and a proxy limit on the upload size would show
here (error 413).

## 7. Import the old app's data

1. Old app (`http://192.168.2.10:4000`) → Definições → Base de Dados → **Transferir Backup** (`dib4t-backup-….dibbak`).
2. New app (`http://192.168.2.10:<DIB4T_PORT>`) → sign in with the old app's default administrator (seeded on the empty
   database) → Definições → Base de Dados → **Restaurar Backup** with that file. Before replacing anything the app keeps
   its current database as `dib4t-pre-restore-….dibbak` in the backup folder.
3. The result dialog must report **no differences** (collections, counts, every document's checksum, indexes). Any
   difference: stop and send the dialog's text to the developer.
4. Sign in again with your old-app login: users and passwords are the old app's from now on.
5. Pilot: users try the new app on this copy; **daily work stays in the old app** (what is typed in the new app is thrown
   away at the switch-over). Repeat 1–3 whenever the pilot wants fresher data.

## 8. Checks N2 and N3

Need folders and printers **on**: outside working hours, one session, with a test client. Can also be done at the
switch-over instead ([9](#9-switch-over), step 5).

1. `.env`: `Nas__Enabled=true`, `LabelPrinter__Enabled=true`; `docker compose up -d` (recreates only the app).
2. **N2** (folders in `/share/Orçamentos` and `/share/Obras`): create a budget, clone it, rename revision 0, create a job
   from it. After each step compare with what the old app makes (same names, same place; the job moves `Documentos` and
   `Geometria`). Registos, category Nas, lists every command and its result. "host SHA256:… refused" = the fingerprint
   in `.env` is not the key the NAS offered: the line names the one received; compare with `ls /etc/ssh/*.pub`.
3. **N3** (labels): "Imprimir etiquetas" on that job with Produção and Maquinação ticked. Both printers print, accented
   letters (ç, ã, é…) are right. Registos, category Printer, lists every label.
4. Delete the test client, budget, job and their folders as in the old app.
5. Back to `Nas__Enabled=false`, `LabelPrinter__Enabled=false`, `docker compose up -d`.

Record the result (date, OK or what differed) in PLAN.md §5.1.

## 9. Switch-over

1. Announce the time; everyone stops working in the old app.
2. Old app → **Transferir Backup**: the final backup. Keep it safe (also copy it to the backup folder): the rollback point.
3. New app → **Restaurar Backup** with it; the verification must show no differences.
4. New NAS password, folders and printers on:
   1. QTS → Control Panel → Users → the `Nas__UserName` account → Change password.
   2. `.env`: `Nas__Password=<new>`, `Nas__Enabled=true`, `LabelPrinter__Enabled=true`.
   3. `docker compose up -d`; `docker compose ps`: both healthy.
5. N2 and N3 if not done during the pilot ([8](#8-checks-n2-and-n3), steps 2–4).
6. Users use `http://192.168.2.10:<DIB4T_PORT>` from now on. The old app stays installed and unchanged; by agreement nobody
   works in it.
7. First day: Registos shows no errors in categories Nas or Printer.
8. Next morning: a new `dib4t-scheduled-<date>T03-00-…Z.dibbak` in the backup folder (the name is in UTC: `T03-00` in
   winter, `T02-00` in summer) and "Scheduled backup finished" in Registos (category Jobs).

## 10. Deploying a new version

Only the app container changes; the database, logs, backups and `.env` stay. About a minute without the app: do it
outside working hours. Example: 1.0.0 → 1.1.0.

1. Development machine: set `<Version>` in `Directory.Build.props`, run `tools/verify.sh`, then build and save with the
   new tag ([4](#4-the-images)): `dib4t-dotnet:1.1.0` → `dib4t-dotnet-1.1.0.tar.gz`. Read the version's notes in
   PLAN.md: a new setting or a change to `docker-compose.yml` is listed there.
2. New app → **Transferir Backup**: a safety copy.
3. NAS:
   ```sh
   cd /share/Container/dib4t
   docker load -i dib4t-dotnet-1.1.0.tar.gz
   # only if the version says so: copy the new docker-compose.yml, add new settings to .env (never replace .env)
   sed -i 's/^DIB4T_VERSION=.*/DIB4T_VERSION=1.1.0/' .env
   docker compose up -d
   docker compose ps                     # dib4t-app healthy
   ```
4. Registos shows "Dib4t 1.1.0 starting (Production)"; open a budget and a job.
5. After a few days without problems: `docker image rm dib4t-dotnet:1.0.0` and delete its `.tar.gz`. Until then it is
   the way back: `DIB4T_VERSION=1.0.0`, `docker compose up -d` (plus the safety backup of step 2 if the version's notes
   say it changed stored data).

## 11. Troubleshooting

| Symptom | Cause and fix |
|---|---|
| `pull access denied for dib4t-dotnet, repository does not exist` | No image `dib4t-dotnet:<DIB4T_VERSION>` on the NAS: not loaded, loaded under another name (`docker tag`, [4](#4-the-images)), or `.env` has CRLF line endings ([2](#2-create-env-on-the-pc)). |
| Blank page; browser console: "This engine doesn't support crypto.subtle" | The browser still has a page from an image built before plain HTTP worked: load the new image ([10](#10-deploying-a-new-version)), then reload with Ctrl+F5. |
| Page does not load at all | `docker compose ps` (healthy? which port?), then `curl http://127.0.0.1:<DIB4T_PORT>/health` on the NAS. Healthy there: check the address (`http://`, `DIB4T_PORT`) and the QTS firewall. From a PC: `Test-NetConnection 192.168.2.10 -Port <DIB4T_PORT>`. |
| "Scheduled backup to /app/backups failed … Access to the path … is denied" | User 1654 cannot write to the backup folder ([3](#3-the-backup-folder)). After fixing it: `docker compose restart dib4t-app` (the missed backup is made at start). Old errors stay in `docker compose logs`: use `--since 2m`. |
| `dib4t-app` unhealthy | Its database does not answer: `docker compose logs dib4t-app` ("Health check mongo … Unhealthy" names the reason), `docker compose ps dib4t-db`. Unhealthy restarts nothing: `docker compose restart dib4t-app`. A crash is restarted by Docker. |
| Change the app's port | `DIB4T_PORT` in `.env`, `docker compose up -d` (and the destination port of the reverse proxy rule, if you use one). |
| Everyone signed out / a token leaked | New `Jwt__Key` in `.env`, `docker compose up -d`. |
| Restore a backup | Definições → Base de Dados → Restaurar Backup with a `.dibbak` file; check the verification result. |
| Logs | Definições → Registos (one month kept, cleanup at 02:00; ~1.25 GB for a month, never over 2 GB). |
| Stop / start the new app | `docker compose stop` / `docker compose start`. The old app is not affected. |

## Rollback

Users go back to the old app at `:4000`, which was never changed and holds the data of the final backup. Work done in
the new app since then has to be typed in again there; the new app's backups keep it. After the password change the old
app cannot reach the NAS folders: give it the new password in its configuration, or set the old one back in QTS.
`docker compose down` stops the new app and keeps its database and logs; `docker compose down -v` also deletes them.


Resumo feito por Romeu:
Alterar a versão, tag </Version>. No ficheiro Directory.Build.props, que está no root

Criar o tar file com versão:
docker build -t dib4t-dotnet:1.1.1 .

Salvar o tar file
docker image save -o dib4t-dotnet-1.1.1.tar dib4t-dotnet:1.1.1

Copiar o tar file para o NAS: exemplo de como copiar para o NAS:
scp dib4t-dotnet-1.1.1.tar webapp@192.168.2.10:/share/DIB4TwebApp

Entrar no Nas por SSH e copiar para o container station
/share/CACHEDEV1_DATA/.qpkg/container-station/bin/docker load -i /share/DIB4TwebApp/dib4t-dotnet-1.1.1.tar

Atualizar a versão no ficheiro .env
sed -i 's/^DIB4T_VERSION=.*/DIB4T_VERSION=1.1.1/' .env

Verificar se a nova versão foi atualizada
grep DIB4T_VERSION .env        # should show DIB4T_VERSION=1.1.1

Atualiza o container, o que faz com que a app atualize também
docker compose up -d           # recreates dib4t-app with the new image

Verifica o estado do container. 
docker compose ps              # wait for dib4t-app to show "healthy"