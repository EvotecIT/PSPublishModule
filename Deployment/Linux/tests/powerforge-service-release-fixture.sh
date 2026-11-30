#!/usr/bin/env bash
set -Eeuo pipefail

root=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../../.." && pwd)
publisher="$root/.github/actions/powerforge-linux-service-package/publish-service-release.sh"
scratch=$(mktemp -d)
trap 'rm -rf -- "$scratch"' EXIT
export RUNNER_TEMP="$scratch" GITHUB_SHA=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa
export GITHUB_REPOSITORY=ExampleOrg/Service GITHUB_RUN_ID=12345 GITHUB_RUN_ATTEMPT=2 GITHUB_REF=refs/heads/main
export GITHUB_EVENT_NAME=push DEFAULT_BRANCH=main REPOSITORY_PRIVATE=true
export PACKAGE_SHA="$GITHUB_SHA" PACKAGE_NAME=service-example UPLOAD_ARTIFACT=false
export GH_TOKEN=fixture-token RELEASE_RETENTION_COUNT=2
export PATH="$scratch/bin:$PATH"
export RELEASE_TAG="powerforge-service-$PACKAGE_NAME-$GITHUB_SHA-$GITHUB_RUN_ID-$GITHUB_RUN_ATTEMPT"
export PREVIOUS_TAG="powerforge-service-$PACKAGE_NAME-bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb-12344-1"
export RETIRED_TAG="powerforge-service-$PACKAGE_NAME-cccccccccccccccccccccccccccccccccccccccc-12343-1"
export TIP_RETRY_TAG="powerforge-service-$PACKAGE_NAME-$GITHUB_SHA-12345-1"

bash "$publisher" check
if GITHUB_EVENT_NAME=pull_request bash "$publisher" check >"$scratch/unsafe.log" 2>&1; then
  echo 'The publisher accepted a pull request.' >&2
  exit 1
fi
grep -Fq 'requires a push or manual workflow run' "$scratch/unsafe.log"

mkdir "$scratch/bin" "$scratch/powerforge-service-package"
printf 'published service\n' >"$scratch/powerforge-service-package/artifact.tar"
printf '{}\n' >"$scratch/powerforge-service-package/package.json"
cat >"$scratch/bin/gh" <<'GH'
#!/usr/bin/env bash
set -Eeuo pipefail
case $1:$2 in
  api:repos/ExampleOrg/Service)
    printf '%s\tmain\tmain\n' "${LIVE_VISIBILITY:-private}"
    ;;
  api:repos/ExampleOrg/Service/branches/main)
    printf '%s\n' "${LIVE_TIP:-$GITHUB_SHA}"
    ;;
  release:create)
    [[ $3 == "$RELEASE_TAG" && -s $4 && -s $5 ]]
    [[ ${4##*/} == artifact.tar && ${5##*/} == package.json ]]
    [[ $* == *"--target $GITHUB_SHA --prerelease --latest=false"* ]]
    printf 'published %s\n' "$3" >>"$RUNNER_TEMP/operations"
    ;;
  api:--paginate)
    printf '2026-11-30T10:00:00Z\t%s\n' "$RELEASE_TAG"
    printf '2026-11-29T10:00:00Z\t%s\n' 'v0.1.0'
    printf '2026-11-29T10:00:00Z\t%s\n' "$PREVIOUS_TAG"
    printf '2026-11-28T10:00:00Z\t%s\n' "$RETIRED_TAG"
    printf '2026-11-27T10:00:00Z\t%s\n' "$TIP_RETRY_TAG"
    ;;
  release:delete)
    [[ $* == *"--repo $GITHUB_REPOSITORY --cleanup-tag --yes" ]]
    printf 'deleted %s\n' "$3" >>"$RUNNER_TEMP/operations"
    ;;
  *) exit 1 ;;
esac
GH
chmod 0755 "$scratch/bin/gh"

if LIVE_VISIBILITY=public bash "$publisher" publish >"$scratch/public.log" 2>&1; then
  echo 'Published to a repository that became public.' >&2
  exit 1
fi
grep -Fq 'publication repository must still be private' "$scratch/public.log"
[[ ! -e $scratch/operations ]]
LIVE_TIP=dddddddddddddddddddddddddddddddddddddddd bash "$publisher" publish
diff -u <(printf 'published %s\n' "$RELEASE_TAG") "$scratch/operations"
rm "$scratch/operations"
bash "$publisher" publish
diff -u <(printf 'published %s\ndeleted %s\n' "$RELEASE_TAG" "$RETIRED_TAG") "$scratch/operations"
echo 'Linux service release publisher fixture passed.'
