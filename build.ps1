# Builds the installers into dist\. Needs Windows and the .NET 10 SDK; the rest is fetched as packages.
#   .\build.ps1                 everything
#   .\build.ps1 -Only windows   just RojoManager-<version>-windows-x64-setup.exe
#   .\build.ps1 -Only linux     just the .deb and the .tar.gz
param([ValidateSet('all', 'windows', 'linux')][string]$Only = 'all')
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
[xml]$project = Get-Content RojoManager.csproj
$version = "$($project.Project.PropertyGroup.Version)".Trim()
$dist = Join-Path $PSScriptRoot 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null
$notices = 'LICENSE.txt', 'THIRD-PARTY-NOTICES.txt'

function New-Stage($name) {
    $folder = Join-Path $PSScriptRoot "obj\stage-$name"
    if (Test-Path $folder) { Remove-Item $folder -Recurse }
    (New-Item -ItemType Directory $folder).FullName
}

function Invoke-Checked($what, [scriptblock]$command) {
    & $command
    if ($LASTEXITCODE) { throw "$what failed." }
}

# Windows can't mark files as programs, so what goes in each archive is listed with its Linux permissions.
function New-Archive($file, $folder, $entries) {
    $now = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    $list = @('#mtree', '/set uid=0 gid=0 uname=root gname=root')
    foreach ($e in $entries) {
        $list += if ($e.From) { "$($e.To) type=file mode=$($e.Mode) contents=$($e.From)" } else { "$($e.To) type=dir mode=0755 time=$now" }
    }
    [IO.File]::WriteAllText("$folder\list.mtree", ($list -join "`n") + "`n")
    Push-Location $folder
    try { Invoke-Checked 'Packing' { & "$env:SystemRoot\System32\tar.exe" --format=gnutar -czf $file '@list.mtree' } } finally { Pop-Location }
}

function Copy-Text($from, $to, $replace = @{}) {
    $text = [IO.File]::ReadAllText((Resolve-Path $from)).Replace("`r`n", "`n")
    foreach ($key in $replace.Keys) { $text = $text.Replace($key, "$($replace[$key])") }
    [IO.File]::WriteAllText($to, $text)
}

if ($Only -ne 'linux') {
    $stage = New-Stage 'windows'
    Invoke-Checked 'The Windows build' { dotnet publish RojoManager.csproj -c Release -f net10.0-windows -r win-x64 --self-contained true -p:PublishReadyToRun=true -p:DebugType=none -o $stage -v q --nologo }
    Get-ChildItem $stage -Filter *.pdb | Remove-Item
    Copy-Item $notices $stage
    $root = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$HOME\.nuget\packages" }
    $compiler = Get-Item "$root\tools.innosetup\*\tools\ISCC.exe" | Select-Object -Last 1
    Invoke-Checked 'The Windows installer' { & $compiler /Qp "/DVersion=$version" "/DFiles=$stage" "/DOutput=$dist" installer\windows.iss }
}

if ($Only -ne 'windows') {
    $stage = New-Stage 'linux'
    Invoke-Checked 'The Linux build' { dotnet publish RojoManager.csproj -c Release -f net10.0 -r linux-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o $stage -v q --nologo }
    foreach ($name in $notices) { Copy-Text $name "$stage\$name" }
    Copy-Item Assets\icon.png $stage
    foreach ($name in 'install.sh', 'rojo-manager.desktop', 'deb-prerm') { Copy-Text "installer\$name" "$stage\$name" }

    New-Archive "$dist\RojoManager-$version-linux-x64.tar.gz" $stage (@(
        @{ To = 'rojo-manager' }
        @{ To = 'rojo-manager/install.sh'; From = 'install.sh'; Mode = '0755' }
        @{ To = 'rojo-manager/RojoManager'; From = 'RojoManager'; Mode = '0755' }
    ) + ($notices | ForEach-Object { @{ To = "rojo-manager/$_"; From = $_; Mode = '0644' } }))

    # A .deb is an "ar" archive of a version note, the package's description and its files.
    $size = [math]::Ceiling((Get-ChildItem $stage -File | Measure-Object Length -Sum).Sum / 1KB)
    Copy-Text installer\deb-control "$stage\control" @{ '@VERSION@' = $version; '@SIZE@' = $size }
    New-Archive "$stage\control.tar.gz" $stage @(@{ To = './control'; From = 'control'; Mode = '0644' }, @{ To = './prerm'; From = 'deb-prerm'; Mode = '0755' })
    $folders = './opt', './opt/rojo-manager', './usr', './usr/share', './usr/share/applications', './usr/share/doc', './usr/share/doc/rojo-manager',
        './usr/share/icons', './usr/share/icons/hicolor', './usr/share/icons/hicolor/256x256', './usr/share/icons/hicolor/256x256/apps'
    New-Archive "$stage\data.tar.gz" $stage (@($folders | ForEach-Object { @{ To = $_ } }) + @(
        @{ To = './opt/rojo-manager/RojoManager'; From = 'RojoManager'; Mode = '0755' }
        @{ To = './usr/share/applications/rojo-manager.desktop'; From = 'rojo-manager.desktop'; Mode = '0644' }
        @{ To = './usr/share/icons/hicolor/256x256/apps/rojo-manager.png'; From = 'icon.png'; Mode = '0644' }
        @{ To = './usr/share/doc/rojo-manager/copyright'; From = 'LICENSE.txt'; Mode = '0644' }
        @{ To = './usr/share/doc/rojo-manager/THIRD-PARTY-NOTICES.txt'; From = 'THIRD-PARTY-NOTICES.txt'; Mode = '0644' }
    ))
    [IO.File]::WriteAllText("$stage\debian-binary", "2.0`n")
    $deb = [IO.File]::Create("$dist\rojo-manager_${version}_amd64.deb")
    try {
        function Write-Ascii($text) { $bytes = [Text.Encoding]::ASCII.GetBytes($text); $deb.Write($bytes, 0, $bytes.Length) }
        Write-Ascii "!<arch>`n"
        $time = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
        foreach ($name in 'debian-binary', 'control.tar.gz', 'data.tar.gz') {
            $bytes = [IO.File]::ReadAllBytes("$stage\$name")
            Write-Ascii ('{0,-16}{1,-12}{2,-6}{3,-6}{4,-8}{5,-10}' -f $name, $time, 0, 0, '100644', $bytes.Length)
            Write-Ascii ([string][char]96 + "`n")
            $deb.Write($bytes, 0, $bytes.Length)
            if ($bytes.Length % 2) { Write-Ascii "`n" }
        }
    } finally { $deb.Dispose() }
}
Get-ChildItem $dist -File | ForEach-Object { '{0}  {1:n1} MB' -f $_.Name, ($_.Length / 1MB) }
