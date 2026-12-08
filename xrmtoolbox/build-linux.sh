#!/usr/bin/env bash
# Offline build on Linux (no NuGet access): Mono reference assemblies + stub. See README "Building".
set -euo pipefail
cd "$(dirname "$0")"
if [ ! -f lib/Microsoft.Xrm.Sdk.dll ]; then
  tmp=$(mktemp -d)
  git clone -q --depth 1 --filter=blob:none --sparse https://github.com/MscrmTools/XrmToolBox "$tmp/xtb"
  git -C "$tmp/xtb" sparse-checkout set "Referenced Assemblies"
  cp "$tmp/xtb/Referenced Assemblies/Microsoft.Xrm.Sdk.dll" "$tmp/xtb/Referenced Assemblies/Microsoft.Crm.Sdk.Proxy.dll" lib/
fi
dotnet restore src/DataverseHealthCheck --configfile nuget.offline.config
dotnet build src/DataverseHealthCheck -c Release --no-restore
dotnet restore tests/HealthCheck.Tests --configfile nuget.offline.config
dotnet run --project tests/HealthCheck.Tests --no-restore
