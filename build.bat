@echo off
setlocal

:: Prefer user-installed dotnet SDK if present, otherwise fall back to PATH
if exist "C:\Users\Neuron\dotnet\dotnet.exe" (
    set DOTNET="C:\Users\Neuron\dotnet\dotnet.exe"
) else (
    where dotnet >nul 2>nul
    if %ERRORLEVEL% equ 0 (
        set DOTNET=dotnet
    ) else (
        echo Error: dotnet SDK not found! Please install .NET SDK or run dotnet-install script.
        pause
        exit /b 1
    )
)

echo ===================================================
echo Building LuminaControl on modern .NET...
echo ===================================================
%DOTNET% build -c Release

if %ERRORLEVEL% equ 0 (
    echo ===================================================
    echo Publishing self-contained single-file executable...
    echo ===================================================
    %DOTNET% publish -c Release -r win-x64 -p:PublishSingleFile=true -p:SelfContained=true -p:PublishReadyToRun=true --self-contained true
    
    if %ERRORLEVEL% equ 0 (
        echo ===================================================
        echo Success! Executable created in:
        echo bin\Release\net8.0-windows10.0.19041.0\win-x64\publish\LuminaControl.exe
        echo ===================================================

        if exist "D:\Pro\LuminaControl\" (
            echo Updating D:\Pro\LuminaControl\ ...
            taskkill /IM LuminaControl.exe /F >nul 2>nul
            timeout /t 1 /nobreak >nul
            copy /Y "bin\Release\net8.0-windows10.0.19041.0\win-x64\publish\LuminaControl.exe" "D:\Pro\LuminaControl\LuminaControl.exe" >nul
            xcopy /E /Y /I /Q "web\*" "D:\Pro\LuminaControl\web\" >nul
            if exist "..\LuminaMobile\app\build\outputs\apk\debug\app-debug.apk" (
                copy /Y "..\LuminaMobile\app\build\outputs\apk\debug\app-debug.apk" "D:\Pro\LuminaControl\LuminaMobile.apk" >nul
            )
            start "" /D "D:\Pro\LuminaControl" "D:\Pro\LuminaControl\LuminaControl.exe"
            echo Updated and restarted D:\Pro\LuminaControl\LuminaControl.exe
        )
    ) else (
        echo Publish FAILED!
    )
) else (
    echo Build FAILED!
)

pause
