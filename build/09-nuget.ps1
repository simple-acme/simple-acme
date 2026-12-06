# Publish NuGet
$Files = Get-ChildItem $Final
$NuGetPath = "..\..\nuget"
Push-Location $NuGetPath -ErrorAction Stop
git checkout main
git pull
$Files | Where-Object { $_.Extension -eq ".nupkg" } | Foreach-Object {
	Write-Host "Copying $($_.Name) to NuGet folder..."
	Copy-Item $_.FullName -Destination "." -Verbose
}
git add .
git commit -m "Release $env:APPVEYOR_REPO_TAG_NAME"
git push
Pop-Location