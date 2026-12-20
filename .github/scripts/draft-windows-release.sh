#!/usr/bin/env bash
set -euo pipefail

names=( "dmdext-${RELEASE_TAG}-"{x86,x64}.{zip,msi} )
declare -A digests
for name in "${names[@]}"; do
  asset="$ARTIFACT_DIR/$name"
  if [[ ! -f "$asset" || ! -s "$asset" || -L "$asset" ]]; then
    echo "::error::Invalid release asset $asset"
    exit 1
  fi
  checksum=$(sha256sum "$asset")
  digests[$name]="sha256:${checksum%% *}"
done
manifest=$(for name in "${names[@]}"; do
  printf '%s %s\n' "$name" "${digests[$name]}"
done | jq -Rnc '[inputs | split(" ") | {(.[0]): .[1]}] | add')

run_url="$GITHUB_SERVER_URL/$GH_REPO/actions/runs/$BUILD_RUN_ID"
build_source="$BUILD_SHA in [Actions run $BUILD_RUN_ID]($run_url)."
tag_marker="<!-- dmdext-windows-tag: $RELEASE_TAG -->"
staging_note="Updating Windows packages from commit $build_source"$'\n'"$tag_marker"
completed_note="Built from commit $build_source"$'\n'"<!-- dmdext-windows-assets: $manifest -->"$'\n'"$tag_marker"

# GitHub can expose a draft with a temporary untagged name.
# shellcheck disable=SC2016
matches_tag='(.tag_name == $tag or (
  .draft and (.tag_name | startswith("untagged-")) and
  ((.body // "") | split("\n") | any(.[]; rtrimstr("\r") == $marker))
))'

verify_tag_commit() {
  local tag_commit
  tag_commit=$(gh api "repos/$GH_REPO/commits/refs/tags/$RELEASE_TAG" --jq .sha) || return
  if [[ "$tag_commit" != "$BUILD_SHA" ]]; then
    echo "::error::Tag $RELEASE_TAG no longer points to $BUILD_SHA. Check any draft before publishing." >&2
    return 1
  fi
}

read_draft() {
  local release
  verify_tag_commit || return
  release=$(gh api "$release_endpoint") || return
  if ! jq -e --arg tag "$RELEASE_TAG" --arg marker "$tag_marker" \
    ".draft and $matches_tag" <<< "$release" > /dev/null; then
    echo "::error::Release $release_id is no longer a draft for $RELEASE_TAG." >&2
    return 1
  fi
  printf '%s\n' "$release"
}

verify_assets() {
  jq -e --argjson expected "$1" '
    .assets as $uploaded |
    all($expected | to_entries[]; . as $file |
      any($uploaded[]; .name == $file.key and .state == "uploaded" and .digest == $file.value))
  ' > /dev/null
}

update_draft() {
  local release
  verify_tag_commit
  release=$(gh api --method PATCH "$release_endpoint" \
    -f tag_name="$RELEASE_TAG" -f target_commitish="$BUILD_SHA" "$@")
  if ! jq -e --arg tag "$RELEASE_TAG" '.draft and .tag_name == $tag' <<< "$release" > /dev/null; then
    echo "::error::GitHub did not retain $RELEASE_TAG on draft $release_id."
    return 1
  fi
}

update_build_note() {
  local body updated_body
  body=$(jq -r '.body // ""' <<< "$1")
  updated_body=$(jq -nr --arg note "$2" --arg body "$body" '
    $body | sub("^(Built from commit|Updating Windows packages from commit) [0-9a-f]{40} in \\[Actions run [0-9]+\\]\\([^\\r\\n]+\\)\\.(\\r?\\n)*(<!-- dmdext-windows-(assets|tag): [^\\r\\n]* -->(\\r?\\n)*)*"; "") |
    if . == "" then $note else $note + "\n\n" + . end
  ')
  if [[ "$updated_body" != "$body" ]]; then
    update_draft -f body="$updated_body"
  elif [[ $(jq -r '.tag_name' <<< "$1") != "$RELEASE_TAG" ]]; then
    update_draft
  fi
}

# GitHub's tag lookup omits drafts. Select the release once, then address its ID for all edits.
releases=$(gh api "repos/$GH_REPO/releases?per_page=100" --paginate |
  jq -sc --arg tag "$RELEASE_TAG" --arg marker "$tag_marker" "[.[][] | select($matches_tag)]")
release_count=$(jq 'length' <<< "$releases")
if (( release_count > 1 )); then
  echo "::error::Multiple releases found for $RELEASE_TAG"
  exit 1
fi

if (( release_count == 0 )); then
  prerelease=false
  if [[ "$RELEASE_TAG" == *-* ]]; then
    prerelease=true
  fi
  verify_tag_commit
  release_id=$(gh api --method POST "repos/$GH_REPO/releases" \
    -f tag_name="$RELEASE_TAG" -f target_commitish="$BUILD_SHA" -f name="$RELEASE_TAG" \
    -F draft=true -F prerelease="$prerelease" -F generate_release_notes=true -f body="$staging_note" --jq .id)
elif [[ $(jq '.[0].draft' <<< "$releases") == false ]]; then
  echo "Release $RELEASE_TAG is already published."
  exit 0
else
  release_id=$(jq -r '.[0].id' <<< "$releases")
fi

release_endpoint="repos/$GH_REPO/releases/$release_id"
upload_url="https://uploads.github.com/$release_endpoint/assets"

draft=$(read_draft)
recorded=$(jq -c --arg prefix "Built from commit $BUILD_SHA in [Actions run " '
  (.body // "") | select(startswith($prefix)) | split("\n")[1] // "" |
  rtrimstr("\r") | capture("^<!-- dmdext-windows-assets: (?<manifest>.*) -->$").manifest |
  fromjson? | objects | select(all(.[]; type == "string" and test("^sha256:[0-9a-f]{64}$")))
' <<< "$draft")
# Rebuilt ZIPs and MSIs can differ byte for byte. Compare to the manifest from the successful upload.
if [[ -n "$recorded" ]] &&
  jq -e --argjson recorded "$recorded" 'keys == ($recorded | keys)' <<< "$manifest" > /dev/null &&
  verify_assets "$recorded" <<< "$draft"; then
  if [[ $(jq -r '.tag_name' <<< "$draft") != "$RELEASE_TAG" ]]; then
    update_draft
  fi
  echo "Verified all four draft assets for $BUILD_SHA."
  exit 0
fi

# An interrupted replacement must never look like a complete build for the previous commit.
update_build_note "$draft" "$staging_note"

for name in "${names[@]}"; do
  asset="$ARTIFACT_DIR/$name"
  digest=${digests[$name]}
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
if ! verify_assets "$manifest" <<< "$draft"; then
  echo "::error::Draft $release_id is missing one or more verified Windows assets."
  exit 1
fi
update_build_note "$draft" "$completed_note"
verify_tag_commit
