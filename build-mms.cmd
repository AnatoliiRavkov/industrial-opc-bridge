@echo off
setlocal
cd /d "%~dp0"
if /i not "%VSCMD_ARG_TGT_ARCH%"=="x86" (
  echo Run from an x86 Native Tools Command Prompt for Visual Studio.
  exit /b 1
)
cmake -S third-party/libiec61850-1.6.1 -B target/native -G Ninja -DCMAKE_BUILD_TYPE=Release -DCONFIG_IEC61850_L2_GOOSE=OFF -DCONFIG_IEC61850_L2_SMV=OFF
if errorlevel 1 exit /b 1
cmake --build target/native --target iec61850-shared server_example_basic_io --parallel
if errorlevel 1 exit /b 1
dotnet restore opc-server/ModbusOpcServer.csproj -p:BridgeMms=true %*
if errorlevel 1 exit /b 1
dotnet build opc-server/ModbusOpcServer.csproj -p:BridgeMms=true --no-restore -c Release -o target/bridge
if errorlevel 1 exit /b 1
copy /y target\native\src\iec61850.dll target\bridge\iec61850.dll >nul
exit /b %errorlevel%