#!/bin/bash
# Shows how many times each RetroShelf release file was downloaded (from GitHub's release download counts).
# In-app updates count too, because the app downloads the same DMG files.
set -euo pipefail
REPO="${1:-anup-khanal/retro-shelf}"
gh api "repos/$REPO/releases" --paginate --jq '.[] | "\(.tag_name)\t\(.published_at[:10])\t" + ([.assets[] | "\(.name): \(.download_count)"] | join("   ")) + "\ttotal \([.assets[].download_count] | add // 0)"' | column -t -s $'\t'
echo
gh api "repos/$REPO/releases" --paginate --jq '[.[].assets[].download_count] | add // 0' | awk '{s+=$1} END {print "All releases: " s " downloads"}'
