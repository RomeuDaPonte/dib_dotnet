#!/bin/sh
# On-site check N1 (PLAN.md §5.1), run ON THE NAS by the owner:  sh check-nas.sh [backup folder]
#
# Read-only for everything that exists: it never stops, changes or connects to the legacy containers or their data.
# It starts a throwaway mongo:9.0.8 (container "dib4t-n1-check", volume "dib4t-n1-check") next to the running
# legacy 4.1.4, pings it, and removes both. Prints PASS/WARN/FAIL per item; exit code 1 if anything FAILed.
#
# Needs: docker on the NAS, and the mongo:9.0.8 image (pulled here if missing; or "docker load" it first).

BACKUP_DIR="${1:-}"
FAILED=0
pass() { echo "PASS  $*"; }
warn() { echo "WARN  $*"; }
fail() { echo "FAIL  $*"; FAILED=1; }

echo "== Dib4t N1 check on $(hostname) ($(date)) =="

# 1. CPU: MongoDB 5.0+ needs AVX on x86-64.
arch="$(uname -m)"
[ "$arch" = "x86_64" ] && pass "architecture $arch" || fail "architecture $arch (the image is linux/amd64)"
if grep -q -m1 -w avx /proc/cpuinfo; then
  pass "CPU has AVX ($(grep -m1 'model name' /proc/cpuinfo | cut -d: -f2 | sed 's/^ *//'))"
else
  fail "CPU has no AVX: mongo:9.0.8 cannot run here (PLAN.md §13, first risk)"
fi

# 2. Memory: the new app needs about 1.5 GB (database 1 GB + app 512 MB, PLAN.md §12).
avail_mb="$(awk '/MemAvailable/ { print int($2 / 1024) }' /proc/meminfo)"
total_mb="$(awk '/MemTotal/ { print int($2 / 1024) }' /proc/meminfo)"
if [ "${avail_mb:-0}" -ge 1536 ]; then
  pass "memory available ${avail_mb} MB of ${total_mb} MB (needs ~1536 MB)"
elif [ "${avail_mb:-0}" -ge 1024 ]; then
  warn "memory available ${avail_mb} MB of ${total_mb} MB: below the ~1536 MB of the limits; lower mem_limit / cache only after a look at real use"
else
  fail "memory available ${avail_mb} MB of ${total_mb} MB (needs ~1536 MB)"
fi

# 3. Disk: Docker's data root (database + log store, a few GB at most) and the backup folder.
docker_root="$(docker info --format '{{.DockerRootDir}}' 2>/dev/null)"
if [ -z "$docker_root" ]; then
  fail "docker does not answer (is Container Station running? run as admin)"
else
  free_mb="$(df -Pm "$docker_root" | awk 'NR == 2 { print $4 }')"
  [ "${free_mb:-0}" -ge 5120 ] && pass "disk free under $docker_root: ${free_mb} MB" || warn "disk free under $docker_root: ${free_mb} MB (keep >= 5 GB: database, 2 GB log store cap)"
fi
if [ -n "$BACKUP_DIR" ]; then
  if [ -d "$BACKUP_DIR" ]; then
    free_mb="$(df -Pm "$BACKUP_DIR" | awk 'NR == 2 { print $4 }')"
    owner="$(stat -c %u "$BACKUP_DIR" 2>/dev/null)"
    pass "backup folder $BACKUP_DIR exists, ${free_mb} MB free"
    [ "$owner" = "1654" ] && pass "backup folder owned by uid 1654 (the app's user)" \
      || warn "backup folder owned by uid ${owner:-?}, not 1654: run  chown 1654 '$BACKUP_DIR'  (or the scheduled backups fail)"
  else
    warn "backup folder $BACKUP_DIR does not exist yet: mkdir -p '$BACKUP_DIR' && chown 1654 '$BACKUP_DIR'"
  fi
fi

# 4. The legacy stack is running (only listed, never touched).
echo "--  running containers (legacy must stay as it is):"
docker ps --format '      {{.Names}}  {{.Image}}  {{.Status}}  {{.Ports}}' 2>/dev/null
if docker ps --format '{{.Ports}}' 2>/dev/null | grep -q ':3010->'; then
  fail "port 3010 is already published by a container"
elif command -v netstat >/dev/null 2>&1 && netstat -tln 2>/dev/null | grep -q ':3010 '; then
  fail "port 3010 is already in use on the NAS"
else
  pass "port 3010 is free"
fi

# 5. Test start of mongo:9.0.8 on a throwaway volume, next to the running 4.1.4.
if [ -n "$docker_root" ]; then
  docker image inspect mongo:9.0.8 >/dev/null 2>&1 || { echo "--  pulling mongo:9.0.8"; docker pull --platform linux/amd64 mongo:9.0.8 >/dev/null; }
  docker rm -f dib4t-n1-check >/dev/null 2>&1
  if docker run -d --name dib4t-n1-check --platform linux/amd64 -v dib4t-n1-check:/data/db \
       mongo:9.0.8 --wiredTigerCacheSizeGB 0.25 >/dev/null; then
    ok=""
    i=0
    while [ $i -lt 60 ]; do
      ok="$(docker exec dib4t-n1-check mongosh --quiet --eval 'db.adminCommand({ping:1}).ok + " " + db.version()' 2>/dev/null)"
      case "$ok" in 1\ *) break ;; esac
      if [ "$(docker inspect -f '{{.State.Running}}' dib4t-n1-check 2>/dev/null)" != "true" ]; then break; fi
      sleep 1; i=$((i + 1))
    done
    case "$ok" in
      1\ *) pass "mongo:9.0.8 starts and answers (version ${ok#1 })" ;;
      *) fail "mongo:9.0.8 did not start; its last log lines:"; docker logs --tail 15 dib4t-n1-check 2>&1 | sed 's/^/      /' ;;
    esac
  else
    fail "could not start mongo:9.0.8"
  fi
  docker rm -f dib4t-n1-check >/dev/null 2>&1
  docker volume rm dib4t-n1-check >/dev/null 2>&1
  echo "--  throwaway container and volume removed"
fi

echo "== $( [ $FAILED = 0 ] && echo 'N1 passed' || echo 'N1 FAILED: do not deploy; send this output' ) =="
exit $FAILED
