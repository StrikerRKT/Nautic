# Building

Nautic has two parts: the application and Dolphin Boot, the GameCube menu. Dolphin Boot comes already built,
so the application is all you need to build.

| Path | Content |
|---|---|
| `src/` | The application: C#, .NET 10 and WPF |
| `firmware/` | Source of Dolphin Boot: C and PowerPC assembly |
| `assets/` | Dolphin Boot already built, artwork, typeface and license texts |
| `tools/firmware/` | Check that Dolphin Boot rebuilds to the same file |

## The application

You need Windows and the .NET 10 SDK, 10.0.404 or later (see [global.json](../global.json)). From the repository
root:

```powershell
dotnet build Nautic.slnx -c Release
```

To create the package in `build/Nautic`:

```powershell
dotnet publish src/Nautic.App/Nautic.App.csproj -p:PublishProfile=Release -o build/Nautic
```

That folder must be new or empty: delete it before you publish again. The result has the same files as the official package, without its signature. It is framework-dependent: it
runs on the installed .NET 10 Desktop Runtime (x64).

## Dolphin Boot

You need an MSYS2 shell with:

- devkitPPC (devkitPro), GCC 16.2.0, and libogc2;
- GNU Make;
- Go, with `GOROOT=/mingw64/lib/go`;
- Python 3 with `pyelftools`.

From the repository root:

```bash
bash tools/firmware/reproduce.sh "$(mktemp -d)"
```

The script builds Dolphin Boot in a new temporary folder and prints `identical` when the result matches the file in
`assets/firmware/dolphin-boot/`. Exact versions, build steps and the changes made to the original program are in
[firmware/README.md](../firmware/README.md).
