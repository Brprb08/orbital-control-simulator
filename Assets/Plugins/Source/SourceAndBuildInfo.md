# Desktop physics plugin

Unity calls the C++17 solver in [Dopri54Physics.cpp](Dopri54Physics.cpp) through [NativePhysics](../../Scripts/Physics/Integration/NativePhysics.cs). The import name is `PhysicsPlugin` on all three platforms.

| Target | Library relative to Assets/Plugins |
| --- | --- |
| Windows x64 | `x86_64/PhysicsPlugin.dll` |
| Linux x64 | `x86_64/libPhysicsPlugin.so` |
| macOS Intel and Apple silicon | `libPhysicsPlugin.dylib` |

## Building a player

[Desktop builds](../../../docs/Technical.md#desktop-builds) reuse the included binaries while the solver source matches the recorded SHA-256. If the source changes, [the native build helper](../../../tools/desktop_physics.py) compiles fresh binaries for the requested platforms in the temporary project. To force that step, run this at the repository root.

```sh
python tools/build_desktop.py --rebuild-physics
```

On Windows the helper uses MinGW-w64 `g++` for Windows, WSL with `g++` for Linux, and Zig 0.14.1 with `llvm-lipo` for the two Mac architectures. It checks `ZIG`, then PATH, then `Builds/_tools/zig-x86_64-windows-0.14.1/zig.exe`. Linux can build its own library with `g++`. On macOS the helper uses Apple's `clang++` for a universal library. Pass `--targets windows`, `--targets linux` or `--targets macos` to limit the build.

## Updating the libraries used by the Editor

Close Unity before replacing a loaded plugin. From the project root run the command for your system.

```sh
# Windows (MinGW-w64)
g++ -std=c++17 -O2 -static -shared Assets/Plugins/Source/Dopri54Physics.cpp -o Assets/Plugins/x86_64/PhysicsPlugin.dll

# Linux
g++ -std=c++17 -O2 -fvisibility=hidden -fPIC -shared -static-libgcc -static-libstdc++ Assets/Plugins/Source/Dopri54Physics.cpp -o Assets/Plugins/x86_64/libPhysicsPlugin.so

# macOS
clang++ -std=c++17 -O2 -fvisibility=hidden -arch x86_64 -arch arm64 -mmacosx-version-min=11.0 -dynamiclib -Wl,-install_name,@rpath/libPhysicsPlugin.dylib Assets/Plugins/Source/Dopri54Physics.cpp -o Assets/Plugins/libPhysicsPlugin.dylib
```

Keep each library's `.meta` file. Only update `PREBUILT_SOURCE` in the helper once all three binaries have been rebuilt and checked. It uses the SHA-256 of the UTF-8 source with LF line endings. Windows uses a thread pool for larger batches. Linux and macOS currently use the serial loop.
