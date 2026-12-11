import os
import runpy
import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path
from textwrap import dedent


selector = runpy.run_path(str(Path(__file__).with_name("select-shared-package-groups.py")))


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
        for path in selector["VERSION_PROJECTS"].values():
            (self.root / path).parent.mkdir(parents=True, exist_ok=True)

    def run_command(self, *args):
        result = subprocess.run(args, cwd=self.root, env=self.env, capture_output=True, text=True)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        return result.stdout

    def write_version(self, group, properties):
        path = self.root / selector["VERSION_PROJECTS"][group]
        path.write_text(
            f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>{properties}</PropertyGroup></Project>',
            encoding="utf-8",
        )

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

    def test_only_changed_versions_are_selected(self):
        self.install_scripts()
        self.write_version("messages", "<Version>1.0.0</Version>")
        self.write_version("grpc", "<Version>1.0.0</Version>")
        self.write_version("building-blocks", "")
        props = self.root / "src/BuildingBlocks/Directory.Build.props"
        props.write_text(
            "<Project><PropertyGroup><VersionPrefix>1.0.0</VersionPrefix>"
            "<VersionSuffix>preview.1</VersionSuffix></PropertyGroup></Project>",
            encoding="utf-8",
        )
        baseline = self.commit_versions()
        self.assertEqual(self.run_command("python3", "scripts/select-shared-package-groups.py", baseline), "")

        self.write_version("grpc", "<Version>1.1.0</Version>")
        props.write_text(props.read_text(encoding="utf-8").replace("preview.1", "preview.2"), encoding="utf-8")
        self.assertEqual(
            self.run_command("python3", "scripts/select-shared-package-groups.py", baseline).splitlines(),
            ["messages-dependency 1.0.0", "grpc 1.1.0", "building-blocks 1.0.0-preview.2"],
        )

    def test_selector_uses_release_package_versions_except_for_pinned_messages(self):
        self.install_scripts()
        for group in selector["VERSION_PROJECTS"]:
            self.write_version(group, "<Version>1.0.0</Version><PackageVersion>1.0.0</PackageVersion>")
        baseline = self.commit_versions()

        self.write_version("messages", "<Version>1.1.0</Version><PackageVersion>1.0.0</PackageVersion>")
        self.write_version(
            "grpc",
            "<Version>1.0.0</Version><PackageVersion>1.0.0</PackageVersion>"
            """<PackageVersion Condition="'$(Configuration)' == 'Release'">1.2.0</PackageVersion>""",
        )
        self.write_version("building-blocks", "<Version>1.3.0</Version><PackageVersion>1.0.0</PackageVersion>")

        self.assertEqual(
            self.run_command("python3", "scripts/select-shared-package-groups.py", baseline).splitlines(),
            ["messages 1.1.0", "grpc 1.2.0"],
        )

    def test_base_project_uses_current_sdk_after_sdk_upgrade(self):
        self.install_scripts()
        self.write_version("messages", "<Version>1.0.0</Version>")
        self.write_version("grpc", "<Version>1.0.0</Version>")
        self.write_version("building-blocks", "<VersionPrefix>1.0.0</VersionPrefix>")
        messages = self.root / selector["VERSION_PROJECTS"]["messages"]
        sdk_pin = messages.with_name("global.json")
        sdk_pin.write_text('{"sdk":{"version":"99.0.100","rollForward":"disable"}}', encoding="utf-8")
        baseline = self.commit_versions()

        sdk_pin.unlink()
        self.write_version("messages", "<Version>1.1.0</Version>")
        self.assertEqual(
            self.run_command("python3", "scripts/select-shared-package-groups.py", baseline).splitlines(),
            ["messages 1.1.0"],
        )

    def test_zero_before_sha_uses_first_parent_or_empty_tree(self):
        self.install_scripts()
        self.write_version("messages", "<Version>1.0.0</Version>")
        self.write_version("grpc", "<Version>1.0.0</Version>")
        self.write_version("building-blocks", "<VersionPrefix>1.0.0</VersionPrefix>")
        self.commit_versions()
        command = ("python3", "scripts/select-shared-package-groups.py", "0" * 40)
        self.assertEqual(
            self.run_command(*command).splitlines(),
            ["messages 1.0.0", "grpc 1.0.0", "building-blocks 1.0.0"],
        )
        self.write_version("grpc", "<Version>1.1.0</Version>")
        self.commit_versions()
        self.assertEqual(self.run_command(*command).splitlines(), ["grpc 1.1.0"])

    def test_pack_stages_changed_packages_and_message_dependency(self):
        scripts = self.install_scripts("pack-shared-packages.sh", "pack-building-blocks.sh")
        (scripts / "verify-contracts-package.sh").write_text("exit 0\n", encoding="utf-8")
        self.write_version("messages", "<Version>1.0.0</Version>")
        self.write_version("grpc", "<Version>1.0.0</Version>")
        self.write_version("building-blocks", "<VersionPrefix>1.0.0</VersionPrefix>")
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
            if [[ "$1" == msbuild ]]; then
                exec "$REAL_DOTNET" "$@"
            fi
            [[ "$#" == 6 && "$1" == pack && "$4" == Release ]]
            case "$2:$3:$5" in
                */Booking.Grpc.Contracts.csproj:-c:-o) package=Booking.Grpc.Contracts.1.0.0.nupkg ;;
                */BuildingBlocks.Core.csproj:--configuration:--output) package=BuildingBlocks.Core.1.1.0-preview.1.nupkg ;;
                *) exit 1 ;;
            esac
            touch -- "$6/$package"
        """), encoding="utf-8")
        dotnet.chmod(0o755)
        self.env["REAL_DOTNET"] = shutil.which("dotnet")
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
