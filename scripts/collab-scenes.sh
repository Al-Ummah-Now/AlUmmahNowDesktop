#!/usr/bin/env bash
# The Studio frames of collaborations, one "<tab> <scene>" a line; a line without a scene shows the tab while they are off.
# Usage: collab-scenes.sh <dark|light>
if [[ $1 == light ]]; then
  printf '%s\n' "videos collab-field" "videos collab-invitations" "videos collab-preview" "videos collab-settings" "uploads collab-upload"
  exit
fi
for scene in field field-search field-refused invitations joined empty decline leave preview preview-waits settings; do echo "videos collab-$scene"; done
printf '%s\n' "uploads collab-upload" "uploads collab-upload-failed" "general collab-general" "live collab-recording" "analytics collab-analytics" "customization layout-collaborations" "videos " "uploads "
