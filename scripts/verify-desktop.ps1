param(
    [Parameter(Mandatory)][string]$Directory,
    [switch]$Signed,
    [ValidatePattern('^\d+\.\d+\.\d+\.\d+$')][string]$ExpectedVersion
)
$ErrorActionPreference='Stop'
$items=@(Get-ChildItem -Force -LiteralPath $Directory)
if($items.Count -ne 2 -or (Compare-Object @('MashiroCast.exe','viewer.exe') $items.Name -CaseSensitive)){
    throw 'Expected exactly MashiroCast.exe and viewer.exe'
}
$publisher=$null
foreach($file in $items){
    if($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Expected regular files'}
    $v=$file.VersionInfo
    if(!$ExpectedVersion){$ExpectedVersion=$v.FileVersion}
    if($ExpectedVersion -notmatch '^\d+\.\d+\.\d+\.\d+$' -or $v.FileVersion -cne $ExpectedVersion -or
       $v.ProductVersion -cne $ExpectedVersion -or $v.ProductName -cne 'MashiroCast' -or $v.OriginalFilename -cne $file.Name){
        throw "Unexpected product, filename or version for $($file.Name)"
    }
    $sig=Get-AuthenticodeSignature -LiteralPath $file.FullName
    if($Signed){
        if($sig.Status -ne 'Valid' -or $sig.SignatureType -ne 'Authenticode' -or !$sig.TimeStamperCertificate -or
           $sig.SignerCertificate.GetNameInfo('SimpleName',$false) -cne 'SignPath Foundation'){
            throw "Missing trusted SignPath Foundation signature or timestamp for $($file.Name)"
        }
        if($publisher -and $sig.SignerCertificate.Thumbprint -ne $publisher){throw 'Signer mismatch'}
        $publisher=$sig.SignerCertificate.Thumbprint
    }elseif($sig.Status -ne 'NotSigned'){throw 'Signing input must be unsigned'}
    Write-Host "$($file.Name) $ExpectedVersion $($sig.Status)"
}
if($env:GITHUB_OUTPUT){"version=$ExpectedVersion" | Out-File -FilePath $env:GITHUB_OUTPUT -Encoding utf8 -Append}
