import os
import runpy
import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path
from textwrap import dedent
from unittest.mock import patch


selector = runpy.run_path(str(Path(__file__).with_name("select-shared-package-groups.py")))


class PackageSelectionTests(unittest.TestCase):
    def test_only_changed_versions_are_selected(self):
        paths = selector["VERSION_FILES"]
        previous = {
            paths["messages"]: b"<Version>1.0.0</Version>",
            paths["grpc"]: b"<Version>1.0.0</Version>",
            paths["building-blocks"]: b"<VersionPrefix>1.0.0</VersionPrefix><VersionSuffix>preview.1</VersionSuffix>",
        }

        def xml(properties):
            return b"<Project><PropertyGroup>" + properties + b"</PropertyGroup></Project>"

        def git_output(args, **kwargs):
            if args[1] == "ls-tree":
                return "\n".join(previous)
            return xml(previous[args[-1].removeprefix("base:")])

        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            for filename, properties in previous.items():
                path = root / filename
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(xml(properties + b"<RepositoryUrl>https://github.com</RepositoryUrl>"))

            with patch.object(subprocess, "run"), patch.object(subprocess, "check_output", side_effect=git_output):
                self.assertEqual(list(selector["changed_groups"]("base", root)), [])

                (root / paths["grpc"]).write_bytes(xml(b"<Version>1.1.0</Version>"))
                (root / paths["building-blocks"]).write_bytes(
                    xml(b"<VersionPrefix>1.0.0</VersionPrefix><VersionSuffix>preview.2</VersionSuffix>")
                )
                self.assertEqual(
                    list(selector["changed_groups"]("base", root)),
                    [("messages-dependency", "1.0.0"), ("grpc", "1.1.0"), ("building-blocks", "1.0.0-preview.2")],
                )


class PackagePipelineTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.env = {
            **os.environ,
            "GIT_AUTHOR_NAME": "Package Pipeline Tests",
            "GIT_AUTHOR_EMAIL": "tests@example.com",
            "GIT_COMMITTER_NAME": "Package Pipeline Tests",
            "GIT_COMMITTER_EMAIL": "tests@example.com",
        }
        self.run_command("git", "init", "--quiet")
        for path in selector["VERSION_FILES"].values():
            (self.root / path).parent.mkdir(parents=True, exist_ok=True)

    def run_command(self, *args):
        result = subprocess.run(args, cwd=self.root, env=self.env, capture_output=True, text=True)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        return result.stdout

    def write_version(self, group, properties):
        path = self.root / selector["VERSION_FILES"][group]
        path.write_text(f"<Project><PropertyGroup>{properties}</PropertyGroup></Project>", encoding="utf-8")

    def commit_versions(self):
        self.run_command("git", "add", "src")
        self.run_command("git", "commit", "--quiet", "--no-gpg-sign", "-m", "Record package versions")
        return self.run_command("git", "rev-parse", "HEAD").strip()

    def install_scripts(self, *names):
        scripts = self.root / "scripts"
        scripts.mkdir()
        for name in ("select-shared-package-groups.py", *names):
            shutil.copyfile(Path(__file__).with_name(name), scripts / name)
        return scripts

    def test_selector_compares_versions_against_real_git_commit(self):
        self.install_scripts()
        self.write_version("messages", "<Version>1.0.0</Version>")
        self.write_version("grpc", "<Version>1.0.0</Version>")
        baseline = self.commit_versions()

        self.write_version("messages", "<Version>1.1.0</Version>")
        self.write_version("grpc", "<Version>1.0.0</Version><RepositoryUrl>https://example.com</RepositoryUrl>")
        self.write_version("building-blocks", "<VersionPrefix>2.0.0</VersionPrefix>")
        self.commit_versions()

        self.assertEqual(
            self.run_command("python3", "scripts/select-shared-package-groups.py", baseline).splitlines(),
            ["messages 1.1.0", "building-blocks 2.0.0"],
        )

    def test_pack_stages_changed_packages_and_message_dependency(self):
        scripts = self.install_scripts("pack-shared-packages.sh", "pack-building-blocks.sh")
        (scripts / "verify-contracts-package.sh").write_text("exit 0\n", encoding="utf-8")
        self.write_version("messages", "<Version>1.0.0</Version>")
        self.write_version("grpc", "<Version>1.0.0</Version>")
        self.write_version("building-blocks", "<VersionPrefix>1.0.0</VersionPrefix>")
        project = self.root / "src/BuildingBlocks/Core/BuildingBlocks.Core.csproj"
        project.parent.mkdir()
        project.write_text("<Project />", encoding="utf-8")
        baseline = self.commit_versions()

        self.write_version("building-blocks", "<VersionPrefix>1.1.0</VersionPrefix><VersionSuffix>preview.1</VersionSuffix>")
        feed = self.root / "nuget-feed"
        feed.mkdir()
        messages = "Booking.Contracts.Messages.1.0.0.nupkg"
        (feed / messages).touch()
        bin_dir = self.root / "bin"
        bin_dir.mkdir()
        dotnet = bin_dir / "dotnet"
        dotnet.write_text(dedent("""\
            #!/usr/bin/env bash
            set -euo pipefail
            [[ "$#" == 6 && "$1" == pack && "$4" == Release ]]
            case "$2:$3:$5" in
                */Booking.Grpc.Contracts.csproj:-c:-o) package=Booking.Grpc.Contracts.1.0.0.nupkg ;;
                */BuildingBlocks.Core.csproj:--configuration:--output) package=BuildingBlocks.Core.1.1.0-preview.1.nupkg ;;
                *) exit 1 ;;
            esac
            touch -- "$6/$package"
        """), encoding="utf-8")
        dotnet.chmod(0o755)
        self.env["PATH"] = f"{bin_dir}{os.pathsep}{self.env['PATH']}"

        output = self.root / "test output"
        self.run_command("bash", "scripts/pack-shared-packages.sh", baseline, str(output))

        building_blocks = "BuildingBlocks.Core.1.1.0-preview.1.nupkg"
        self.assertCountEqual(
            [path.name for path in (output / "packed").iterdir()],
            ["Booking.Grpc.Contracts.1.0.0.nupkg", building_blocks],
        )
        publish = output / "publish"
        self.assertCountEqual([path.name for path in publish.glob("*.nupkg")], [building_blocks])
        self.assertCountEqual([path.name for path in (publish / "dependencies").iterdir()], [messages])


if __name__ == "__main__":
    unittest.main()
