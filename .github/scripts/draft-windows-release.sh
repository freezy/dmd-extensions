#!/usr/bin/env bash
set -euo pipefail

assets=( "release/dmdext-${GITHUB_REF_NAME}-"{x86,x64}.{zip,msi} )
for asset in "${assets[@]}"; do
  if [[ ! -s "$asset" ]]; then
    echo "::error::Missing release asset $asset"
    exit 1
  fi
done

run_url="$GITHUB_SERVER_URL/$GH_REPO/actions/runs/$GITHUB_RUN_ID"
build_source="$GITHUB_SHA in [Actions run $GITHUB_RUN_ID]($run_url)."
build_note="Built from commit $build_source"

verify_tag_commit() {
  local tag_commit
  tag_commit=$(gh api "repos/$GH_REPO/commits/$GITHUB_REF" --jq .sha) || return
  if [[ "$tag_commit" != "$GITHUB_SHA" ]]; then
    echo "::error::Tag $GITHUB_REF_NAME no longer points to $GITHUB_SHA. Check any draft before publishing." >&2
    return 1
  fi
}

read_draft() {
  local release
  verify_tag_commit || return
  release=$(gh api "$release_endpoint") || return
  if ! jq -e --arg tag "$GITHUB_REF_NAME" '.draft and .tag_name == $tag' <<< "$release" > /dev/null; then
    echo "::error::Release $release_id is no longer a draft for $GITHUB_REF_NAME." >&2
    return 1
  fi
  printf '%s\n' "$release"
}

has_all_assets() {
  jq -e --args '
    .assets as $uploaded |
    all($ARGS.positional[]; . as $name |
      any($uploaded[]; .name == $name and .state == "uploaded" and .size > 0))
  ' "${assets[@]##*/}" > /dev/null
}

update_build_note() {
  local body updated_body
  body=$(jq -r '.body // ""' <<< "$1")
  updated_body=$(jq -nr --arg note "$2" --arg body "$body" '
    $body | sub("^(Built from commit|Updating Windows packages from commit) [0-9a-f]{40} in \\[Actions run [0-9]+\\]\\([^\\r\\n]+\\)\\.(\\r?\\n)*"; "") |
    if . == "" then $note else $note + "\n\n" + . end
  ')
  if [[ "$updated_body" != "$body" ]]; then
    gh api --method PATCH "$release_endpoint" -f body="$updated_body" --silent
  fi
}

# GitHub's tag lookup omits drafts. Select the release once, then address its ID for all edits.
releases=$(gh api "repos/$GH_REPO/releases?per_page=100" --paginate |
  jq -sc --arg tag "$GITHUB_REF_NAME" '[.[][] | select(.tag_name == $tag)]')
release_count=$(jq 'length' <<< "$releases")
if (( release_count > 1 )); then
  echo "::error::Multiple releases found for $GITHUB_REF_NAME"
  exit 1
fi

if (( release_count == 0 )); then
  flags=()
  if [[ "$GITHUB_REF_NAME" == *-* ]]; then
    flags+=( --prerelease )
  fi
  verify_tag_commit
  gh release create "$GITHUB_REF_NAME" "${assets[@]}" --verify-tag --draft \
    --title "$GITHUB_REF_NAME" --generate-notes --notes "$build_note" "${flags[@]}"
  verify_tag_commit
  exit 0
fi

if [[ $(jq '.[0].draft' <<< "$releases") == false ]]; then
  echo "Release $GITHUB_REF_NAME is already published."
  exit 0
fi

release_id=$(jq -r '.[0].id' <<< "$releases")
release_endpoint="repos/$GH_REPO/releases/$release_id"
upload_url="https://uploads.github.com/$release_endpoint/assets"

draft=$(read_draft)
if jq -e --arg prefix "Built from commit $GITHUB_SHA in [Actions run " \
  '(.body // "") | startswith($prefix)' <<< "$draft" > /dev/null &&
  has_all_assets <<< "$draft"; then
  echo "The draft already has all four assets for $GITHUB_SHA."
  exit 0
fi

# An interrupted replacement must never look like a complete build for the previous commit.
update_build_note "$draft" "Updating Windows packages from commit $build_source"

for asset in "${assets[@]}"; do
  name=${asset##*/}
  checksum=$(sha256sum "$asset")
  digest="sha256:${checksum%% *}"
  draft=$(read_draft)
  existing=$(jq -c --arg name "$name" 'first(.assets[] | select(.name == $name)) // null' <<< "$draft")
  if jq -e --arg digest "$digest" '.state == "uploaded" and .digest == $digest' <<< "$existing" > /dev/null; then
    continue
  fi

  if [[ "$existing" != null ]]; then
    asset_id=$(jq -r '.id' <<< "$existing")
    gh api --method DELETE "repos/$GH_REPO/releases/assets/$asset_id"
    read_draft > /dev/null
  fi

  if ! curl --fail-with-body --silent --show-error \
    -H "Authorization: Bearer $GH_TOKEN" -H 'Content-Type: application/octet-stream' \
    --data-binary "@$asset" "$upload_url?name=$name" |
    jq -e --arg digest "$digest" '.state == "uploaded" and .digest == $digest' > /dev/null; then
    echo "::error::Could not verify the upload of $name to draft $release_id."
    exit 1
  fi
done

draft=$(read_draft)
if ! has_all_assets <<< "$draft"; then
  echo "::error::Draft $release_id is missing Windows release assets."
  exit 1
fi
update_build_note "$draft" "$build_note"
verify_tag_commit
