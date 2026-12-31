#!/usr/bin/env bash
# Publishes the samples outside this source tree with the packages build/pack-nuget.sh made, and runs them, so that
# a package that lacks something fails here: one on nuget.org cannot be replaced. What the packages' own READMEs show
# is built too. Runs under whichever compositors build/smoke.sh finds.
#     build/check-nuget.sh 0.3.0-preview [the packages' directory]
set -euo pipefail
version="${1:?the version}"
packages="$(realpath "${2:-publish/nuget}")"
cd "$(dirname "$(readlink -f "$0")")/.."
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

# Ours from here and nowhere else, and kept out of the user's own cache, where this version would linger.
cat > "$work/nuget.config" <<XML
<configuration>
  <config><add key="globalPackagesFolder" value="$work/cache" /></config>
  <packageSources><clear />
    <add key="made" value="$packages" />
    <add key="nuget" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="made"><package pattern="Majorsilence.Wayland*" /><package pattern="Majorsilence.Forms.Wayland" /></packageSource>
    <packageSource key="nuget"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
XML
case "$(uname -m)" in aarch64) arch=arm64 ;; *) arch=x64 ;; esac
skia="$(sed -n 's/.*Include="SkiaSharp" Version="\([^"]*\)".*/\1/p' Directory.Packages.props)"

project() { # name, package, other packages...
    local name="$1" references="" reference
    shift
    for reference in "$@"; do
        references+="<PackageReference Include=\"${reference%=*}\" Version=\"${reference#*=}\" />"
    done
    mkdir "$work/$name"
    cat > "$work/$name/$name.csproj" <<XML
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
    <PublishAot>true</PublishAot>
    <TrimmerSingleWarn>false</TrimmerSingleWarn>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>$references</ItemGroup>
</Project>
XML
}

project Spike "Majorsilence.Wayland=$version" "SkiaSharp=$skia" "SkiaSharp.NativeAssets.Linux=$skia"
project Demo "Majorsilence.Wayland.Windowing=$version" "SkiaSharp=$skia" "SkiaSharp.NativeAssets.Linux=$skia"
project FormsSmoke "Majorsilence.Forms.Wayland=$version"
samples="Spike Demo FormsSmoke"
building=()
for sample in $samples; do
    cp "samples/$sample"/*.cs "$work/$sample/"
    dotnet publish "$work/$sample" -c Release -r "linux-$arch" -o "$work/out/$sample" > "$work/$sample.log" 2>&1 &
    building+=($!)
done
for package in Majorsilence.Wayland Majorsilence.Wayland.Windowing Majorsilence.Forms.Wayland; do
    project "Readme.$package" "$package=$version"
    sed -n '/^```csharp$/,/^```$/{/^```/d;p}' "src/$package/README.md" > "$work/Readme.$package/Program.cs"
done
# A README's lines need not be a whole program.
echo 'return;' >> "$work/Readme.Majorsilence.Wayland/Program.cs"
for package in Majorsilence.Wayland Majorsilence.Wayland.Windowing Majorsilence.Forms.Wayland; do
    dotnet build "$work/Readme.$package" -c Release > "$work/Readme.$package.log" 2>&1 &
    building+=($!)
done

failed=0
for build in "${building[@]}"; do
    wait "$build" || failed=1
done
if [ "$failed" != 0 ]; then
    cat "$work"/*.log
    exit 1
fi

for sample in $samples; do
    build/smoke.sh "$work/out/$sample/$sample"
done
echo "The packages work on their own."
