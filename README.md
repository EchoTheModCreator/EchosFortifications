# EchosFortifications

EchosFortifications is a plugin for Ages of Conflict. It adds a fortification system with construction, management, maintenance and AI-controlled decisions.

## Features

- Build, upgrade and remove fortifications.
- Track fortification levels, condition and durability.
- Manage construction costs and maintenance.
- Configure economy-related settings.
- Let AI-controlled countries plan and manage fortifications.
- View and manage fortifications through the in-game interface.
- Save and load fortification data.
- Use the interface in multiple languages.

## Requirements

- Ages of Conflict.
- BepInEx, installed for the game.
- .NET Framework 4.7.2 Developer Pack.
- A .NET SDK with a C# 14 compiler.
- The game and BepInEx assemblies listed in the project file.

## Dependencies

The project references these game and plugin assemblies:

- BepInEx
- 0Harmony
- Assembly-CSharp
- UnityEngine.CoreModule
- Unity.InputSystem
- UnityEngine.UI
- UnityEngine.UIModule
- UnityEngine.IMGUIModule
- UnityEngine.TextRenderingModule

System.Core is provided by the .NET Framework.

## Project layout

- `Fortifications/Plugin.cs` contains the main plugin and the fortification systems.
- `Fortifications/FortWindowDrag.cs` handles dragging the fortification window.
- `Properties/AssemblyInfo.cs` contains assembly metadata.
- `Fortifications.csproj` contains the build settings and references.

## Building

The project uses the game files and BepInEx assemblies from the local game installation. They are not included in this repository.

On Windows, open a terminal in the project directory and run:

```powershell
dotnet build -p:AOCGameDir="C:\Path\To\Ages of Conflict"
```

`AOCGameDir` should point to the folder containing `Ages of Conflict.exe` and the `Ages of Conflict_Data` and `BepInEx` folders.

The project file looks for the game assemblies in:

- `$(AOCGameDir)\Ages of Conflict_Data\Managed`
- `$(AOCGameDir)\BepInEx\core`

Make sure the .NET Framework 4.7.2 Developer Pack and a .NET SDK with C# 14 support are installed. If your game uses a different folder layout, update the assembly paths in `Fortifications.csproj`.

The compiled assembly is written to the project's `bin` directory.

## Plugin information

- Plugin ID: `com.fortifications.aoc`
- Plugin name: `Fortifications`
- Plugin version: `1.0.4`
- Target framework: `.NET Framework 4.7.2`
