#!/usr/bin/env bash
# Makes the NuGet packages: build/pack-nuget.sh 0.3.0-preview [output directory]
set -euo pipefail
version="${1:?the version, such as 0.3.0-preview}"
output="$(realpath -m "${2:-publish/nuget}")"
cd "$(dirname "$(readlink -f "$0")")/.."

# Against the released Majorsilence.Forms, as whoever uses the package will have, and not a checkout beside this.
export MajorsilenceFormsRoot=/nonexistent
mkdir -p "$output"
for project in Majorsilence.Wayland Majorsilence.Wayland.Windowing Majorsilence.Forms.Wayland; do
    dotnet pack "src/$project" -c Release -p:Version="$version" -p:ContinuousIntegrationBuild=true -o "$output"
done
ls "$output"
