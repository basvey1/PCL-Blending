#!/usr/bin/env python3
"""Run LF checks in this checkout. Never publishes, stamps sources or simulates a hosted runner."""
import argparse
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import time

ROOT = Path(__file__).resolve().parents[1]
LOGS = ROOT / "artifacts/local-ci"
MAIN = "modern/Main/PCL-Living-Fork.Modern.csproj"
FACADE = "tests/PCLLF.Native.Facade.Tests/PCLLF.Native.Facade.Tests.csproj"
BASELINE = "f4aa0fae62c3ee8af24c81e61844c8fdd13c8983"
SHARED = "c774ae4c85fd94e0eaa171db21e78a65870df19b"
STRICT = ("modern/Core/PCLLF.Core.csproj", "PCLLF.WPF.Core/PCLLF.WPF.Core.csproj",
          "modern/Presentation/PCLLF.Presentation.Modern.csproj",
          "modern/BuildResources/ResourceGenerator.csproj", "modern/BuildEvents/filter-task/Lf.Build.Tasks.csproj")
EXPLICIT = ("glass-onboarding-tour", "launch-relaunch", "mmc-launch-replay", "mmc-phase2-launch")
REVIEW = (
    "application-services", "launcher-lifecycle", "launch-dependencies", "launch-process",
    "glass-shell", "glass-window", "glass-context-navigation", "glass-presentation",
    "glass-projection-regressions", "glass-reported-regressions", "glass-modal-lifecycle",
    "theme-transition", "workbench-commands", "account-ui", "glass-account-ui",
    "skin-site-authentication", "skin-library", "updater", "launcher-update-page",
    "classic-shell", "onboarding-backend", "resource-detail-loader-filters",
    "pack-root-install", "mmc-managed-import", "modpack-update", "resource-updates",
)
SUITES = ("quick", "tools", "migration", "wpf", "native", "facade", "history", "package")


def run(name, *cmd):
    log = LOGS / (name + ".log")
    print(f"RUN  {name}", flush=True)
    start = time.monotonic()
    with log.open("wb") as output:
        result = subprocess.run(cmd, stdout=output, stderr=subprocess.STDOUT)
    if result.returncode:
        print("\n".join(log.read_text(encoding="utf-8", errors="replace").splitlines()[-15:]), file=sys.stderr)
        raise SystemExit(f"FAIL {name} (exit {result.returncode}): {log}")
    print(f"PASS {name} ({time.monotonic() - start:.1f}s)", flush=True)
    return log


def python_test(path, *args):
    return run(Path(path).stem, sys.executable, path, *args)


def configure_sdk(explicit):
    if not explicit and not os.getenv("DOTNET_ROOT") and os.name == "nt":
        # Prefer normal SDK discovery. Some desktop shells expose only SDK 9
        # on PATH and keep the user-installed SDK 10 alongside the editor.
        for home in (Path.home() / ".dotnet", Path.home() / ".codex/tools/dotnet10"):
            if (home / "dotnet.exe").is_file() and any((home / "sdk").glob("10.0.*")):
                explicit = home / "dotnet.exe"
                break
    if explicit:
        binary = Path(explicit).resolve(strict=True)
        if not binary.is_file():
            raise SystemExit("--dotnet requires the SDK executable")
        os.environ["DOTNET_ROOT"] = str(binary.parent)
    if os.getenv("DOTNET_ROOT"):
        os.environ["PATH"] = os.environ["DOTNET_ROOT"] + os.pathsep + os.environ["PATH"]
    if not shutil.which("dotnet"):
        raise SystemExit("Missing .NET 10 SDK. Set DOTNET_ROOT or --dotnet.")
    version = run("sdk", "dotnet", "--version").read_text().strip()
    if not version.startswith("10."):
        raise SystemExit("Use .NET 10 SDK via --dotnet or DOTNET_ROOT")
    if subprocess.check_output(["git", "-C", "MeloongCore", "rev-parse", "HEAD"], text=True).strip() != SHARED:
        raise SystemExit("Check the pinned MeloongCore submodule before testing")


def can_link():
    if os.name != "nt":
        return True
    with tempfile.TemporaryDirectory(prefix="lf-ci-link-") as tmp:
        try:
            (Path(tmp) / "probe").symlink_to(Path(tmp) / "missing")
        except OSError as error:
            if error.winerror != 1314:
                raise
            print("DEFER Windows symlink tests to release CI (WinError 1314).", flush=True)
            return False
    return True


def configure_java():
    for major in (8, 17, 21):
        key = f"PCLLF_MMC_TEST_JAVA{major}"
        if key in os.environ:
            continue
        home = os.getenv(f"JAVA_HOME_{major}_X64")
        if home:
            os.environ[key] = str(Path(home) / "bin/java.exe")
            continue
        # Probe standard installation paths without editing the launcher Java list.
        root = Path(os.environ["ProgramFiles"])
        for vendor in ("Java", "Microsoft", "Eclipse Adoptium"):
            for exe in sorted((root / vendor).glob("*/bin/java.exe"), reverse=True):
                marker = exe.parents[1] / "release"
                if not marker.is_file():
                    continue
                if re.search(rf'^JAVA_VERSION="(?:1\.)?{major}[."]', marker.read_text(errors="replace"), re.M):
                    os.environ[key] = str(exe)
                    break
            if key in os.environ:
                break


def build(project, config, *options, strict=True):
    run(f"{config}-{Path(project).stem}" + ("-link" if "-p:EnableLegacyLink=true" in options else ""),
        "dotnet", "build", project, "-c", config, "-p:ContinuousIntegrationBuild=true",
        "--disable-build-servers", "-nodeReuse:false", "-m:1", "-v:q",
        *(["-warnaserror"] if strict else []), *options)


def migration(requested, links):
    project = Path("tests/PCLLF.Migration.Tests/PCLLF.Migration.Tests.csproj")
    out = "bin/local-ci/Release/net10.0"
    build(project, "Release", f"-p:OutputPath={out}/", strict=False)
    host = project.parent / out / ("PCLLF.Migration.Tests.exe" if os.name == "nt" else "PCLLF.Migration.Tests")
    groups = requested
    if not groups:
        names = run("migration-registry", host, "--list-groups").read_text(encoding="utf-8").splitlines()
        groups = [n for n in names if not n.startswith("resources (alias for ")]
        if "legacy-java" not in groups or not all(re.fullmatch("[a-z0-9-]+", n) for n in groups):
            raise SystemExit("Unexpected migration registry")
    # The live JVM hand-off fixture has a short process-observation budget.
    # Run it in its own host before the memory- and I/O-heavy archive tests.
    if "legacy-java" in groups:
        run("migration-java", host, "--group", "legacy-java")
    args = [arg for group in groups if group != "legacy-java" for arg in ("--group", group)]
    if args:
        if not links:
            args.insert(0, "--defer-windows-links")
        run("migration-targeted" if requested else "migration", host, *args)


def native(config, strict):
    # Never copy bin/Release user profiles, saves or credentials into a fixture.
    out = f"bin/local-ci/{config}/net10.0-windows"
    if strict:
        for project in STRICT:
            build(project, "Release" if project.endswith("Lf.Build.Tasks.csproj") else config)
    build(MAIN, config, f"-p:OutputPath={out}/", strict=False)
    main = ROOT / "modern/Main" / out / "LivingPCL.dll"
    if strict:
        python_test("modern/BuildResources/tests/Test-NativeResources.py", "--main", main,
                    "--generator", f"modern/BuildResources/bin/{config}/net10.0/ResourceGenerator.dll",
                    "--dotnet", shutil.which("dotnet"))
        export = "tests/PCLLF.Mmc.Export.Tests/PCLLF.Mmc.Export.Tests.csproj"
        build(export, config)
        run(config+"-mmc-export", "dotnet", "run", "--project", export, "-c", config, "--no-build")
    return main


def facade(config, main, requested):
    out = f"bin/local-ci/{config}/net10.0-windows"
    build(FACADE, config, f"-p:LauncherMainAssembly={main}", f"-p:OutputPath={out}/", "-p:EnableDefaultPageItems=false")
    exe = ROOT / Path(FACADE).parent / out / "PCLLF.Native.Facade.Tests.exe"
    def registry(flag):
        names = json.loads(subprocess.check_output([exe, flag], text=True))
        if not names or len(set(names)) != len(names) or not all(re.fullmatch("[a-z0-9-]+", n) for n in names):
            raise SystemExit("Invalid facade registry")
        return names
    registered = registry("--list-groups")
    explicit = registry("--list-explicit-groups")
    if ("registry-data" not in registered or not set(EXPLICIT).issubset(explicit)
            or not set(REVIEW).issubset(registered)):
        raise SystemExit("Missing isolated facade group")
    groups = [n for n in registered if n != "registry-data"] + list(EXPLICIT)
    if requested:
        if not set(requested).issubset(groups):
            raise SystemExit("Unknown or hosted-only group: " + str(set(requested) - set(groups)))
        groups = requested
    configure_java()
    if set(groups).intersection(EXPLICIT):
        for major in (8, 17, 21):
            key = f"PCLLF_MMC_TEST_JAVA{major}"
            if not Path(os.getenv(key, "")).is_file():
                raise SystemExit(f"Set {key} to a Java {major} executable")
    failures = []
    for group in groups:
        try:
            run(f"{config}-facade-{group}", exe, "--groups", group)
        except SystemExit as error:
            print(error, file=sys.stderr)
            failures.append(group)
    if failures:
        raise SystemExit("Failed facade groups: " + ", ".join(failures))


def history(links):
    inventory = LOGS / "source-inventory.baseline.json"
    python_test("scripts/Inventory-Migration.py", "--ref", BASELINE, "--output", inventory)
    if inventory.read_text(encoding="utf-8") != Path("docs/migration/source-inventory.baseline.json").read_text(encoding="utf-8"):
        raise SystemExit("Source inventory differs from the committed LF baseline")
    if links:
        run("path-oracle", "powershell", "-NoProfile", "-File", "scripts/Test-MigrationResourcePaths.ps1",
            "-Mode", "RequireEquivalent", "-ReportPath", LOGS / "resource-paths.json")
    run("fixed-source", "powershell", "-NoProfile", "-File", "scripts/tests/Test-FixedLfSource.ps1")
    for shell in ("powershell", "pwsh"):
        run("vb-"+shell, shell, "-NoProfile", "-File", "scripts/tests/Test-VbCompilerDiscovery.ps1")
    run("historical-credentials", "powershell", "-NoProfile", "-File", "scripts/native-smoke/Test-HistoricalCredentialFailures.ps1")
    run("credential-factories", "pwsh", "-NoProfile", "-File", "scripts/tests/Test-CSharpCredentialFactories.ps1")


def package(config):
    with tempfile.TemporaryDirectory(prefix="lf-pack-") as temp:
        directory = Path(temp) / "native"
        run(config+"-package", "pwsh", "-NoProfile", "-File", "scripts/Build-Release.ps1",
            "-Configuration", config, "-OutputPath", directory)
        index = json.loads((directory / "NativeRelease.Artifacts.json").read_text(encoding="utf-8-sig"))
        payload = directory / next(a["fileName"] for a in index["artifacts"] if a["role"] == "native-exe")
        managed = Path("modern/Main/bin") / config / "net10.0-windows/win-x64"
        run(config+"-credentials", "pwsh", "-NoProfile", "-File", "scripts/tests/Test-NativeBuildCredentials.ps1",
            "-ManagedMainPath", managed / "LivingPCL.dll", "-NativeExecutablePath", payload, "-KeylessBuild")
        run(config+"-bridge", "pwsh", "-NoProfile", "-File", "scripts/tests/Test-BridgePayloadIdentity.ps1",
            "-BridgeBuildScript", "scripts/Build-UpdateBridge.ps1", "-NativePayloadPath", payload,
            "-ManagedPayloadPath", managed / "LivingPCL.dll", "-UnbundledAppHostPath", managed / "LivingPCL.exe",
            "-ForeignManagedPath", f"modern/BuildResources/bin/{config}/net10.0/ResourceGenerator.dll",
            "-NativeInspectorProject", "scripts/native-update-inspector/NativeUpdateInspector.csproj",
            "-NativeUpdaterSource", "modern/Main/Modules/ModernBundleIdentity.cs", "-EvidenceRoot", Path(temp) / "identity")
        if config == "Release":
            run("Release-slim", "pwsh", "-NoProfile", "-File", "scripts/Build-Release.ps1",
                "-Configuration", config, "-Slim", "-OutputPath", Path(temp) / "slim")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--suite", action="append", choices=(*SUITES, "review", "all"), help="Repeat to combine. Default: quick")
    parser.add_argument("--config", choices=["Debug", "Release", "both"])
    parser.add_argument("--dotnet", help="Path to the .NET 10 dotnet executable")
    parser.add_argument("--group", action="append", help="Select migration group (repeatable)")
    parser.add_argument("--facade-group", action="append", help="Select isolated Main group (repeatable)")
    args = parser.parse_args()
    os.chdir(ROOT)
    LOGS.mkdir(parents=True, exist_ok=True)
    os.environ.update(PYTHONUTF8="1", PYTHONDONTWRITEBYTECODE="1", MSBUILDDISABLENODEREUSE="1",
                      DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_CLI_USE_MSBUILD_SERVER="0", DOTNET_NOLOGO="1",
                      PCL_NATIVE_REPOSITORY_ROOT=str(ROOT), PCLLF_GLASS_INTERACTIVE="0")
    # Let each PowerShell edition resolve its own built-in modules. A PS7
    # PSModulePath passed through Python can shadow Windows PowerShell 5.1.
    for key in ("PCL_MS_CLIENT_ID", "PCL_CURSEFORGE_API_KEY", "PYTHONOPTIMIZE", "PSModulePath"):
        os.environ.pop(key, None)
    suites = set(args.suite or ())
    if args.group:
        suites.add("migration")
    if args.facade_group:
        suites.add("facade")
    if not suites:
        suites.add("quick")
    if "review" in suites:
        if len(suites) != 1 or args.group or args.facade_group:
            parser.error("Run --suite review separately")
        suites = {"quick", "tools", "migration", "wpf", "native", "facade"}
        args.facade_group = [*REVIEW, *EXPLICIT]
    if "all" in suites:
        if args.group or args.facade_group:
            parser.error("Do not narrow --suite all with individual groups")
        suites = set(SUITES)
    config = args.config or ("both" if "all" in (args.suite or []) else "Release")
    configs = ["Release", "Debug"] if config == "both" else [config]
    if suites - {"tools", "quick"}:
        if os.name != "nt" and suites - {"quick", "migration", "tools"}:
            parser.error("Use Windows for WPF, Main and historical checks")
        configure_sdk(args.dotnet)
    if suites & {"quick", "tools"}:
        if (LOGS / "python").is_dir():
            os.environ["PYTHONPATH"] = os.pathsep.join(filter(None, (str(LOGS / "python"), os.getenv("PYTHONPATH"))))
        run("yaml", sys.executable, "-c", "import yaml")
    if "quick" in suites:
        for script in ("Check-Documentation", "Check-Licenses", "tests/Test-MainCiGates", "Test-CnbMirror", "Test-CnbTrigger"):
            python_test(f"scripts/{script}.py")
    if "tools" in suites:
        for script in ("Test-MigrationSelection", "Test-Documentation", "Test-MmcAudit"):
            python_test(f"scripts/tests/{script}.py")
        python_test("scripts/tests/Test-NativeUpgradeQualification.py", "--junction-fallback")
    link_groups = {"resource-paths", "resource-files", "resources", "mmc-backend", "local-data", "personal-options", "keybindings"}
    needs_links = "history" in suites or ("migration" in suites and (not args.group or bool(link_groups.intersection(args.group))))
    links = not needs_links or can_link()
    if "migration" in suites:
        migration(args.group, links)
    if "history" in suites:
        history(links)
    for cfg in configs:
        if "wpf" in suites:
            project = "tests/PCLLF.Modern.Wpf.Tests/PCLLF.Modern.Wpf.Tests.csproj"
            build(project, cfg)
            run(cfg+"-wpf", "dotnet", "run", "--project", project, "-c", cfg, "--no-build", "--", ROOT)
        if suites & {"native", "facade"}:
            main_dll = native(cfg, "native" in suites)
            if "facade" in suites:
                facade(cfg, main_dll, args.facade_group)
            if "native" in suites:
                build(MAIN, cfg, "-p:EnableLegacyLink=true", f"-p:OutputPath=bin/local-ci-link/{cfg}/net10.0-windows/", strict=False)
        if "package" in suites:
            package(cfg)
    status = "PASS" if links else "PASS local subset (Windows symlink checks deferred)"
    print(status + ": " + ", ".join(sorted(suites)) + f" (logs: {LOGS})")


if __name__ == "__main__":
    main()
