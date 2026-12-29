"""Refresh the native library in the build copy if the C++ source has changed."""
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import sys

# Normalized UTF-8, so a Git CRLF checkout can use the same prebuilt desktop plugins.
PREBUILT_SOURCE = "6d2507c2471106bab7d2b73a083c0db34f59e67e71f54720b29c394783c14633"


def prepare_physics(project, targets, force=False):
    root = project / "Assets/Plugins"
    src = "Source/Dopri54Physics.cpp"
    source = (root / src).read_text(encoding="utf-8").encode("utf-8")
    if not force and hashlib.sha256(source).hexdigest() == PREBUILT_SOURCE:
        return

    def run(*args):
        print("Compiling physics:", *map(str, args), flush=True)
        subprocess.run(args, cwd=root, check=True)

    common = ["-std=c++17", "-O2"]
    if "windows" in targets:
        gxx = "g++" if sys.platform == "win32" else "x86_64-w64-mingw32-g++"
        run(gxx, *common, "-static", "-shared", src, "-o", "x86_64/PhysicsPlugin.dll")
    if "linux" in targets:
        compiler = {"linux": ["g++"], "win32": ["wsl.exe", "--exec", "g++"],
                    "darwin": ["x86_64-linux-gnu-g++"]}[sys.platform]
        run(*compiler, *common, "-fvisibility=hidden", "-fPIC", "-shared",
            "-static-libgcc", "-static-libstdc++", src, "-o", "x86_64/libPhysicsPlugin.so")
    if "macos" in targets:
        dest = "libPhysicsPlugin.dylib"
        flags = [*common, "-fvisibility=hidden", "-dynamiclib", "-Wl,-install_name,@rpath/" + dest]
        if sys.platform == "darwin":
            run("clang++", *flags, "-arch", "x86_64", "-arch", "arm64",
                "-mmacosx-version-min=11.0", src, "-o", dest)
        else:
            tools = Path(__file__).resolve().parents[1] / "Builds/_tools"
            zig = os.getenv("ZIG") or shutil.which("zig") or tools / "zig-x86_64-windows-0.14.1/zig.exe"
            slices = []
            for arch in ("x86_64", "aarch64"):
                out = project.parent / (arch + ".dylib")
                run(zig, "c++", "-target", arch + "-macos.11.0", *flags, src, "-o", out)
                slices.append(out)
            run("llvm-lipo", "-create", *slices, "-output", dest)
