#!/bin/sh
# Copies the screenshots and icons from docs/ into site/ for a local preview.
# The Pages workflow does the same at deploy time; docs/ stays the single source.
set -e
root="$(cd "$(dirname "$0")/.." && pwd)"
mkdir -p "$root/site/img"
cp "$root"/docs/screenshots/*.png "$root/site/img/" 2>/dev/null || echo "docs/screenshots/*.png not found yet; screenshots will be missing."
cp "$root/docs/icon.ico" "$root/site/favicon.ico"
cp "$root/docs/witnix-icon.svg" "$root/site/img/icon.svg"
echo "Assets copied into site/."
