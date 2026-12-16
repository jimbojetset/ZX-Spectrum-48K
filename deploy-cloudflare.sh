#!/bin/bash
set -euo pipefail

cd "$(dirname "$0")"
site="https://zx-spectrum-48k.pectrum-48.workers.dev"
usage="Usage: ./deploy-cloudflare.sh [--dry-run]"
case "$#:${1-}" in
    0:) dry_run=false ;;
    1:--dry-run) dry_run=true ;;
    1:-h|1:--help) echo "$usage"; exit 0 ;;
    *) echo "$usage" >&2; exit 2 ;;
esac

if [[ ! -f ROMs/48.rom || $(wc -c < ROMs/48.rom) -ne 16384 ]]; then
    echo "A 16 KiB ROM is required at ROMs/48.rom." >&2
    exit 1
fi
if [[ ! -f Test/SpectrumSelfTest.cs ]]; then
    echo "Restore Test/SpectrumSelfTest.cs from your local backup before deploying." >&2
    exit 1
fi

build=$(mktemp -d "${TMPDIR:-/tmp}/zx-spectrum-deploy.XXXXXXXX")
trap 'rm -rf "$build"' EXIT
tools="$PWD/Cloudflare/bin"
node_package=node-v24.24.0-darwin-arm64
if [[ $(uname -sm) == "Darwin arm64" ]] && { ! command -v node >/dev/null || ! command -v npm >/dev/null; }; then
    export PATH="$tools/$node_package/bin:$PATH"
    if ! command -v node >/dev/null || ! command -v npm >/dev/null; then
        echo "Installing Node.js for this project…"
        mkdir -p "$tools"
        curl -fsSL --retry 3 "https://nodejs.org/dist/v24.24.0/$node_package.tar.gz" -o "$build/node.tar.gz"
        echo "a729e07b7a04780eaf657544ab0a6d6c25a64a06f835cbc4caf50d9fe4126e14  $build/node.tar.gz" | shasum -a 256 -c -
        tar -xzf "$build/node.tar.gz" -C "$tools"
    fi
fi

echo "Running Spectrum and Worker tests…"
dotnet run --project "ZX Spectrum 48K.csproj" -c Release -- --self-test
node --test Cloudflare/worker.test.mjs

# A clean publish keeps obsolete fingerprinted WebAssembly files out of the upload.
dotnet publish "Web/ZX Spectrum 48K Web.csproj" -c Release -p:CompressionEnabled=false -o "$build/site"
assets="$build/site/wwwroot"
cmp Assets/CRTbezel.png "$assets/Assets/CRTbezel.png"
cmp Assets/keyboard.png "$assets/Assets/keyboard.png"
cmp Web/wwwroot/games.json "$assets/games.json"

if ! wrangler=$(command -v wrangler); then
    version=4.174.0
    prefix="$tools/wrangler-$version"
    wrangler="$prefix/node_modules/.bin/wrangler"
    if [[ ! -x "$wrangler" ]]; then
        npm install --prefix "$prefix" --no-save --no-package-lock --no-fund --no-audit "wrangler@$version"
    fi
fi

export WRANGLER_SEND_METRICS=false WRANGLER_HIDE_BANNER=true
deploy=(deploy --config Cloudflare/wrangler.toml --assets "$assets")
if "$dry_run"; then
    "$wrangler" "${deploy[@]}" --dry-run
    echo "Dry run passed. Nothing was uploaded."
    exit 0
fi

"$wrangler" "${deploy[@]}"

check_cloudflare_site() (
    cd "$assets" || return 1
    local file
    for file in index.html app.css spectrum.js screen.js zxart.mjs \
        _framework/blazor.webassembly.js _framework/dotnet.js _framework/zx-spectrum-48k-web.*.wasm; do
        curl -fsSL --compressed --max-time 15 "$site/$file" | cmp -s "$file" - || return 1
    done
    curl -fsS --max-time 15 "$site/api/search?q=STUN%20Runner" |
        node -e 'const data = JSON.parse(require("node:fs").readFileSync(0, "utf8"));
                 process.exit(data.games?.some(game => game.id === 4965) ? 0 : 1)'
)

echo "Verifying the live emulator and catalogue…"
for attempt in {1..6}; do
    if check_cloudflare_site; then
        echo "Deployment verified at $site/"
        exit 0
    fi
    if [[ $attempt -lt 6 ]]; then sleep 5; fi
done
echo "Cloudflare accepted the upload, but verification failed. Check $site/ before redeploying." >&2
exit 1
