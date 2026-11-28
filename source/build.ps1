[CmdletBinding()]
param([switch]$RenderArtwork)

$ErrorActionPreference = 'Stop'
$source = $PSScriptRoot
$destination = Join-Path (Split-Path $source -Parent) 'Rover.exe'
$framework = Join-Path ([Environment]::GetFolderPath('Windows')) 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path -LiteralPath (Join-Path $framework 'csc.exe'))) {
    $framework = Join-Path ([Environment]::GetFolderPath('Windows')) 'Microsoft.NET\Framework\v4.0.30319'
}
$compiler = Join-Path $framework 'csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    throw 'The Windows .NET Framework C# compiler was not found.'
}

if ($RenderArtwork) {
    & python (Join-Path $source 'art\render_rover.py')
    if ($LASTEXITCODE -ne 0) { throw 'Sprite rendering failed.' }
}

$assets = Join-Path $source 'assets'
$icon = Join-Path $assets 'rover.ico'
$sprites = Join-Path $assets 'rover.png'
$retro = Join-Path $assets 'rover_retro.png'
$frames = Join-Path $assets 'rover.csv'
$eyes = Join-Path $assets 'rover.eyes'
$manifest = Join-Path $source 'Rover.manifest'
$sources = @(Get-ChildItem -LiteralPath $source -Filter '*.cs' -File | ForEach-Object FullName)
$options = @(
    '/nologo', '/target:winexe', '/platform:anycpu', '/optimize+', '/unsafe+', '/codepage:65001', '/define:TRACE',
    '/reference:System.Drawing.dll', '/reference:System.Windows.Forms.dll',
    "/out:$destination", "/win32icon:$icon", "/win32manifest:$manifest",
    "/resource:$icon,rover.icon", "/resource:$sprites,rover.sprites", "/resource:$retro,rover.retro",
    "/resource:$frames,rover.frames", "/resource:$eyes,rover.eyes"
)
& $compiler @options @sources
if ($LASTEXITCODE -ne 0) { throw 'Rover compilation failed.' }
if ($RenderArtwork) {
    & python (Join-Path $source 'art\make_preview.py')
    if ($LASTEXITCODE -ne 0) { throw 'Preview rendering failed.' }
}
Write-Output $destination
