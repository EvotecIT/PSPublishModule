#!/usr/bin/env bash
set -Eeuo pipefail

fail() { printf 'powerforge-service-release: %s\n' "$*" >&2; exit 1; }

[[ $PACKAGE_NAME =~ ^[a-z0-9][a-z0-9-]{0,62}$ ]] || fail 'invalid service package name for a release tag'
[[ $RELEASE_RETENTION_COUNT =~ ^(0|[1-9][0-9]?)$ ]] || fail 'release retention must be between 0 and 99'
[[ $GITHUB_SHA =~ ^[a-f0-9]{40}$ && $GITHUB_RUN_ID =~ ^[1-9][0-9]*$ && $GITHUB_RUN_ATTEMPT =~ ^[1-9][0-9]*$ ]] ||
  fail 'invalid workflow provenance'

if [[ $1 == check ]]; then
  [[ $UPLOAD_ARTIFACT == false ]] || fail 'release publishing requires upload-artifact: false'
  [[ $REPOSITORY_PRIVATE == true && -n $DEFAULT_BRANCH && $GITHUB_REF == "refs/heads/$DEFAULT_BRANCH" ]] ||
    fail 'release publishing requires the default branch of a private repository'
  [[ $GITHUB_EVENT_NAME == push || $GITHUB_EVENT_NAME == workflow_dispatch ]] ||
    fail 'release publishing requires a push or manual workflow run'
  [[ $PACKAGE_SHA == "$GITHUB_SHA" ]] || fail 'release publishing requires the workflow commit'
  exit 0
fi
[[ $1 == publish ]] || fail 'expected check or publish'
: "${GH_TOKEN:?}"
export GH_HOST=github.com GH_PROMPT_DISABLED=1

repository=$(gh api "repos/$GITHUB_REPOSITORY" \
  --template '{{.visibility}}{{"\t"}}{{.default_branch}}{{"\t"}}{{urlquery .default_branch}}') ||
  fail 'unable to verify the publication repository'
IFS=$'\t' read -r visibility default_branch encoded_branch <<<"$repository"
[[ $visibility == private && -n $default_branch && $GITHUB_REF == "refs/heads/$default_branch" ]] ||
  fail 'publication repository must still be private and on its default branch'

prefix="powerforge-service-$PACKAGE_NAME-"
tag="$prefix$GITHUB_SHA-$GITHUB_RUN_ID-$GITHUB_RUN_ATTEMPT"
package_root="$RUNNER_TEMP/powerforge-service-package"
archive="$package_root/artifact.tar"
manifest="$package_root/package.json"
[[ -f $archive && -s $archive && -f $manifest && -s $manifest ]] || fail 'validated package files are missing'
(( $(stat -c %s -- "$archive") <= 1072693248 && $(stat -c %s -- "$manifest") <= 1048576 )) ||
  fail 'validated package exceeds the Linux service pull limits'

gh release create "$tag" "$archive" "$manifest" --repo "$GITHUB_REPOSITORY" \
  --target "$GITHUB_SHA" --prerelease --latest=false \
  --title "$PACKAGE_NAME deployment $GITHUB_RUN_ID/$GITHUB_RUN_ATTEMPT" \
  --notes "Validated deployment package for $GITHUB_SHA." || fail 'unable to publish the service release'

if (( RELEASE_RETENTION_COUNT == 0 )); then
  exit 0
fi

# Keep the new release and the preceding releases in this package's exact namespace.
# Never let an old rerun or unfinished publication remove a current-tip candidate.
tag_pattern="^${prefix}[0-9a-f]{40}-[1-9][0-9]*-[1-9][0-9]*$"
current_tip() {
  local tip
  tip=$(gh api "repos/$GITHUB_REPOSITORY/branches/$encoded_branch" --jq '.commit.sha') || return 1
  [[ $tip == "$GITHUB_SHA" ]]
}
current_tip || exit 0
if ! releases=$(gh api --paginate "repos/$GITHUB_REPOSITORY/releases?per_page=100" \
  --jq '.[] | select(.draft == false and .prerelease == true) | [.published_at, .tag_name] | @tsv'); then
  printf '::warning::Unable to list old service releases for retention.\n'
  exit 0
fi

kept=1
while IFS=$'\t' read -r _ older_tag; do
  [[ $older_tag =~ $tag_pattern && $older_tag != "$tag" ]] || continue
  if (( kept < RELEASE_RETENTION_COUNT )); then
    kept=$((kept + 1))
  elif [[ $older_tag != "$prefix$GITHUB_SHA-"* ]]; then
    current_tip || break
    if ! gh release delete "$older_tag" --repo "$GITHUB_REPOSITORY" --cleanup-tag --yes; then
      printf '::warning::Unable to remove old service release %s.\n' "$older_tag"
    fi
  fi
done < <(LC_ALL=C sort -r <<<"$releases")
