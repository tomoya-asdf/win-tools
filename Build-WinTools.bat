@echo off
setlocal DisableDelayedExpansion
pushd "%~dp0" || exit /b 1
where dotnet >nul 2>&1 || (
  echo Install the .NET 10 SDK for Windows x64 before building.
  popd
  exit /b 1
)
where cargo >nul 2>&1 || (
  echo Install Rust and the Visual Studio C++ build tools before building.
  popd
  exit /b 1
)
cargo test --all-targets --locked --manifest-path "tools\glazewm\Cargo.toml" || goto :failed
cargo build --release --locked --manifest-path "tools\glazewm\Cargo.toml" || goto :failed
dotnet run --project "tests\core\WinTools.Core.Tests.csproj" -c Release || goto :failed
set "PUBLISH=-c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false"
dotnet publish "tools\search\engine\WinTools.Search.csproj" %PUBLISH% -o "%CD%\bin" || goto :failed
dotnet publish "tools\explorer\native\WinTools.Explorer.csproj" %PUBLISH% -o "%CD%\bin" || goto :failed
dotnet publish "tools\workspace\native\WinTools.Workspace.csproj" %PUBLISH% -o "%CD%\bin" || goto :failed
dotnet publish "tools\launcher\native\WinTools.Launcher.csproj" %PUBLISH% -o "%CD%\bin" || goto :failed
dotnet publish "tools\cli\native\WinTools.CLI.csproj" %PUBLISH% -o "%CD%\bin" || goto :failed
dotnet publish "tools\mcp\native\WinTools.MCP.csproj" %PUBLISH% -o "%CD%\bin" || goto :failed
copy /y "tools\core\WinTools.Builtins.json" "bin\WinTools.Builtins.json" >nul || goto :failed
copy /y "tools\glazewm\target\release\wintools-glazewm.exe" "bin\wintools-glazewm.exe" >nul || goto :failed
copy /y "tools\glazewm\config.yaml" "bin\WinTools.GlazeWM.yaml" >nul || goto :failed
start "" /wait "bin\WinTools.Launcher.exe" --self-test || goto :failed
echo Build complete. Run bin\WinTools.Launcher.exe.
popd
exit /b 0
:failed
echo Build or launcher smoke test failed.
popd
exit /b 1
