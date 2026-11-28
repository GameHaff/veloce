function Get-WindowsTestGame([string]$Destination) {
    $root = New-Item -ItemType Directory -Force $Destination
    $archives = @(
        @{ Name = 'openttd'; Url = 'https://cdn.openttd.org/openttd-releases/15.3/openttd-15.3-windows-win64.zip'; Hash = '61c0a6a43d81008c7ff4330fb56351bbf66a980cdad041f1d0e08b51f2eeb34c' }
        @{ Name = 'opengfx'; Url = 'https://cdn.openttd.org/opengfx-releases/8.0/opengfx-8.0-all.zip'; Hash = '43a0c1dabf39cb865394f3a6cc36d4da5c10ecfaaf55652043104806810903be' }
    )
    foreach ($archive in $archives) {
        $zip = Join-Path $root.FullName ($archive.Name + '.zip')
        Invoke-WebRequest -UseBasicParsing -Uri $archive.Url -OutFile $zip -TimeoutSec 90
        if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne $archive.Hash) {
            throw "Unexpected checksum for $($archive.Name)"
        }
        Expand-Archive $zip $root.FullName
    }
    $game = Get-ChildItem $root.FullName -Recurse -Filter openttd.exe | Select-Object -First 1
    if (!$game) { throw 'OpenTTD executable missing from the official archive.' }
    Copy-Item (Join-Path $root.FullName 'opengfx-8.0.tar') (Join-Path $game.DirectoryName 'baseset')
    return $game
}
