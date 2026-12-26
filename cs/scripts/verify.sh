#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."

version=$(../scripts/version.sh "${TAG:?set TAG, e.g. v5.0.0}" nuget)
frameworks=$(dotnet msbuild src/EyePop/EyePop.csproj -getProperty:TargetFrameworks)
: "${frameworks:?set TargetFrameworks in Directory.Build.props}"

scratch=$(mktemp -d)
trap 'rm -rf "$scratch"' EXIT
cd "$scratch"
cat >verify.csproj <<XML
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFrameworks>$frameworks</TargetFrameworks>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="EyePop.Sdk" Version="[$version]" />
  </ItemGroup>
</Project>
XML
echo 'Console.WriteLine(EyePop.EyePopClient.Version);' >Program.cs

export NUGET_PACKAGES="$scratch/packages"

# nuget.org validates a pushed package before it lists it, which can take longer than the 20 minutes waited here.
attempts=60
for attempt in $(seq "$attempts"); do
  dotnet restore --source https://api.nuget.org/v3/index.json --no-cache >restore.log 2>&1 && break
  if [ "$attempt" -eq "$attempts" ]; then
    cat restore.log >&2
    [ "${ALLOW_UNLISTED:-}" = true ] || { echo "cannot restore EyePop.Sdk $version" >&2; exit 1; }
    echo "::warning::EyePop.Sdk $version is pushed but not yet listed on nuget.org: verify again later"
    exit 0
  fi
  sleep 20
done

for framework in ${frameworks//;/ }; do
  got=$(dotnet run -f "$framework" --no-restore)
  [ "$got" = "$version" ] || { echo "$framework: got $got, want $version" >&2; exit 1; }
  echo "ok EyePop.Sdk $got on $framework"
done
