#!/usr/bin/env bash
# Upgrades Gander, on this computer or on a server over SSH, and goes back if the new version does not start.
# shellcheck disable=SC2329 # The trap uses most of the functions.
set -euo pipefail

usage() {
  cat <<'USAGE'
Usage: scripts/upgrade.sh [options]

  --server USER@HOST   Upgrade Gander on this server, over SSH. Also takes a name from your
                       SSH settings. Without it, Gander is upgraded on this computer.
  --key FILE           Private key for SSH (default: from your SSH settings)
  --dir DIR            Folder with compose.yaml (default: /opt/gander on a server, otherwise
                       the folder this script is in)
  --yes                Do not ask before upgrading
  --help               Show this

Gets the latest code for the current branch, builds it, backs up the data and restarts Gander.
If the new version does not start, the old version and its data are put back.
Backups go to the backups folder, which keeps the last 5.
USAGE
}

die() { echo "Error: $*" >&2; exit 1; }
step() { echo; echo "==> $*"; }

server="" key="" dir="" yes="" stage="" container="" old_commit="" old_image="" image_name="" project="" data="" backup="" lock=""
git=(git)

# Runs a command in the old version's image, with the data but without the app.
with_data() { docker run --rm -i -v "$data:/data" "$@"; }

is_healthy() { docker compose exec -T gander dotnet Gander.Api.dll healthcheck </dev/null >/dev/null 2>&1; }

wait_until_healthy() {
  local tries=0 id
  until is_healthy; do
    tries=$((tries + 1))
    [ "$tries" -lt 90 ] || return 1
    # It crashes on every start, so there is nothing to wait for.
    id=$(docker compose ps -aq gander) || return 1
    [ -n "$id" ] && [ "$(docker inspect -f '{{.RestartCount}}' "$id")" -lt 4 ] || return 1
    sleep 2
  done
}

restore_code() {
  "${git[@]}" reset -q --keep "$old_commit" && docker tag "$old_image" "$image_name"
}

restore_script='rm -f /data/gander.db* && tar xzf - -C /data'
restore_data() {
  # Checked first, because the next command deletes the database.
  gzip -t "$backup" && with_data --entrypoint sh "$old_image" -c "$restore_script" < "$backup"
}

# Not with compose, which cannot do it if the new compose.yaml has a mistake.
stop_gander() {
  local ids
  ids=$(docker ps -aq --filter "label=com.docker.compose.project=$project" --filter label=com.docker.compose.service=gander) || return 1
  # shellcheck disable=SC2086 # One argument per container.
  [ -z "$ids" ] || docker stop $ids >/dev/null
}

# What go_back does, to run by hand if it could not.
manual_steps() {
  echo "Gander could not go back by itself. Fix what is wrong above, such as a full disk, and run these commands,"
  [ "$(id -u)" -ne 0 ] || echo "as root (sudo -i),"
  echo "in this order:"
  printf '  cd %q\n' "$PWD"
  if [ "$stage" = start ]; then
    echo "  docker compose stop gander"
    printf '  docker run --rm -i -v %q:/data --entrypoint sh %s -c "%s" < %q\n' "$data" "$old_image" "$restore_script" "$backup"
  fi
  printf '  '; printf '%q ' "${git[@]}"; echo "reset --keep $old_commit"
  printf '  docker tag %s %q\n' "$old_image" "$image_name"
  [ "$stage" = build ] || echo "  docker compose up -d --no-build"
}

go_back() {
  case "$stage" in
    build) restore_code ;;
    backup)
      rm -f "$backup.partial"
      restore_code && docker start "$container" >/dev/null && wait_until_healthy
      ;;
    start)
      echo "The last log lines of the new version:"
      docker compose logs --no-color --tail 40 gander
      echo
      stop_gander && restore_data && restore_code && docker compose up -d --no-build && wait_until_healthy
      ;;
  esac
}

release_lock() { [ -z "$lock" ] || rmdir "$lock" 2>/dev/null || true; }

go_back_and_report() {
  trap '' HUP INT TERM PIPE
  local result=0
  if go_back; then
    if [ "$stage" = start ]; then
      echo "The old version is running again, with its data from before the upgrade."
    else
      echo "The old version is running, and its data did not change."
    fi
  else
    result=1
    echo
    manual_steps
  fi
  release_lock
  exit "$result"
}

on_exit() {
  local code=$? log=backups/last-failure.log
  if [ -z "$stage" ]; then
    release_lock
    exit "$code"
  fi
  # Stopping halfway through this would leave Gander down. The terminal or SSH connection may be gone, or somebody
  # may press Ctrl-C, so it runs as a job of its own and writes to a file. Docker ends when it cannot write.
  # The traps do nothing instead of being off, because some versions of bash crash on a second Ctrl-C otherwise.
  trap : HUP INT TERM PIPE
  set +e
  set -m
  { mkdir -p backups && chmod 700 backups && : > "$log"; } 2>/dev/null || log=/dev/null
  go_back_and_report </dev/null >"$log" 2>&1 &
  local job=$! result
  set +m
  {
    echo
    echo "The upgrade failed. Going back to the old version, which can take a few minutes."
  } >&2
  # Signals end the wait early. Bash would also print the job itself if it fails.
  {
    while kill -0 "$job"; do wait "$job"; done
    wait "$job"
    result=$?
  } 2>/dev/null
  {
    cat "$log"
    if [ "$log" = /dev/null ]; then
      if [ "$result" -eq 0 ]; then echo "The old version is running again."; else manual_steps; fi
    else
      echo "This is also in $PWD/$log"
    fi
  } >&2
  [ "$code" -ne 0 ] || code=1
  exit "$code"
}

# Sends this script along, so it does not matter which version the server has.
upgrade_server() {
  [[ "$server" != -* ]] || die "--server takes an address, such as ubuntu@gander.example.com."
  local tool script folder command options=(-o ConnectTimeout=15 -o ServerAliveInterval=30)
  for tool in ssh base64; do
    command -v "$tool" >/dev/null || die "$tool is not installed."
  done
  if [ -n "$key" ]; then
    [ -r "$key" ] || die "Cannot read the key $key."
    options+=(-i "$key" -o IdentitiesOnly=yes)
    # launch-ec2.sh saves the server's identity under the name of the key.
    if ssh-keygen -F "$(basename "$key")" >/dev/null 2>&1; then
      options+=(-o "HostKeyAlias=$(basename "$key")")
    fi
  fi
  # For the question, and for sudo if it needs a password.
  [ ! -t 0 ] || options+=(-t)

  script=$(tr -d '\r' < "${BASH_SOURCE[0]}" | base64 | tr -d '\n')
  printf -v folder %q "${dir:-/opt/gander}"
  # As an argument, because standard input is needed for the answer.
  command="script=\$(echo $script | base64 -d)
if [ -w $folder/.git ] && docker info >/dev/null 2>&1; then sudo=; else sudo=sudo; fi
\$sudo bash -c \"\$script\" upgrade.sh --dir $folder ${yes:+--yes}"

  echo "Connecting to $server"
  local code=0
  ssh "${options[@]}" -- "$server" "$command" || code=$?
  [ "$code" -ne 255 ] || echo "The SSH connection failed or was lost. If the upgrade had started, check that Gander is running. What went wrong is in backups/last-failure.log on the server." >&2
  exit "$code"
}

# In a function so that bash has read all of it before git replaces this file.
main() {
  while [ $# -gt 0 ]; do
    case "$1" in
      --yes) yes=1 ;;
      --help|-h) usage; exit 0 ;;
      --server|--key|--dir)
        [ -n "${2:-}" ] || die "$1 needs a value."
        case "$1" in
          --server) server=$2 ;;
          --key) key=$2 ;;
          --dir) dir=$2 ;;
        esac
        shift
        ;;
      *) usage >&2; die "Unknown option: $1" ;;
    esac
    shift
  done

  [ -z "$server" ] || upgrade_server
  [ -z "$key" ] || die "--key only works with --server."

  [ -n "$dir" ] || dir=$(dirname "${BASH_SOURCE[0]}")/..
  cd "$dir" || die "Gander is not in $dir. Choose its folder with --dir."
  for tool in git docker gzip; do
    command -v "$tool" >/dev/null || die "$tool is not installed."
  done
  docker info >/dev/null 2>&1 || die "Cannot use Docker. Is it running, and do you need sudo?"

  # Root would leave files that the owner of the folder cannot change, and does not have their keys for GitHub.
  local owner
  # shellcheck disable=SC2012 # stat takes different options on Linux and macOS.
  owner=$(ls -ldn .git | awk '{ print $3 }')
  if [ "$(id -u)" -eq 0 ] && [ "$owner" -ne 0 ] && command -v sudo >/dev/null; then
    git=(sudo -H -u "#$owner" git)
  fi

  # Before anything is looked up, because another upgrade would change it.
  local lock_path
  lock_path=$("${git[@]}" rev-parse --absolute-git-dir)/gander-upgrade.lock
  trap on_exit EXIT
  trap 'exit 129' HUP
  trap 'exit 130' INT
  trap 'exit 141' PIPE
  trap 'exit 143' TERM
  mkdir "$lock_path" 2>/dev/null ||
    die "Another upgrade is running. If you are sure that it is not, run: rmdir $(printf %q "$lock_path")"
  lock=$lock_path

  container=$(docker compose ps -q gander)
  [ -n "$container" ] || die "Gander is not running here. Start it with: docker compose up -d --build"
  data=$(docker inspect -f '{{range .Mounts}}{{if eq .Destination "/data"}}{{if eq .Type "volume"}}{{.Name}}{{else}}{{.Source}}{{end}}{{end}}{{end}}' "$container")
  [ -n "$data" ] || die "Could not find where Gander keeps its data."
  old_image=$(docker inspect -f '{{.Image}}' "$container")
  image_name=$(docker inspect -f '{{.Config.Image}}' "$container")
  project=$(docker inspect -f '{{index .Config.Labels "com.docker.compose.project"}}' "$container")

  "${git[@]}" diff --quiet HEAD -- || die "Files in $PWD were changed. Commit or undo that first. See: git status"
  "${git[@]}" rev-parse -q --verify '@{upstream}' >/dev/null || die "The current branch does not follow a remote one."
  old_commit=$("${git[@]}" rev-parse HEAD)

  step "Looking for changes"
  "${git[@]}" fetch -q
  "${git[@]}" merge-base --is-ancestor HEAD '@{upstream}' || die "This branch has commits that the remote one does not."
  if [ "$old_commit" = "$("${git[@]}" rev-parse '@{upstream}')" ]; then
    echo "The code is up to date. Continuing rebuilds it with the latest base images."
  else
    "${git[@]}" --no-pager log --oneline 'HEAD..@{upstream}'
  fi
  if [ -z "$yes" ]; then
    read -r -p "Upgrade? Gander is away for a moment while it restarts. [y/N] " answer || true
    [[ "${answer:-}" =~ ^[Yy] ]] || die "Nothing was changed."
  fi

  step "Building the new version. The old one keeps running"
  stage=build
  # Keeps the old image from being cleaned up, since the new one takes its name.
  # Named after the project, because another Gander on this computer has its own.
  local older_image previous=gander:previous-$project
  older_image=$(docker image inspect -f '{{.Id}}' "$previous" 2>/dev/null || true)
  docker tag "$old_image" "$previous"
  "${git[@]}" merge -q --ff-only '@{upstream}'
  docker compose build --pull gander

  step "Backing up"
  mkdir -p backups && chmod 700 backups
  backup=backups/upgrade-$(date +%Y%m%d-%H%M%S).tar.gz
  stage=backup
  # Stopped first, so that going back does not lose anything.
  stop_gander
  # The backup command is for while Gander runs. Versions before it was added would start the whole app instead.
  (umask 077 && with_data --entrypoint sh "$old_image" -c 'cd /data && tar czf - gander.db* keys' </dev/null > "$backup.partial")
  gzip -t "$backup.partial"
  mv "$backup.partial" "$backup"
  echo "$PWD/$backup"

  step "Starting the new version"
  stage=start
  docker compose up -d --no-build
  wait_until_healthy
  stage=""

  # The names sort by date, and nothing else in the folder is touched.
  local backups=(backups/upgrade-*.tar.gz)
  while [ "${#backups[@]}" -gt 5 ]; do
    rm -f "${backups[0]}"
    backups=("${backups[@]:1}")
  done

  # Without this, every upgrade would leave another image on the disk. One with a name belongs to something else.
  if [ -n "$older_image" ] && [ "$(docker image inspect -f '{{len .RepoTags}}' "$older_image" 2>/dev/null)" = 0 ]; then
    docker image rm "$older_image" >/dev/null 2>&1 || true
  fi

  step "Gander is upgraded and running"
  echo "Version: $("${git[@]}" log -1 --format='%h %s')"
  echo "Backup:  $PWD/$backup. It holds the encryption keys, so keep it as safe as a password."
  echo "Look at the GitHub page in Gander, which says if the app needs more access for new features."
}

main "$@"
exit
