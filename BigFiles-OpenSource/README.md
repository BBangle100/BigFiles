# BigFiles

**BigFiles** is a Windows desktop utility built with C# and WPF.

This repository contains the application source code. Downloadable application builds are published separately on the [GitHub Releases page](https://github.com/BBangle100/BigFiles/releases).

## Project

- **Platform:** Windows
- **UI:** WPF and Windows Forms
- **Framework:** .NET 10 (`net10.0-windows`)
- **Publish target:** Windows x64
- **NuGet dependency:** `System.Management` 9.0.0

The source tree includes the application windows, services, models, and bundled assets.

## Requirements

To build the project, install:

1. Windows
2. The .NET 10 SDK
3. Visual Studio 2022 with the .NET desktop development workload, or the .NET CLI

Open `BigFiles.slnx` in Visual Studio, or build from the repository root:

```powershell
dotnet build BigFiles.slnx -c Release
```

## Publish

Run `publish.bat` from the repository root on Windows:

```bat
publish.bat
```

The script publishes a self-contained, single-file Windows x64 executable to the `publish` directory. The target computer does not need a separate .NET runtime installation.

You can also run the underlying command manually:

```powershell
dotnet publish BigFiles\BigFiles.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish
```

## Repository layout

```text
.
├── BigFiles/
│   ├── Assets/
│   ├── Models/
│   ├── Properties/
│   ├── Services/
│   ├── *.cs
│   ├── *.xaml
│   └── BigFiles.csproj
├── BigFiles.slnx
├── publish.bat
├── .gitignore
├── LICENSE
└── README.md
```

## Releases

Prebuilt downloads are available on the [Releases page](https://github.com/BBangle100/BigFiles/releases).

## License

This project is licensed under the MIT License. See [LICENSE](LICENSE) for details.
