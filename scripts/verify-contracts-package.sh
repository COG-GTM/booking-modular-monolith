#!/usr/bin/env bash
set -euo pipefail

export DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 DOTNET_CLI_TELEMETRY_OPTOUT=1

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root/src/Contracts/Booking.Contracts.Messages"
project=Booking.Contracts.Messages.csproj
version="$(dotnet msbuild "$project" -nologo -getProperty:Version | tail -n 1)"
framework="$(dotnet msbuild "$project" -nologo -getProperty:TargetFramework | tail -n 1)"
package="$root/nuget-feed/Booking.Contracts.Messages.$version.nupkg"
assembly=Booking.Contracts.Messages.dll

git -C "$root" ls-files -z --cached --others --exclude-standard -- '*.csproj' |
    python3 -c '
import os
from pathlib import Path
import sys
import xml.etree.ElementTree as ET

root, version = sys.argv[1:]
expected = f"[{version}]"
invalid = False
for entry in set(sys.stdin.buffer.read().split(b"\0")) - {b""}:
    path = Path(root, os.fsdecode(entry))
    if not path.is_file():
        continue
    for reference in ET.parse(path).iter():
        if reference.tag.rsplit("}", 1)[-1] != "PackageReference":
            continue
        ids = (part.strip().casefold() for key in ("Include", "Update") for part in reference.get(key, "").split(";"))
        if "booking.contracts.messages" not in ids:
            continue
        versions = [reference.attrib[key] for key in ("Version", "VersionOverride") if key in reference.attrib]
        versions += [child.text for child in reference if child.tag.rsplit("}", 1)[-1] in ("Version", "VersionOverride")]
        if not versions or any(value != expected for value in versions):
            print(f"{os.fsdecode(entry)}: Booking.Contracts.Messages must be pinned to {expected}.", file=sys.stderr)
            invalid = True
sys.exit(invalid)
' "$root" "$version"

if [[ ! -f "$package" ]]; then
    echo "Missing contracts package: $package" >&2
    exit 1
fi

output="$(mktemp -d)"
trap 'rm -r -- "$output"' EXIT

python3 - "$package" "$framework" "$assembly" "$output/packaged.dll" <<'PY'
from pathlib import Path
import sys
from zipfile import ZipFile

package, framework, assembly, dll = sys.argv[1:]
assembly_path = f"lib/{framework}/{assembly}"
stem = assembly_path.removesuffix(".dll")
allowed = {
    "lib/",
    f"lib/{framework}/",
    assembly_path,
    f"{stem}.xml",
    f"{stem}.pdb",
    "Booking.Contracts.Messages.nuspec",
    "[Content_Types].xml",
    "_rels/",
    "_rels/.rels",
    "package/",
    "package/services/",
    "package/services/metadata/",
    "package/services/metadata/core-properties/",
}
metadata = "package/services/metadata/core-properties/"
with ZipFile(package) as archive:
    seen = set()
    for name in archive.namelist():
        if name in seen:
            sys.exit(f"Duplicate contracts package entry: {name!r}")
        seen.add(name)
        core_properties = name.removeprefix(metadata)
        if name in allowed or name.casefold() in ("readme", "readme.md", "readme.txt"):
            continue
        if name.startswith(metadata) and "/" not in core_properties and core_properties.endswith(".psmdcp"):
            continue
        sys.exit(f"Unexpected contracts package entry: {name!r}")
    if assembly_path not in seen:
        sys.exit(f"Missing contracts package assembly: {assembly_path}")
    Path(dll).write_bytes(archive.read(assembly_path))
PY

dotnet build "$project" --configuration Release --no-incremental --output "$output"
if ! cmp -s "$output/$assembly" "$output/packaged.dll"; then
    echo "Contracts package $version does not match the Release assembly built from source." >&2
    exit 1
fi

echo "Verified Booking.Contracts.Messages $version ($framework) against source."
