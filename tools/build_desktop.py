"""Build standalone players from a snapshot of the saved project, even while Unity is open."""
import argparse
from contextlib import contextmanager
import hashlib
import os
from pathlib import Path
import platform
import plistlib
import re
import shutil
import stat
import subprocess
import sys
import tempfile
import zipfile

from desktop_physics import prepare_physics

ROOT = Path(__file__).resolve().parents[1]
BUILDS = ROOT / "Builds"
UNITY_VERSION = "6000.0.85f2"
APP = "OrbitalControlSimulator"
TARGETS = {
    "windows": ("Win64", "-buildWindows64Player", ".exe", "PhysicsPlugin.dll"),
    "linux": ("Linux64", "-buildLinux64Player", ".x86_64", "libPhysicsPlugin.so"),
    "macos": ("OSXUniversal", "-buildOSXUniversalPlayer", ".app", "libPhysicsPlugin.dylib"),
}
HOST = {"Windows": "windows", "Linux": "linux", "Darwin": "macos"}[platform.system()]


def editor():
    if os.getenv("UNITY_EDITOR"):
        return Path(os.environ["UNITY_EDITOR"])
    if HOST == "windows":
        local = Path(os.environ["LOCALAPPDATA"]) / "Unity/Editors"
        hub = Path(os.environ["ProgramFiles"]) / "Unity/Hub/Editor"
        for base in (local, hub):
            exe = base / UNITY_VERSION / "Editor/Unity.exe"
            if exe.is_file():
                return exe
    elif HOST == "macos":
        return Path("/Applications/Unity/Hub/Editor") / UNITY_VERSION / "Unity.app/Contents/MacOS/Unity"
    else:
        return Path.home() / "Unity/Hub/Editor" / UNITY_VERSION / "Editor/Unity"


def revision():
    try:
        return subprocess.check_output(
            ["git", "describe", "--tags", "--always", "--dirty"], cwd=ROOT,
            stderr=subprocess.DEVNULL, text=True).strip()
    except (FileNotFoundError, subprocess.CalledProcessError):
        return "local"


def smoke(executable, log):
    subprocess.run([str(executable), "-batchmode", "-nographics", "-orbitSmokeTest",
                    "-logFile", str(log)], check=True, timeout=90)
    text = log.read_text(encoding="utf-8", errors="replace")
    if "ORBIT_SMOKE_PASS" not in text or re.search(r"^\w+(?:\.\w+)*Exception:", text, re.M):
        raise RuntimeError(f"Player check failed. See {log}")
    print(next(line for line in text.splitlines() if "ORBIT_SMOKE_PASS" in line), flush=True)


def package(player, target, label, release):
    _, _, suffix, plugin = TARGETS[target]
    entry = player / (APP + suffix)
    exe = entry
    if target == "macos":
        info = plistlib.loads((entry / "Contents/Info.plist").read_bytes())
        exe = entry / "Contents/MacOS" / info["CFBundleExecutable"]
    if not exe.is_file():
        raise RuntimeError(f"Missing executable in {player}")
    for assembly in ("CoreRuntime.dll", "OrbitalMath.dll"):
        if not any(player.rglob(assembly)):
            raise RuntimeError(f"Missing {assembly} in {player}")
    # The DLL can be present even if Unity dropped the scene's script references.
    assets = list(player.rglob("globalgamemanagers.assets"))
    if len(assets) != 1 or b"SimulationBootstrap" not in assets[0].read_bytes():
        raise RuntimeError(f"Missing scene bootstrap in the {target} player. See {BUILDS}/{target}-build.log")
    if [p.name for p in player.rglob("*PhysicsPlugin.*") if "DoNotShip" not in str(p)] != [plugin]:
        raise RuntimeError(f"Expected only {plugin} in {player}")
    if target == HOST:
        smoke(exe, BUILDS / f"{target}-smoke.log")

    shutil.copyfile(ROOT / "LICENSE", player / "LICENSE.txt")
    shutil.copyfile(ROOT / "Assets/Scripts/Core/Data/Parsing/Sgp4/NOTICE.txt", player / "SGP4-NOTICE.txt")
    tmp = ROOT / "Assets/DefaultUnity/TextMesh Pro"
    for src in (tmp / "Fonts/LiberationSans - OFL.txt", tmp / "Sprites/EmojiOne Attribution.txt"):
        shutil.copy(src, player)
    (player / "Start Here.txt").write_text(
        f"Orbital Control Simulator   {label}\n\n"
        f"Extract the entire ZIP first. Keep the files together and open {entry.name}.\n"
        "Choose Start sandbox, Missions or Start with tutorial. Try Missions > Orbital Basics > A Little Higher on Easy.\n"
        "F11 switches between fullscreen and a resizable window. Esc opens the simulation menu. Ctrl+S saves your sandbox.\n", encoding="utf-8")

    name = f"{APP}-{label}-{target}.zip"
    temp = player.parent / name
    with zipfile.ZipFile(temp, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
        for path in sorted(player.rglob("*")):
            rel = path.relative_to(player)
            if any("DoNotShip" in part or "BackUpThisFolder" in part for part in rel.parts):
                continue
            if path.is_dir() and not path.is_symlink():
                continue
            info = zipfile.ZipInfo((Path(APP) / rel).as_posix())
            info.create_system = 3
            if path.is_symlink():
                info.external_attr = (stat.S_IFLNK | 0o777) << 16
                archive.writestr(info, os.readlink(path))
                continue
            runnable = path == exe or "MacOS" in rel.parts or path.suffix in (".so", ".dylib", ".x86_64", ".exe")
            info.external_attr = (stat.S_IFREG | (0o755 if runnable else 0o644)) << 16
            info.compress_type = zipfile.ZIP_DEFLATED
            with path.open("rb") as source, archive.open(info, "w") as dest:
                shutil.copyfileobj(source, dest, 1024 * 1024)
    with zipfile.ZipFile(temp) as archive:
        if archive.testzip() is not None:
            raise RuntimeError(f"Corrupt ZIP: {name}")
    output = release / name
    temp.replace(output)
    digest = hashlib.sha256()
    with output.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    output.with_suffix(".zip.sha256").write_text(f"{digest.hexdigest()}  {output.name}\n", encoding="ascii")
    print(f"Created {output}", flush=True)


@contextmanager
def snapshot():
    # Unity's script map can go stale when Library moves to a different
    # project path. Keep compiled shaders only, never the asset database.
    cache = BUILDS / "DesktopLibrary"
    cached = ("ShaderCache", "ShaderCache.db")
    cache.mkdir(exist_ok=True)
    if cache.resolve().parent != BUILDS.resolve():
        raise RuntimeError("Unexpected build cache location")
    # Unity packages can exceed MAX_PATH. Let Python use extended paths for
    # cleanup while the editor still receives a normal project path.
    parent = str(BUILDS.resolve())
    if os.name == "nt":
        parent = "\\\\?\\" + ("UNC\\" + parent[2:] if parent.startswith("\\\\") else parent)
    with tempfile.TemporaryDirectory(prefix="desktop-", dir=parent) as work:
        project = BUILDS / Path(work).name / "Project"
        for folder in ("Assets", "Packages", "ProjectSettings"):
            shutil.copytree(ROOT / folder, project / folder)
        library = project / "Library"
        library.mkdir()
        try:
            for name in cached:
                entry = cache / name
                if entry.exists():
                    if entry.resolve().parent != cache.resolve():
                        raise RuntimeError("Unexpected shader cache location")
                    entry.rename(library / name)
            yield project
        finally:
            for name in cached:
                entry = library / name
                if entry.exists() and not (cache / name).exists():
                    entry.rename(cache / name)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--unity", type=Path, default=editor(), help="Path to the Unity Editor executable")
    parser.add_argument("--label", default=revision(), help="ZIP version, defaults to git describe")
    parser.add_argument("--targets", nargs="+", choices=TARGETS, default=list(TARGETS))
    parser.add_argument("--rebuild-physics", action="store_true", help="Recompile native libraries even if the solver source is unchanged")
    args = parser.parse_args()
    if not args.unity or not args.unity.is_file():
        parser.error(f"Install Unity {UNITY_VERSION} with desktop build support or pass --unity PATH")
    label = re.sub(r"[^A-Za-z0-9._-]", "-", args.label)[:80]
    if not label:
        parser.error("Empty build label")
    release = BUILDS / "Releases"
    release.mkdir(parents=True, exist_ok=True)
    with snapshot() as project:
        prepare_physics(project, args.targets, args.rebuild_physics)
        workspace = project.parent
        for target in dict.fromkeys(args.targets):
            platform_id, flag, suffix, _ = TARGETS[target]
            player = workspace / target
            player.mkdir()
            log = BUILDS / f"{target}-build.log"
            print(f"Building {target} ... {log}", flush=True)
            subprocess.run([str(args.unity.resolve()), "-batchmode", "-nographics", "-quit",
                            "-accept-apiupdate", "-projectPath", str(project), "-buildTarget", platform_id,
                            flag, str(player / (APP + suffix)), "-logFile", str(log)], check=True)
            package(player, target, label, release)


if __name__ == "__main__":
    try:
        main()
    except (OSError, subprocess.SubprocessError, RuntimeError) as error:
        sys.exit(f"Build failed: {error}\nSee {BUILDS} for logs.")
