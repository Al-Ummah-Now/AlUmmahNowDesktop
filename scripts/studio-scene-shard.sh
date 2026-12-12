# shellcheck shell=bash
# Shared by the Linux scene lists. --list enumerates every scene without starting the app.
studio_shard_init() {
  studio_list=false
  studio_scene_index=0
  if [[ ${1:-} == --list ]]; then
    studio_list=true
    return
  fi

  SHARD_INDEX=${SHARD_INDEX:-0}
  SHARD_TOTAL=${SHARD_TOTAL:-1}
  if ! [[ $SHARD_INDEX =~ ^(0|[1-9][0-9]*)$ && $SHARD_TOTAL =~ ^[1-9][0-9]*$ ]] ||
      (( SHARD_INDEX >= SHARD_TOTAL )); then
    echo "Invalid Studio scene shard: $SHARD_INDEX of $SHARD_TOTAL" >&2
    return 2
  fi
}

studio_scene_selected() {
  if [[ $studio_list == true ]]; then
    printf '%s\n' "$1"
    return 1
  fi

  # Round robin spreads groups of similar scenes across runners.
  local shard=$((studio_scene_index % SHARD_TOTAL))
  studio_scene_index=$((studio_scene_index + 1))
  [[ $shard == "$SHARD_INDEX" ]]
}
