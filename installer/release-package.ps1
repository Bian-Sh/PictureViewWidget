#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Tag,
    [Parameter(Mandatory)][string]$Directory,
    [switch]$VerifyOnly
)

$ErrorActionPreference = 'Stop'
$parts = [regex]::Match($Tag, '\Av(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,4})\z')
if (!$parts.Success -or [int]$parts.Groups[1].Value -gt 255 -or [int]$parts.Groups[2].Value -gt 255 -or [int]$parts.Groups[3].Value -gt 65535) {
    throw '发布 Tag 必须为 vX.Y.Z，无前导零；MSI 各段上限为 255、255、65535。'
}

$version = $Tag.Substring(1)
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Directory)
$assetName = "PictureViewWidget-Setup-$version-win-x64.msi"
$asset = Join-Path $output $assetName
$checksum = Join-Path $output 'SHA256SUMS.txt'
$publish = Join-Path $output 'publish'

if (!$VerifyOnly) {
    if ((Test-Path -LiteralPath $asset) -or (Test-Path -LiteralPath $checksum) -or (Test-Path -LiteralPath $publish)) {
        throw '输出目录已有构建产物，请使用新的目录。'
    }

    Push-Location (Join-Path $PSScriptRoot '..')
    try {
        dotnet publish src/PictureViewWidget/PictureViewWidget.csproj -c Release -r win-x64 --self-contained true `
            -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false "-p:Version=$version" -o $publish | Out-Host
        if ($LASTEXITCODE -ne 0) { throw '看图挂件发布构建失败。' }

        dotnet tool run wix build (Join-Path $PSScriptRoot 'PictureViewWidget.wxs') -arch x64 `
            -b "Publish=$publish" -d "ProductVersion=$version" -o $asset | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'MSI 构建失败。' }
    } finally {
        Pop-Location
    }
}

$file = Get-Item -LiteralPath $asset
$installer = New-Object -ComObject WindowsInstaller.Installer
$database = $installer.OpenDatabase($file.FullName, 0)
$query = $database.OpenView('SELECT `Value` FROM `Property` WHERE `Property` = ''ProductVersion''')
$null = $query.Execute()
$productVersion = $query.Fetch().StringData(1)
$query.Close()
if ($productVersion -cne $version) { throw "MSI 的 ProductVersion 与 $Tag 不一致。" }
$summary = $database.SummaryInformation(0)
if (($summary.Property(7) -split ';')[0] -cne 'x64') { throw '安装包不是 x64。' }

$query = $database.OpenView('SELECT `FileName`, `FileSize` FROM `File`')
$null = $query.Execute()
$names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$installedBytes = 0L
$fileCount = 0
while ($row = $query.Fetch()) {
    $null = $names.Add(($row.StringData(1) -split '\|')[-1])
    $installedBytes += $row.IntegerData(2)
    $fileCount++
}
$query.Close()
foreach ($name in @('PictureViewWidget.exe', 'PictureViewWidget.dll', 'PictureViewWidget.runtimeconfig.json',
        'coreclr.dll', 'hostfxr.dll', 'PresentationFramework.dll', 'Magick.Native-Q8-x64.dll',
        'Microsoft.Data.Sqlite.dll', 'SQLitePCLRaw.core.dll', 'e_sqlite3.dll',
        'Magick.NET-Notice.txt', 'dotnet-THIRD-PARTY-NOTICES.txt')) {
    if (!$names.Contains($name)) { throw "MSI 缺少自包含多文件发布所需的 $name。" }
}

$query = $database.OpenView('SELECT `Directory_`, `Component_`, `Target`, `Icon_`, `WkDir` FROM `Shortcut` WHERE `Shortcut` = ''WidgetDesktop''')
$null = $query.Execute()
$desktopShortcut = $query.Fetch()
$query.Close()
if (!$desktopShortcut -or $desktopShortcut.StringData(1) -cne 'DesktopFolder' -or
        $desktopShortcut.StringData(2) -cne 'Widget' -or $desktopShortcut.StringData(3) -cne 'Product' -or
        $desktopShortcut.StringData(4) -cne 'WidgetIcon.exe' -or $desktopShortcut.StringData(5) -cne 'INSTALLFOLDER') {
    throw 'MSI 缺少指向看图挂件、使用应用图标的桌面快捷方式。'
}

$hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
$line = "$hash  $assetName"
if ($VerifyOnly) {
    if ((Get-Content -LiteralPath $checksum -Raw -Encoding ascii).Trim() -cne $line) { throw '安装包与 SHA-256 清单不一致。' }
} else {
    Set-Content -LiteralPath $checksum -Value "$line`n" -Encoding ascii -NoNewline
}

[pscustomobject]@{
    Version = $productVersion
    Installer = $file.FullName
    DownloadBytes = $file.Length
    InstalledFileCount = $fileCount
    InstalledBytes = $installedBytes
    SHA256 = $hash
}
