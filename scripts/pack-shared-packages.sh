#!/usr/bin/env bash
set -euo pipefail

if (($# != 2)); then
    echo "Usage: $0 <base-commit> <output-directory>" >&2
    exit 2
fi

output="$(realpath -m -- "$2")"
cd "$(dirname "${BASH_SOURCE[0]}")/.."
selected="$(python3 scripts/select-shared-package-groups.py "$1")"
mkdir -p "$output/packed" "$output/publish"
bash scripts/verify-contracts-package.sh
dotnet pack src/Contracts/Grpc/Booking.Grpc.Contracts.csproj -c Release -o "$output/packed"
PACKAGE_OUTPUT_PATH="$output/packed" bash scripts/pack-building-blocks.sh

if [[ -z "$selected" ]]; then
    echo "No shared package versions changed."
    exit 0
fi

while read -r group version; do
    echo "Staging $group $version for release."
    case "$group" in
        messages) cp "nuget-feed/Booking.Contracts.Messages.$version.nupkg" "$output/publish/" ;;
        messages-dependency)
            mkdir -p "$output/publish/dependencies"
            cp "nuget-feed/Booking.Contracts.Messages.$version.nupkg" "$output/publish/dependencies/"
            ;;
        grpc) cp "$output/packed/Booking.Grpc.Contracts.$version.nupkg" "$output/publish/" ;;
        building-blocks) cp "$output/packed"/BuildingBlocks.*."$version".nupkg "$output/publish/" ;;
        *) echo "Unknown package group: $group" >&2; exit 1 ;;
    esac
done <<< "$selected"
