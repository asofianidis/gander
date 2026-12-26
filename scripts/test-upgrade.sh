#!/usr/bin/env bash
# Tests upgrade.sh on a throwaway copy of the last commit. Needs Docker and a free port 8080.
set -euo pipefail

source=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
work=$(mktemp -d)
export COMPOSE_PROJECT_NAME=gander-upgrade-test
# Not the published name, so that this leaves a real installation's image alone.
printf 'services:\n  gander:\n    image: gander-upgrade-test\n' > "$work/override.yaml"
export COMPOSE_FILE=compose.yaml:$work/override.yaml

cleanup() {
  cd "$work/server" 2>/dev/null && docker compose down -v --rmi local >/dev/null 2>&1
  docker image rm gander:previous-gander-upgrade-test >/dev/null 2>&1
  rm -rf "$work"
  return 0
}
trap cleanup EXIT

commit() { git -C "$work/origin" -c user.name=Test -c user.email=test@example.com commit -qam "$1"; }
signed_up() { curl --retry 20 --retry-delay 1 --retry-all-errors -fsS http://localhost:8080/api/auth/status | grep -q '"needsSetup":false'; }
stopped_upgrading() { for _ in {1..120}; do [ -d .git/gander-upgrade.lock ] || return 0; sleep 1; done; return 1; }
fail() { echo "FAILED: $*" >&2; exit 1; }

git clone -q "$source" "$work/origin"
git -C "$work/origin" switch -q -C main
cp "$source/scripts/upgrade.sh" "$work/origin/scripts/"
cp "$source/.gitignore" "$source/.dockerignore" "$work/origin/"
git -C "$work/origin" add -A
git -C "$work/origin" diff --cached --quiet || commit "Current scripts"
git clone -q "$work/origin" "$work/server"

cd "$work/server"
docker compose up -d --build
curl --retry 20 --retry-delay 1 --retry-all-errors -fsS -o /dev/null http://localhost:8080/api/auth/setup \
  -H 'content-type: application/json' -d '{"email":"a@example.com","name":"A","password":"correct-horse"}'

# Stands in for SSH: runs the command, which comes last, on this computer.
mkdir "$work/bin"
# shellcheck disable=SC2016 # Expanded when it runs.
printf '#!/bin/sh\nfor command; do :; done\nexec sh -c "$command"\n' > "$work/bin/ssh"
chmod +x "$work/bin/ssh"

echo "--- A version that works, from another computer"
echo 'ENV UPGRADE_TEST=new' >> "$work/origin/Dockerfile"
commit "Works"
(cd / && PATH="$work/bin:$PATH" "$source/scripts/upgrade.sh" --server test --dir "$work/server" --yes)
[ "$(git log -1 --format=%s)" = Works ] || fail "the code was not updated"
[ "$(docker compose exec -T gander printenv UPGRADE_TEST)" = new ] || fail "the new version is not running"
signed_up || fail "the data was lost"

echo "--- A version that damages the database and does not start"
echo 'ENTRYPOINT ["sh", "-c", "echo broken > /data/gander.db; exit 1"]' >> "$work/origin/Dockerfile"
commit "Does not start"
if scripts/upgrade.sh --yes; then fail "a broken version was reported as working"; fi
[ "$(git log -1 --format=%s)" = Works ] || fail "the code was not put back"
signed_up || fail "the data was not put back"

echo "--- The same, with the connection lost while it starts"
# sed quits at that line, so everything written after it fails.
scripts/upgrade.sh --yes 2>&1 | sed '/Starting the new version/q' || true
stopped_upgrading || fail "going back did not finish"
[ "$(git log -1 --format=%s)" = Works ] || fail "the code was not put back"
grep -q "old version is running again" backups/last-failure.log || fail "going back did not work"
signed_up || fail "the data was not put back"

echo "--- A backup that fails"
backups=$(ls backups/upgrade-*)
# shellcheck disable=SC2016 # Expanded when it runs.
printf '#!/bin/sh\ncase "$*" in *"tar czf"*) echo part; exit 1 ;; esac\nPATH=${PATH#*:} exec docker "$@"\n' > "$work/bin/docker"
chmod +x "$work/bin/docker"
if PATH="$work/bin:$PATH" scripts/upgrade.sh --yes; then fail "a failed backup was reported as working"; fi
[ "$(ls backups/upgrade-*)" = "$backups" ] || fail "a broken backup was kept"
[ "$(git log -1 --format=%s)" = Works ] || fail "the code was not put back"
signed_up || fail "the old version is not running"

echo "--- Two upgrades at once"
mkdir .git/gander-upgrade.lock
if scripts/upgrade.sh --yes; then fail "a second upgrade was allowed"; fi
[ -d .git/gander-upgrade.lock ] || fail "the lock of the other upgrade was removed"
rmdir .git/gander-upgrade.lock

echo "--- A version that does not build"
echo 'RUN false' >> "$work/origin/Dockerfile"
commit "Does not build"
if scripts/upgrade.sh --yes; then fail "a failed build was reported as working"; fi
[ "$(git log -1 --format=%s)" = Works ] || fail "the code was not put back"
signed_up || fail "the old version is not running"
[ ! -d .git/gander-upgrade.lock ] || fail "the lock was left behind"

echo "All upgrade tests passed."
