[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $PackagePath,

    [Parameter(Mandatory)]
    [string] $ManifestTool
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.ZipFile

$packageNamespace = 'http://schemas.microsoft.com/appx/manifest/foundation/windows10'
$capabilityNamespace = 'http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities'
$executionLevelNamespace = 'urn:schemas-microsoft-com:asm.v3'

if (-not (Test-Path -LiteralPath $ManifestTool -PathType Leaf)) {
    throw "Windows SDK manifest tool was not found at '$ManifestTool'."
}

$tempDir = [System.IO.Directory]::CreateTempSubdirectory('guideassistant-uac-')
try {
    $exePath = Join-Path $tempDir.FullName 'GuideAssistant.exe'
    $manifestPath = Join-Path $tempDir.FullName 'GuideAssistant.manifest'

    $archive = [System.IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $PackagePath).Path)
    try {
        $packageEntry = $archive.GetEntry('AppxManifest.xml')
        if ($null -eq $packageEntry) { throw 'MSIX has no AppxManifest.xml.' }

        $manifest = [System.Xml.XmlDocument]::new()
        $stream = $packageEntry.Open()
        try { $manifest.Load($stream) } finally { $stream.Dispose() }

        $namespaces = [System.Xml.XmlNamespaceManager]::new($manifest.NameTable)
        $namespaces.AddNamespace('appx', $packageNamespace)
        $namespaces.AddNamespace('rescap', $capabilityNamespace)
        $app = $manifest.SelectSingleNode('/appx:Package/appx:Applications/appx:Application[@Id="App"]', $namespaces)
        if ($null -eq $app -or $app.GetAttribute('Executable') -cne 'GuideAssistant.exe') {
            throw 'MSIX launch entry App does not point to GuideAssistant.exe.'
        }
        if ($app.GetAttribute('EntryPoint') -cne 'Windows.FullTrustApplication') {
            throw 'MSIX launch entry App is not a Windows.FullTrustApplication.'
        }
        foreach ($capability in 'runFullTrust', 'allowElevation') {
            $capabilityPath = '/appx:Package/appx:Capabilities/rescap:Capability[@Name="' + $capability + '"]'
            if ($null -eq $manifest.SelectSingleNode($capabilityPath, $namespaces)) {
                throw "MSIX is missing the '$capability' restricted capability."
            }
        }

        $exeEntry = $archive.GetEntry($app.GetAttribute('Executable'))
        if ($null -eq $exeEntry) { throw 'MSIX is missing its launch executable.' }
        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($exeEntry, $exePath)
    } finally {
        $archive.Dispose()
    }

    # Read the real EXE resource; a correct source .manifest does not prove
    # that packaging preserved it. The argument names PE resource ID 1.
    & $ManifestTool -nologo "-inputresource:$exePath;#1" "-out:$manifestPath"
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
        throw "Could not extract the launch EXE's embedded manifest (mt.exe exit $LASTEXITCODE)."
    }
    $exeManifest = [System.Xml.XmlDocument]::new()
    $exeManifest.Load($manifestPath)
    $levels = $exeManifest.GetElementsByTagName('requestedExecutionLevel', $executionLevelNamespace)
    if ($levels.Count -ne 1 -or $levels[0].GetAttribute('level') -cne 'requireAdministrator' -or
        $levels[0].GetAttribute('uiAccess') -cne 'false') {
        throw 'Release GuideAssistant.exe must request requireAdministrator with uiAccess=false.'
    }
    Write-Host 'MSIX elevation verified: Windows.FullTrustApplication + allowElevation; EXE requireAdministrator (uiAccess=false).'
} finally {
    Remove-Item -LiteralPath $tempDir.FullName -Recurse -Force -ErrorAction SilentlyContinue
}
