#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$repo_root"

version_args=()
if (($# > 1)); then
    echo "Usage: $0 [semver]" >&2
    exit 2
fi
if (($# == 1)); then
    version_args=("-p:Version=$1")
fi

for project in src/BuildingBlocks/*/BuildingBlocks.*.csproj; do
    dotnet pack "$project" --configuration Release --output "${PACKAGE_OUTPUT_PATH:-artifacts/packages}" ${version_args[@]+"${version_args[@]}"}
done
