#!/bin/bash
# Tests, then makes dist/Lantern-Setup-<version>.exe. Needs the .NET 10 SDK and NSIS (apt install nsis).
set -euo pipefail
cd "$(dirname "$0")"
version=$(sed -n 's:.*<Version>\([0-9.]*\)</Version>.*:\1:p' Directory.Build.props)
rm -rf publish dist && mkdir dist
dotnet publish src/Lantern -c Release -o publish -p:DebugType=none -nologo
cp THIRD-PARTY.md publish/
LANTERN_PROGRAM="$PWD/publish" dotnet test tests/Lantern.Tests -nologo       # includes a look into the finished program
makensis -V2 -DVERSION="$version" installer/lantern.nsi
cd dist && sha256sum "Lantern-Setup-$version.exe" > "Lantern-Setup-$version.exe.sha256"
