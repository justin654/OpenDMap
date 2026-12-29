#!/bin/sh
# Builds what people download, a folder and a ZIP file that run without .NET:
#   sh scripts/release.sh [win-x64|linux-x64|osx-arm64|osx-x64 ...]
# Only win-x64 was ever started, so the others are named untested.
set -e
cd "$(dirname "$0")/.."
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)
packages=$(dotnet nuget locals global-packages --list | sed 's/^global-packages: //' | tr '\\' '/')
out=artifacts/release
mkdir -p "$out"

for system in ${@:-win-x64 linux-x64 osx-arm64 osx-x64}; do
  name=OpenDMap-$version-$system
  [ "$system" = win-x64 ] || name=$name-untested
  rm -rf "${out:?}/$name" "$out/$name.zip"
  dotnet publish src/OpenDMap.App -c Release -r "$system" --self-contained -p:PublishSingleFile=true -p:DebugType=none \
    -o "$out/$name" -v q -nologo
  rm -f "$out/$name"/*.pdb # of the native libraries, over 100 MB

  cp LICENSE "$out/$name/LICENSE.txt"
  cp THIRD-PARTY-NOTICES.md "$out/$name/THIRD-PARTY-NOTICES.txt"
  cp docs/guide.md "$out/$name/Guide.txt"
  # the license files of every library that is in it: from its package or, where that has none, from licenses/
  grep -oE '"[^"/]+/[0-9][^"]*": \{' "src/OpenDMap.App/obj/Release/net10.0/$system/OpenDMap.deps.json" | sort -u \
    | tr 'A-Z' 'a-z' | sed 's/^"\(runtimepack\.\)\{0,1\}//; s/": {$//' | grep -v '^opendmap' | while read -r library; do
      id=${library%/*}
      case $id in avalonia.angle*) ;; avalonia*) id=avalonia ;; esac
      from=$packages$library
      ls "$from"/LICENSE* > /dev/null 2>&1 || from=licenses/$id
      if ! ls "$from"/LICENSE* > /dev/null 2>&1; then
        echo "$library has no license file. Put it into licenses/$id." >&2
        exit 1
      fi
      mkdir -p "$out/$name/licenses/$id"
      for file in "$from"/LICENSE* "$from"/NOTICE* "$from"/THIRD-PARTY-NOTICES*; do
        [ ! -f "$file" ] || cp "$file" "$out/$name/licenses/$id/"
      done
    done

  cp -R licenses/tabler-icons "$out/$name/licenses/" # no package, so the list above doesn't have it

  if find "$out/$name" -type f | grep -iE '\.(dmap|pul|pux|scene|ani|dds|tga|msk|wdf|tp[id]|7z|odmap)$'; then
    echo "No file of a game may be in a release." >&2
    exit 1
  fi
  if command -v zip > /dev/null; then
    (cd "$out" && zip -qr "$name.zip" "$name")
  else
    "$SYSTEMROOT/System32/tar.exe" -a -c -f "$out/$name.zip" -C "$out" "$name"
  fi
  du -sh "$out/$name" "$out/$name.zip"
done
