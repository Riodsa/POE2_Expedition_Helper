[CmdletBinding()]
param(
    [switch]$SkipBuild,
    [switch]$NoDesktopShortcut,
    [switch]$SelfContained,
    [switch]$Launch
)

$ErrorActionPreference = 'Stop'

$AppName = 'PoE2 Overlay'
$AppDisplayName = 'PoE2 Overlay — Expedition OCR & Price Search'
$AppId = 'Poe2Overlay.DesktopApp'
$AppVersion = '1.0.0'
$ExeName = 'Poe2Overlay.exe'
$UninstallKeyName = 'PoE2Overlay'

$RepoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$ProjectFile = Join-Path $RepoRoot 'Poe2Overlay\Poe2Overlay.csproj'
$DistDir = Join-Path $RepoRoot 'dist'
$DistExe = Join-Path $DistDir $ExeName
$IconSource = Join-Path $RepoRoot 'Poe2Overlay\Assets\app.ico'

$InstallDir = Join-Path $env:LOCALAPPDATA 'Programs\PoE2 Overlay'
$InstalledExe = Join-Path $InstallDir $ExeName
$StartMenuShortcut = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\PoE2 Overlay.lnk'
$DesktopDir = [Environment]::GetFolderPath('Desktop')
$DesktopShortcut = Join-Path $DesktopDir 'PoE2 Overlay.lnk'

function Set-ShortcutWithAppId {
    param(
        [string]$ShortcutPath,
        [string]$TargetPath,
        [string]$WorkingDirectory,
        [string]$Description,
        [string]$IconLocation,
        [string]$AppUserModelId
    )

    $shortcutDir = Split-Path -Parent $ShortcutPath
    if (-not (Test-Path $shortcutDir)) {
        New-Item -ItemType Directory -Path $shortcutDir -Force | Out-Null
    }

    $wsh = New-Object -ComObject WScript.Shell
    $sc = $wsh.CreateShortcut($ShortcutPath)
    $sc.TargetPath = $TargetPath
    $sc.WorkingDirectory = $WorkingDirectory
    $sc.Description = $Description
    $sc.IconLocation = $IconLocation
    $sc.Save()
    [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($sc)
    [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($wsh)

    # Stamp System.AppUserModel.ID onto the .lnk for clean Windows 10/11 Taskbar pinning & Start Menu integration
    if (-not ([System.Management.Automation.PSTypeName]'ShortcutAppIdHelper').Type) {
        $cs = @"
using System;
using System.Runtime.InteropServices;

public static class ShortcutAppIdHelper
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr pwszVal;
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class CShellLink { }

    [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        int GetCount(out uint cProps);
        int GetAt(uint iProp, out PROPERTYKEY pkey);
        int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        int SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
        int Commit();
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);

    public static void SetAppUserModelId(string shortcutPath, string appId)
    {
        var link = new CShellLink();
        var pv = new PROPVARIANT();
        try
        {
            var persistFile = (IPersistFile)link;
            const uint STGM_READWRITE = 0x00000002;
            persistFile.Load(shortcutPath, STGM_READWRITE);

            var store = (IPropertyStore)link;
            var key = new PROPERTYKEY
            {
                fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
                pid = 5 // System.AppUserModel.ID
            };
            pv.vt = 31; // VT_LPWSTR
            pv.pwszVal = Marshal.StringToCoTaskMemUni(appId);

            Marshal.ThrowExceptionForHR(store.SetValue(ref key, ref pv));
            Marshal.ThrowExceptionForHR(store.Commit());
            persistFile.Save(shortcutPath, true);
        }
        finally
        {
            PropVariantClear(ref pv);
            Marshal.ReleaseComObject(link);
        }
    }
}
"@
        Add-Type -TypeDefinition $cs
    }

    try {
        [ShortcutAppIdHelper]::SetAppUserModelId($ShortcutPath, $AppUserModelId)
    } catch {
        Write-Warning "Could not stamp AppUserModelID on $ShortcutPath : $_"
    }
}

Write-Host "=== Building & Installing $AppName ($AppVersion) ===" -ForegroundColor Yellow

# Stop running app cleanly before building/updating so exe files aren't locked
$running = Get-Process -Name 'Poe2Overlay' -ErrorAction SilentlyContinue
if ($running) {
    Write-Host "Stopping running PoE2 Overlay instance..." -ForegroundColor DarkYellow
    $running | ForEach-Object { $_.CloseMainWindow() | Out-Null }
    Start-Sleep -Milliseconds 500
    Get-Process -Name 'Poe2Overlay' -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 400
}

# 1. Publish single-file executable
if (-not $SkipBuild) {
    Write-Host "[1/4] Publishing single-file $ExeName (win-x64)..." -ForegroundColor Cyan
    if (Test-Path $DistDir) {
        Remove-Item -Path $DistDir -Recurse -Force
    }
    New-Item -ItemType Directory -Path $DistDir -Force | Out-Null

    $scArg = if ($SelfContained) { 'true' } else { 'false' }
    $compressArg = if ($SelfContained) { 'true' } else { 'false' }
    $publishArgs = @(
        'publish', $ProjectFile,
        '-c', 'Release',
        '-r', 'win-x64',
        '--self-contained', $scArg,
        '-p:PublishSingleFile=true',
        "-p:EnableCompressionInSingleFile=$compressArg",
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:DebugType=none',
        '-p:DebugSymbols=false',
        '-m:1',
        '-o', $DistDir
    )

    & dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE"
    }

    # Keep dist clean (single standalone .exe)
    Get-ChildItem -Path $DistDir -Filter '*.pdb' -ErrorAction SilentlyContinue | Remove-Item -Force
}

if (-not (Test-Path $DistExe)) {
    throw "Published executable not found at $DistExe"
}

$exeSizeBytes = (Get-Item $DistExe).Length
$exeSizeMB = [Math]::Round($exeSizeBytes / 1MB, 2)
Write-Host "      Built $DistExe ($exeSizeMB MB)" -ForegroundColor Green

# 2. Copy executable & uninstaller into install directory
Write-Host "[2/4] Preparing install directory ($InstallDir)..." -ForegroundColor Cyan

New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
Copy-Item -Path $DistExe -Destination $InstalledExe -Force
if (Test-Path $IconSource) {
    Copy-Item -Path $IconSource -Destination (Join-Path $InstallDir 'app.ico') -Force
}

# Write self-contained Uninstaller into install folder
$uninstallScriptPath = Join-Path $InstallDir 'Uninstall.ps1'
$uninstallScript = @"
param([switch]`$Silent)
`$ErrorActionPreference = 'SilentlyContinue'

`$InstallDir = '$InstallDir'
`$StartMenuShortcut = '$StartMenuShortcut'
`$DesktopShortcut = '$DesktopShortcut'

Get-Process -Name 'Poe2Overlay' | Stop-Process -Force
Start-Sleep -Milliseconds 300

if (Test-Path `$StartMenuShortcut) { Remove-Item -Path `$StartMenuShortcut -Force }
if (Test-Path `$DesktopShortcut) { Remove-Item -Path `$DesktopShortcut -Force }

Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'PoE2Overlay' -ErrorAction SilentlyContinue
Remove-Item -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$UninstallKeyName' -Recurse -Force -ErrorAction SilentlyContinue

if (-not `$Silent) {
    Add-Type -AssemblyName PresentationFramework
    [System.Windows.MessageBox]::Show(
        "PoE2 Overlay has been uninstalled.``n(Your settings remain safely saved at %AppData%\Poe2Overlay)",
        "PoE2 Overlay Uninstall",
        [System.Windows.MessageBoxButton]::OK,
        [System.Windows.MessageBoxImage]::Information
    ) | Out-Null
}

# Clean up install folder after this script exits
`$cleanupCmd = '/c timeout /t 2 /nobreak >nul & rmdir /s /q "' + `$InstallDir + '"'
Start-Process -FilePath 'cmd.exe' -ArgumentList `$cleanupCmd -WindowStyle Hidden
"@
[System.IO.File]::WriteAllText($uninstallScriptPath, $uninstallScript, [System.Text.UTF8Encoding]::new($true))

# 3. Create Start Menu & Desktop shortcuts
Write-Host "[3/4] Creating Start Menu & Desktop shortcuts..." -ForegroundColor Cyan
Set-ShortcutWithAppId `
    -ShortcutPath $StartMenuShortcut `
    -TargetPath $InstalledExe `
    -WorkingDirectory $InstallDir `
    -Description $AppDisplayName `
    -IconLocation "$InstalledExe,0" `
    -AppUserModelId $AppId

if (-not $NoDesktopShortcut) {
    Set-ShortcutWithAppId `
        -ShortcutPath $DesktopShortcut `
        -TargetPath $InstalledExe `
        -WorkingDirectory $InstallDir `
        -Description $AppDisplayName `
        -IconLocation "$InstalledExe,0" `
        -AppUserModelId $AppId
}

# Update HKCU Run startup path if user had Start-with-Windows enabled
$runRegPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$existingRun = (Get-ItemProperty -Path $runRegPath -Name 'PoE2Overlay' -ErrorAction SilentlyContinue).PoE2Overlay
if (-not [string]::IsNullOrWhiteSpace($existingRun)) {
    Set-ItemProperty -Path $runRegPath -Name 'PoE2Overlay' -Value "`"$InstalledExe`" --minimized"
}

# 4. Register in Windows Settings -> Apps -> Installed Apps (HKCU, no Admin needed)
Write-Host "[4/4] Registering in Windows Installed Apps..." -ForegroundColor Cyan
$uninstallRegPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$UninstallKeyName"
New-Item -Path $uninstallRegPath -Force | Out-Null

$sizeKB = [int][Math]::Ceiling($exeSizeBytes / 1KB)
$uninstallCmd = "powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$uninstallScriptPath`""
$quietUninstallCmd = "powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$uninstallScriptPath`" -Silent"

Set-ItemProperty -Path $uninstallRegPath -Name 'DisplayName'          -Value $AppName
Set-ItemProperty -Path $uninstallRegPath -Name 'DisplayVersion'       -Value $AppVersion
Set-ItemProperty -Path $uninstallRegPath -Name 'Publisher'            -Value 'Poe2Overlay'
Set-ItemProperty -Path $uninstallRegPath -Name 'DisplayIcon'          -Value "$InstalledExe,0"
Set-ItemProperty -Path $uninstallRegPath -Name 'InstallLocation'      -Value $InstallDir
Set-ItemProperty -Path $uninstallRegPath -Name 'InstallDate'          -Value (Get-Date -Format 'yyyyMMdd')
Set-ItemProperty -Path $uninstallRegPath -Name 'EstimatedSize'        -Value $sizeKB -Type DWord
Set-ItemProperty -Path $uninstallRegPath -Name 'NoModify'             -Value 1 -Type DWord
Set-ItemProperty -Path $uninstallRegPath -Name 'NoRepair'             -Value 1 -Type DWord
Set-ItemProperty -Path $uninstallRegPath -Name 'UninstallString'      -Value $uninstallCmd
Set-ItemProperty -Path $uninstallRegPath -Name 'QuietUninstallString' -Value $quietUninstallCmd

Write-Host ""
Write-Host "Installation complete!" -ForegroundColor Green
Write-Host "  Installed App : $InstalledExe ($exeSizeMB MB)"
Write-Host "  Portable Copy : $DistExe"
Write-Host "  Start Menu    : $StartMenuShortcut"
if (-not $NoDesktopShortcut) {
    Write-Host "  Desktop Icon  : $DesktopShortcut"
}
Write-Host "  Uninstall via : Windows Settings -> Apps -> Installed apps -> PoE2 Overlay"

if ($Launch) {
    Start-Process -FilePath $InstalledExe -WorkingDirectory $InstallDir
}
