# Copies the example games into wwwroot\games and writes wwwroot\games\games.json (the list the player shows).
# Run it again after adding or changing games. To add your own game, put its .nds file into one of the folders below
# (or add a folder to $groups) and run this script.
#   powershell -ExecutionPolicy Bypass -File make-games-list.ps1 [-From "<folder with the .nds files>"]
param([string]$From = (Join-Path $PSScriptRoot '..\NitroBlocks Studio\Full Finished Files'))

# Folder inside $From  ->  the heading shown in the list
$groups = [ordered]@{
    '2D'                = '2D games'
    '3D'                = '3D games'
    'Testing Games\One DSi' = 'Test games'
}

$to = Join-Path $PSScriptRoot 'wwwroot\games'
New-Item -ItemType Directory -Force $to | Out-Null
$list = @()
foreach ($folder in $groups.Keys) {
    $src = Join-Path $From $folder
    if (-not (Test-Path $src)) { Write-Warning "Not found: $src"; continue }
    $dest = Join-Path $to $folder
    New-Item -ItemType Directory -Force $dest | Out-Null
    foreach ($f in Get-ChildItem $src -Filter *.nds | Sort-Object Name) {
        Copy-Item $f.FullName (Join-Path $dest $f.Name) -Force
        $list += [ordered]@{ group = $groups[$folder]; name = $f.BaseName; file = ($folder -replace '\\', '/') + '/' + $f.Name }
    }
}
$json = ConvertTo-Json @($list) -Depth 3
[IO.File]::WriteAllText((Join-Path $to 'games.json'), $json, (New-Object Text.UTF8Encoding $false))
Write-Host "$($list.Count) games listed in $to\games.json"
