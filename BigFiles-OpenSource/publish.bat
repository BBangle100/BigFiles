@echo off
rem Builds BigFiles as a single self-contained exe (no .NET install needed on the target PC)
dotnet publish BigFiles\BigFiles.csproj -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true ^
  -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish
echo.
echo Done: publish\BigFiles.exe
pause
