function ConvertMain($type, $arch) { 
	ConvertZip "$Final\simple-acme.v$($env:APPVEYOR_BUILD_VERSION).win-$arch.$type.zip" "$Final\win-acme.v$($env:APPVEYOR_BUILD_VERSION).$arch.$type.zip"
}

function ConvertZip($source, $destination) {
	Remove-Item $Temp\* -recurse
	Decompress $Temp $source
	SimpleToWin $Temp
	Compress $Temp $destination
}

ConvertMain "pluggable" "x64"
ConvertMain "pluggable" "x86"
ConvertMain "pluggable" "arm64"
ConvertMain "trimmed" "x64"
ConvertMain "trimmed" "x86"
ConvertMain "trimmed" "arm64"
ConvertNuGet