#!/usr/bin/env bash
set -Eeuo pipefail
PATH='/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin'
export PATH

log() {
  printf 'powerforge-server-data-capture: %s\n' "$*" >&2
}

die() {
  log "$*"
  exit 1
}

require_command() {
  local name="$1" resolved
  resolved="$(command -v -- "$name" 2>/dev/null || true)"
  [[ -n "$resolved" && "$resolved" == /* ]] || die "required command is unavailable: $name"
  printf '%s\n' "$resolved"
}

assert_identifier() {
  [[ "$1" =~ ^[A-Za-z0-9_][A-Za-z0-9_-]{0,63}$ ]] || die "unsafe identifier: $1"
}

assert_unix_identity() {
  [[ "$1" =~ ^[A-Za-z_][A-Za-z0-9_-]{0,31}$ ]] || die "unsafe Unix identity: $1"
}

assert_database_name() {
  [[ "$1" =~ ^[A-Za-z_][A-Za-z0-9_]{0,62}$ ]] || die "unsafe PostgreSQL database name: $1"
}

assert_absolute_path() {
  local path="$1"
  [[ "$path" =~ ^/[A-Za-z0-9._@/-]+$ ]] || die "unsafe absolute path: $path"
  [[ "$path" != '/' && "$path" != *'//'* && "$path" != */ ]] || die "path must be a dedicated exact path: $path"
  [[ ! "$path" =~ (^|/)\.{1,2}(/|$) ]] || die "path contains a traversal segment: $path"
}

assert_dedicated_export_root() {
  case "$1" in
    /etc|/home|/root|/srv|/var|/var/lib) die "export root must be a dedicated directory below a system data root: $1" ;;
  esac
}

paths_overlap() {
  [[ "$1" == "$2" || "$1" == "$2/"* || "$2" == "$1/"* ]]
}

assert_root_controlled_ancestry() {
  local current="$1" leaf="$1" label="${2:-export}" mode
  while :; do
    [[ "$($stat_bin -c '%u' -- "$current")" == '0' ]] || die "$label ancestry must be owned by root: $current"
    mode="$($stat_bin -c '%a' -- "$current")"
    if (( (8#$mode & 0022) != 0 )); then
      if [[ "$current" == "$leaf" ]] || (( (8#$mode & 01000) == 0 )); then
        die "$label ancestry must not be writable by non-root accounts: $current"
      fi
    fi
    [[ "$current" != '/' ]] || break
    current="${current%/*}"
    [[ -n "$current" ]] || current='/'
  done
}

[[ "${EUID}" -eq 0 ]] || die 'capture must run as root'
[[ "$#" -eq 1 ]] || die 'usage: powerforge-server-data-capture <server-recovery-manifest.json>'
umask 0027

readonly manifest="$1"
[[ -f "$manifest" && ! -L "$manifest" ]] || die "manifest must be a regular file: $manifest"

jq_bin="$(require_command jq)"
age_bin="$(require_command age)"
tar_bin="$(require_command tar)"
rsync_bin="$(require_command rsync)"
sha256_bin="$(require_command sha256sum)"
runuser_bin="$(require_command runuser)"
flock_bin="$(require_command flock)"
mktemp_bin="$(require_command mktemp)"
stat_bin="$(require_command stat)"
readlink_bin="$(require_command readlink)"
readonly jq_bin age_bin tar_bin rsync_bin sha256_bin runuser_bin flock_bin mktemp_bin stat_bin readlink_bin

manifest_uid="$($stat_bin -c '%u' "$manifest")"
manifest_mode="$($stat_bin -c '%a' "$manifest")"
[[ "$manifest_uid" == '0' ]] || die 'manifest must be owned by root'
(( (8#$manifest_mode & 0022) == 0 )) || die 'manifest must not be group- or world-writable'

"$jq_bin" -e '
  .schemaVersion == 2 and
  (.durableBackup | type == "object") and
  (.durableBackup.databases | type == "array" and length > 0) and
  (.durableBackup.encryptedFiles | type == "array" and length > 0) and
  (.durableBackup.artifactStores | type == "array" and length > 0)
' "$manifest" >/dev/null || die 'manifest does not contain a complete schema-v2 durableBackup contract'

pg_dump_bin=''
pg_dumpall_bin=''
pg_restore_bin=''
psql_bin=''
sqlite3_bin=''
if "$jq_bin" -e 'any(.durableBackup.databases[]; .provider == "postgresql")' "$manifest" >/dev/null; then
  pg_dump_bin="$(require_command pg_dump)"
  pg_dumpall_bin="$(require_command pg_dumpall)"
  pg_restore_bin="$(require_command pg_restore)"
  psql_bin="$(require_command psql)"
fi
if "$jq_bin" -e 'any(.durableBackup.databases[]; .provider == "sqlite")' "$manifest" >/dev/null; then
  sqlite3_bin="$(require_command sqlite3)"
fi
readonly pg_dump_bin pg_dumpall_bin pg_restore_bin psql_bin sqlite3_bin

export_root="$($jq_bin -er '.durableBackup.exportRoot' "$manifest")"
export_group="$($jq_bin -er '.durableBackup.exportGroup' "$manifest")"
recipient="$($jq_bin -er '.durableBackup.recipient' "$manifest")"
retention_hours="$($jq_bin -er '.durableBackup.stagingRetentionHours' "$manifest")"
validation_root="$($jq_bin -er 'if .durableBackup | has("sqliteValidationRoot") then .durableBackup.sqliteValidationRoot | select(type == "string" and length > 0) else "-" end' "$manifest")" ||
  die 'sqliteValidationRoot must be a nonempty absolute path when set'
validation_reserve="$($jq_bin -er 'if .durableBackup | has("sqliteValidationReserveBytes") then .durableBackup.sqliteValidationReserveBytes | select(type == "number" and floor == . and . >= 0 and . <= 1099511627776) else 4294967296 end' "$manifest")" ||
  die 'sqliteValidationReserveBytes must be an integer from 0 through 1099511627776'
[[ "$validation_reserve" =~ ^(0|[1-9][0-9]{0,12})$ ]] || die 'invalid SQLite validation reserve'
if [[ "$validation_root" == '-' ]] && "$jq_bin" -e '.durableBackup | has("sqliteValidationReserveBytes")' "$manifest" >/dev/null; then
  die 'sqliteValidationReserveBytes requires sqliteValidationRoot'
fi
assert_absolute_path "$export_root"
assert_dedicated_export_root "$export_root"
assert_unix_identity "$export_group"
[[ "$recipient" =~ ^age1[a-z0-9]+$ ]] || die 'durable backup requires a literal age public recipient'
printf '' | /usr/bin/age -r "$recipient" -o /dev/null 2>/dev/null || die 'durable backup requires a valid checksummed age public recipient'
if [[ ! "$retention_hours" =~ ^[0-9]+$ ]] || ((retention_hours < 24 || retention_hours > 720)); then
  die 'staging retention must be from 24 through 720 hours'
fi
getent group "$export_group" >/dev/null || die "export group does not exist: $export_group"

export_parent="${export_root%/*}"
[[ -n "$export_parent" ]] || export_parent='/'
[[ -d "$export_parent" && ! -L "$export_parent" && "$($readlink_bin -f -- "$export_parent")" == "$export_parent" ]] ||
  die 'export root parent must be a canonical non-link directory'
# An existing root-owned leaf can safely have a sticky shared ancestor. A new
# leaf requires a protected parent so another account cannot precreate it.
if [[ -e "$export_root" || -L "$export_root" ]]; then
  assert_root_controlled_ancestry "$export_root"
else
  assert_root_controlled_ancestry "$export_parent"
fi
if [[ -e "$export_root" || -L "$export_root" ]]; then
  [[ -d "$export_root" && ! -L "$export_root" && "$($readlink_bin -f -- "$export_root")" == "$export_root" ]] ||
    die 'existing export root must be a canonical non-link directory'
fi
if [[ -e "$export_root/snapshots" || -L "$export_root/snapshots" ]]; then
  [[ -d "$export_root/snapshots" && ! -L "$export_root/snapshots" && "$($readlink_bin -f -- "$export_root/snapshots")" == "$export_root/snapshots" ]] ||
    die 'existing export snapshot root must be a canonical non-link directory'
  assert_root_controlled_ancestry "$export_root/snapshots"
fi
install -d -m 0750 -o root -g "$export_group" "$export_root" "$export_root/snapshots"
[[ -d "$export_root" && ! -L "$export_root" && "$($readlink_bin -f -- "$export_root")" == "$export_root" ]] ||
  die 'export root must be a canonical non-link directory'
[[ -d "$export_root/snapshots" && ! -L "$export_root/snapshots" && "$($readlink_bin -f -- "$export_root/snapshots")" == "$export_root/snapshots" ]] ||
  die 'export snapshot root must be a canonical non-link directory'
exec 9>"$export_root/.capture.lock"
"$flock_bin" -n 9 || die 'another durable capture is already running'

stamp="$(date -u +%Y%m%dT%H%M%SZ)"
readonly stamp
[[ "$stamp" =~ ^[0-9]{8}T[0-9]{6}Z$ ]] || die 'unable to generate a safe UTC capture stamp'
partial="$export_root/snapshots/.partial-${stamp}-$$"
final="$export_root/snapshots/$stamp"
checksum_temp="$export_root/.checksums-${stamp}-$$"
work=''
validation_work=''
[[ ! -e "$partial" && ! -e "$final" ]] || die "capture path already exists: $final"

cleanup_validation_work() {
  [[ -n "${validation_work:-}" ]] || return 0
  if [[ "$validation_root" != '-' && "$validation_work" == "$validation_root/.sqlite-validation."* &&
        -d "$validation_work" && ! -L "$validation_work" &&
        "$($readlink_bin -f -- "${validation_work%/*}")" == "$validation_root" &&
        "$($stat_bin -c '%u' -- "$validation_work")" == '0' ]]; then
    rm -rf -- "$validation_work" || return 1
    validation_work=''
  else
    log "refusing to clean unsafe SQLite validation path: $validation_work"
    return 1
  fi
}

cleanup() {
  if [[ -n "${partial:-}" && "$partial" == "$export_root/snapshots/.partial-"* && -d "$partial" ]]; then
    if [[ ! -L "$partial" && "$($readlink_bin -f -- "${partial%/*}")" == "$export_root/snapshots" ]]; then
      rm -rf -- "$partial"
    else
      log "refusing to clean unsafe partial capture path: $partial"
    fi
  fi
  if [[ -n "${checksum_temp:-}" && "$checksum_temp" == "$export_root/.checksums-"* && -f "$checksum_temp" ]]; then
    rm -f -- "$checksum_temp"
  fi
  if [[ -n "${work:-}" && "$work" == /var/tmp/powerforge-server-data-capture.* && -d "$work" ]]; then
    rm -rf -- "$work"
  fi
  cleanup_validation_work || true
}
trap cleanup EXIT INT TERM

install -d -m 0750 -o root -g "$export_group" "$partial"
install -d -m 0750 -o root -g "$export_group" "$partial/artifacts"
work="$($mktemp_bin -d /var/tmp/powerforge-server-data-capture.XXXXXXXX)"
[[ "$work" == /var/tmp/powerforge-server-data-capture.* && -d "$work" && ! -L "$work" ]] ||
  die 'unable to create a safe database staging directory'
chmod 0711 "$work"
install -d -m 0700 -o root -g root "$work/databases"

database_ids=()
sqlite_paths=()
sqlite_accounts=()
sqlite_identities=()
declare -A seen_database_ids=()
# Decode every collection completely before capture. Process substitution would hide
# jq failure after an earlier valid row and could publish an incomplete READY snapshot.
database_rows="$($jq_bin -r '.durableBackup.databases[] | [.id, .provider, .database, (.runAs // "-"), (.required // false)] | @tsv' "$manifest")" ||
  die 'database manifest decoding failed'
encrypted_rows="$($jq_bin -r '.durableBackup.encryptedFiles[] | [.target, (.required // false)] | @tsv' "$manifest")" ||
  die 'encrypted-file manifest decoding failed'
artifact_rows="$($jq_bin -r '.durableBackup.artifactStores[] | [.id, .path, (.required // false)] | @tsv' "$manifest")" ||
  die 'artifact-store manifest decoding failed'

if [[ "$validation_root" != '-' ]]; then
  assert_absolute_path "$validation_root"
  case "$validation_root" in
    /etc|/home|/root|/srv|/var|/var/lib|/tmp|/var/tmp|/dev|/dev/shm)
      die 'SQLite validation root must be a dedicated private directory' ;;
  esac
  [[ -d "$validation_root" && ! -L "$validation_root" && "$($readlink_bin -f -- "$validation_root")" == "$validation_root" ]] ||
    die 'SQLite validation root must be an existing canonical non-link directory'
  assert_root_controlled_ancestry "$validation_root" 'SQLite validation'
  [[ "$($stat_bin -c '%a' -- "$validation_root")" == '700' ]] || die 'SQLite validation root must have mode 0700'
  paths_overlap "$validation_root" "$export_root" && die 'SQLite validation root overlaps durable export root'
  while IFS=$'\t' read -r _ provider database _ _; do
    if [[ "$provider" == 'sqlite' ]] && paths_overlap "$validation_root" "$database"; then
      die 'SQLite validation root overlaps a live SQLite source'
    fi
  done <<<"$database_rows"
  while IFS=$'\t' read -r encrypted_path _; do
    paths_overlap "$validation_root" "$encrypted_path" && die 'SQLite validation root overlaps an encrypted input'
  done <<<"$encrypted_rows"
  while IFS=$'\t' read -r _ source _; do
    paths_overlap "$validation_root" "$source" && die 'SQLite validation root overlaps an artifact store'
  done <<<"$artifact_rows"
  dd_bin="$(require_command dd)"
  df_bin="$(require_command df)"
  # Serialize users of this fast workspace even when their export locks differ.
  validation_lock="$validation_root/.validation.lock"
  if [[ -e "$validation_lock" || -L "$validation_lock" ]]; then
    [[ -f "$validation_lock" && ! -L "$validation_lock" && "$($stat_bin -c '%u:%h' -- "$validation_lock")" == '0:1' ]] ||
      die 'SQLite validation lock is unsafe'
  fi
  exec 8>>"$validation_lock"
  chmod 0600 "$validation_lock"
  "$flock_bin" -n 8 || die 'another SQLite validation workspace user is running'
  validation_work="$($mktemp_bin -d "$validation_root/.sqlite-validation.XXXXXXXX")"
  [[ -d "$validation_work" && ! -L "$validation_work" && "$($stat_bin -c '%u:%a' -- "$validation_work")" == '0:700' ]] ||
    die 'unable to create a private SQLite validation directory'
fi

while IFS=$'\t' read -r id provider database run_as required; do
  assert_identifier "$id"
  [[ ! -v seen_database_ids["$id"] ]] || die "duplicate database id: $id"
  seen_database_ids["$id"]=1
  [[ "$required" == 'true' || "$required" == 'false' ]] || die "invalid required flag for database: $id"
  case "$provider" in
    postgresql)
      [[ "$run_as" == '-' ]] || die "PostgreSQL database must not set runAs: $id"
      assert_database_name "$database"
      if ! "$runuser_bin" -u postgres -- "$psql_bin" -Atqc "select 1 from pg_database where datname = '$database'" | grep -qx '1'; then
        [[ "$required" == 'false' ]] && { log "optional database is absent: $database"; continue; }
        die "required PostgreSQL database is absent: $database"
      fi
      install -d -m 0711 -o root -g root "$work/postgresql"
      install -d -m 0700 -o postgres -g postgres "$work/postgresql/$id"
      staging_path="$work/postgresql/$id/backup.dump"
      "$runuser_bin" -u postgres -- "$pg_dump_bin" --format=custom --no-owner --no-privileges --file="$staging_path" --dbname="$database"
      install -d -m 0700 -o root -g root "$work/postgresql/$id"
      [[ -s "$staging_path" && -f "$staging_path" && ! -L "$staging_path" ]] || die "PostgreSQL dump is missing or unsafe: $database"
      dump_path="$work/databases/$id.dump"
      # A retained service-account descriptor still reaches the staged inode after chown/move.
      # Copy into a new inode under the root-only directory before validating or packaging it.
      install -m 0600 -o root -g root -- "$staging_path" "$dump_path"
      "$pg_restore_bin" --list "$dump_path" >/dev/null || die "PostgreSQL dump cannot be listed: $database"
      ;;
    sqlite)
      assert_absolute_path "$database"
      paths_overlap "$database" "$export_root" && die "SQLite database overlaps durable export root: $database"
      sqlite_paths+=("$database")
      [[ "$run_as" != '-' && "$run_as" != 'root' ]] || die "SQLite database requires a non-root runAs account: $id"
      assert_unix_identity "$run_as"
      getent passwd "$run_as" >/dev/null || die "SQLite backup account does not exist: $run_as"
      [[ "$(id -u "$run_as")" != '0' ]] || die "SQLite backup account must not have UID 0: $run_as"
      sqlite_accounts+=("$run_as")
      if [[ ! -e "$database" && ! -L "$database" ]]; then
        [[ "$required" == 'false' ]] && { log "optional SQLite database is absent: $database"; continue; }
        die "required SQLite database is absent: $database"
      fi
      [[ -f "$database" && ! -L "$database" && "$($readlink_bin -f -- "$database")" == "$database" ]] ||
        die "SQLite source must be a canonical non-link file: $database"
      # WAL/journal paths may disappear when the online backup closes its connection.
      # Retain their identities so an artifact hard link remains detectable afterward.
      for sqlite_file in "$database" "$database"-wal "$database"-shm "$database"-journal; do
        if [[ -f "$sqlite_file" && ! -L "$sqlite_file" ]]; then
          sqlite_identities+=("$($stat_bin -c '%d:%i' -- "$sqlite_file")")
        fi
      done
      install -d -m 0711 -o root -g root "$work/sqlite"
      install -d -m 0700 -o "$run_as" "$work/sqlite/$id"
      staging_path="$work/sqlite/$id/backup.sqlite"
      # Wait briefly for a concurrent SQLite writer to release a required lock.
      log "starting SQLite online backup: $id"
      if ! "$runuser_bin" -u "$run_as" -- "$sqlite3_bin" -readonly -cmd '.timeout 15000' "$database" ".backup '$staging_path'"; then
        die "SQLite online backup failed: $id"
      fi
      # Revoke the service account's directory access before root inspects its output.
      install -d -m 0700 -o root -g root "$work/sqlite/$id"
      [[ -s "$staging_path" && -f "$staging_path" && ! -L "$staging_path" ]] || die "SQLite backup is missing or unsafe: $id"
      dump_path="$work/databases/$id.sqlite"
      if [[ "$validation_root" == '-' ]]; then
        install -m 0600 -o root -g root -- "$staging_path" "$dump_path"
        [[ "$("$sqlite3_bin" -readonly "$dump_path" 'PRAGMA integrity_check;')" == 'ok' ]] ||
          die "SQLite backup integrity check failed: $id"
      else
        staging_bytes="$($stat_bin -c '%s' -- "$staging_path")"
        available_bytes="$($df_bin -B1 --output=avail -- "$validation_work" | tail -n 1 | tr -d ' ')"
        [[ "$staging_bytes" =~ ^[1-9][0-9]*$ && "$available_bytes" =~ ^[0-9]+$ ]] || die 'unable to measure SQLite validation capacity'
        (( available_bytes >= validation_reserve && staging_bytes <= available_bytes - validation_reserve )) ||
          die "insufficient SQLite validation space including reserve: $id"
        validation_copy="$validation_work/$id.sqlite"
        install -m 0600 -o root -g root /dev/null "$validation_copy"
        # A service account may retain its staging descriptor. Bound reads to the
        # measured size and create a different root-only inode before validation.
        if ! "$dd_bin" if="$staging_path" of="$validation_copy" bs=1M iflag=count_bytes,fullblock count="$staging_bytes" status=none; then
          die "SQLite sealed copy failed: $id"
        fi
        [[ "$($stat_bin -c '%s' -- "$validation_copy")" == "$staging_bytes" ]] || die "SQLite sealed copy size mismatch: $id"
        [[ "$("$sqlite3_bin" -readonly "$validation_copy" 'PRAGMA integrity_check;')" == 'ok' ]] ||
          die "SQLite backup integrity check failed: $id"
        validation_digest="$($sha256_bin -- "$validation_copy" | awk '{print $1}')"
        [[ "$validation_digest" =~ ^[a-f0-9]{64}$ ]] || die "SQLite validation digest failed: $id"
        if ! install -m 0600 -o root -g root -- "$validation_copy" "$dump_path"; then
          die "SQLite validated transfer failed: $id"
        fi
        [[ "$($stat_bin -c '%s' -- "$dump_path")" == "$staging_bytes" &&
           "$($sha256_bin -- "$dump_path" | awk '{print $1}')" == "$validation_digest" ]] ||
          die "SQLite validated transfer verification failed: $id"
        rm -- "$validation_copy"
      fi
      ;;
    *) die "unsupported database provider for $id: $provider" ;;
  esac
  database_ids+=("$id")
done <<<"$database_rows"
(( ${#database_ids[@]} > 0 )) || die 'durable capture did not produce any database dump'
cleanup_validation_work || die 'unable to clean SQLite validation plaintext'

if [[ -n "$pg_dump_bin" ]]; then
  install -d -m 0711 -o root -g root "$work/postgresql"
  install -d -m 0700 -o postgres -g postgres "$work/postgresql/globals"
  # Open the output as postgres too: root redirection inside its writable
  # staging directory would follow a link planted by a concurrent postgres process.
  "$runuser_bin" -u postgres -- "$pg_dumpall_bin" --globals-only --file="$work/postgresql/globals/globals.sql"
  install -d -m 0700 -o root -g root "$work/postgresql/globals"
  [[ -s "$work/postgresql/globals/globals.sql" && -f "$work/postgresql/globals/globals.sql" && ! -L "$work/postgresql/globals/globals.sql" ]] || die 'PostgreSQL globals dump is missing or unsafe'
  install -m 0600 -o root -g root -- "$work/postgresql/globals/globals.sql" "$work/databases/postgresql-globals.sql"
  [[ -s "$work/databases/postgresql-globals.sql" ]] || die 'PostgreSQL globals dump is empty'
fi

tar_args=(-C "$work" databases)
encrypted_paths=()
encrypted_identities=()
while IFS=$'\t' read -r path required; do
  assert_absolute_path "$path"
  [[ "$required" == 'true' || "$required" == 'false' ]] || die "invalid required flag for encrypted file: $path"
  encrypted_paths+=("$path")
  if [[ ! -e "$path" && ! -L "$path" ]]; then
    [[ "$required" == 'false' ]] && { log "optional encrypted path is absent: $path"; continue; }
    die "required encrypted path is absent: $path"
  fi
  [[ -f "$path" && ! -L "$path" ]] || die "encrypted path must be a regular non-link file: $path"
  [[ "$($readlink_bin -f -- "$path")" == "$path" ]] || die "encrypted path must be canonical: $path"
  encrypted_identities+=("$($stat_bin -c '%d:%i' -- "$path")")
  tar_args+=(-C / "${path#/}")
done <<<"$encrypted_rows"

for sqlite_path in "${sqlite_paths[@]}"; do
  for encrypted_path in "${encrypted_paths[@]}"; do
    if paths_overlap "$sqlite_path" "$encrypted_path" ||
      [[ "$encrypted_path" == "$sqlite_path"-wal || "$encrypted_path" == "$sqlite_path"-shm || "$encrypted_path" == "$sqlite_path"-journal ]]; then
      die "SQLite database overlaps directly captured encrypted file: $sqlite_path and $encrypted_path"
    fi
  done
done

"$tar_bin" -czf - "${tar_args[@]}" | "$age_bin" -r "$recipient" -o "$partial/recovery.tar.gz.age"
[[ -s "$partial/recovery.tar.gz.age" ]] || die 'encrypted recovery bundle is empty'

previous="$(find "$export_root/snapshots" -mindepth 1 -maxdepth 1 -type d -name '????????T??????Z' -print | sort | tail -n 1)"
artifact_ids=()
while IFS=$'\t' read -r id source required; do
  assert_identifier "$id"
  assert_absolute_path "$source"
  [[ "$required" == 'true' || "$required" == 'false' ]] || die "invalid required flag for artifact store: $id"
  paths_overlap "$source" "$export_root" &&
    die "artifact store overlaps durable export root: $source and $export_root"
  for encrypted_path in "${encrypted_paths[@]}"; do
    paths_overlap "$encrypted_path" "$source" &&
      die "encrypted path overlaps plaintext artifact store: $encrypted_path and $source"
  done
  for sqlite_path in "${sqlite_paths[@]}"; do
    paths_overlap "$sqlite_path" "$source" &&
      die "SQLite database overlaps plaintext artifact store: $sqlite_path and $source"
  done
  if [[ ! -d "$source" || -L "$source" ]]; then
    [[ "$required" == 'false' ]] && { log "optional artifact store is absent: $source"; continue; }
    die "required artifact store is absent or unsafe: $source"
  fi
  [[ "$($readlink_bin -f -- "$source")" == "$source" ]] || die "artifact store must be canonical: $source"
  unsafe_source_entry="$(find "$source" -mindepth 1 ! -type f ! -type d -print -quit)"
  [[ -z "$unsafe_source_entry" ]] || die "artifact store contains a link or special entry: $unsafe_source_entry"
  find "$source" -type f -printf '%D:%i\n' >"$work/artifact-inodes" || die "artifact identity scan failed: $source"
  for sqlite_identity in "${sqlite_identities[@]}"; do
    if grep -Fx "$sqlite_identity" "$work/artifact-inodes" >/dev/null; then
      die "artifact store contains a hard link to live SQLite data: $source"
    fi
  done
  for encrypted_identity in "${encrypted_identities[@]}"; do
    if grep -Fx "$encrypted_identity" "$work/artifact-inodes" >/dev/null; then
      die "artifact store contains a hard link to directly encrypted data: $source"
    fi
  done
  # A database writer must not be able to add a sensitive hard link after the scan.
  for sqlite_account in "${sqlite_accounts[@]}"; do
    sqlite_uid="$(id -u "$sqlite_account")"
    artifact_parent="$source"
    while [[ "$artifact_parent" != '/' ]]; do
      [[ "$($stat_bin -c '%u' "$artifact_parent")" != "$sqlite_uid" ]] ||
        die "SQLite account owns artifact-store ancestry: $sqlite_account and $artifact_parent"
      if "$runuser_bin" -u "$sqlite_account" -- test -w "$artifact_parent"; then
        artifact_parent_mode="$($stat_bin -c '%a' "$artifact_parent")"
        # Sticky ancestors cannot rename an independently owned child; the store itself
        # must still be non-writable, because it could receive new entries.
        if [[ "$artifact_parent" == "$source" ]] || (( (8#$artifact_parent_mode & 01000) == 0 )); then
          die "SQLite account can modify artifact-store ancestry: $sqlite_account and $artifact_parent"
        fi
      fi
      artifact_parent="${artifact_parent%/*}"
      [[ -n "$artifact_parent" ]] || artifact_parent='/'
    done
    owned_entry="$(find "$source" -mindepth 1 -uid "$sqlite_uid" -print -quit)" || die "artifact ownership scan failed: $source"
    [[ -z "$owned_entry" ]] || die "SQLite account owns artifact-store entry: $sqlite_account and $owned_entry"
    find "$source" -mindepth 1 -print0 >"$work/artifact-entries" || die "artifact entry scan failed: $source"
    # One unprivileged process tests effective access (including ACLs), rather
    # than starting a process for every payload file in a large release store.
    # shellcheck disable=SC2016 # Variables belong to the unprivileged Bash process.
    if ! "$runuser_bin" -u "$sqlite_account" -- /bin/bash --noprofile --norc -c '
      while IFS= read -r -d "" entry; do
        if [[ -w "$entry" ]]; then printf "%s\n" "$entry" >&2; exit 1; fi
      done
      exit 0
    ' <"$work/artifact-entries"; then
      die "SQLite account can modify artifact-store entry: $sqlite_account"
    fi
  done
  for encrypted_path in "${encrypted_paths[@]}"; do
    [[ -f "$encrypted_path" && ! -L "$encrypted_path" ]] || continue
    hardlink_entry="$(find "$source" -type f -samefile "$encrypted_path" -print -quit)"
    [[ -z "$hardlink_entry" ]] || die "artifact store contains a hard link to directly encrypted data: $hardlink_entry"
  done
  for sqlite_path in "${sqlite_paths[@]}"; do
    for sqlite_file in "$sqlite_path" "$sqlite_path"-wal "$sqlite_path"-shm "$sqlite_path"-journal; do
      [[ -f "$sqlite_file" && ! -L "$sqlite_file" ]] || continue
      hardlink_entry="$(find "$source" -type f -samefile "$sqlite_file" -print -quit)"
      [[ -z "$hardlink_entry" ]] || die "artifact store contains a hard link to live SQLite data: $hardlink_entry"
    done
  done

  destination="$partial/artifacts/$id"
  install -d -m 0750 -o root -g "$export_group" "$destination"
  # Ownership and modes are normalized after capture. Ignoring those source attributes lets
  # --link-dest reuse immutable bytes from the preceding root:export snapshot.
  rsync_args=(--archive --hard-links --no-owner --no-group --no-perms --no-links --no-devices --no-specials --delete-delay)
  if [[ -n "$previous" && -d "$previous/artifacts/$id" ]]; then
    rsync_args+=("--link-dest=$previous/artifacts/$id")
  fi
  "$rsync_bin" "${rsync_args[@]}" "$source/" "$destination/"
  artifact_ids+=("$id")
done <<<"$artifact_rows"
(( ${#artifact_ids[@]} > 0 )) || die 'durable capture did not export any artifact store'

unsafe_snapshot_entry="$(find "$partial" -mindepth 1 ! -type f ! -type d -print -quit)"
[[ -z "$unsafe_snapshot_entry" ]] || die "snapshot contains a link or special entry: $unsafe_snapshot_entry"
while IFS= read -r -d '' snapshot_entry; do
  relative_entry="${snapshot_entry#"$partial/"}"
  [[ "$relative_entry" != *$'\n'* && "$relative_entry" != *$'\r'* && "$relative_entry" != *\\* ]] ||
    die "snapshot path cannot be represented safely in SHA256SUMS: $relative_entry"
done < <(find "$partial" -mindepth 1 -print0)

database_json="$($jq_bin -c '[.durableBackup.databases[] | {id, provider, database, runAs, required: (.required // false)}]' "$manifest")"
artifact_json="$($jq_bin -c '[.durableBackup.artifactStores[] | {id, path, required: (.required // false)}]' "$manifest")"
manifest_sha="$($sha256_bin "$manifest" | awk '{print $1}')"
# shellcheck disable=SC2016 # jq variables are intentionally evaluated by jq, not Bash.
"$jq_bin" -n \
  --arg capturedAtUtc "$(date -u +%Y-%m-%dT%H:%M:%SZ)" \
  --arg sourceManifestSha256 "$manifest_sha" \
  --argjson databases "$database_json" \
  --argjson artifactStores "$artifact_json" \
  '{schemaVersion:1,capturedAtUtc:$capturedAtUtc,sourceManifestSha256:$sourceManifestSha256,databases:$databases,artifactStores:$artifactStores}' \
  >"$partial/metadata.json"

rm -rf -- "$work"
work=''
chown -R "root:$export_group" "$partial"
find "$partial" -type d -exec chmod 0750 {} +
find "$partial" -type f -exec chmod 0640 {} +
(
  cd "$partial"
  find . -type f ! -path ./SHA256SUMS ! -path ./READY -print0 |
    sort -z |
    xargs -0 "$sha256_bin" >"$checksum_temp"
  mv -- "$checksum_temp" SHA256SUMS
  "$sha256_bin" -c SHA256SUMS >/dev/null
)
printf 'ready\n' >"$partial/READY"
chown "root:$export_group" "$partial/READY" "$partial/SHA256SUMS"
chmod 0640 "$partial/READY" "$partial/SHA256SUMS"
mv -T -- "$partial" "$final"
partial=''
log "completed durable snapshot $stamp"

retention_minutes=$((retention_hours * 60))
mapfile -d '' expired < <(find "$export_root/snapshots" -mindepth 1 -maxdepth 1 -type d -name '????????T??????Z' -mmin "+$retention_minutes" -print0)
snapshot_count="$(find "$export_root/snapshots" -mindepth 1 -maxdepth 1 -type d -name '????????T??????Z' -print | wc -l)"
for expired_path in "${expired[@]}"; do
  ((snapshot_count > 2)) || break
  [[ "$expired_path" == "$export_root/snapshots/"????????T??????Z && -d "$expired_path" && ! -L "$expired_path" ]] ||
    die "refusing to prune unsafe capture path: $expired_path"
  [[ "$($readlink_bin -f -- "$expired_path")" == "$expired_path" && "$($readlink_bin -f -- "${expired_path%/*}")" == "$export_root/snapshots" ]] ||
    die "refusing to prune capture outside the canonical export root: $expired_path"
  rm -rf -- "$expired_path"
  snapshot_count=$((snapshot_count - 1))
done

trap - EXIT INT TERM
