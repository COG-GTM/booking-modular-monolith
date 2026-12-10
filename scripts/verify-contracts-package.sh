#!/usr/bin/env bash
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root/src/Contracts/Booking.Contracts.Messages"
project=Booking.Contracts.Messages.csproj
IFS= read -r version < <(dotnet msbuild "$project" -nologo -getProperty:Version)
IFS= read -r framework < <(dotnet msbuild "$project" -nologo -getProperty:TargetFramework)
package="$root/nuget-feed/Booking.Contracts.Messages.$version.nupkg"
assembly=Booking.Contracts.Messages.dll

if [[ ! -f "$package" ]]; then
    echo "Missing contracts package: $package" >&2
    exit 1
fi

output="$(mktemp -d)"
trap 'rm -r -- "$output"' EXIT

dotnet build "$project" --configuration Release --no-incremental --output "$output"
unzip -p "$package" "lib/$framework/$assembly" > "$output/packaged.dll"
if ! cmp -s "$output/$assembly" "$output/packaged.dll"; then
    echo "Contracts package $version does not match the Release assembly built from source." >&2
    exit 1
fi

echo "Verified Booking.Contracts.Messages $version ($framework) against source."
